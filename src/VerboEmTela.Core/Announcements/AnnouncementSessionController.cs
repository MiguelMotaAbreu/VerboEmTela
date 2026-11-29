namespace VerboEmTela.Core.Announcements;

public enum AnnouncementSessionCommand
{
    Pause,
    Resume,
    Stop,
    TestAudio,
}

public static class AnnouncementSessionController
{
    public static async Task RunAsync(
        Func<CancellationToken, Task> runSession,
        Func<CancellationToken, ValueTask<AnnouncementSessionCommand>> readCommand,
        Action<bool> reportPaused,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? playAudioTest = null,
        Action<bool>? reportAudioTestActive = null,
        bool startPaused = false)
    {
        ArgumentNullException.ThrowIfNull(runSession);
        ArgumentNullException.ThrowIfNull(readCommand);
        ArgumentNullException.ThrowIfNull(reportPaused);
        cancellationToken.ThrowIfCancellationRequested();

        using var controls = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationTokenSource? activeCancellation = null;
        Task? activeSession = null;
        Task<AnnouncementSessionCommand>? pendingCommand = null;
        var testingAudio = false;

        try
        {
            if (startPaused)
            {
                reportPaused(true);
            }
            else
            {
                StartOperation(runSession);
            }
            while (true)
            {
                pendingCommand ??= readCommand(controls.Token).AsTask();
                if (activeSession is { } running &&
                    await Task.WhenAny(running, pendingCommand).ConfigureAwait(false) == running)
                {
                    await running.ConfigureAwait(false);
                    if (!testingAudio)
                    {
                        return;
                    }

                    await StopSessionAsync().ConfigureAwait(false);
                    testingAudio = false;
                    reportAudioTestActive?.Invoke(false);
                    continue;
                }

                var command = await pendingCommand.ConfigureAwait(false);
                pendingCommand = null;
                switch (command)
                {
                    case AnnouncementSessionCommand.Pause when activeSession is not null && !testingAudio:
                        await StopSessionAsync().ConfigureAwait(false);
                        reportPaused(true);
                        break;
                    case AnnouncementSessionCommand.Resume when activeSession is null:
                        reportPaused(false);
                        StartOperation(runSession);
                        break;
                    case AnnouncementSessionCommand.TestAudio when activeSession is null && playAudioTest is not null:
                        testingAudio = true;
                        reportAudioTestActive?.Invoke(true);
                        StartOperation(playAudioTest);
                        break;
                    case AnnouncementSessionCommand.Stop:
                        return;
                }
            }
        }
        finally
        {
            controls.Cancel();
            try
            {
                await StopSessionAsync().ConfigureAwait(false);
                if (testingAudio)
                {
                    reportAudioTestActive?.Invoke(false);
                }
            }
            finally
            {
                if (pendingCommand is not null)
                {
                    try
                    {
                        await pendingCommand.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (controls.IsCancellationRequested)
                    {
                    }
                }
            }
        }

        void StartOperation(Func<CancellationToken, Task> run)
        {
            activeCancellation = CancellationTokenSource.CreateLinkedTokenSource(controls.Token);
            var token = activeCancellation.Token;
            activeSession = Task.Run(() => run(token));
        }

        async Task StopSessionAsync()
        {
            using var cancellation = activeCancellation;
            if (cancellation is null)
            {
                return;
            }

            var running = activeSession!;
            activeCancellation = null;
            activeSession = null;
            try
            {
                cancellation.Cancel();
            }
            finally
            {
                try
                {
                    await running.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                }
            }
        }
    }
}
