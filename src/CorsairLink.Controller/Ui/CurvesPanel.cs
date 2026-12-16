using CorsairLink.FanEngine;

namespace CorsairLink.Controller.Ui;

/// <summary>Curves tab: list of curves, graphical editor (graph) or children/function (mix), live marker.</summary>
public sealed class CurvesPanel : UserControl
{
    private readonly FanDraft _draft;
    private readonly ListBox _list = new() { Width = 260, IntegralHeight = false, Dock = DockStyle.Fill };
    private readonly Button _newGraph = new() { Text = "Nueva curva", AutoSize = true };
    private readonly Button _newMix = new() { Text = "Nueva mezcla", AutoSize = true };
    private readonly Button _duplicate = new() { Text = "Duplicar", AutoSize = true };
    private readonly Button _delete = new() { Text = "Eliminar", AutoSize = true };

    private readonly TextBox _name = new() { Width = 260 };
    private readonly Label _usedBy = new() { AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(620, 0) };

    // graph
    private readonly Panel _graphPanel = new() { Dock = DockStyle.Fill };
    private readonly ComboBox _source = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly NumericUpDown _hUp = Num(0, 20, 1);
    private readonly NumericUpDown _hDown = Num(0, 20, 1);
    private readonly NumericUpDown _rUp = Num(0, 60, 0);
    private readonly NumericUpDown _rDown = Num(0, 60, 0);
    private readonly CheckBox _ignoreLimits = new() { Text = "Ignorar histéresis en los extremos", AutoSize = true };
    private readonly CurveGraph _graph = new() { Dock = DockStyle.Fill };
    private readonly Label _live = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };

    // mix
    private readonly Panel _mixPanel = new() { Dock = DockStyle.Fill };
    private readonly ComboBox _mixFunction = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    private readonly CheckedListBox _children = new() { Width = 360, Height = 300, CheckOnClick = true };

    private List<(string Id, string Name)> _sensorChoices = new();
    private bool _loading;

    public CurvesPanel(FanDraft draft)
    {
        _draft = draft;
        Dock = DockStyle.Fill;
        Padding = new Padding(8);
        _mixFunction.Items.AddRange(new object[] { "Máximo de las curvas", "Mínimo de las curvas", "Media de las curvas" });

        var left = new TableLayoutPanel { Dock = DockStyle.Left, Width = 280, ColumnCount = 1, RowCount = 3, Padding = new Padding(0, 0, 12, 0) };
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.Controls.Add(new Label { Text = "Curvas", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) }, 0, 0);
        left.Controls.Add(_list, 0, 1);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange(new Control[] { _newGraph, _newMix, _duplicate, _delete });
        left.Controls.Add(buttons, 0, 2);

        // graph editor
        var graphTop = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
        void Field(string label, Control control, int col, int row, int span = 1)
        {
            graphTop.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(col == 0 ? 0 : 16, 7, 6, 0) }, col, row);
            graphTop.Controls.Add(control, col + 1, row);
            if (span > 1)
            {
                graphTop.SetColumnSpan(control, span);
            }
        }

        Field("Temperatura", _source, 0, 0, 3);
        Field("Histéresis subida °C", _hUp, 0, 1);
        Field("bajada °C", _hDown, 2, 1);
        Field("Respuesta subida s", _rUp, 0, 2);
        Field("bajada s", _rDown, 2, 2);
        graphTop.Controls.Add(_ignoreLimits, 1, 3);
        graphTop.SetColumnSpan(_ignoreLimits, 3);
        var graphHelp = new Label
        {
            Text = "Arrastra los puntos · doble clic para añadir · clic derecho en un punto para quitarlo. Línea roja: temperatura y % actuales.",
            AutoSize = false, Height = 40, ForeColor = SystemColors.GrayText, Dock = DockStyle.Bottom, Padding = new Padding(0, 4, 0, 0),
        };
        _live.Dock = DockStyle.Bottom;
        var graphHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 6) };
        graphHost.Controls.Add(_graph);
        _graphPanel.Controls.Add(graphHost);
        _graphPanel.Controls.Add(graphTop);
        _graphPanel.Controls.Add(graphHelp);
        _graphPanel.Controls.Add(_live);

        // mix editor
        var mixLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        mixLayout.Controls.Add(new Label { Text = "La mezcla da a cada ventilador el resultado combinado de estas curvas:", AutoSize = true });
        mixLayout.Controls.Add(_mixFunction);
        mixLayout.Controls.Add(_children);
        _mixPanel.Controls.Add(mixLayout);

        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        header.Controls.Add(Row(new Label { Text = "Nombre", AutoSize = true, Margin = new Padding(0, 7, 6, 0) }, _name));
        header.Controls.Add(_usedBy);

        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(_graphPanel);
        right.Controls.Add(_mixPanel);
        right.Controls.Add(header);

        Controls.Add(right);
        Controls.Add(left);

        _list.SelectedIndexChanged += (_, _) => LoadEditor();
        _newGraph.Click += (_, _) => AddCurve(new CurveConfig
        {
            Name = UniqueName("Nueva curva"),
            Type = CurveType.Graph,
            Source = _sensorChoices.FirstOrDefault().Id,
            Points = new List<double[]> { new[] { 40.0, 30 }, new[] { 70.0, 60 }, new[] { 85.0, 100 } },
            Hysteresis = new HysteresisConfig { Up = 1, Down = 3, ResponseUpSeconds = 1, ResponseDownSeconds = 5 },
        });
        _newMix.Click += (_, _) => AddCurve(new CurveConfig { Name = UniqueName("Nueva mezcla"), Type = CurveType.Mix });
        _duplicate.Click += (_, _) => Duplicate();
        _delete.Click += (_, _) => Delete();
        _name.Leave += (_, _) => Rename();
        _name.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { Rename(); e.SuppressKeyPress = true; } };
        _source.SelectedIndexChanged += (_, _) => GraphChanged();
        foreach (var n in new[] { _hUp, _hDown, _rUp, _rDown })
        {
            n.ValueChanged += (_, _) => GraphChanged();
        }

        _ignoreLimits.CheckedChanged += (_, _) => GraphChanged();
        _graph.PointsChanged += (_, _) => _draft.MarkChanged();
        _mixFunction.SelectedIndexChanged += (_, _) => MixChanged();
        _children.ItemCheck += (_, _) =>
        {
            if (!_loading && IsHandleCreated)
            {
                BeginInvoke(MixChanged); // CheckedItems updates after the event
            }
        };
        _draft.Reloaded += Rebuild;
        Rebuild();
    }

    private static NumericUpDown Num(int min, int max, int decimals) => new() { Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = decimals > 0 ? 0.5m : 1, Width = 70 };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        p.Controls.AddRange(controls);
        return p;
    }

    private CurveConfig? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _draft.Config.Curves.Count ? _draft.Config.Curves[_list.SelectedIndex] : null;

    private void Rebuild(string? select = null)
    {
        _loading = true;
        var keep = select ?? Selected?.Name;
        _list.Items.Clear();
        foreach (var c in _draft.Config.Curves)
        {
            _list.Items.Add($"{c.Name}  ({(c.Type == CurveType.Mix ? "mezcla" : c.Type == CurveType.Flat ? "fija" : "gráfica")})");
        }

        var index = _draft.Config.Curves.FindIndex(c => string.Equals(c.Name, keep, StringComparison.OrdinalIgnoreCase));
        _list.SelectedIndex = index >= 0 ? index : _list.Items.Count > 0 ? 0 : -1;
        _loading = false;
        LoadEditor();
    }

    private void Rebuild() => Rebuild(null);

    private void LoadEditor()
    {
        if (_loading)
        {
            return;
        }

        var c = Selected;
        _graphPanel.Visible = c?.Type == CurveType.Graph;
        _mixPanel.Visible = c?.Type == CurveType.Mix;
        _name.Enabled = _duplicate.Enabled = _delete.Enabled = c is not null;
        if (c is null)
        {
            _name.Text = string.Empty;
            _usedBy.Text = string.Empty;
            return;
        }

        _loading = true;
        _name.Text = c.Name;
        var users = UsersOf(c.Name);
        _usedBy.Text = users.Count == 0 ? "No la usa ningún ventilador ni mezcla." : $"La usan: {string.Join(", ", users)}";

        if (c.Type == CurveType.Graph)
        {
            FillSources(c.Source);
            _hUp.Value = Math.Clamp((decimal)c.Hysteresis.Up, _hUp.Minimum, _hUp.Maximum);
            _hDown.Value = Math.Clamp((decimal)c.Hysteresis.Down, _hDown.Minimum, _hDown.Maximum);
            _rUp.Value = Math.Clamp((decimal)c.Hysteresis.ResponseUpSeconds, _rUp.Minimum, _rUp.Maximum);
            _rDown.Value = Math.Clamp((decimal)c.Hysteresis.ResponseDownSeconds, _rDown.Minimum, _rDown.Maximum);
            _ignoreLimits.Checked = c.Hysteresis.IgnoreAtLimits;
            _graph.Points = c.Points;
        }
        else if (c.Type == CurveType.Mix)
        {
            _mixFunction.SelectedIndex = (int)c.Mix;
            _children.Items.Clear();
            foreach (var other in _draft.Config.Curves.Where(o => !ReferenceEquals(o, c)))
            {
                _children.Items.Add(other.Name, c.Curves.Contains(other.Name, StringComparer.OrdinalIgnoreCase));
            }
        }

        _loading = false;
    }

    private void FillSources(string? current)
    {
        _source.Items.Clear();
        var choices = _sensorChoices.ToList();
        if (current is not null && !choices.Any(s => string.Equals(s.Id, current, StringComparison.OrdinalIgnoreCase)))
        {
            choices.Insert(0, (current, $"{current} (sin dato ahora)"));
        }

        _sourceIds = choices.Select(s => s.Id).ToList();
        foreach (var s in choices)
        {
            _source.Items.Add($"{s.Name}");
        }

        _source.SelectedIndex = _sourceIds.FindIndex(id => string.Equals(id, current, StringComparison.OrdinalIgnoreCase));
    }

    private List<string> _sourceIds = new();

    private List<string> UsersOf(string name) =>
        _draft.Config.Controls.Where(c => string.Equals(c.Curve, name, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name)
            .Concat(_draft.Config.Curves.Where(m => m.Type == CurveType.Mix && m.Curves.Contains(name, StringComparer.OrdinalIgnoreCase)).Select(m => $"mezcla {m.Name}"))
            .ToList();

    private string UniqueName(string baseName)
    {
        var name = baseName;
        for (var i = 2; _draft.Config.Curves.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
        {
            name = $"{baseName} {i}";
        }

        return name;
    }

    private void AddCurve(CurveConfig curve)
    {
        _draft.Config.Curves.Add(curve);
        _draft.MarkChanged();
        Rebuild(curve.Name);
    }

    private void Duplicate()
    {
        if (Selected is not { } c)
        {
            return;
        }

        var copy = FanConfig.Parse(new FanConfig { Curves = { c } }.ToJson()).Curves[0];
        copy.Name = UniqueName(c.Name + " copia");
        AddCurve(copy);
    }

    private void Delete()
    {
        if (Selected is not { } c)
        {
            return;
        }

        var users = UsersOf(c.Name);
        if (users.Count > 0)
        {
            MessageBox.Show(this, $"No se puede eliminar \"{c.Name}\": la usan {string.Join(", ", users)}.", "Curvas", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _draft.Config.Curves.Remove(c);
        _draft.MarkChanged();
        Rebuild();
    }

    private void Rename()
    {
        if (_loading || Selected is not { } c)
        {
            return;
        }

        var name = _name.Text.Trim();
        if (name.Length == 0 || string.Equals(name, c.Name, StringComparison.Ordinal))
        {
            _name.Text = c.Name;
            return;
        }

        if (_draft.Config.Curves.Any(o => !ReferenceEquals(o, c) && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"Ya hay una curva llamada \"{name}\".", "Curvas", MessageBoxButtons.OK, MessageBoxIcon.Information);
            _name.Text = c.Name;
            return;
        }

        // keep every reference pointing at the renamed curve
        foreach (var control in _draft.Config.Controls.Where(x => string.Equals(x.Curve, c.Name, StringComparison.OrdinalIgnoreCase)))
        {
            control.Curve = name;
        }

        foreach (var mix in _draft.Config.Curves.Where(m => m.Type == CurveType.Mix))
        {
            for (var i = 0; i < mix.Curves.Count; i++)
            {
                if (string.Equals(mix.Curves[i], c.Name, StringComparison.OrdinalIgnoreCase))
                {
                    mix.Curves[i] = name;
                }
            }
        }

        c.Name = name;
        _draft.MarkChanged();
        Rebuild(name);
    }

    private void GraphChanged()
    {
        if (_loading || Selected is not { Type: CurveType.Graph } c)
        {
            return;
        }

        if (_source.SelectedIndex >= 0)
        {
            c.Source = _sourceIds[_source.SelectedIndex];
        }

        c.Hysteresis.Up = (double)_hUp.Value;
        c.Hysteresis.Down = (double)_hDown.Value;
        c.Hysteresis.ResponseUpSeconds = (double)_rUp.Value;
        c.Hysteresis.ResponseDownSeconds = (double)_rDown.Value;
        c.Hysteresis.IgnoreAtLimits = _ignoreLimits.Checked;
        _draft.MarkChanged();
    }

    private void MixChanged()
    {
        if (_loading || Selected is not { Type: CurveType.Mix } c)
        {
            return;
        }

        c.Mix = (MixFunction)Math.Max(0, _mixFunction.SelectedIndex);
        c.Curves = _children.CheckedItems.Cast<string>().ToList();
        _draft.MarkChanged();
    }

    /// <summary>Live values: sensor list for the source box, marker on the graph.</summary>
    public void ShowStatus(ControllerStatus status)
    {
        var choices = status.AllSensors.Select(s => (s.Id, $"{s.Name}  ({(s.Value is double v ? $"{v:0.0} °C" : "sin dato")})")).ToList();
        var namesChanged = choices.Count != _sensorChoices.Count || choices.Zip(_sensorChoices).Any(p => p.First.Id != p.Second.Id);
        _sensorChoices = choices;
        if (namesChanged && Selected is { Type: CurveType.Graph } current && !_source.DroppedDown)
        {
            _loading = true;
            FillSources(current.Source);
            _loading = false;
        }

        if (Selected is not { } c)
        {
            return;
        }

        if (status.Curves.TryGetValue(c.Name, out var value))
        {
            _graph.SetLive(value.Temperature, _draft.Dirty ? null : value.Percent);
            _live.Text = value.FailSafe ? "Ahora: sin dato del sensor → 100 % (fail-safe)"
                : c.Type == CurveType.Mix ? $"Ahora: {value.Percent:0} %"
                : $"Ahora: {value.Temperature:0.0} °C → {value.Percent:0} %{(_draft.Dirty ? "  (curva guardada; guarda para aplicar los cambios)" : string.Empty)}";
        }
        else
        {
            var temp = c.Source is null ? null : status.AllSensors.FirstOrDefault(s => string.Equals(s.Id, c.Source, StringComparison.OrdinalIgnoreCase))?.Value;
            _graph.SetLive(temp, null);
            _live.Text = temp is double t ? $"Ahora: {t:0.0} °C (no la usa ningún ventilador)" : "No la usa ningún ventilador.";
        }
    }
}
