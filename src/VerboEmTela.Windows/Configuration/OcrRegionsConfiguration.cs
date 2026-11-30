using VerboEmTela.Core.Imaging;
using VerboEmTela.Core.Processing;

namespace VerboEmTela.Windows.Configuration;

public sealed record OcrRegionsConfiguration
{
    public required OcrRegionConfiguration Sector { get; init; }
    public required OcrRegionConfiguration Name { get; init; }
    public required OcrRegionConfiguration? Password { get; init; }
    public required OcrRegionConfiguration Destination { get; init; }

    internal CallRegionLayout CreateLayout(int frameWidth, int frameHeight) => new(
        Sector.CreateRegion("sector", frameWidth, frameHeight),
        Name.CreateRegion("name", frameWidth, frameHeight),
        Password?.CreateRegion("password", frameWidth, frameHeight),
        Destination.CreateRegion("destination", frameWidth, frameHeight));
}

public sealed record OcrRegionConfiguration
{
    public required int Left { get; init; }
    public required int Top { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }

    internal FrameRegion CreateRegion(string name, int frameWidth, int frameHeight)
    {
        if (Left < 0 || Top < 0 || Width <= 0 || Height <= 0 ||
            (long)Left + Width > frameWidth || (long)Top + Height > frameHeight)
        {
            throw new ConfigurationException(
                $"O recorte ocrRegions.{name} deve ter tamanho positivo e caber no quadro de {frameWidth}x{frameHeight}.");
        }

        return new FrameRegion(Left, Top, Width, Height);
    }
}
