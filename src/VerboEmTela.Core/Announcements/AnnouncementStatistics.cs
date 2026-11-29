namespace VerboEmTela.Core.Announcements;

public readonly record struct AnnouncementStatistics(long Accepted, long QueueFull, long Expired, long Played);

public readonly record struct AnnouncementQueueSnapshot(
    AnnouncementStatistics Statistics,
    int Pending,
    int PeakPending,
    int Capacity);
