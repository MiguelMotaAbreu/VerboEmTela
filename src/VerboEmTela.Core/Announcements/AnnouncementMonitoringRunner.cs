using System.Runtime.CompilerServices;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Processing;

namespace VerboEmTela.Core.Announcements;

public sealed class AnnouncementMonitoringRunner
{
    private readonly FrameProcessingRunner _frames;
    private readonly AnnouncementQueue _queue;
    private readonly DestinationPronunciationMap? _pronunciations;
    private readonly AnnouncementTemplate? _template;
    private int _running;

    public AnnouncementMonitoringRunner(
        CallFrameProcessor processor,
        AnnouncementQueue queue,
        DestinationPronunciationMap? pronunciations = null,
        AnnouncementTemplate? template = null)
    {
        _frames = new FrameProcessingRunner(processor);
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _pronunciations = pronunciations;
        _template = template;
    }

    public async IAsyncEnumerable<AnnouncementMonitoringResult> RunAsync(
        IFrameSource source,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            throw new InvalidOperationException("Announcement monitoring is already active.");
        }

        try
        {
            _queue.Clear();
            await foreach (var frame in _frames.RunAsync(source, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (frame.PanelLost)
                {
                    _queue.Clear();
                }

                AnnouncementEnqueueResult? enqueueResult = frame.DetectedCall is { } call
                    ? _queue.Enqueue(call, _pronunciations, _template)
                    : null;
                yield return new AnnouncementMonitoringResult(frame.Status, frame.PanelLost, enqueueResult)
                {
                    DashboardTimestamp = frame.DashboardTimestamp,
                };
            }
        }
        finally
        {
            _queue.Clear();
            Volatile.Write(ref _running, 0);
        }
    }
}
