using VerboEmTela.Core.Application;
using VerboEmTela.Core.Detection;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Imaging;
using VerboEmTela.Core.Layout;
using VerboEmTela.Core.Ocr;
using VerboEmTela.Core.Processing;
using VerboEmTela.Windows.Capture;

namespace VerboEmTela.Core.Specs.TestData;

sealed class StatusWindowClickProbe : System.Windows.Forms.Control
{
    public void SendClick(System.Windows.Forms.Button button) => InvokeOnClick(button, EventArgs.Empty);
}

sealed class StubTextExtractor : IFrameTextExtractor
{
    public StubTextExtractor(ExtractedCallText result)
    {
        Result = result;
    }

    public ExtractedCallText Result { get; set; }

    public int InvocationCount { get; private set; }

    public TimeSpan? LastObservedAt { get; private set; }

    public ExtractedCallText ExtractCall(CapturedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        InvocationCount++;
        LastObservedAt = frame.ObservedAt;
        return Result;
    }
}

sealed class FixedPanelLayoutRecognizer : IPanelLayoutRecognizer
{
    public FixedPanelLayoutRecognizer(PanelMode mode)
    {
        Mode = mode;
    }

    public PanelMode Mode { get; set; }

    public LayoutRecognition Recognize(Rgb24Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        return new LayoutRecognition(
            Mode,
            Array.Empty<HorizontalBand>(),
            Mode is PanelMode.Invalid
                ? LayoutRejectionReason.UnexpectedGreenBandCount
                : LayoutRejectionReason.None);
    }
}

sealed record RecordedOcrInvocation(
    OcrFieldKind Field,
    int Width,
    int Height,
    byte FirstPixel);

sealed class RecordingOcrRegionReader : IOcrRegionReader
{
    private readonly IReadOnlyDictionary<OcrFieldKind, OcrRegionRead> _results;

    public RecordingOcrRegionReader(
        IReadOnlyDictionary<OcrFieldKind, OcrRegionRead> results)
    {
        _results = results;
    }

    public List<RecordedOcrInvocation> Invocations { get; } = new();

    public OcrRegionRead Read(
        OcrFieldKind field,
        Luminance8Frame frame)
    {
        Invocations.Add(new RecordedOcrInvocation(
            field,
            frame.Width,
            frame.Height,
            frame.PixelData.Span[0]));

        return _results[field];
    }
}

sealed class StubScreenPixelCapture(Func<int, Rgb24Frame>? produceFrame = null) : IScreenPixelCapture
{
    public int InvocationCount { get; private set; }

    public ScreenRegion LastRegion { get; private set; }

    public Rgb24Frame Capture(ScreenRegion region)
    {
        InvocationCount++;
        LastRegion = region;
        if (produceFrame is not null)
        {
            return produceFrame(InvocationCount);
        }

        var pixels = new byte[checked(region.Width * region.Height * 3)];
        Array.Fill(pixels, (byte)245);
        return new Rgb24Frame(region.Width, region.Height, pixels);
    }
}

sealed class StubDisplayMonitorProvider : IDisplayMonitorProvider
{
    private readonly IReadOnlyList<DisplayMonitor> _monitors;

    public StubDisplayMonitorProvider(params DisplayMonitor[] monitors)
    {
        _monitors = monitors;
    }

    public IReadOnlyList<DisplayMonitor> GetMonitors() => _monitors;
}

sealed class MappedScreenPixelCapture : IScreenPixelCapture
{
    private readonly IReadOnlyDictionary<ScreenRegion, Rgb24Frame> _frames;

    public MappedScreenPixelCapture(
        IReadOnlyDictionary<ScreenRegion, Rgb24Frame> frames)
    {
        _frames = frames;
    }

    public int InvocationCount => CapturedRegions.Count;

    public List<ScreenRegion> CapturedRegions { get; } = new();

    public Rgb24Frame Capture(ScreenRegion region)
    {
        CapturedRegions.Add(region);

        if (!_frames.TryGetValue(region, out var frame))
        {
            throw new InvalidOperationException(
                $"No synthetic frame was configured for {region}.");
        }

        return frame;
    }
}

sealed class CountingContentCleaner : ITransientContentCleaner
{
    public int InvocationCount { get; private set; }

    public void Clear()
    {
        InvocationCount++;
    }
}
