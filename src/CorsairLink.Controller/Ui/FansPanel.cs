using CorsairLink.FanEngine;

namespace CorsairLink.Controller.Ui;

/// <summary>Working copy of fans.json shared by the tabs; saved explicitly ("Guardar").</summary>
public sealed class FanDraft
{
    public FanDraft(FanConfig config)
    {
        Config = config;
    }

    public FanConfig Config { get; private set; }
    public bool Dirty { get; private set; }

    public event Action? Changed;
    public event Action? Reloaded;

    public void MarkChanged()
    {
        Dirty = true;
        Changed?.Invoke();
    }

    public void Reset(FanConfig config)
    {
        Config = config;
        Dirty = false;
        Reloaded?.Invoke();
        Changed?.Invoke();
    }
}

/// <summary>Fans tab: live state of every fan/pump and its settings (curve, limits, steps, manual).</summary>
public sealed class FansPanel : UserControl
{
    private readonly FanDraft _draft;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill, HeaderStyle = ColumnHeaderStyle.Nonclickable };
    private readonly ListView _sensors = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HeaderStyle = ColumnHeaderStyle.Nonclickable };
    private readonly Label _title = new() { AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) };
    private readonly CheckBox _enabled = new() { Text = "Controlado por la app", AutoSize = true };
    private readonly ComboBox _curve = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly NumericUpDown _min = Num(0, 100);
    private readonly NumericUpDown _max = Num(0, 100);
    private readonly NumericUpDown _offset = Num(-50, 50);
    private readonly NumericUpDown _stepUp = Num(0, 100);
    private readonly NumericUpDown _stepDown = Num(0, 100);
    private readonly NumericUpDown _start = Num(0, 100);
    private readonly NumericUpDown _stop = Num(0, 100);
    private readonly CheckBox _manual = new() { Text = "Manual:", AutoSize = true };
    private readonly NumericUpDown _manualValue = Num(0, 100);
    private readonly Label _pumpNote = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Text = "Bomba: nunca baja del 50 %." };
    private readonly TableLayoutPanel _editor = new() { ColumnCount = 4, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
    private bool _loading;

    public FansPanel(FanDraft draft)
    {
        _draft = draft;
        Dock = DockStyle.Fill;
        Padding = new Padding(8);

        foreach (var (text, width) in new[] { ("Ventilador", 250), ("Curva", 150), ("% curva", 80), ("% aplicado", 95), ("RPM", 70), ("Estado", 300) })
        {
            _list.Columns.Add(text, width);
        }

        foreach (var (text, width) in new[] { ("Temperatura", 360), ("°C", 70), ("Id", 300) })
        {
            _sensors.Columns.Add(text, width);
        }

        void Field(string label, Control control, int col, int row)
        {
            _editor.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(col == 0 ? 0 : 18, 7, 6, 0) }, col, row);
            _editor.Controls.Add(control, col + 1, row);
        }

        _editor.Controls.Add(_title, 0, 0);
        _editor.SetColumnSpan(_title, 3);
        _editor.Controls.Add(_enabled, 3, 0);
        Field("Curva", _curve, 0, 1);
        Field("Desfase %", _offset, 2, 1);
        Field("Mínimo %", _min, 0, 2);
        Field("Máximo %", _max, 2, 2);
        Field("Subida máx. %/s", _stepUp, 0, 3);
        Field("Bajada máx. %/s", _stepDown, 2, 3);
        Field("Arranque %", _start, 0, 4);
        Field("Parada por debajo de %", _stop, 2, 4);
        _editor.Controls.Add(_manual, 0, 5);
        _editor.Controls.Add(_manualValue, 1, 5);
        _editor.Controls.Add(_pumpNote, 2, 5);
        _editor.SetColumnSpan(_pumpNote, 2);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        layout.Controls.Add(_list, 0, 0);
        layout.Controls.Add(_editor, 0, 1);
        layout.Controls.Add(new Label { Text = "Temperaturas disponibles", AutoSize = true, Margin = new Padding(0, 10, 0, 2), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) }, 0, 2);
        layout.Controls.Add(_sensors, 0, 3);
        Controls.Add(layout);

        _list.SelectedIndexChanged += (_, _) => LoadEditor();
        foreach (var n in new[] { _min, _max, _offset, _stepUp, _stepDown, _start, _stop, _manualValue })
        {
            n.ValueChanged += (_, _) => EditorChanged();
        }

        _curve.SelectedIndexChanged += (_, _) => EditorChanged();
        _manual.CheckedChanged += (_, _) => EditorChanged();
        _enabled.CheckedChanged += (_, _) => EditorChanged();
        _draft.Reloaded += Rebuild;
        _draft.Changed += RefreshCurveNames;
        Rebuild();
    }

    private static NumericUpDown Num(int min, int max) => new() { Minimum = min, Maximum = max, Width = 70 };

    private ControlConfig? Selected => _list.SelectedIndices.Count == 1 ? _draft.Config.Controls[_list.SelectedIndices[0]] : null;

    private void Rebuild()
    {
        _list.Items.Clear();
        foreach (var c in _draft.Config.Controls)
        {
            _list.Items.Add(new ListViewItem(new[] { c.Name, c.Curve ?? "-", "—", "—", "—", c.Enabled ? "…" : "no controlado" }));
        }

        RefreshCurveNames();
        if (_list.Items.Count > 0)
        {
            _list.Items[0].Selected = true;
        }

        LoadEditor();
    }

    private void RefreshCurveNames()
    {
        var names = _draft.Config.Curves.Select(c => c.Name).ToArray();
        if (_curve.Items.Cast<string>().SequenceEqual(names))
        {
            return;
        }

        _loading = true;
        var current = _curve.SelectedItem as string;
        _curve.Items.Clear();
        _curve.Items.AddRange(names);
        _curve.SelectedItem = current;
        _loading = false;
    }

    private void LoadEditor()
    {
        var c = Selected;
        _editor.Enabled = c is not null;
        if (c is null)
        {
            _title.Text = "Elige un ventilador";
            return;
        }

        _loading = true;
        _title.Text = $"{c.Name}  ·  {(c.Device == DeviceKind.Core ? "Commander CORE" : "iCUE LINK")} canal {c.Channel}";
        _enabled.Checked = c.Enabled;
        _curve.SelectedItem = c.Curve;
        _min.Value = Dec(c.MinPercent, _min);
        _max.Value = Dec(c.MaxPercent, _max);
        _offset.Value = Dec(c.Offset, _offset);
        _stepUp.Value = Dec(c.StepUp, _stepUp);
        _stepDown.Value = Dec(c.StepDown, _stepDown);
        _start.Value = Dec(c.Start, _start);
        _stop.Value = Dec(c.Stop, _stop);
        _manual.Checked = c.Manual is not null;
        _manualValue.Value = Dec(c.Manual ?? 100, _manualValue);
        _manualValue.Enabled = _manual.Checked;
        _pumpNote.Visible = c.IsPump;
        _loading = false;
    }

    private static decimal Dec(double v, NumericUpDown n) => Math.Clamp((decimal)v, n.Minimum, n.Maximum);

    private void EditorChanged()
    {
        var c = Selected;
        if (_loading || c is null)
        {
            return;
        }

        c.Enabled = _enabled.Checked;
        c.Curve = _curve.SelectedItem as string ?? c.Curve;
        c.MinPercent = (double)_min.Value;
        c.MaxPercent = (double)_max.Value;
        c.Offset = (double)_offset.Value;
        c.StepUp = (double)_stepUp.Value;
        c.StepDown = (double)_stepDown.Value;
        c.Start = (double)_start.Value;
        c.Stop = (double)_stop.Value;
        c.Manual = _manual.Checked ? (double)_manualValue.Value : null;
        _manualValue.Enabled = _manual.Checked;
        _list.Items[_list.SelectedIndices[0]].SubItems[1].Text = c.Manual is not null ? "manual" : c.Curve ?? "-";
        _draft.MarkChanged();
    }

    /// <summary>Live values (called every second by the main window).</summary>
    public void ShowStatus(ControllerStatus status)
    {
        _list.BeginUpdate();
        for (var i = 0; i < _draft.Config.Controls.Count && i < _list.Items.Count; i++)
        {
            var c = _draft.Config.Controls[i];
            var live = status.Controls.FirstOrDefault(s => string.Equals(s.Name, c.Name, StringComparison.OrdinalIgnoreCase));
            var item = _list.Items[i];
            item.SubItems[2].Text = live?.CurvePercent is double p ? $"{p:0}" : "—";
            item.SubItems[3].Text = live is null ? "—" : $"{live.Percent:0}";
            item.SubItems[4].Text = live?.Rpm?.ToString() ?? "—";
            item.SubItems[5].Text = !c.Enabled ? "no controlado" : live is null ? "(guarda para aplicar)" : live.FailSafe ? $"100 % fail-safe: {live.Reason}" : "OK";
            item.ForeColor = live?.FailSafe == true ? Color.Firebrick : SystemColors.WindowText;
        }

        _list.EndUpdate();

        _sensors.BeginUpdate();
        while (_sensors.Items.Count > status.AllSensors.Count)
        {
            _sensors.Items.RemoveAt(_sensors.Items.Count - 1);
        }

        for (var i = 0; i < status.AllSensors.Count; i++)
        {
            var s = status.AllSensors[i];
            var row = new[] { s.Name, s.Value is double v ? $"{v:0.0}" : "sin dato", s.Id };
            if (i < _sensors.Items.Count)
            {
                for (var c = 0; c < row.Length; c++)
                {
                    _sensors.Items[i].SubItems[c].Text = row[c];
                }
            }
            else
            {
                _sensors.Items.Add(new ListViewItem(row));
            }
        }

        _sensors.EndUpdate();
    }
}
