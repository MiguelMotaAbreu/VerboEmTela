using System.Drawing;
using System.Windows.Forms;
using System.Windows.Threading;
using VerboEmTela.Core.Announcements;
using VerboEmTela.Core.Application;
using VerboEmTela.Windows.Capture;

namespace VerboEmTela.Windows.Application;

public sealed class NotificationAreaStatus : IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly NotifyIcon _icon;
    private readonly Task _completion;
    private int _disposed;

    private NotificationAreaStatus(Dispatcher dispatcher, NotifyIcon icon, Task completion)
    {
        _dispatcher = dispatcher;
        _icon = icon;
        _completion = completion;
    }

    public static Task<NotificationAreaStatus> OpenAsync(
        ApplicationState initialState,
        (DisplayMonitor Monitor, Func<PanelStatusSnapshot> ReadStatus, Action<AnnouncementSessionCommand> SendCommand)? statusWindow = null,
        Action<PanelAudioSettings>? setAudioSettings = null,
        Action<PanelAudioSettings>? saveAudioSettings = null,
        string? configurationPath = null)
    {
        var opened = new TaskCompletionSource<NotificationAreaStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                using var icon = new NotifyIcon();
                icon.Icon = SystemIcons.Application;
                icon.Text = Tooltip(initialState);
                PanelStatusWindow? window = null;
                if (statusWindow is { } options)
                {
                    icon.MouseClick += (_, args) =>
                    {
                        if (args.Button != MouseButtons.Left)
                        {
                            return;
                        }

                        if (window is { IsDisposed: false })
                        {
                            if (window.WindowState is FormWindowState.Minimized)
                            {
                                window.WindowState = FormWindowState.Normal;
                            }

                            window.Activate();
                        }
                        else
                        {
                            window = PanelStatusWindow.ShowOnOtherMonitor(
                                options.Monitor, options.ReadStatus, options.SendCommand, setAudioSettings, saveAudioSettings, configurationPath);
                        }
                    };
                }

                icon.Visible = true;
                opened.SetResult(new NotificationAreaStatus(dispatcher, icon, closed.Task));
                try
                {
                    Dispatcher.Run();
                }
                finally
                {
                    window?.Dispose();
                }
            }
            catch (Exception error)
            {
                if (!opened.TrySetException(error))
                {
                    closed.TrySetException(error);
                }
            }
            finally
            {
                closed.TrySetResult();
            }
        })
        {
            IsBackground = true,
            Name = "VerboEmTela.NotificationArea",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return opened.Task;
    }

    public void SetState(ApplicationState state)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _ = _dispatcher.InvokeAsync(() => { _icon.Text = Tooltip(state); });
        }
    }

    internal Task<(bool Visible, string Text)> ReadIconAsync() =>
        _dispatcher.InvokeAsync(() => (_icon.Visible, _icon.Text)).Task;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        }

        await _completion.ConfigureAwait(false);
    }

    private static string Tooltip(ApplicationState state) => $"VerboEmTela — {ApplicationStateLabels.NameOf(state)}";
}
