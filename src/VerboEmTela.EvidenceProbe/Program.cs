using System.IO;
using System.Text;
using VerboEmTela.Core.Detection;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Layout;
using VerboEmTela.Core.Processing;
using VerboEmTela.EvidenceProbe;
using VerboEmTela.Ocr.Tesseract;
using VerboEmTela.Windows.Configuration;
using VerboEmTela.Windows.Evidence;

Console.OutputEncoding = Encoding.UTF8;

var useOcr = args is ["--ocr", ..];
var checkExpected = args is ["--check-expected", ..];
var compareExpected = args is ["--ocr", _, "--config", _, "--expected", _];
var hasValidArguments = args switch
{
    ["--ocr", _, "--config", _] or ["--check-expected", _, _] => true,
    ["--ocr", ..] => compareExpected,
    ["--check-expected", ..] => false,
    _ => args.Length is 1 or 2,
};
if (!hasValidArguments)
{
    Console.Error.WriteLine(
        "Uso: VerboEmTela.EvidenceProbe <vídeo> [intervalo-ms] ou " +
        "VerboEmTela.EvidenceProbe --ocr <vídeo fictício ou anonimizado> --config <arquivo.json> [--expected <referência.json>] ou " +
        "VerboEmTela.EvidenceProbe --check-expected <vídeo> <referência.json>");
    return 2;
}

var intervalMilliseconds = 500;
if (!useOcr && !checkExpected && args.Length == 2 &&
    (!int.TryParse(args[1], out intervalMilliseconds) ||
     intervalMilliseconds is < 100 or > 5_000))
{
    Console.Error.WriteLine("O intervalo deve estar entre 100 e 5000 ms.");
    return 2;
}

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancelHandler;

try
{
    if (checkExpected)
    {
        var expectations = await VideoExpectationsLoader.LoadAsync(args[1], args[2], cancellation.Token);
        Console.WriteLine($"Referência válida — {expectations.Occurrences.Length} ocorrência(s) esperada(s). SHA-256 do vídeo conferido.");
        return 0;
    }

    if (useOcr)
    {
        return await ProbeOcrAsync(args[1], args[3], compareExpected ? args[5] : null, cancellation.Token);
    }

    var interval = TimeSpan.FromMilliseconds(intervalMilliseconds);
    var recognizer = new RecordingLayoutRecognizer(
        new PanelLayoutRecognizer());
    var textExtractor = new FictitiousTextExtractor();
    var processor = new CallFrameProcessor(recognizer, textExtractor);
    var observations = new List<EvidenceObservation>();
    var detectedAt = new List<TimeSpan>();

    await new WpfVideoFrameReader().ReadAtIntervalAsync(
        args[0],
        interval,
        frame =>
        {
            var processing = processor.Process(
                frame.Frame,
                frame.ObservedAt);
            var recognition = recognizer.LastRecognition ??
                throw new InvalidOperationException(
                    "The layout recognizer did not expose the processed frame result.");
            observations.Add(new EvidenceObservation(
                frame.ObservedAt,
                recognition.Mode,
                recognition.RejectionReason,
                recognition.GreenBands));

            if (processing.DetectedCall is not null)
            {
                detectedAt.Add(processing.DetectedCall.DetectedAt);
            }
        },
        cancellation.Token);

    Console.WriteLine(
        $"{observations.Count} amostras processadas em memória; " +
        "nenhum quadro ou texto foi gravado.");
    Console.WriteLine(
        $"{detectedAt.Count} ocorrência(s) estrutural(is) detectada(s) " +
        "com conteúdo fictício; OCR não executado.");

    foreach (var timestamp in detectedAt)
    {
        Console.WriteLine($"- ocorrência estrutural em {Format(timestamp)}");
    }

    foreach (var run in GroupRuns(observations))
    {
        Console.WriteLine(
            $"{Format(run.Start)}–{Format(run.End)}  " +
            $"{Describe(run.Mode, run.RejectionReason)}  " +
            $"({run.SampleCount} amostras)");
    }

    WriteBandSummary(observations);

    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.WriteLine("Leitura cancelada.");
    return compareExpected ? 130 : 0;
}
catch (ConfigurationException exception) when (useOcr || checkExpected)
{
    var source = (checkExpected, compareExpected) switch
    {
        (true, _) => "Referência",
        (_, true) => "Configuração ou referência",
        _ => "Configuração",
    };
    Console.Error.WriteLine($"{source} inválida — {exception.Message}");
    return 6;
}
catch (Exception exception)
{
    Console.Error.WriteLine((useOcr, checkExpected) switch
    {
        (true, _) => $"Falha na análise de OCR ({exception.GetType().Name}). Confira o vídeo, o decodificador do Windows e os modelos de OCR.",
        (_, true) => $"Falha ao verificar a referência ({exception.GetType().Name}).",
        _ => $"Falha ao analisar a evidência ({exception.GetType().Name}). Confira o vídeo e o decodificador do Windows.",
    });
    return 10;
}
finally
{
    Console.CancelKeyPress -= cancelHandler;
}

static async Task<int> ProbeOcrAsync(string videoPath, string configurationPath, string? expectationsPath, CancellationToken cancellationToken)
{
    var configuration = new MonitoringConfigurationLoader().LoadFile(configurationPath);
    var layout = configuration.CreateOcrLayout() ?? throw new ConfigurationException(
        "A análise de OCR exige os quatro recortes em ocrRegions.");
    // Keep a read handle open until decoding ends so the checked video cannot be replaced in between.
    using var video = expectationsPath is null ? null : VideoExpectationsLoader.OpenVideo(videoPath);
    var comparison = video is null ? null : new VideoOccurrenceComparison(
        (await VideoExpectationsLoader.LoadAsync(video, expectationsPath!, cancellationToken)).Occurrences);
    var recognizer = new PanelLayoutRecognizer(new PanelLayoutRecognizerOptions
    {
        RequiredWidth = configuration.RequiredWidth,
        RequiredHeight = configuration.RequiredHeight,
    });
    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var processor = new CallFrameProcessor(recognizer, new CallRegionTextExtractor(layout, reader));
    var statistics = new OcrMonitoringStatistics();
    var sampleCount = 0;
    var fullScreenCount = 0;
    var confirmedPasswords = 0L;

    try
    {
        await new WpfVideoFrameReader().ReadAtIntervalAsync(
            videoPath,
            TimeSpan.FromSeconds(1 / configuration.FramesPerSecond),
            frame =>
            {
                var result = processor.Process(frame);
                sampleCount++;
                if (result.PanelMode is PanelMode.FullScreenCall)
                {
                    fullScreenCount++;
                }

                statistics.Observe(result.Status, result.PanelLost);
                if (result.DetectedCall is { } call)
                {
                    comparison?.Observe(call);
                    if (call.IdentityKind is IdentityKind.Password)
                    {
                        confirmedPasswords++;
                    }
                }
            },
            cancellationToken);
    }
    finally
    {
        processor.Reset();
    }

    Console.WriteLine($"Amostras processadas — {sampleCount} ({fullScreenCount} em tela de chamada)");
    Console.WriteLine($"Chamadas confirmadas — {statistics.ConfirmedCalls} ({statistics.ConfirmedCalls - confirmedPasswords} por nome, {confirmedPasswords} por senha)");
    Console.WriteLine($"Períodos de leitura incompleta — {statistics.IncompleteReadPeriods}");
    Console.WriteLine($"Perdas do painel — {statistics.PanelLosses} | Rearmes — {statistics.Recoveries}");

    return comparison is null || WriteComparison(comparison) ? 0 : 8;
}

static bool WriteComparison(VideoOccurrenceComparison comparison)
{
    var results = comparison.Results;
    var matches = results.Count(result => result is VideoOccurrenceResult.Match);
    var mismatches = results.Count(result => result is VideoOccurrenceResult.Mismatch);
    var missing = results.Count - matches - mismatches;
    Console.WriteLine($"Comparação — {results.Count} esperadas | {matches} pares corretos | {mismatches} divergentes | {missing} ausentes | {comparison.UnexpectedCount} inesperadas");
    for (var index = 0; index < results.Count; index++)
    {
        var description = results[index] switch
        {
            VideoOccurrenceResult.Mismatch => "par divergente",
            VideoOccurrenceResult.Missing => "ausente",
            _ => null,
        };
        if (description is not null)
        {
            Console.WriteLine($"- Ocorrência esperada {index + 1} — {description}");
        }
    }

    return matches == results.Count && comparison.UnexpectedCount == 0;
}

static IEnumerable<EvidenceRun> GroupRuns(
    IReadOnlyList<EvidenceObservation> observations)
{
    if (observations.Count == 0)
    {
        yield break;
    }

    var first = observations[0];
    var start = first.ObservedAt;
    var previous = first;
    var count = 1;

    for (var index = 1; index < observations.Count; index++)
    {
        var current = observations[index];
        if (current.Mode == previous.Mode &&
            current.RejectionReason == previous.RejectionReason)
        {
            previous = current;
            count++;
            continue;
        }

        yield return new EvidenceRun(
            start,
            previous.ObservedAt,
            previous.Mode,
            previous.RejectionReason,
            count);
        start = current.ObservedAt;
        previous = current;
        count = 1;
    }

    yield return new EvidenceRun(
        start,
        previous.ObservedAt,
        previous.Mode,
        previous.RejectionReason,
        count);
}

static string Format(TimeSpan value) => value.ToString(@"mm\:ss\.fff");

static string Describe(
    PanelMode mode,
    LayoutRejectionReason rejectionReason)
{
    return mode switch
    {
        PanelMode.Dashboard => "painel normal",
        PanelMode.FullScreenCall => "chamada em tela cheia",
        PanelMode.Invalid => $"inválido: {rejectionReason}",
        _ => "estado desconhecido",
    };
}

static void WriteBandSummary(
    IReadOnlyList<EvidenceObservation> observations)
{
    Console.WriteLine("Resumo estrutural das faixas verdes:");

    foreach (var group in observations
        .GroupBy(observation => observation.GreenBands.Count)
        .OrderBy(group => group.Key))
    {
        Console.WriteLine(
            $"- {group.Key} faixa(s): {group.Count()} amostra(s)");

        for (var bandIndex = 0; bandIndex < group.Key; bandIndex++)
        {
            var bands = group
                .Select(observation => observation.GreenBands[bandIndex])
                .ToArray();
            Console.WriteLine(
                $"  faixa {bandIndex + 1}: " +
                $"topo {bands.Min(band => band.Top)}–{bands.Max(band => band.Top)}, " +
                $"altura {bands.Min(band => band.Height)}–{bands.Max(band => band.Height)}, " +
                $"cobertura {bands.Min(band => band.AverageGreenCoverage):P1}–" +
                $"{bands.Max(band => band.AverageGreenCoverage):P1}");
        }
    }
}

sealed record EvidenceObservation(
    TimeSpan ObservedAt,
    PanelMode Mode,
    LayoutRejectionReason RejectionReason,
    IReadOnlyList<HorizontalBand> GreenBands);

sealed record EvidenceRun(
    TimeSpan Start,
    TimeSpan End,
    PanelMode Mode,
    LayoutRejectionReason RejectionReason,
    int SampleCount);

sealed class RecordingLayoutRecognizer : IPanelLayoutRecognizer
{
    private readonly IPanelLayoutRecognizer _inner;

    public RecordingLayoutRecognizer(IPanelLayoutRecognizer inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public LayoutRecognition? LastRecognition { get; private set; }

    public LayoutRecognition Recognize(VerboEmTela.Core.Imaging.Rgb24Frame frame)
    {
        LastRecognition = _inner.Recognize(frame);
        return LastRecognition;
    }
}

sealed class FictitiousTextExtractor : IFrameTextExtractor
{
    public ExtractedCallText ExtractCall(CapturedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return new ExtractedCallText(
            "SETOR FICTÍCIO",
            "PESSOA FICTÍCIA",
            null,
            "DESTINO FICTÍCIO");
    }
}
