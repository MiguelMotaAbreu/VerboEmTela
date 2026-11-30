using System.IO;
using System.Threading.Channels;
using VerboEmTela.Core.Announcements;
using VerboEmTela.Core.Application;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Layout;
using VerboEmTela.Core.Processing;
using VerboEmTela.Ocr.Tesseract;
using VerboEmTela.Speech.SherpaOnnx;
using VerboEmTela.Windows.Application;
using VerboEmTela.Windows.Audio;
using VerboEmTela.Windows.Capture;
using VerboEmTela.Windows.Configuration;
using static VerboEmTela.Diagnostic.DiagnosticConsole;

namespace VerboEmTela.Diagnostic;

internal static class PanelVoiceMonitoring
{
    public static async Task RunAsync(
        IFrameSource source,
        IPanelLayoutRecognizer recognizer,
        CallRegionLayout regions,
        DisplayMonitor monitor,
        string voiceDirectory,
        string configurationPath,
        MonitoringConfiguration configuration,
        PanelMonitoringCommand launch,
        ApplicationStateMachine stateMachine,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new TesseractOcrRegionReader(
            Path.Combine(AppContext.BaseDirectory, "tessdata"),
            Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
        var voices = new LocalVoiceCatalog(voiceDirectory, configurationPath);
        var activeVoiceId = configuration.AnnouncementVoiceId ?? PiperSpeechEngine.DefaultVoiceId;
        using var speech = voices.Open(activeVoiceId);
        var processor = new CallFrameProcessor(recognizer, new CallRegionTextExtractor(regions, reader));
        var stateUpdates = new object();
        NotificationAreaStatus? statusIcon = null;
        var output = new DefaultWindowsAudioOutput(
            volume: launch.GetAnnouncementVolume(configuration),
            onPlaybackActiveChanged: ReportPlayback,
            onDeviceAvailabilityChanged: availability => Console.WriteLine(DescribeAudioDevice(availability)));
        var session = DiagnosticVoiceSession.Create(processor, speech, output, configuration, queueCapacity: 8);
        var audioTestEnabled = configuration.Profile is MonitoringConfiguration.TestProfile;
        var audioSettings = new PanelAudioSettings(configuration.AnnouncementVolumePercent, (decimal)configuration.AnnouncementSpeed, activeVoiceId);
        var voiceOptions = voices.VoiceIds.Select(id => new PanelVoiceOption(id,
            id == PiperSpeechEngine.DefaultVoiceId ? "Faber (padrão)" : id)).ToArray();
        var audioTestActive = false;
        string? audioTestResult = null;
        var windowCommands = Channel.CreateUnbounded<AnnouncementSessionCommand>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        await using var icon = await NotificationAreaStatus.OpenAsync(
            stateMachine.Current.State,
            (monitor,
                () => new PanelStatusSnapshot(
                    stateMachine.Current,
                    session.Statistics,
                    DescribeAudioDevice(output.DeviceAvailability),
                    audioTestEnabled,
                    Volatile.Read(ref audioTestActive),
                    Volatile.Read(ref audioTestResult),
                    Volatile.Read(ref audioSettings),
                    voiceOptions),
                command => windowCommands.Writer.TryWrite(command)),
            settings => Volatile.Write(ref audioSettings, settings),
            SaveAudioSettings,
            configurationPath);
        statusIcon = icon;

        speech.WarmUp();
        var resources = ProcessResourceMonitor.Start();
        ReportStatus(stateMachine.CompleteStartup());
        if (!Console.IsInputRedirected)
        {
            Console.WriteLine("Comandos do ensaio — P para pausar, R para retomar, C para ver contadores e recursos, Q para encerrar.");
            if (launch.StartsPaused)
            {
                Console.WriteLine("O piloto inicia pausado. Pressione R quando o ambiente estiver pronto para anúncios.");
            }
        }

        await AnnouncementSessionController.RunAsync(
            token => session.RunAsync(
                source, token,
                onPlaybackResult: result =>
                {
                    if (result is AnnouncementPlaybackResult.Played)
                    {
                        var label = launch.Mode is PanelMonitoringMode.MutedTest ? "Reproduções silenciosas" : "Reproduções";
                        Console.WriteLine($"{label} concluídas nesta sessão: {session.Statistics.Played}");
                    }
                },
                onPanelArmedChanged: ReportPanel,
                onFrameStatusChanged: status =>
                {
                    if (status is FrameProcessingStatus.IncompleteCall)
                    {
                        Console.WriteLine("Leitura incompleta em quadro de chamada. Aguardando uma leitura válida.");
                    }
                }),
            token => ReadPanelCommandAsync(windowCommands.Reader, WriteCounters, token),
            paused => ReportStatus(paused ? stateMachine.Pause() : stateMachine.Resume()),
            cancellationToken,
            playAudioTest: audioTestEnabled ? PlayAudioTestAsync : null,
            reportAudioTestActive: active => Volatile.Write(ref audioTestActive, active),
            startPaused: launch.StartsPaused).ConfigureAwait(false);

        async Task PlayAudioTestAsync(CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var settings = Volatile.Read(ref audioSettings);
                using var previewSpeech = string.Equals(settings.VoiceId, activeVoiceId, StringComparison.OrdinalIgnoreCase)
                    ? null : voices.Open(settings.VoiceId);
                var audio = (previewSpeech ?? speech).Synthesize(
                    "Teste de áudio do VerboEmTela. Dirija-se para a sala três.",
                    (float)settings.Speed);
                await output.PlayAtVolumeAsync(audio, settings.VolumePercent / 100f, token).ConfigureAwait(false);
                const string success = "Teste de áudio concluído.";
                Volatile.Write(ref audioTestResult, success);
                Console.WriteLine(success);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                var reason = $"Falha no teste de áudio ({error.GetType().Name}).";
                Volatile.Write(ref audioTestResult, reason);
                Console.Error.WriteLine(reason);
            }
        }

        void SaveAudioSettings(PanelAudioSettings settings)
        {
            try
            {
                voices.EnsureAvailable(settings.VoiceId);
            }
            catch (FileNotFoundException error)
            {
                throw new ConfigurationException(error.Message, error);
            }

            new MonitoringConfigurationEditor().SaveAudioSettings(configurationPath, settings.VolumePercent, settings.Speed, settings.VoiceId);
        }

        void WriteCounters()
        {
            var queue = session.GetQueueSnapshot();
            var totals = queue.Statistics;
            Console.WriteLine(
                $"{totals.Accepted} aceitas | {totals.QueueFull} recusadas por fila cheia | " +
                $"{totals.Expired} expiradas | {totals.Played} reproduzidas");
            Console.WriteLine($"Fila — {queue.Pending}/{queue.Capacity} pendentes | pico de {queue.PeakPending} pendentes nesta sessão");
            Console.WriteLine(DescribeAudioDevice(output.DeviceAvailability));
            Console.WriteLine(session.LastPanelRearmDuration is { } rearm
                ? $"Último rearme após perda — {rearm.TotalSeconds:F3} s desde o quadro de retorno."
                : "Rearme após perda — aguardando a primeira medição.");
            Console.WriteLine(session.LastPlaybackStartLatency is { } latency
                ? $"Último anúncio — {latency.TotalSeconds:F3} s do quadro inicial ao acionamento do áudio."
                : "Latência do anúncio — aguardando o primeiro acionamento do áudio.");
            WriteResourceUsage(resources.Read());
        }

        void ReportPanel(bool armed)
        {
            lock (stateUpdates)
            {
                ReportStatus(armed ? stateMachine.ConfirmPanelReady() : stateMachine.ReportPanelLost());
            }
        }

        void ReportPlayback(bool playing)
        {
            lock (stateUpdates)
            {
                var current = stateMachine.Current.State;
                if (playing && current is ApplicationState.Monitoring)
                {
                    ReportStatus(stateMachine.BeginSpeaking());
                }
                else if (!playing && current is ApplicationState.Speaking)
                {
                    ReportStatus(stateMachine.CompleteSpeaking());
                }
            }
        }

        void ReportStatus(ApplicationStatus status)
        {
            statusIcon?.SetState(status.State);
            WriteApplicationStatus(status);
        }
    }

    private static string DescribeAudioDevice(AudioDeviceAvailability availability) => availability switch
    {
        AudioDeviceAvailability.Available => "Áudio padrão disponível na última tentativa.",
        AudioDeviceAvailability.Unavailable => "Áudio padrão indisponível na última tentativa.",
        _ => "Áudio padrão aguardando a primeira tentativa de reprodução.",
    };

    private static async ValueTask<AnnouncementSessionCommand> ReadPanelCommandAsync(
        ChannelReader<AnnouncementSessionCommand> windowCommands,
        Action writeCounters,
        CancellationToken cancellationToken)
    {
        if (Console.IsInputRedirected)
        {
            return await windowCommands.ReadAsync(cancellationToken).ConfigureAwait(false);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (windowCommands.TryRead(out var command))
            {
                return command;
            }

            if (Console.KeyAvailable)
            {
                switch (Console.ReadKey(intercept: true).Key)
                {
                    case ConsoleKey.P:
                        return AnnouncementSessionCommand.Pause;
                    case ConsoleKey.R:
                        return AnnouncementSessionCommand.Resume;
                    case ConsoleKey.C:
                        writeCounters();
                        break;
                    case ConsoleKey.Q:
                        return AnnouncementSessionCommand.Stop;
                }
            }
            else
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
