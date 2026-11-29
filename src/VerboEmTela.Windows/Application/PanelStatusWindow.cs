using System.Drawing;
using System.Windows.Forms;
using VerboEmTela.Core.Announcements;
using VerboEmTela.Core.Application;
using VerboEmTela.Windows.Capture;
using VerboEmTela.Windows.Configuration;

namespace VerboEmTela.Windows.Application;

public sealed record PanelStatusSnapshot(
    ApplicationStatus Status,
    AnnouncementStatistics Statistics,
    string AudioStatus,
    bool AudioTestEnabled = false,
    bool AudioTestActive = false,
    string? AudioTestResult = null,
    PanelAudioSettings? AudioSettings = null,
    IReadOnlyList<PanelVoiceOption>? VoiceOptions = null);

public sealed record PanelAudioSettings(int VolumePercent, decimal Speed, string? VoiceId = null);
public sealed record PanelVoiceOption(string Id, string Label);

internal sealed class PanelStatusWindow : Form
{
    private static readonly Size WindowSize = new(460, 380);
    private readonly Rectangle _panelBounds;
    private readonly Label _summary = new() { Dock = DockStyle.Fill, Padding = new Padding(20), UseMnemonic = false };
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 500 };
    private readonly DisplayMonitor _monitor;
    private readonly Func<PanelStatusSnapshot> _readStatus;
    private readonly Button _pause = new() { Text = "Pausar", AutoSize = true };
    private readonly Button _resume = new() { Text = "Retomar", AutoSize = true };
    private readonly Button _stop = new() { Text = "Encerrar", AutoSize = true };
    private readonly Button _testAudio = new() { Text = "Testar áudio", AutoSize = true };
    private readonly Button _saveAudioSettings = new() { Text = "Salvar ajustes", AutoSize = true };
    private readonly Button _editDestinations = new() { Text = "Editar destinos", AutoSize = true };
    private readonly DestinationPronunciationsEditor? _destinationsEditor;
    private bool _editingDestinations;
    private string? _saveResult;
    private readonly FlowLayoutPanel _audioSettings = new()
    {
        Dock = DockStyle.Bottom,
        Height = 40,
        Padding = new Padding(16, 4, 16, 4),
        WrapContents = false,
    };
    private readonly NumericUpDown _volume = new() { AccessibleName = "Volume em porcentagem", Width = 65, Maximum = 100 };
    private readonly NumericUpDown _speed = new()
    {
        AccessibleName = "Velocidade da voz",
        Width = 65,
        Minimum = (decimal)MonitoringConfiguration.MinimumAnnouncementSpeed,
        Maximum = (decimal)MonitoringConfiguration.MaximumAnnouncementSpeed,
        DecimalPlaces = 2,
        Increment = 0.05m,
    };
    private readonly FlowLayoutPanel _voiceSettings = new()
    {
        Dock = DockStyle.Bottom,
        Height = 40,
        Padding = new Padding(16, 4, 16, 4),
        WrapContents = false,
    };
    private readonly ComboBox _voice = new()
    {
        AccessibleName = "Voz",
        DropDownStyle = ComboBoxStyle.DropDownList,
        DisplayMember = nameof(PanelVoiceOption.Label),
        Width = 300,
    };

    internal PanelStatusWindow(
        DisplayMonitor monitor,
        Rectangle panelBounds,
        Rectangle bounds,
        Func<PanelStatusSnapshot> readStatus,
        Action<AnnouncementSessionCommand> sendCommand,
        Action<PanelAudioSettings>? setAudioSettings = null,
        Action<PanelAudioSettings>? saveAudioSettings = null,
        string? configurationPath = null)
    {
        _monitor = monitor;
        _panelBounds = panelBounds;
        _readStatus = readStatus;
        Text = "VerboEmTela — Estado";
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        AutoScaleMode = AutoScaleMode.None;
        Bounds = bounds;
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            Padding = new Padding(16, 4, 16, 4),
            AutoScroll = true,
        };
        _pause.Click += (_, _) => sendCommand(AnnouncementSessionCommand.Pause);
        _resume.Click += (_, _) => sendCommand(AnnouncementSessionCommand.Resume);
        _stop.Click += (_, _) => sendCommand(AnnouncementSessionCommand.Stop);
        _testAudio.Click += (_, _) => sendCommand(AnnouncementSessionCommand.TestAudio);
        buttons.Controls.AddRange([_pause, _resume, _testAudio, _stop]);
        var initial = readStatus();
        if (setAudioSettings is not null && initial.AudioSettings is { } settings)
        {
            _volume.Value = settings.VolumePercent;
            _speed.Value = settings.Speed;
            if (initial.VoiceOptions is { Count: > 0 } voices)
            {
                _voice.Items.AddRange([.. voices]);
                _voice.SelectedItem = voices.FirstOrDefault(voice =>
                    string.Equals(voice.Id, settings.VoiceId, StringComparison.OrdinalIgnoreCase));
                _voice.SelectedIndexChanged += (_, _) => setAudioSettings(ReadAudioSettings());
                _voiceSettings.Controls.AddRange([
                    new Label { Text = "Voz", AutoSize = true, Margin = new Padding(3, 7, 3, 3) },
                    _voice,
                ]);
            }

            _volume.ValueChanged += (_, _) => setAudioSettings(ReadAudioSettings());
            _speed.ValueChanged += (_, _) => setAudioSettings(ReadAudioSettings());
            _audioSettings.Controls.AddRange([
                new Label { Text = "Volume (%)", AutoSize = true, Margin = new Padding(3, 7, 3, 3) },
                _volume,
                new Label { Text = "Velocidade (×)", AutoSize = true, Margin = new Padding(10, 7, 3, 3) },
                _speed,
            ]);
            if (saveAudioSettings is not null)
            {
                buttons.Controls.Add(_saveAudioSettings);
                _saveAudioSettings.Click += (_, _) => SaveAudioSettings(saveAudioSettings);
            }
        }
        Controls.Add(_summary);
        if (configurationPath is not null)
        {
            _destinationsEditor = new DestinationPronunciationsEditor(configurationPath, CanEditSettings, CloseDestinationsEditor);
            Controls.Add(_destinationsEditor);
            buttons.Controls.Add(_editDestinations);
            _editDestinations.Click += (_, _) => OpenDestinationsEditor();
        }

        Controls.Add(_voiceSettings);
        Controls.Add(_audioSettings);
        Controls.Add(buttons);
        _refresh.Tick += (_, _) => RefreshStatus();
        RefreshStatus();
    }

    internal static PanelStatusWindow? ShowOnOtherMonitor(
        DisplayMonitor monitor,
        Func<PanelStatusSnapshot> readStatus,
        Action<AnnouncementSessionCommand> sendCommand,
        Action<PanelAudioSettings>? setAudioSettings = null,
        Action<PanelAudioSettings>? saveAudioSettings = null,
        string? configurationPath = null)
    {
        var region = monitor.Bounds;
        var panel = new Rectangle(region.Left, region.Top, region.Width, region.Height);
        if (SelectWindowBounds(panel, Screen.AllScreens.Select(screen => screen.WorkingArea)) is not { } bounds)
        {
            return null;
        }

        var window = new PanelStatusWindow(monitor, panel, bounds, readStatus, sendCommand, setAudioSettings, saveAudioSettings, configurationPath);
        try
        {
            window.Show();
            return window;
        }
        catch
        {
            window.Dispose();
            throw;
        }
    }

    internal static Rectangle? SelectWindowBounds(Rectangle panel, IEnumerable<Rectangle> workAreas)
    {
        const int margin = 12;
        foreach (var area in workAreas)
        {
            if (!area.IntersectsWith(panel) &&
                area.Width >= WindowSize.Width + (2 * margin) &&
                area.Height >= WindowSize.Height + (2 * margin))
            {
                return new Rectangle(area.Left + margin, area.Top + margin, WindowSize.Width, WindowSize.Height);
            }
        }

        return null;
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (Bounds.IntersectsWith(_panelBounds))
        {
            Close();
            return;
        }

        _refresh.Start();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (Visible && Bounds.IntersectsWith(_panelBounds))
        {
            Close();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refresh.Dispose();
        }

        base.Dispose(disposing);
    }

    internal void RefreshStatus()
    {
        var snapshot = _readStatus();
        var state = snapshot.Status.State;
        var error = snapshot.Status.ErrorReason is { } reason ? $" — {reason}" : "";
        var totals = snapshot.Statistics;
        var audioTest = snapshot.AudioTestActive ? "Teste de áudio em andamento." : snapshot.AudioTestResult;
        _summary.Text = $"""
            Estado — {ApplicationStateLabels.NameOf(state)}{error}
            Monitor — {_monitor.DeviceName} · {_monitor.Bounds.Width} × {_monitor.Bounds.Height}
            {snapshot.AudioStatus}

            Aceitas — {totals.Accepted}
            Recusadas por fila cheia — {totals.QueueFull}
            Expiradas — {totals.Expired}
            Reproduzidas — {totals.Played}
            """ + (audioTest is null ? "" : $"{Environment.NewLine}{Environment.NewLine}{audioTest}")
                + (_saveResult is null ? "" : $"{Environment.NewLine}{_saveResult}");
        _pause.Enabled = state is ApplicationState.Arming or ApplicationState.Monitoring or ApplicationState.Speaking;
        _resume.Enabled = state is ApplicationState.Paused && !snapshot.AudioTestActive;
        _stop.Enabled = state is not (ApplicationState.Error or ApplicationState.Stopped);
        var canEdit = CanEditSettings(snapshot);
        var showAudioTest = !_editingDestinations && snapshot.AudioTestEnabled;
        _summary.Visible = !_editingDestinations;
        _testAudio.Visible = showAudioTest;
        _testAudio.Enabled = showAudioTest && canEdit;
        _audioSettings.Visible = !_editingDestinations && _audioSettings.HasChildren;
        _audioSettings.Enabled = canEdit;
        _voiceSettings.Visible = !_editingDestinations && _voiceSettings.HasChildren;
        _voiceSettings.Enabled = canEdit;
        _saveAudioSettings.Visible = !_editingDestinations;
        _saveAudioSettings.Enabled = canEdit;
        _editDestinations.Visible = !_editingDestinations;
        _editDestinations.Enabled = canEdit;
        if (_destinationsEditor is not null)
        {
            _destinationsEditor.Visible = _editingDestinations;
            _destinationsEditor.SetEditingEnabled(canEdit);
        }
    }

    private PanelAudioSettings ReadAudioSettings() => new((int)_volume.Value, _speed.Value, (_voice.SelectedItem as PanelVoiceOption)?.Id);

    private bool CanEditSettings() => CanEditSettings(_readStatus());

    private static bool CanEditSettings(PanelStatusSnapshot snapshot) =>
        snapshot.Status.State is ApplicationState.Paused && !snapshot.AudioTestActive;

    private void OpenDestinationsEditor()
    {
        if (_destinationsEditor is null || _editingDestinations || !CanEditSettings())
        {
            return;
        }

        _saveResult = null;
        try
        {
            _destinationsEditor.LoadMappings();
            _editingDestinations = true;
        }
        catch (ConfigurationException error)
        {
            _saveResult = error.Message;
        }

        RefreshStatus();
    }

    private void CloseDestinationsEditor(bool saved)
    {
        _editingDestinations = false;
        _saveResult = saved ? "Destinos salvos para a próxima execução." : null;
        RefreshStatus();
    }

    private void SaveAudioSettings(Action<PanelAudioSettings> save)
    {
        if (_editingDestinations || !CanEditSettings())
        {
            return;
        }

        try
        {
            save(ReadAudioSettings());
            _saveResult = "Ajustes salvos para a próxima execução.";
        }
        catch (ConfigurationException error)
        {
            _saveResult = error.Message;
        }

        RefreshStatus();
    }
}
