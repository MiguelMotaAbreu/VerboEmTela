using VerboEmTela.Core.Detection;

namespace VerboEmTela.Core.Announcements;

public enum AnnouncementEnqueueResult
{
    Accepted,
    Expired,
    Full,
}

public sealed class AnnouncementQueue
{
    private readonly object _sync = new();
    private readonly LinkedList<Announcement> _pending = new();
    private readonly int _capacity;
    private readonly TimeProvider _clock;
    private TaskCompletionSource? _itemAvailable;
    private AnnouncementStatistics _statistics;
    private int _peakPending;

    public AnnouncementQueue(int capacity, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _clock = clock ?? TimeProvider.System;
    }

    internal TimeProvider Clock => _clock;

    public AnnouncementStatistics Statistics
    {
        get
        {
            lock (_sync)
            {
                return _statistics;
            }
        }
    }

    public AnnouncementQueueSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            var now = _clock.GetTimestamp();
            var pending = _pending.Count(announcement => !AnnouncementLifetime.HasExpired(_clock, announcement.DetectedTimestamp, now));
            return new AnnouncementQueueSnapshot(_statistics, pending, _peakPending, _capacity);
        }
    }

    public AnnouncementEnqueueResult Enqueue(
        DetectedCall call,
        DestinationPronunciationMap? pronunciations = null,
        AnnouncementTemplate? template = null)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (call.DetectionTimestamp is not { } detection ||
            call.VisualStartTimestamp is not { } visualStart ||
            !ReferenceEquals(detection.Clock, _clock) ||
            !ReferenceEquals(visualStart.Clock, _clock))
        {
            throw new ArgumentException("The call timestamps must use the queue's clock.", nameof(call));
        }

        return Enqueue(CallUtteranceFormatter.Format(call, pronunciations, template), detection.Value, visualStart.Value);
    }

    public AnnouncementEnqueueResult Enqueue(string text, long detectedTimestamp) =>
        Enqueue(text, detectedTimestamp, detectedTimestamp);

    // Both timestamps must come from GetTimestamp() on the same clock.
    public AnnouncementEnqueueResult Enqueue(string text, long detectedTimestamp, long visualStartTimestamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (_clock.GetElapsedTime(visualStartTimestamp, detectedTimestamp) < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(visualStartTimestamp), "Visual start cannot follow detection.");
        }

        lock (_sync)
        {
            var now = _clock.GetTimestamp();
            var expired = AnnouncementLifetime.HasExpired(_clock, detectedTimestamp, now);
            RemoveExpired(now);
            if (expired)
            {
                _statistics = _statistics with { Expired = _statistics.Expired + 1 };
                return AnnouncementEnqueueResult.Expired;
            }

            if (_pending.Count == _capacity)
            {
                _statistics = _statistics with { QueueFull = _statistics.QueueFull + 1 };
                return AnnouncementEnqueueResult.Full;
            }

            _pending.AddLast(new Announcement(text, detectedTimestamp, visualStartTimestamp));
            _peakPending = Math.Max(_peakPending, _pending.Count);
            _statistics = _statistics with { Accepted = _statistics.Accepted + 1 };
            _itemAvailable?.SetResult();
            _itemAvailable = null;
            return AnnouncementEnqueueResult.Accepted;
        }
    }

    public Announcement? Dequeue()
    {
        lock (_sync)
        {
            return TakePending();
        }
    }

    internal async ValueTask<Announcement> DequeueAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task available;
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TakePending() is { } announcement)
                {
                    return announcement;
                }

                _itemAvailable ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                available = _itemAvailable.Task;
            }

            await available.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private Announcement? TakePending()
    {
        RemoveExpired(_clock.GetTimestamp());
        if (_pending.First is not { } oldest)
        {
            return null;
        }

        _pending.RemoveFirst();
        return oldest.Value;
    }

    public void Clear()
    {
        lock (_sync)
        {
            _pending.Clear();
        }
    }

    internal void RecordPlaybackCompletion(bool played)
    {
        lock (_sync)
        {
            _statistics = played
                ? _statistics with { Played = _statistics.Played + 1 }
                : _statistics with { Expired = _statistics.Expired + 1 };
        }
    }

    private void RemoveExpired(long now)
    {
        for (var node = _pending.First; node is not null;)
        {
            var next = node.Next;
            if (AnnouncementLifetime.HasExpired(_clock, node.Value.DetectedTimestamp, now))
            {
                _pending.Remove(node);
                _statistics = _statistics with { Expired = _statistics.Expired + 1 };
            }

            node = next;
        }
    }
}
