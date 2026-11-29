using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VerboEmTela.Core.Announcements;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Imaging;
using VerboEmTela.Core.Layout;
using VerboEmTela.Core.Processing;
using VerboEmTela.Core.Speech;
using VerboEmTela.Ocr.Tesseract;
using VerboEmTela.Speech.SherpaOnnx;
using VerboEmTela.Windows.Audio;
using VerboEmTela.Windows.Configuration;

namespace VerboEmTela.Diagnostic;

internal static class SyntheticCallSession
{
    private const int Width = MonitoringConfiguration.SupportedWidth;
    private const int Height = MonitoringConfiguration.SupportedHeight;
    private static readonly ExtractedCallText Expected = new("ATENDIMENTO", "PESSOA FICTÍCIA", null, "SALA 3");
    private static readonly CallRegionLayout Layout = new(
        sector: new FrameRegion(40, 180, 680, 110),
        name: new FrameRegion(40, 340, 1_300, 130),
        password: new FrameRegion(1_430, 340, 400, 130),
        destination: new FrameRegion(40, 540, 780, 130));

    public static async Task RunAsync(
        LocalVoiceCatalog voices,
        MonitoringConfiguration configuration,
        bool mute,
        bool simulateAudio,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var speech = voices.Open(configuration.AnnouncementVoiceId);
        using var reader = new TesseractOcrRegionReader(
            Path.Combine(AppContext.BaseDirectory, "tessdata"),
            Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

        var clock = TimeProvider.System;
        var call = DrawFrame(fullScreenCall: true);
        var extractor = new CallRegionTextExtractor(Layout, reader);
        if (extractor.ExtractCall(new CapturedFrame(call, TimeSpan.Zero)) != Expected)
        {
            throw new InvalidOperationException("O OCR não reconheceu os campos esperados na chamada fictícia.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        speech.WarmUp();
        var processor = new CallFrameProcessor(new PanelLayoutRecognizer(), extractor);
        var output = new TestAudioOutput(simulateAudio ? null : new DefaultWindowsAudioOutput(mute ? 0f : configuration.GetAnnouncementVolume()));
        var source = new TestFrameSource(DrawFrame(fullScreenCall: false), call, clock, output.Played);
        var session = DiagnosticVoiceSession.Create(
            processor, speech, output, configuration, queueCapacity: 1,
            fallbackPronunciations: new DestinationPronunciationMap([KeyValuePair.Create(Expected.Destination!, "sala três")]));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            await session.RunAsync(source, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException("A sessão fictícia não concluiu a reprodução em 25 segundos.");
        }
    }

    private static Rgb24Frame DrawFrame(bool fullScreenCall)
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            var green = new SolidColorBrush(Color.FromRgb(60, 93, 36));
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
            drawing.DrawRectangle(green, null, new Rect(0, 120, Width, 44));
            if (fullScreenCall)
            {
                DrawText(drawing, Layout.Sector, Expected.Sector!);
                DrawText(drawing, Layout.Name, Expected.Name!);
                DrawText(drawing, Layout.Destination, Expected.Destination!);
            }
            else
            {
                drawing.DrawRectangle(green, null, new Rect(0, 450, Width, 44));
                drawing.DrawRectangle(green, null, new Rect(0, 760, Width, 44));
            }
        }

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var rgb = new FormatConvertedBitmap(bitmap, PixelFormats.Rgb24, null, 0);
        var pixels = new byte[Width * Height * 3];
        rgb.CopyPixels(pixels, Width * 3, 0);
        return new Rgb24Frame(Width, Height, pixels);
    }

    private static void DrawText(DrawingContext drawing, FrameRegion region, string text)
    {
        var formatted = new FormattedText(
            text, CultureInfo.GetCultureInfo("pt-BR"), FlowDirection.LeftToRight,
            new Typeface("Arial"), 52, Brushes.Black, 1);
        drawing.DrawText(formatted, new Point(region.Left + 20, region.Top + 20));
    }

    private sealed class TestFrameSource(Rgb24Frame dashboard, Rgb24Frame call, TimeProvider clock, Task played) : IFrameSource
    {
        public async IAsyncEnumerable<CapturedFrame> ReadFramesAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var startedAt = clock.GetTimestamp();
            yield return Stamp(dashboard, startedAt);

            for (var sample = 0; sample < 3; sample++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(350), clock, cancellationToken).ConfigureAwait(false);
                yield return Stamp(call, startedAt);
            }

            await played.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        private CapturedFrame Stamp(Rgb24Frame frame, long startedAt)
        {
            var timestamp = clock.GetTimestamp();
            return new CapturedFrame(frame, clock.GetElapsedTime(startedAt, timestamp), new MonotonicTimestamp(clock, timestamp));
        }
    }

    private sealed class TestAudioOutput(DefaultWindowsAudioOutput? device) : IAudioOutput
    {
        private readonly TaskCompletionSource _played = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Played => _played.Task;

        public async Task PlayAsync(SynthesizedSpeech speech, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (device is not null)
            {
                await device.PlayAsync(speech, cancellationToken).ConfigureAwait(false);
            }
            else if (!speech.Samples.Span.ContainsAnyExcept(0f))
            {
                throw new InvalidOperationException("A síntese da chamada fictícia produziu apenas silêncio.");
            }

            _played.SetResult();
        }
    }
}
