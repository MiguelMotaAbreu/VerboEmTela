using VerboEmTela.Core.Detection;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Layout;

namespace VerboEmTela.Core.Processing;

public sealed record FrameProcessingResult(
    PanelMode PanelMode,
    FrameProcessingStatus Status,
    LayoutRejectionReason LayoutRejectionReason,
    DetectedCall? DetectedCall)
{
    public bool PanelLost { get; init; }
    internal MonotonicTimestamp? DashboardTimestamp { get; init; }
}
