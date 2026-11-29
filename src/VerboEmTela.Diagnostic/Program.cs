using System.Text;
using System.IO;
using System.Threading.Channels;
using VerboEmTela.Core.Announcements;
using VerboEmTela.Core.Application;
using VerboEmTela.Core.Detection;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Layout;
using VerboEmTela.Core.Processing;
using VerboEmTela.Diagnostic;
using VerboEmTela.Ocr.Tesseract;
using VerboEmTela.Speech.SherpaOnnx;
using VerboEmTela.Windows.Application;
using VerboEmTela.Windows.Audio;
using VerboEmTela.Windows.Capture;
using VerboEmTela.Windows.Configuration;

Console.OutputEncoding = Encoding.UTF8;

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

Console.CancelKeyPress += cancelHandler;

try
{
    return await RunAsync(args, cancellation);
}
finally
{
    Console.CancelKeyPress -= cancelHandler;
}

static async Task<int> RunAsync(
    string[] commandLineArguments,
    CancellationTokenSource cancellation)
{
    var cancellationToken = cancellation.Token;
    var stateMachine = new ApplicationStateMachine(
        new DiagnosticTransientContentCleaner());

    try
    {
        if (commandLineArguments is ["--prepare-startup", ..])
        {
            var withVoice = commandLineArguments is ["--prepare-startup", _, _, "--with-voice"];
            if (!withVoice && commandLineArguments is not ["--prepare-startup", _, _])
            {
                throw new ConfigurationException(
                    "Uso esperado: VerboEmTela.Diagnostic --prepare-startup <arquivo.json> <pasta-de-destino> [--with-voice].");
            }

            var configPath = Path.GetFullPath(commandLineArguments[1].Trim());
            var startupConfiguration = new MonitoringConfigurationLoader().LoadFile(configPath);
            _ = startupConfiguration.CreateOcrLayout() ?? throw new ConfigurationException(
                "A inicialização exige os quatro recortes em ocrRegions.");
            if (withVoice)
            {
                ValidateVoiceStartup(configPath, startupConfiguration);
            }

            var executable = Path.Combine(AppContext.BaseDirectory, "VerboEmTela.Diagnostic.exe");
            var shortcut = StartupShortcut.Prepare(commandLineArguments[2], executable, configPath, withVoice);
            Console.WriteLine($"Atalho preparado em {shortcut}");
            return 0;
        }

        if (commandLineArguments is ["--check-config", ..])
        {
            if (commandLineArguments is not ["--check-config", var configPath])
            {
                throw new ConfigurationException(
                    "Uso esperado: VerboEmTela.Diagnostic --check-config <arquivo.json>.");
            }

            var checkedConfiguration = new MonitoringConfigurationLoader().LoadFile(configPath);
            WriteProfile(checkedConfiguration.Profile);
            Console.WriteLine(checkedConfiguration.OcrRegions is null
                ? "Configuração válida para o diagnóstico visual."
                : "Configuração válida. Os quatro recortes de OCR cabem no quadro.");
            return 0;
        }

        using var instanceLease = SingleInstanceLease.TryAcquire(
            @"Local\VerboEmTela.SingleInstance");

        if (instanceLease is null)
        {
            stateMachine.Stop();
            Console.Error.WriteLine(
                "O VerboEmTela já está em execução nesta sessão do Windows.");
            return 5;
        }

        if (commandLineArguments is ["--test-session", .. var testArguments])
        {
            var mute = testArguments is [.., "--mute"];
            var simulateAudio = testArguments is [.., "--simulate-audio"];
            var options = mute || simulateAudio ? testArguments[..^1] : testArguments;
            var testConfiguration = options switch
            {
                [_] => MonitoringConfiguration.SafeDefault,
                [_, "--config", var testConfigPath] => new MonitoringConfigurationLoader().LoadFile(testConfigPath),
                _ => throw new ConfigurationException(
                    "Uso esperado: VerboEmTela.Diagnostic --test-session <pasta-da-voz> [--config <arquivo.json>] [--mute | --simulate-audio]."),
            };
            testConfiguration.RequireTestProfile();
            Console.WriteLine("VerboEmTela — sessão de teste com uma chamada fictícia");
            var testVoices = new LocalVoiceCatalog(options[0], options is [_, "--config", var path] ? path : null);
            await SyntheticCallSession.RunAsync(testVoices, testConfiguration, mute, simulateAudio, cancellationToken);
            Console.WriteLine(simulateAudio
                ? "Sessão fictícia concluída com áudio simulado."
                : "Sessão fictícia concluída com reprodução no dispositivo padrão.");
            return 0;
        }

        var launch = PanelMonitoringCommand.Parse(commandLineArguments, BundledVoiceDirectory());
        var configuration = launch.ConfigurationPath is { } configurationPath
            ? new MonitoringConfigurationLoader().LoadFile(configurationPath)
            : MonitoringConfiguration.SafeDefault;
        if (launch.Mode is PanelMonitoringMode.Pilot)
        {
            configuration.RequirePilotProfile();
            if (Console.IsInputRedirected)
            {
                throw new ConfigurationException("O piloto com voz exige um terminal interativo para pausar ou encerrar.");
            }
        }
        else if (launch.Mode is PanelMonitoringMode.MutedTest)
        {
            configuration.RequireTestProfile();
        }

        var ocrLayout = launch.UsesOcr
            ? configuration.CreateOcrLayout() ?? throw new ConfigurationException(
                "Este diagnóstico exige os quatro recortes em ocrRegions.")
            : null;
        if (launch.Mode is PanelMonitoringMode.VoiceStartup)
        {
            ValidateVoiceStartup(launch.ConfigurationPath!, configuration);
        }

        Console.WriteLine(launch.Mode switch
        {
            PanelMonitoringMode.VoiceStartup => "VerboEmTela — operação com voz",
            PanelMonitoringMode.Pilot => "VerboEmTela — piloto supervisionado com voz",
            PanelMonitoringMode.MutedTest => "VerboEmTela — teste integrado do painel com volume zero",
            PanelMonitoringMode.Visual => "VerboEmTela — diagnóstico visual sem OCR e sem voz",
            _ => "VerboEmTela — diagnóstico de OCR sem voz",
        });
        WriteProfile(configuration.Profile);
        WriteApplicationStatus(stateMachine.Current);
        Console.WriteLine(
            $"Configuração válida: {configuration.RequiredWidth}x" +
            $"{configuration.RequiredHeight}, {configuration.FramesPerSecond:g} FPS.");
        Console.WriteLine(launch.WaitForPanel
            ? "Aguardando um único painel válido. Pressione Ctrl+C para encerrar."
            : "Procurando um único painel válido nos monitores disponíveis...");

        var layoutRecognizer = new PanelLayoutRecognizer(
            new PanelLayoutRecognizerOptions
            {
                RequiredWidth = configuration.RequiredWidth,
                RequiredHeight = configuration.RequiredHeight,
            });
        var pixelCapture = new GdiScreenPixelCapture();
        var selector = new PanelMonitorSelector(
            new Win32DisplayMonitorProvider(),
            pixelCapture,
            layoutRecognizer);
        var selection = launch.WaitForPanel
            ? await selector.WaitForPanelAsync(cancellationToken)
            : selector.Select();

        if (selection.Status is not PanelMonitorSelectionStatus.Selected)
        {
            WriteApplicationStatus(stateMachine.Fail(
                "Não foi possível selecionar um único painel válido."));
            return ReportSelectionFailure(selection);
        }

        var monitor = selection.Monitor!;
        Console.WriteLine(
            $"Monitor selecionado: {monitor.DeviceName} " +
            $"({monitor.Bounds.Width}x{monitor.Bounds.Height} em " +
            $"{monitor.Bounds.Left},{monitor.Bounds.Top}).");
        Console.WriteLine(
            $"Monitorando a {configuration.FramesPerSecond:g} FPS. " +
            "Pressione Ctrl+C para encerrar.");

        var sourceOptions = new ScreenFrameSourceOptions
        {
            Region = monitor.Bounds,
            FramesPerSecond = configuration.FramesPerSecond,
        };
        if (ocrLayout is not null)
        {
            var source = new ScreenFrameSource(pixelCapture, sourceOptions);
            await launch.RunOcrAsync(
                () => MonitorOcrAsync(source, layoutRecognizer, ocrLayout, stateMachine, cancellationToken),
                voiceDirectory => RunPanelAnnouncementsAsync(
                    source, layoutRecognizer, ocrLayout, monitor, voiceDirectory,
                    Path.GetFullPath(launch.ConfigurationPath!.Trim()), configuration,
                    launch, stateMachine, cancellationToken));

            WriteApplicationStatus(stateMachine.Stop());
            return 0;
        }

        Console.WriteLine("Comandos: P = pausar, R = retomar, Q = encerrar.");
        WriteApplicationStatus(stateMachine.CompleteStartup());
        var captureGate = new FrameCaptureGate();
        var frameSource = new ScreenFrameSource(pixelCapture, sourceOptions, captureGate: captureGate);
        var monitoringRunner = new LayoutMonitoringRunner(layoutRecognizer);
        var commandTask = ReadCommandsAsync(
            captureGate,
            stateMachine,
            cancellation);

        try
        {
            await foreach (var state in monitoringRunner
                .RunAsync(frameSource, cancellationToken)
                .ConfigureAwait(false))
            {
                if (stateMachine.Current.State is ApplicationState.Paused)
                {
                    continue;
                }

                UpdateApplicationState(stateMachine, state);
                Console.WriteLine(FormatState(state));
            }
        }
        finally
        {
            cancellation.Cancel();

            try
            {
                await commandTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        WriteApplicationStatus(stateMachine.Stop());
        return 0;
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        if (stateMachine.Current.State is not ApplicationState.Stopped)
        {
            WriteApplicationStatus(stateMachine.Stop());
        }

        Console.WriteLine("Monitoramento encerrado.");
        return 0;
    }
    catch (ConfigurationException exception)
    {
        WriteApplicationStatus(stateMachine.Fail(exception.Message));
        Console.Error.WriteLine($"Configuração inválida: {exception.Message}");
        return 6;
    }
    catch (Exception exception)
    {
        // Messages from native components and the file system can include input data and paths.
        var reason = $"Falha técnica ({exception.GetType().Name}).";
        if (stateMachine.Current.State is not ApplicationState.Stopped)
        {
            WriteApplicationStatus(stateMachine.Fail(reason));
        }

        Console.Error.WriteLine(reason);
        return 10;
    }
}

static async Task RunPanelAnnouncementsAsync(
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
            onPanelArmedChanged: ReportPanel),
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

static string DescribeAudioDevice(AudioDeviceAvailability availability) => availability switch
{
    AudioDeviceAvailability.Available => "Áudio padrão disponível na última tentativa.",
    AudioDeviceAvailability.Unavailable => "Áudio padrão indisponível na última tentativa.",
    _ => "Áudio padrão aguardando a primeira tentativa de reprodução.",
};

static async ValueTask<AnnouncementSessionCommand> ReadPanelCommandAsync(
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

static async Task MonitorOcrAsync(
    IFrameSource source,
    IPanelLayoutRecognizer recognizer,
    CallRegionLayout regions,
    ApplicationStateMachine stateMachine,
    CancellationToken cancellationToken)
{
    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var runner = new FrameProcessingRunner(new CallFrameProcessor(
        recognizer, new CallRegionTextExtractor(regions, reader)));
    WriteApplicationStatus(stateMachine.CompleteStartup());

    var statistics = new OcrMonitoringStatistics();
    var resources = ProcessResourceMonitor.Start();
    try
    {
        await foreach (var result in runner.RunAsync(source, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            resources.SampleIfDue();
            var previousIncompletePeriods = statistics.IncompleteReadPeriods;
            statistics.Observe(result.Status, result.PanelLost);
            if (result.PanelLost)
            {
                WriteApplicationStatus(stateMachine.ReportPanelLost());
            }

            if (result.Status is FrameProcessingStatus.DashboardObserved &&
                stateMachine.Current.State is ApplicationState.Arming)
            {
                WriteApplicationStatus(stateMachine.ConfirmPanelReady());
            }
            else if (result.Status is FrameProcessingStatus.CallDetected)
            {
                Console.WriteLine($"Chamadas confirmadas nesta sessão: {statistics.ConfirmedCalls}");
            }
            else if (statistics.IncompleteReadPeriods > previousIncompletePeriods)
            {
                Console.WriteLine("Leitura incompleta em quadro de chamada.");
            }
        }
    }
    finally
    {
        Console.WriteLine(
            $"Resumo do OCR — {statistics.ConfirmedCalls} chamadas confirmadas | " +
            $"{statistics.IncompleteReadPeriods} períodos de leitura incompleta | " +
            $"{statistics.PanelLosses} perdas do painel | {statistics.Recoveries} rearmes");
        WriteResourceUsage(resources.Read(), resources.PeakPrivateMemoryBytes);
    }
}

static void WriteResourceUsage(ProcessResourceUsage? usage, long? peakPrivateMemoryBytes = null)
{
    const double bytesPerMiB = 1024.0 * 1024.0;
    if (usage is { } sample)
    {
        var cpu = sample.AverageCpuPercent is { } percent ? $"{percent:F1}%" : "indisponível";
        Console.WriteLine(
            $"Medição de {sample.Elapsed:hh\\:mm\\:ss} | CPU média {cpu} | " +
            $"Memória privada {sample.PrivateMemoryBytes / bytesPerMiB:F1} MiB");
    }
    else
    {
        Console.WriteLine("CPU e memória privada indisponíveis nesta consulta.");
    }

    if (peakPrivateMemoryBytes is { } peak)
    {
        Console.WriteLine($"Maior memória privada amostrada — {peak / bytesPerMiB:F1} MiB");
    }
}

static async Task ReadCommandsAsync(
    FrameCaptureGate captureGate,
    ApplicationStateMachine stateMachine,
    CancellationTokenSource cancellation)
{
    while (!cancellation.IsCancellationRequested)
    {
        var command = await Console.In
            .ReadLineAsync(cancellation.Token)
            .ConfigureAwait(false);

        if (command is null)
        {
            return;
        }

        switch (command.Trim().ToUpperInvariant())
        {
            case "P":
                if (stateMachine.Current.State is ApplicationState.Paused)
                {
                    Console.WriteLine("O monitoramento já está pausado.");
                    break;
                }

                WriteApplicationStatus(stateMachine.Pause());
                captureGate.Pause();
                break;

            case "R":
                if (stateMachine.Current.State is not ApplicationState.Paused)
                {
                    Console.WriteLine("O monitoramento não está pausado.");
                    break;
                }

                WriteApplicationStatus(stateMachine.Resume());
                captureGate.Resume();
                break;

            case "Q":
                cancellation.Cancel();
                return;

            case "":
                break;

            default:
                Console.WriteLine("Comando inválido. Use P, R ou Q.");
                break;
        }
    }
}

static void UpdateApplicationState(
    ApplicationStateMachine stateMachine,
    LayoutMonitoringEvent layout)
{
    if (layout.Mode is PanelMode.Dashboard &&
        stateMachine.Current.State is ApplicationState.Arming)
    {
        WriteApplicationStatus(stateMachine.ConfirmPanelReady());
    }
    else if (layout.Mode is PanelMode.Invalid &&
             stateMachine.Current.State is
                 ApplicationState.Monitoring or ApplicationState.Speaking)
    {
        WriteApplicationStatus(stateMachine.ReportPanelLost());
    }
}

static void WriteProfile(string profile)
{
    var name = profile == MonitoringConfiguration.ProductionProfile ? "Produção" : "Teste";
    Console.WriteLine($"Perfil de operação — {name}");
}

static void WriteApplicationStatus(ApplicationStatus status)
{
    var name = ApplicationStateLabels.NameOf(status.State);
    var description = status.ErrorReason is { } reason ? $"{name} — {reason}" : name;

    Console.WriteLine($"Estado da aplicação: {description}");
}

static string BundledVoiceDirectory() => Path.Combine(AppContext.BaseDirectory, "vits-piper-pt_BR-faber-medium");

static void ValidateVoiceStartup(string configurationPath, MonitoringConfiguration configuration)
{
    if (configuration.Profile is not MonitoringConfiguration.ProductionProfile)
    {
        throw new ConfigurationException("A inicialização com voz exige o perfil Produção.");
    }

    try
    {
        var voices = new LocalVoiceCatalog(BundledVoiceDirectory(), configurationPath);
        voices.EnsureAvailable(configuration.AnnouncementVoiceId);
    }
    catch (FileNotFoundException error)
    {
        throw new ConfigurationException(error.Message, error);
    }
}

static int ReportSelectionFailure(PanelMonitorSelectionResult selection)
{
    var (message, exitCode) = selection.Status switch
    {
        PanelMonitorSelectionStatus.NoMonitorsAvailable =>
            ("O Windows não informou monitores disponíveis.", 2),
        PanelMonitorSelectionStatus.NoPanelFound =>
            ($"Nenhum painel válido foi encontrado nos " +
             $"{selection.ScannedMonitorCount} monitores examinados.", 3),
        PanelMonitorSelectionStatus.MultiplePanelsFound =>
            ($"Foram encontrados {selection.MatchingMonitorCount} painéis válidos; " +
             "a seleção é ambígua.", 4),
        _ => ("A seleção do monitor retornou um estado inesperado.", 10),
    };

    Console.Error.WriteLine(message);
    return exitCode;
}

static string FormatState(LayoutMonitoringEvent state)
{
    var elapsed = state.ObservedAt.ToString(@"hh\:mm\:ss\.fff");
    var description = state.Mode switch
    {
        PanelMode.Dashboard => "painel normal",
        PanelMode.FullScreenCall => "chamada em tela cheia",
        PanelMode.Invalid => $"painel inválido ({Describe(state.RejectionReason)})",
        _ => "estado desconhecido",
    };

    return $"[{elapsed}] {description}";
}

static string Describe(LayoutRejectionReason reason)
{
    return reason switch
    {
        LayoutRejectionReason.UnexpectedDimensions => "dimensões inesperadas",
        LayoutRejectionReason.InsufficientLightBackground => "fundo visual insuficiente",
        LayoutRejectionReason.UnexpectedGreenBandCount => "faixas do painel não reconhecidas",
        LayoutRejectionReason.FirstBandOutsideExpectedRegion => "posição do painel inesperada",
        _ => "motivo não identificado",
    };
}

sealed class DiagnosticTransientContentCleaner : ITransientContentCleaner
{
    public void Clear()
    {
    }
}
