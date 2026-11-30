using System.IO;
using VerboEmTela.Core.Application;
using VerboEmTela.Core.Detection;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Layout;
using VerboEmTela.Core.Processing;
using VerboEmTela.Ocr.Tesseract;
using VerboEmTela.Windows.Application;
using VerboEmTela.Windows.Capture;
using static VerboEmTela.Diagnostic.DiagnosticConsole;

namespace VerboEmTela.Diagnostic;

internal static class PanelDiagnostics
{
    public static async Task RunVisualAsync(
        IScreenPixelCapture pixelCapture,
        ScreenFrameSourceOptions sourceOptions,
        IPanelLayoutRecognizer layoutRecognizer,
        ApplicationStateMachine stateMachine,
        CancellationTokenSource cancellation)
    {
        var cancellationToken = cancellation.Token;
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
    }

    public static async Task RunOcrAsync(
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

    private static async Task ReadCommandsAsync(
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

    private static void UpdateApplicationState(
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

    private static string FormatState(LayoutMonitoringEvent state)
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

    private static string Describe(LayoutRejectionReason reason)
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
}
