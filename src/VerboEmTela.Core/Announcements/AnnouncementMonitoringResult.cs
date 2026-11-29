using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Processing;

namespace VerboEmTela.Core.Announcements;

public sealed record AnnouncementMonitoringResult(
    FrameProcessingStatus Status,
    bool PanelLost,
    AnnouncementEnqueueResult? EnqueueResult)
{
    internal MonotonicTimestamp? DashboardTimestamp { get; init; }
}
