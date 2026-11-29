using System.Runtime.CompilerServices;
using VerboEmTela.Core.Speech;

namespace VerboEmTela.Core.Announcements;

public enum AnnouncementPlaybackResult
{
    NoPendingAnnouncement,
    Busy,
    Expired,
    Played,
}

public sealed class AnnouncementQueuePlayer
{
    private readonly AnnouncementQueue _queue;
    private readonly AnnouncementPlayback _playback;
    private readonly TimeSpan _startDelay;
    private int _playing;

    public AnnouncementQueuePlayer(
        AnnouncementQueue queue,
        ISpeechEngine speech,
        IAudioOutput output,
        TimeSpan startDelay = default,
        float speechSpeed = 1f)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(startDelay, TimeSpan.Zero);
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _playback = new AnnouncementPlayback(speech, output, queue.Clock, speechSpeed);
        _startDelay = startDelay;
    }

    public TimeSpan? LastPlaybackStartLatency => _playback.LastPlaybackStartLatency;

    public async Task<AnnouncementPlaybackResult> PlayNextAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _playing, 1, 0) != 0)
        {
            return AnnouncementPlaybackResult.Busy;
        }

        try
        {
            return _queue.Dequeue() is { } announcement
                ? await PlayAsync(announcement, cancellationToken).ConfigureAwait(false)
                : AnnouncementPlaybackResult.NoPendingAnnouncement;
        }
        finally
        {
            Volatile.Write(ref _playing, 0);
        }
    }

    public async IAsyncEnumerable<AnnouncementPlaybackResult> PlayContinuouslyAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _playing, 1, 0) != 0)
        {
            throw new InvalidOperationException("This announcement player already has an active consumer.");
        }

        try
        {
            while (true)
            {
                var announcement = await _queue.DequeueAsync(cancellationToken).ConfigureAwait(false);
                yield return await PlayAsync(announcement, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Volatile.Write(ref _playing, 0);
        }
    }

    private async Task<AnnouncementPlaybackResult> PlayAsync(
        Announcement announcement,
        CancellationToken cancellationToken)
    {
        var played = await _playback.PlayIfFreshAsync(
            announcement,
            _startDelay,
            cancellationToken).ConfigureAwait(false);
        _queue.RecordPlaybackCompletion(played);
        return played ? AnnouncementPlaybackResult.Played : AnnouncementPlaybackResult.Expired;
    }
}
