using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Processing;
using VerboEmTela.Core.Speech;

namespace VerboEmTela.Core.Announcements;

public sealed class AnnouncementSessionRunner
{
    private readonly AnnouncementQueue _queue;
    private readonly AnnouncementMonitoringRunner _monitor;
    private readonly AnnouncementQueuePlayer _player;
    private long _lastPanelRearmTicks = -1;
    private int _running;

    public AnnouncementSessionRunner(
        CallFrameProcessor processor,
        ISpeechEngine speech,
        IAudioOutput output,
        int queueCapacity,
        TimeSpan startDelay = default,
        TimeProvider? clock = null,
        DestinationPronunciationMap? pronunciations = null,
        AnnouncementTemplate? template = null,
        float speechSpeed = 1f)
    {
        _queue = new AnnouncementQueue(queueCapacity, clock);
        _monitor = new AnnouncementMonitoringRunner(processor, _queue, pronunciations, template);
        _player = new AnnouncementQueuePlayer(_queue, speech, output, startDelay, speechSpeed);
    }

    public AnnouncementStatistics Statistics => _queue.Statistics;
    public TimeSpan? LastPlaybackStartLatency => _player.LastPlaybackStartLatency;
    public AnnouncementQueueSnapshot GetQueueSnapshot() => _queue.GetSnapshot();

    public TimeSpan? LastPanelRearmDuration
    {
        get
        {
            var ticks = Volatile.Read(ref _lastPanelRearmTicks);
            return ticks >= 0 ? TimeSpan.FromTicks(ticks) : null;
        }
    }

    public async Task RunAsync(
        IFrameSource source,
        CancellationToken cancellationToken = default,
        Action<AnnouncementPlaybackResult>? onPlaybackResult = null,
        Action<bool>? onPanelArmedChanged = null,
        Action<FrameProcessingStatus>? onFrameStatusChanged = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            throw new InvalidOperationException("This announcement session is already active.");
        }

        try
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            CancellationTokenSource? playbackCancellation = null;
            var playback = Task.CompletedTask;
            var recoveringPanel = false;
            FrameProcessingStatus? previousStatus = null;

            try
            {
                await foreach (var result in _monitor.RunAsync(source, session.Token).ConfigureAwait(false))
                {
                    if (result.Status != previousStatus)
                    {
                        onFrameStatusChanged?.Invoke(result.Status);
                        previousStatus = result.Status;
                    }

                    if (result.PanelLost)
                    {
                        recoveringPanel = true;
                        await StopPlaybackAsync(panelLost: true).ConfigureAwait(false);
                    }

                    if (result.Status is FrameProcessingStatus.DashboardObserved && playbackCancellation is null)
                    {
                        playbackCancellation = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                        playback = ConsumeAsync(session, playbackCancellation.Token, onPlaybackResult);
                        if (recoveringPanel && !session.IsCancellationRequested &&
                            result.DashboardTimestamp is { Clock: { } frameClock } returningFrame)
                        {
                            var duration = frameClock.GetElapsedTime(returningFrame.Value);
                            if (duration >= TimeSpan.Zero)
                            {
                                Volatile.Write(ref _lastPanelRearmTicks, duration.Ticks);
                            }
                        }

                        recoveringPanel = false;
                        onPanelArmedChanged?.Invoke(true);
                    }
                }
            }
            finally
            {
                await StopPlaybackAsync().ConfigureAwait(false);
            }

            async Task StopPlaybackAsync(bool panelLost = false)
            {
                using var activePlayback = playbackCancellation;
                if (activePlayback is null)
                {
                    return;
                }

                playbackCancellation = null;
                try
                {
                    activePlayback.Cancel();
                    if (panelLost)
                    {
                        onPanelArmedChanged?.Invoke(false);
                    }
                }
                finally
                {
                    await playback.ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task ConsumeAsync(
        CancellationTokenSource session,
        CancellationToken cancellationToken,
        Action<AnnouncementPlaybackResult>? onPlaybackResult)
    {
        try
        {
            await foreach (var result in _player.PlayContinuouslyAsync(cancellationToken).ConfigureAwait(false))
            {
                onPlaybackResult?.Invoke(result);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            session.Cancel();
            throw;
        }
    }
}
