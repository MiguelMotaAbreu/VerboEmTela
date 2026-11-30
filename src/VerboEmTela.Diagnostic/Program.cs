using System.IO;
using System.Text;
using VerboEmTela.Core.Application;
using VerboEmTela.Core.Layout;
using VerboEmTela.Diagnostic;
using VerboEmTela.Speech.SherpaOnnx;
using VerboEmTela.Windows.Application;
using VerboEmTela.Windows.Capture;
using VerboEmTela.Windows.Configuration;
using static VerboEmTela.Diagnostic.DiagnosticConsole;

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
            PrepareStartup(commandLineArguments);
            return 0;
        }

        if (commandLineArguments is ["--check-config", ..])
        {
            CheckConfiguration(commandLineArguments);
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
            await RunSyntheticTestAsync(testArguments, cancellationToken);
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
                "Este diagnóstico exige a configuração de ocrRegions.")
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
        if (ocrLayout is null)
        {
            await PanelDiagnostics.RunVisualAsync(pixelCapture, sourceOptions, layoutRecognizer, stateMachine, cancellation);
        }
        else
        {
            var source = new ScreenFrameSource(pixelCapture, sourceOptions);
            await launch.RunOcrAsync(
                () => PanelDiagnostics.RunOcrAsync(source, layoutRecognizer, ocrLayout, stateMachine, cancellationToken),
                voiceDirectory => PanelVoiceMonitoring.RunAsync(
                    source, layoutRecognizer, ocrLayout, monitor, voiceDirectory,
                    Path.GetFullPath(launch.ConfigurationPath!.Trim()), configuration,
                    launch, stateMachine, cancellationToken));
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

static void PrepareStartup(string[] arguments)
{
    var withVoice = arguments is ["--prepare-startup", _, _, "--with-voice"];
    if (!withVoice && arguments is not ["--prepare-startup", _, _])
    {
        throw new ConfigurationException(
            "Uso esperado: VerboEmTela.Diagnostic --prepare-startup <arquivo.json> <pasta-de-destino> [--with-voice].");
    }

    var configPath = Path.GetFullPath(arguments[1].Trim());
    var configuration = new MonitoringConfigurationLoader().LoadFile(configPath);
    _ = configuration.CreateOcrLayout() ?? throw new ConfigurationException(
        "A inicialização exige a configuração de ocrRegions.");
    if (withVoice)
    {
        ValidateVoiceStartup(configPath, configuration);
    }

    var executable = Path.Combine(AppContext.BaseDirectory, "VerboEmTela.Diagnostic.exe");
    var shortcut = StartupShortcut.Prepare(arguments[2], executable, configPath, withVoice);
    Console.WriteLine($"Atalho preparado em {shortcut}");
}

static void CheckConfiguration(string[] arguments)
{
    if (arguments is not ["--check-config", var configPath])
    {
        throw new ConfigurationException(
            "Uso esperado: VerboEmTela.Diagnostic --check-config <arquivo.json>.");
    }

    var configuration = new MonitoringConfigurationLoader().LoadFile(configPath);
    WriteProfile(configuration.Profile);
    Console.WriteLine(configuration.OcrRegions is null
        ? "Configuração válida para o diagnóstico visual."
        : "Configuração válida. Os recortes de OCR cabem no quadro.");
}

static async Task RunSyntheticTestAsync(string[] arguments, CancellationToken cancellationToken)
{
    var mute = arguments is [.., "--mute"];
    var simulateAudio = arguments is [.., "--simulate-audio"];
    var options = mute || simulateAudio ? arguments[..^1] : arguments;
    var configPath = options switch
    {
        [_] => null,
        [_, "--config", var path] => path,
        _ => throw new ConfigurationException(
            "Uso esperado: VerboEmTela.Diagnostic --test-session <pasta-da-voz> [--config <arquivo.json>] [--mute | --simulate-audio]."),
    };
    var configuration = configPath is null
        ? MonitoringConfiguration.SafeDefault
        : new MonitoringConfigurationLoader().LoadFile(configPath);
    configuration.RequireTestProfile();

    Console.WriteLine("VerboEmTela — sessão de teste com uma chamada fictícia");
    var voices = new LocalVoiceCatalog(options[0], configPath);
    await SyntheticCallSession.RunAsync(voices, configuration, mute, simulateAudio, cancellationToken);
    Console.WriteLine(simulateAudio
        ? "Sessão fictícia concluída com áudio simulado."
        : "Sessão fictícia concluída com reprodução no dispositivo padrão.");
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

sealed class DiagnosticTransientContentCleaner : ITransientContentCleaner
{
    public void Clear()
    {
    }
}
