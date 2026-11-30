using VerboEmTela.Core.Imaging;

namespace VerboEmTela.Core.Processing;

public sealed class CallRegionLuminancePreprocessor
{
    public CallLuminanceRegions Prepare(CallFrameRegions regions)
    {
        ArgumentNullException.ThrowIfNull(regions);

        return new CallLuminanceRegions(
            regions.ObservedAt,
            Rgb24LuminanceConverter.Convert(regions.Sector),
            Rgb24LuminanceConverter.Convert(regions.Name),
            regions.Password is { } password ? Rgb24LuminanceConverter.Convert(password) : null,
            Rgb24LuminanceConverter.Convert(regions.Destination));
    }
}
