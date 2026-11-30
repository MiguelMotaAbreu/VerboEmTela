using VerboEmTela.Core.Imaging;
using VerboEmTela.Core.Ocr;

namespace VerboEmTela.Ocr.Tesseract;

public sealed class TesseractOcrRegionReader : IOcrRegionReader, IDisposable
{
    private const int BoundarySafetyMarginPixels = 1;
    private const int MaximumBlankLuminanceRange = 20;
    private const float MinimumPasswordConfidence = 0.50f;
    private const float PasswordVerificationScale = 0.75f;
    private const int NameLineSeparationPixels = 12;
    private const int NameLineMinimumHeight = 11;
    private const int NameLinePadding = 14;
    private const int MaximumNameBorderWidth = 8;

    private readonly global::Tesseract.TesseractEngine _fastEngine;
    private readonly global::Tesseract.TesseractEngine _linguisticEngine;
    private readonly object _sync = new();
    private bool _disposed;

    public TesseractOcrRegionReader(
        string fastTessdataPath,
        string linguisticTessdataPath)
    {
        if (!string.IsNullOrEmpty(
            Environment.GetEnvironmentVariable("TESSDATA_PREFIX")))
        {
            throw new InvalidOperationException(
                "TESSDATA_PREFIX must be unset so the packaged OCR model cannot be overridden.");
        }

        _fastEngine = CreateEngine(fastTessdataPath);

        try
        {
            _linguisticEngine = CreateEngine(linguisticTessdataPath);
        }
        catch
        {
            _fastEngine.Dispose();
            throw;
        }
    }

    private static global::Tesseract.TesseractEngine CreateEngine(
        string tessdataPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tessdataPath);

        var fullDataPath = Path.GetFullPath(tessdataPath);
        var modelPath = Path.Combine(
            fullDataPath,
            "por.traineddata");

        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException(
                "The packaged Portuguese OCR model was not found.",
                modelPath);
        }

        return new global::Tesseract.TesseractEngine(
            fullDataPath,
            "por",
            global::Tesseract.EngineMode.LstmOnly);
    }

    public OcrRegionRead Read(
        OcrFieldKind field,
        Luminance8Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (HasNoTrustworthyContrast(frame))
            {
                return new OcrRegionRead(null);
            }

            if (field is OcrFieldKind.Name)
            {
                return ReadName(frame);
            }

            using var image = global::Tesseract.Pix.LoadFromMemory(
                GrayscaleBmpEncoder.Encode(frame));

            return field switch
            {
                OcrFieldKind.Destination => ReadDestinationWithCompactCodeConsensus(image),
                OcrFieldKind.Password => ReadPassword(image),
                OcrFieldKind.Sector => ReadSector(frame, image),
                _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unsupported OCR field."),
            };
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                _linguisticEngine.Dispose();
            }
            finally
            {
                _fastEngine.Dispose();
            }

            _disposed = true;
        }
    }

    private OcrRegionRead ReadPassword(global::Tesseract.Pix image)
    {
        var original = ReadSingleLine(_fastEngine, image);
        if (original.Confidence >= MinimumPasswordConfidence)
        {
            return original;
        }

        var originalText = OcrTextNormalizer.Normalize(OcrFieldKind.Password, original).Text;
        if (originalText is not null)
        {
            using var scaled = image.Scale(PasswordVerificationScale, PasswordVerificationScale);
            var verification = ReadSingleLine(_fastEngine, scaled);
            if (verification.Confidence >= MinimumPasswordConfidence &&
                string.Equals(originalText, OcrTextNormalizer.Normalize(OcrFieldKind.Password, verification).Text, StringComparison.Ordinal))
            {
                return verification;
            }
        }

        return new OcrRegionRead(null, original.Confidence);
    }

    private static OcrRegionRead ReadSingleLine(global::Tesseract.TesseractEngine engine, global::Tesseract.Pix image)
    {
        using var page = engine.Process(image, global::Tesseract.PageSegMode.SingleLine);
        var text = page.GetText();
        return new OcrRegionRead(text, page.GetMeanConfidence(), !string.IsNullOrWhiteSpace(text) && TouchesBoundary(page, image));
    }

    private OcrRegionRead ReadSector(Luminance8Frame frame, global::Tesseract.Pix image)
    {
        var original = ReadSingleLine(_linguisticEngine, image);
        if (OcrTextNormalizer.Normalize(OcrFieldKind.Sector, original).IsAccepted)
        {
            return original;
        }

        const int darkBackground = 140;
        const int minimumBandHeight = 20;
        var source = frame.PixelData.Span;
        var normalized = new byte[source.Length];
        Array.Fill(normalized, byte.MaxValue);
        var bandRows = 0;
        for (var row = 0; row < frame.Height; row++)
        {
            var line = source.Slice(row * frame.Width, frame.Width);
            var dark = 0;
            foreach (var value in line)
            {
                if (value <= darkBackground)
                {
                    dark++;
                }
            }

            if (dark < frame.Width / 2)
            {
                continue;
            }

            bandRows++;
            for (var column = 0; column < line.Length; column++)
            {
                normalized[row * frame.Width + column] =
                    (byte)(255 - Math.Clamp((line[column] - darkBackground) * 5, 0, 255));
            }
        }

        if (bandRows < minimumBandHeight)
        {
            return original;
        }

        using var inverted = global::Tesseract.Pix.LoadFromMemory(
            GrayscaleBmpEncoder.Encode(new Luminance8Frame(frame.Width, frame.Height, normalized)));
        return ReadVerifiedLine(OcrFieldKind.Sector, inverted) ?? original;
    }

    private OcrRegionRead? ReadVerifiedLine(OcrFieldKind field, global::Tesseract.Pix image)
    {
        var primary = ReadSingleLine(_linguisticEngine, image);
        var verification = ReadSingleLine(_fastEngine, image);
        var first = OcrTextNormalizer.Normalize(field, primary);
        var second = OcrTextNormalizer.Normalize(field, verification);
        if (!first.IsAccepted || !second.IsAccepted ||
            !string.Equals(first.Text, second.Text, StringComparison.Ordinal))
        {
            return null;
        }

        return new OcrRegionRead(first.Text,
            Math.Min(primary.Confidence.GetValueOrDefault(), verification.Confidence.GetValueOrDefault()));
    }

    private OcrRegionRead ReadName(Luminance8Frame frame)
    {
        var borderWidth = GetNameBorderWidth(frame);
        if (borderWidth >= frame.Width)
        {
            return new OcrRegionRead(null);
        }

        var nameFrame = borderWidth > 0 ? CropName(frame, borderWidth, 0, frame.Height) : frame;
        using var image = global::Tesseract.Pix.LoadFromMemory(GrayscaleBmpEncoder.Encode(nameFrame));
        var block = ReadNameWithMultilineConsensus(image);
        if (!string.IsNullOrWhiteSpace(block.Text) && !block.TouchesBoundary)
        {
            return block;
        }

        var bands = FindNameLineBands(frame, borderWidth);
        if (bands.Count < 2 ||
            bands[0].Top <= BoundarySafetyMarginPixels ||
            bands[^1].Bottom >= frame.Height - BoundarySafetyMarginPixels)
        {
            return block;
        }

        var lines = new List<string>(bands.Count);
        double? confidence = null;
        foreach (var (top, bottom) in bands)
        {
            var cropTop = Math.Max(0, top - NameLinePadding);
            var cropBottom = Math.Min(frame.Height, bottom + NameLinePadding);
            using var lineImage = global::Tesseract.Pix.LoadFromMemory(
                GrayscaleBmpEncoder.Encode(CropName(frame, borderWidth, cropTop, cropBottom)));
            var verified = ReadVerifiedLine(OcrFieldKind.Name, lineImage);
            if (verified?.Text is not { } text)
            {
                return block;
            }

            var lineConfidence = verified.Confidence.GetValueOrDefault();
            confidence = Math.Min(confidence ?? lineConfidence, lineConfidence);
            lines.Add(text);
        }

        return new OcrRegionRead(string.Join(' ', lines), confidence);
    }

    private static Luminance8Frame CropName(Luminance8Frame frame, int left, int top, int bottom)
    {
        var width = frame.Width - left;
        var height = bottom - top;
        var pixels = new byte[checked(width * height)];
        for (var row = 0; row < height; row++)
        {
            frame.PixelData.Span.Slice((top + row) * frame.Width + left, width)
                .CopyTo(pixels.AsSpan(row * width, width));
        }

        return new Luminance8Frame(width, height, pixels);
    }

    private static int GetNameBorderWidth(Luminance8Frame frame)
    {
        var pixels = frame.PixelData.Span;
        var left = 0;
        for (; left < Math.Min(MaximumNameBorderWidth, frame.Width); left++)
        {
            var dark = 0;
            for (var row = 0; row < frame.Height; row++)
            {
                if (pixels[row * frame.Width + left] < 180)
                {
                    dark++;
                }
            }

            if (dark <= frame.Height * 0.8)
            {
                break;
            }
        }

        return left;
    }

    private static List<(int Top, int Bottom)> FindNameLineBands(Luminance8Frame frame, int borderWidth)
    {
        var bands = new List<(int Top, int Bottom)>();
        var pixels = frame.PixelData.Span;
        var top = -1;
        var last = -1;
        for (var row = 0; row < frame.Height; row++)
        {
            var dark = 0;
            for (var column = Math.Max(5, borderWidth); column < frame.Width - 4; column++)
            {
                if (pixels[row * frame.Width + column] < 170)
                {
                    dark++;
                }
            }

            if (dark < 6)
            {
                continue;
            }

            if (top >= 0 && row - last > NameLineSeparationPixels)
            {
                if (last - top + 1 >= NameLineMinimumHeight)
                {
                    bands.Add((top, last + 1));
                }

                top = -1;
            }

            if (top < 0)
            {
                top = row;
            }

            last = row;
        }

        if (top >= 0 && last - top + 1 >= NameLineMinimumHeight)
        {
            bands.Add((top, last + 1));
        }

        return bands;
    }

    private OcrRegionRead ReadNameWithMultilineConsensus(global::Tesseract.Pix image)
    {
        using var linguisticPage = _linguisticEngine.Process(
            image,
            global::Tesseract.PageSegMode.SingleBlock);
        var linguisticText = linguisticPage.GetText();
        var confidence = linguisticPage.GetMeanConfidence();

        if (!HasMultipleTextLines(linguisticText))
        {
            return new OcrRegionRead(
                linguisticText,
                confidence,
                !string.IsNullOrWhiteSpace(linguisticText) &&
                TouchesBoundary(linguisticPage, image));
        }

        using var verificationPage = _fastEngine.Process(
            image,
            global::Tesseract.PageSegMode.SingleBlock);
        var verificationText = verificationPage.GetText();
        confidence = Math.Min(
            confidence,
            verificationPage.GetMeanConfidence());

        if (!string.Equals(
                NormalizeWhitespace(linguisticText),
                NormalizeWhitespace(verificationText),
                StringComparison.Ordinal))
        {
            return new OcrRegionRead(null, confidence);
        }

        return new OcrRegionRead(
            linguisticText,
            confidence,
            !string.IsNullOrWhiteSpace(linguisticText) &&
            (TouchesBoundary(linguisticPage, image) ||
             TouchesBoundary(verificationPage, image)));
    }

    private static bool HasMultipleTextLines(string value)
    {
        return value
            .Split(
                new[] { "\r\n", "\r", "\n" },
                StringSplitOptions.RemoveEmptyEntries)
            .Length > 1;
    }

    private static string NormalizeWhitespace(string value)
    {
        return string.Join(
            ' ',
            value.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries));
    }

    private OcrRegionRead ReadDestinationWithCompactCodeConsensus(global::Tesseract.Pix image)
    {
        using var linguisticPage = _linguisticEngine.Process(
            image,
            global::Tesseract.PageSegMode.SingleLine);
        var linguisticText = linguisticPage.GetText();
        var confidence = linguisticPage.GetMeanConfidence();

        if (!HasAdjacentLetterAndDigit(linguisticText))
        {
            return new OcrRegionRead(
                linguisticText,
                confidence,
                !string.IsNullOrWhiteSpace(linguisticText) &&
                TouchesBoundary(linguisticPage, image));
        }

        using var verificationPage = _fastEngine.Process(
            image,
            global::Tesseract.PageSegMode.SingleLine);
        var verificationText = verificationPage.GetText();
        confidence = Math.Min(
            confidence,
            verificationPage.GetMeanConfidence());

        if (!string.Equals(
                NormalizeWhitespace(linguisticText),
                NormalizeWhitespace(verificationText),
                StringComparison.Ordinal))
        {
            return new OcrRegionRead(null, confidence);
        }

        return new OcrRegionRead(
            linguisticText,
            confidence,
            !string.IsNullOrWhiteSpace(linguisticText) &&
            (TouchesBoundary(linguisticPage, image) ||
             TouchesBoundary(verificationPage, image)));
    }

    private static bool HasAdjacentLetterAndDigit(string value)
    {
        for (var index = 1; index < value.Length; index++)
        {
            var previous = value[index - 1];
            var current = value[index];

            if ((char.IsLetter(previous) && char.IsDigit(current)) ||
                (char.IsDigit(previous) && char.IsLetter(current)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasNoTrustworthyContrast(Luminance8Frame frame)
    {
        var pixels = frame.PixelData.Span;
        var minimum = pixels[0];
        var maximum = pixels[0];

        for (var index = 1; index < pixels.Length; index++)
        {
            minimum = Math.Min(minimum, pixels[index]);
            maximum = Math.Max(maximum, pixels[index]);

            if (maximum - minimum > MaximumBlankLuminanceRange)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TouchesBoundary(
        global::Tesseract.Page page,
        global::Tesseract.Pix image)
    {
        var rightBoundary = image.Width - BoundarySafetyMarginPixels;
        var bottomBoundary = image.Height - BoundarySafetyMarginPixels;

        foreach (var bounds in page.GetSegmentedRegions(
                     global::Tesseract.PageIteratorLevel.Symbol))
        {
            if (bounds.Left <= BoundarySafetyMarginPixels ||
                bounds.Top <= BoundarySafetyMarginPixels ||
                bounds.Right >= rightBoundary ||
                bounds.Bottom >= bottomBoundary)
            {
                return true;
            }
        }

        return false;
    }
}
