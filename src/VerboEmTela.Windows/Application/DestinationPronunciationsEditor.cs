using System.Windows.Forms;
using VerboEmTela.Windows.Configuration;

namespace VerboEmTela.Windows.Application;

internal sealed class DestinationPronunciationsEditor : UserControl
{
    private readonly string _configurationPath;
    private readonly DataGridView _grid = new()
    {
        AccessibleName = "Mapeamentos de destino",
        Dock = DockStyle.Fill,
        RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
    };
    private readonly Label _error = new() { Dock = DockStyle.Fill, AutoSize = true, UseMnemonic = false };
    private readonly Button _remove = new() { Text = "Remover linha", AutoSize = true };
    private readonly Button _save = new() { Text = "Salvar destinos", AutoSize = true };
    private IReadOnlyDictionary<string, string>? _originalMappings;

    internal DestinationPronunciationsEditor(string configurationPath, Func<bool> canEdit, Action<bool> close)
    {
        Dock = DockStyle.Fill;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Texto no painel", SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Pronúncia", SortMode = DataGridViewColumnSortMode.NotSortable });
        var cancel = new Button { Text = "Cancelar", AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        buttons.Controls.AddRange([_save, _remove, cancel]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(16) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_grid, 0, 0);
        layout.Controls.Add(_error, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        Controls.Add(layout);

        _configurationPath = configurationPath;
        _remove.Click += (_, _) =>
        {
            if (canEdit() && _grid.CurrentRow is { IsNewRow: false } row)
            {
                _grid.Rows.Remove(row);
            }
        };
        _save.Click += (_, _) =>
        {
            if (!canEdit() || !_grid.EndEdit())
            {
                return;
            }

            try
            {
                var entries = _grid.Rows.Cast<DataGridViewRow>()
                    .Where(row => !row.IsNewRow)
                    .Select(row => KeyValuePair.Create((string?)row.Cells[0].Value ?? "", (string?)row.Cells[1].Value ?? ""))
                    .ToArray();
                new MonitoringConfigurationEditor().SaveDestinationPronunciations(_configurationPath, _originalMappings, entries);
                close(true);
            }
            catch (ConfigurationException error)
            {
                _error.Text = error.Message;
            }
        };
        cancel.Click += (_, _) => close(false);
    }

    internal void LoadMappings()
    {
        _originalMappings = new MonitoringConfigurationLoader().LoadFile(_configurationPath).DestinationPronunciations;
        _grid.CancelEdit();
        _grid.Rows.Clear();
        if (_originalMappings is not null)
        {
            foreach (var (destination, pronunciation) in _originalMappings)
            {
                _grid.Rows.Add(destination, pronunciation);
            }
        }

        _error.Text = "";
    }

    internal void SetEditingEnabled(bool enabled)
    {
        _grid.Enabled = enabled;
        _remove.Enabled = enabled;
        _save.Enabled = enabled;
    }
}
