namespace CorsairLink.LightingUi;

/// <summary>
/// Layers: effects drawn on top of the elements' base effect (a wave of light over a gradient, sparkles over
/// everything...). Each layer picks its elements, effect, blend mode and opacity, and can be switched off.
/// Layers are drawn in list order: the last one is on top. Every change is passed to <c>changed</c> (saved by the panel).
/// </summary>
internal sealed class LayersForm : Form
{
    private static readonly string[] EffectNames =
    {
        "Ola: un pulso suave que recorre",
        "Escáner: va y viene",
        "Cometa: cabeza brillante con cola",
        "Destellos: puntos que centellean",
        "Fuego: llamas que parpadean",
        "Arcoíris",
        "Colores en movimiento",
        "Color fijo",
    };

    private static readonly string[] EffectShort = { "Ola", "Escáner", "Cometa", "Destellos", "Fuego", "Arcoíris", "Colores", "Color fijo" };

    private static readonly string[] BlendNames =
    {
        "Normal: cubre lo de abajo",
        "Suma: añade luz (brillos)",
        "Pantalla: aclara sin quemar",
        "Multiplicar: oscurece",
        "Aclarar: se queda con lo más brillante",
    };

    private static readonly string[] BlendShort = { "normal", "suma", "pantalla", "multiplicar", "aclarar" };

    private readonly LightingState _state;
    private readonly Action _changed;
    private bool _loading;

    private readonly ListBox _list = new() { Width = 330, Height = 340, IntegralHeight = false };
    private readonly Button _add = new() { Text = "Nueva", AutoSize = true };
    private readonly Button _duplicate = new() { Text = "Duplicar", AutoSize = true };
    private readonly Button _remove = new() { Text = "Quitar", AutoSize = true };
    private readonly Button _up = new() { Text = "Subir", AutoSize = true };
    private readonly Button _down = new() { Text = "Bajar", AutoSize = true };

    private readonly CheckBox _enabled = new() { Text = "Capa activa", AutoSize = true };
    private readonly ComboBox _effect = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly Label _locked = new() { AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = SystemColors.GrayText };
    private readonly CheckedListBox _zones = new() { Width = 330, Height = 130, CheckOnClick = true, IntegralHeight = false };
    private readonly Button _allZones = new() { Text = "Todos", AutoSize = true };
    private readonly Button _noZones = new() { Text = "Ninguno", AutoSize = true };
    private readonly ComboBox _blend = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly TrackBar _opacity = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 330 };
    private readonly Label _opacityLabel = new() { AutoSize = true };
    private readonly Label _syncTitle = new() { Text = "Reparto:", AutoSize = true };
    private readonly ComboBox _sync = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly Label _widthTitle = new() { Text = "Longitud:", AutoSize = true };
    private readonly TrackBar _width = new() { Minimum = 5, Maximum = 100, TickFrequency = 10, Width = 330 };
    private readonly Label _widthLabel = new() { AutoSize = true };
    private readonly CheckBox _mirror = new() { Text = "Espejo: desde el centro hacia fuera", AutoSize = true };
    private readonly Label _speedTitle = new() { Text = "Velocidad:", AutoSize = true };
    private readonly TrackBar _speed = new() { Minimum = 1, Maximum = 30, TickFrequency = 2, Width = 330 };
    private readonly Label _speedLabel = new() { AutoSize = true };
    private readonly Label _colorsTitle = new() { Text = "Colores:", AutoSize = true };
    private readonly Label _countLabel = new() { Text = "Cuántos:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
    private readonly NumericUpDown _colorCount = new() { Minimum = 1, Maximum = 3, Width = 50 };
    private readonly Button[] _swatches = { NewSwatch(), NewSwatch(), NewSwatch() };
    private readonly Label _hint = new() { AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = SystemColors.GrayText };

    private readonly List<Control> _editorControls = new();

    public LayersForm(LightingState state, Action changed)
    {
        _state = state;
        _changed = changed;

        Text = "Capas de iluminación";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);
        Font = new Font("Segoe UI", 10f);

        _effect.Items.AddRange(EffectNames);
        _blend.Items.AddRange(BlendNames);
        _sync.Items.AddRange(new object[]
        {
            "Juntos: todos los elementos a la vez",
            "Continuo: una sola animación entre elementos",
            "Escalonado: uno detrás de otro",
        });
        foreach (var id in _state.Order)
        {
            _zones.Items.Add(_state.DisplayName(id));
        }

        var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 18, 0) };
        left.Controls.Add(new Label { Text = "Capas (la de abajo queda encima)", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) });
        left.Controls.Add(new Label { Text = "Se dibujan sobre el efecto base de cada elemento", AutoSize = true, ForeColor = SystemColors.GrayText });
        left.Controls.Add(_list);
        left.Controls.Add(Flow(_add, _duplicate, _remove));
        left.Controls.Add(Flow(_up, _down));

        var editor = new TableLayoutPanel { ColumnCount = 2, AutoSize = true };
        void Row(Control? label, Control control)
        {
            if (label is not null)
            {
                label.Margin = new Padding(0, 8, 10, 0);
            }

            editor.Controls.Add(label ?? new Label { AutoSize = true }, 0, editor.RowCount);
            editor.Controls.Add(control, 1, editor.RowCount);
            editor.RowCount++;
        }

        Row(null, _enabled);
        Row(new Label { Text = "Efecto:", AutoSize = true }, Stack(_effect, _locked));
        Row(new Label { Text = "Elementos:", AutoSize = true }, Stack(_zones, Flow(_allZones, _noZones)));
        Row(new Label { Text = "Mezcla:", AutoSize = true }, _blend);
        Row(new Label { Text = "Opacidad:", AutoSize = true }, Stack(_opacity, _opacityLabel));
        Row(_syncTitle, _sync);
        Row(_widthTitle, Stack(_width, _widthLabel));
        Row(null, _mirror);
        Row(_speedTitle, Stack(_speed, _speedLabel));
        Row(_colorsTitle, Flow(_countLabel, _colorCount, _swatches[0], _swatches[1], _swatches[2]));
        Row(null, _hint);

        var body = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        body.Controls.Add(left);
        body.Controls.Add(editor);

        var close = new Button { Text = "Cerrar", DialogResult = DialogResult.OK, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        root.Controls.Add(body);
        root.Controls.Add(close);
        Controls.Add(root);
        AcceptButton = close;
        CancelButton = close;

        _editorControls.AddRange(new Control[] { _enabled, _effect, _zones, _allZones, _noZones, _blend, _opacity, _sync, _width, _mirror, _speed, _colorCount, _swatches[0], _swatches[1], _swatches[2] });

        _list.SelectedIndexChanged += (_, _) => LoadEditor();
        _add.Click += (_, _) => AddLayer();
        _duplicate.Click += (_, _) => Duplicate();
        _remove.Click += (_, _) => RemoveLayer();
        _up.Click += (_, _) => Move(-1);
        _down.Click += (_, _) => Move(1);

        _enabled.CheckedChanged += (_, _) => Edit(effect: false);
        _blend.SelectedIndexChanged += (_, _) => Edit(effect: false);
        _opacity.ValueChanged += (_, _) => Edit(effect: false);
        _zones.ItemCheck += (_, e) =>
        {
            if (_loading || Current is not { } layer)
            {
                return;
            }

            layer.Zones.Clear();
            for (var i = 0; i < _state.Order.Count; i++)
            {
                if (i == e.Index ? e.NewValue == CheckState.Checked : _zones.GetItemChecked(i))
                {
                    layer.Zones.Add(_state.Order[i]);
                }
            }

            Changed();
        };
        _allZones.Click += (_, _) => SetAllZones(true);
        _noZones.Click += (_, _) => SetAllZones(false);

        _effect.SelectedIndexChanged += (_, _) => Edit(effect: true);
        _sync.SelectedIndexChanged += (_, _) => Edit(effect: true);
        _width.ValueChanged += (_, _) => Edit(effect: true);
        _mirror.CheckedChanged += (_, _) => Edit(effect: true);
        _speed.ValueChanged += (_, _) => Edit(effect: true);
        _colorCount.ValueChanged += (_, _) => Edit(effect: true);
        for (var i = 0; i < _swatches.Length; i++)
        {
            var index = i;
            _swatches[i].Click += (_, _) => PickColor(index);
        }

        FillList(0);
        LoadEditor();
    }

    private LayerEntry? Current => _list.SelectedIndex >= 0 && _list.SelectedIndex < _state.Layers.Count ? _state.Layers[_list.SelectedIndex] : null;

    private static Button NewSwatch() => new() { Width = 44, Height = 30, FlatStyle = FlatStyle.Flat, Margin = new Padding(6, 0, 0, 0) };

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private static FlowLayoutPanel Stack(params Control[] controls)
    {
        var panel = Flow(controls);
        panel.FlowDirection = FlowDirection.TopDown;
        return panel;
    }

    // ---- effect <-> combo ------------------------------------------------------------------------------

    private static int EffectIndex(ElementSettings s) => s.Mode switch
    {
        LightingMode.Motion => (int)s.Kind,
        LightingMode.Rainbow => 5,
        LightingMode.Colors => 6,
        LightingMode.Static => 7,
        _ => -1,
    };

    private static void SetEffect(ElementSettings s, int index)
    {
        switch (index)
        {
            case >= 0 and <= 4:
                s.Mode = LightingMode.Motion;
                s.Kind = (MotionKind)index;
                break;
            case 5:
                s.Mode = LightingMode.Rainbow;
                s.Across = true;
                break;
            case 6:
                s.Mode = LightingMode.Colors;
                s.Animation = ColorsAnimation.Wave;
                s.Across = true;
                s.ColorCount = Math.Max(2, s.ColorCount);
                break;
            default:
                s.Mode = LightingMode.Static;
                break;
        }
    }

    private static string Describe(LayerEntry layer)
    {
        var effect = EffectIndex(layer.Settings) is var i and >= 0 ? EffectShort[i] : "otro efecto";
        var zones = layer.Zones.Contains("*") ? "todos" : layer.Zones.Count.ToString();
        var blend = BlendShort[Math.Max(0, Array.IndexOf(LayerEntry.BlendIds, layer.Blend))];
        return $"{(layer.Enabled ? "●" : "○")}  {effect}  ·  {zones} elem.  ·  {blend} {layer.Opacity} %";
    }

    // ---- list ----------------------------------------------------------------------------------------

    private void FillList(int select)
    {
        var previous = _loading;
        _loading = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var layer in _state.Layers)
        {
            _list.Items.Add(Describe(layer));
        }

        _list.EndUpdate();
        if (_list.Items.Count > 0)
        {
            _list.SelectedIndex = Math.Clamp(select, 0, _list.Items.Count - 1);
        }

        _loading = previous;
    }

    private void RefreshCurrentText()
    {
        if (Current is { } layer)
        {
            var wasLoading = _loading;
            _loading = true;
            _list.Items[_list.SelectedIndex] = Describe(layer);
            _loading = wasLoading;
        }
    }

    private void Changed()
    {
        RefreshCurrentText();
        _changed();
    }

    private void AddLayer()
    {
        var layer = new LayerEntry { EffectDirty = true };
        layer.Settings.Colors[0] = Color.White;
        layer.Zones.AddRange(_state.Order);
        _state.Layers.Add(layer);
        FillList(_state.Layers.Count - 1);
        LoadEditor();
        _changed();
    }

    private void Duplicate()
    {
        if (Current is not { } layer)
        {
            return;
        }

        _state.Layers.Insert(_list.SelectedIndex + 1, layer.Clone());
        FillList(_list.SelectedIndex + 1);
        LoadEditor();
        _changed();
    }

    private void RemoveLayer()
    {
        if (Current is null)
        {
            return;
        }

        var index = _list.SelectedIndex;
        _state.Layers.RemoveAt(index);
        FillList(Math.Min(index, _state.Layers.Count - 1));
        LoadEditor();
        _changed();
    }

    private void Move(int delta)
    {
        var i = _list.SelectedIndex;
        var j = i + delta;
        if (i < 0 || j < 0 || j >= _state.Layers.Count)
        {
            return;
        }

        (_state.Layers[i], _state.Layers[j]) = (_state.Layers[j], _state.Layers[i]);
        FillList(j);
        LoadEditor();
        _changed();
    }

    // ---- editor --------------------------------------------------------------------------------------

    private void LoadEditor()
    {
        if (_loading)
        {
            return;
        }

        var layer = Current;
        foreach (var c in _editorControls)
        {
            c.Enabled = layer is not null;
        }

        _remove.Enabled = _duplicate.Enabled = layer is not null;
        _up.Enabled = layer is not null && _list.SelectedIndex > 0;
        _down.Enabled = layer is not null && _list.SelectedIndex < _state.Layers.Count - 1;
        if (layer is null)
        {
            _locked.Text = "Pulsa «Nueva» para crear una capa.";
            UpdateVisibility(null);
            return;
        }

        _loading = true;
        var s = layer.Settings;
        _enabled.Checked = layer.Enabled;
        _effect.SelectedIndex = EffectIndex(s);
        for (var i = 0; i < _state.Order.Count; i++)
        {
            _zones.SetItemChecked(i, layer.Zones.Contains("*") || layer.Zones.Contains(_state.Order[i], StringComparer.OrdinalIgnoreCase));
        }

        _blend.SelectedIndex = Math.Max(0, Array.IndexOf(LayerEntry.BlendIds, layer.Blend));
        _opacity.Value = layer.Opacity;
        _sync.SelectedIndex = (int)s.MotionSync;
        _width.Value = Math.Clamp(s.Width, _width.Minimum, _width.Maximum);
        _mirror.Checked = s.Mirror;
        _speed.Value = Math.Clamp(s.PeriodSeconds, _speed.Minimum, _speed.Maximum);
        _colorCount.Value = Math.Clamp(s.ColorCount, 1, 3);
        _loading = false;
        UpdateVisibility(layer);
    }

    private void UpdateVisibility(LayerEntry? layer)
    {
        var s = layer?.Settings;
        var editable = layer is not null && layer.EffectEditable;
        var motion = editable && s!.Mode == LightingMode.Motion;
        var hasWidth = motion && s!.Kind is MotionKind.Wave or MotionKind.Scanner or MotionKind.Comet;
        var animated = editable && s!.Mode != LightingMode.Static;
        var usesColors = editable && s!.Mode != LightingMode.Rainbow;

        _effect.Enabled = layer is not null && layer.EffectEditable;
        _locked.Visible = layer is not null && !layer.EffectEditable;
        _locked.Text = "Este efecto viene de lighting.json y no se edita aquí: se conserva tal cual. Puedes cambiar elementos, mezcla y opacidad.";
        _syncTitle.Visible = _sync.Visible = motion;
        _widthTitle.Visible = _width.Parent!.Visible = hasWidth;
        _mirror.Visible = motion && s!.Kind is MotionKind.Wave or MotionKind.Scanner or MotionKind.Comet;
        _speedTitle.Visible = _speed.Parent!.Visible = animated;
        _colorsTitle.Visible = _swatches[0].Parent!.Visible = usesColors;
        _countLabel.Visible = _colorCount.Visible = usesColors && s!.Mode != LightingMode.Static;

        var count = s is null ? 0 : s.Mode == LightingMode.Static ? 1 : (int)_colorCount.Value;
        for (var i = 0; i < _swatches.Length; i++)
        {
            _swatches[i].Visible = usesColors && i < count;
            if (s is not null)
            {
                _swatches[i].BackColor = s.Colors[i];
            }
        }

        _opacityLabel.Text = $"{_opacity.Value} %";
        _widthLabel.Text = $"{_width.Value} % del recorrido";
        _speedLabel.Text = $"Ciclo de {_speed.Value} s";
        _hint.Text = layer is null ? string.Empty
            : s!.Mode == LightingMode.Motion && s.Kind == MotionKind.Fire ? "Con 1 color se usan las llamas clásicas; con 2 o 3, tu paleta (de apagado a brillante)."
            : "Con «Suma» o «Pantalla» el negro no tapa nada: es lo mejor para brillos sobre un fondo. Con «Normal» y opacidad 100 % la capa tapa lo de abajo.";
    }

    private void Edit(bool effect)
    {
        if (_loading || Current is not { } layer)
        {
            return;
        }

        var s = layer.Settings;
        layer.Enabled = _enabled.Checked;
        layer.Blend = LayerEntry.BlendIds[Math.Max(0, _blend.SelectedIndex)];
        layer.Opacity = _opacity.Value;

        if (effect && layer.EffectEditable)
        {
            if (_effect.SelectedIndex >= 0 && _effect.SelectedIndex != EffectIndex(s))
            {
                SetEffect(s, _effect.SelectedIndex);
                _loading = true; // a new effect may need other defaults for the controls below
                _colorCount.Minimum = s.Mode == LightingMode.Colors ? 2 : 1;
                _colorCount.Value = Math.Clamp(s.ColorCount, (int)_colorCount.Minimum, 3);
                _loading = false;
            }

            s.MotionSync = (MotionSync)Math.Max(0, _sync.SelectedIndex);
            s.Width = _width.Value;
            s.Mirror = _mirror.Checked;
            s.PeriodSeconds = _speed.Value;
            s.ColorCount = Math.Max(s.Mode == LightingMode.Colors ? 2 : 1, (int)_colorCount.Value);
            layer.EffectDirty = true;
        }

        UpdateVisibility(layer);
        Changed();
    }

    private void SetAllZones(bool on)
    {
        if (Current is not { } layer)
        {
            return;
        }

        _loading = true;
        for (var i = 0; i < _zones.Items.Count; i++)
        {
            _zones.SetItemChecked(i, on);
        }

        _loading = false;
        layer.Zones.Clear();
        if (on)
        {
            layer.Zones.AddRange(_state.Order);
        }

        Changed();
    }

    private void PickColor(int index)
    {
        if (Current is not { } layer)
        {
            return;
        }

        using var dialog = new ColorDialog { Color = layer.Settings.Colors[index], FullOpen = true, AnyColor = true };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            layer.Settings.Colors[index] = dialog.Color;
            layer.EffectDirty = true;
            UpdateVisibility(layer);
            Changed();
        }
    }
}
