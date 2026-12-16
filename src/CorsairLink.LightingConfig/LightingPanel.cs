namespace CorsairLink.LightingUi;

/// <summary>
/// Lighting per element: pick one or more elements on the left, set their effect on the right.
/// Every change is saved (debounced) and the controller/plugin applies it live.
/// Hosted by the standalone lighting window and by the controller's main window.
/// </summary>
public sealed class LightingPanel : UserControl
{
    private readonly LightingState _state;
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 300 };
    private readonly System.Windows.Forms.Timer _identifyTimer = new() { Interval = 3000 };
    private bool _loading = true;

    // elements
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.MultiExtended, Width = 390, Height = 330, IntegralHeight = false };
    private readonly Button _selectAll = new() { Text = "Todos", AutoSize = true };
    private readonly Button _identify = new() { Text = "Identificar", AutoSize = true };
    private readonly Button _rename = new() { Text = "Renombrar", AutoSize = true };
    private readonly Button _up = new() { Text = "Subir", AutoSize = true };
    private readonly Button _down = new() { Text = "Bajar", AutoSize = true };

    // effect editor (applies to the selected elements)
    private readonly Label _editorTitle = new() { AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), MaximumSize = new Size(380, 0) };
    private readonly RadioButton _rainbow = new() { Text = "Arcoíris", AutoSize = true };
    private readonly RadioButton _colors = new() { Text = "Colores (hasta 3)", AutoSize = true };
    private readonly RadioButton _static = new() { Text = "Color fijo", AutoSize = true };
    private readonly RadioButton _off = new() { Text = "Apagado", AutoSize = true };
    private readonly RadioButton _fanControl = new() { Text = "Controlado por FanControl (curva)", AutoSize = true };
    private readonly Label _fanControlHint = new() { AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = SystemColors.GrayText };
    private readonly RadioButton _temperature = new() { Text = "Según temperatura", AutoSize = true };
    private readonly RadioButton _motion = new() { Text = "Animaciones", AutoSize = true };
    private readonly Label _motionKindLabel = new() { Text = "Animación:", AutoSize = true };
    private readonly ComboBox _motionKind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly Label _motionSyncLabel = new() { Text = "Reparto:", AutoSize = true };
    private readonly ComboBox _motionSync = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly Label _widthTitle = new() { Text = "Longitud:", AutoSize = true };
    private readonly TrackBar _width = new() { Minimum = 5, Maximum = 100, TickFrequency = 10, Width = 330 };
    private readonly Label _widthLabel = new() { AutoSize = true };
    private readonly CheckBox _mirror = new() { Text = "Espejo: desde el centro hacia fuera", AutoSize = true };
    private readonly Label _sensorLabel = new() { Text = "Sensor:", AutoSize = true };
    private readonly ComboBox _sensor = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly Label _rangeLabel = new() { Text = "Rango:", AutoSize = true };
    private readonly NumericUpDown _minTemp = new() { Minimum = 0, Maximum = 120, DecimalPlaces = 1, Increment = 0.5m, Width = 70 };
    private readonly NumericUpDown _maxTemp = new() { Minimum = 0, Maximum = 120, DecimalPlaces = 1, Increment = 0.5m, Width = 70 };
    private readonly List<(string Id, string Name)> _sensors = LightingFile.ReadSensors();
    private readonly Label _colorsLabel = new() { Text = "Colores:", AutoSize = true };
    private readonly Label _countLabel = new() { Text = "Cuántos:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
    private readonly NumericUpDown _colorCount = new() { Minimum = 1, Maximum = 3, Width = 50 };
    private readonly Button[] _swatches = { NewSwatch(), NewSwatch(), NewSwatch() };
    private readonly Label _animationLabel = new() { Text = "Animación:", AutoSize = true };
    private readonly ComboBox _animation = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly CheckBox _across = new() { Text = "Onda continua entre elementos", AutoSize = true };
    private readonly Label _speedLabelTitle = new() { Text = "Velocidad:", AutoSize = true };
    private readonly TrackBar _speed = new() { Minimum = 2, Maximum = 30, TickFrequency = 2, Width = 330 };
    private readonly Label _speedLabel = new() { AutoSize = true };

    // global
    private readonly CheckBox _enabled = new() { Text = "Luces encendidas", AutoSize = true };
    private readonly TrackBar _brightness = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 250 };
    private readonly Label _brightnessLabel = new() { AutoSize = true };
    private readonly Button _layers = new() { Text = "Capas…", AutoSize = true, Margin = new Padding(24, 0, 0, 0) };
    private readonly Label _status = new() { AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(680, 0) };

    public LightingPanel()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);
        Font = new Font("Segoe UI", 10f);

        var zones = LightingFile.ReadZones();
        _state = LightingFile.Load(zones);

        _animation.Items.AddRange(new object[]
        {
            "Onda: los colores recorren los elementos",
            "Fundido: todos cambian de color a la vez",
            "Quieto: degradado fijo",
        });

        _motionKind.Items.AddRange(new object[]
        {
            "Ola: un pulso suave que recorre",
            "Escáner: va y viene",
            "Cometa: cabeza brillante con cola",
            "Destellos: puntos que centellean",
            "Fuego: llamas que parpadean",
        });
        _motionSync.Items.AddRange(new object[]
        {
            "Juntos: todos los elementos a la vez",
            "Continuo: una sola animación entre elementos",
            "Escalonado: uno detrás de otro",
        });

        // left: elements
        var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 18, 0) };
        left.Controls.Add(new Label { Text = "Elementos", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) });
        left.Controls.Add(new Label { Text = "Ctrl/Mayús para elegir varios", AutoSize = true, ForeColor = SystemColors.GrayText });
        left.Controls.Add(_list);
        left.Controls.Add(Flow(_selectAll, _identify, _rename));
        left.Controls.Add(Flow(new Label { Text = "Orden de la onda:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) }, _up, _down));

        // right: editor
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

        editor.Controls.Add(_editorTitle, 0, 0);
        editor.SetColumnSpan(_editorTitle, 2);
        editor.RowCount = 1;
        Row(new Label { Text = "Efecto:", AutoSize = true }, Stack(Flow(_rainbow, _colors), Flow(_static, _off), Flow(_temperature, _fanControl), Flow(_motion)));
        Row(_motionKindLabel, _motionKind);
        Row(_motionSyncLabel, _motionSync);
        Row(_sensorLabel, _sensor);
        Row(_rangeLabel, Flow(_minTemp, new Label { Text = "°C  →", AutoSize = true, Margin = new Padding(4, 6, 4, 0) }, _maxTemp, new Label { Text = "°C", AutoSize = true, Margin = new Padding(4, 6, 0, 0) }));
        Row(_colorsLabel, Flow(_countLabel, _colorCount, _swatches[0], _swatches[1], _swatches[2]));
        Row(_animationLabel, _animation);
        Row(null, _across);
        Row(_widthTitle, Stack(_width, _widthLabel));
        Row(null, _mirror);
        Row(_speedLabelTitle, Stack(_speed, _speedLabel));
        Row(null, _fanControlHint);

        var top = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        top.Controls.Add(left);
        top.Controls.Add(editor);

        var bottom = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
        bottom.Controls.Add(_enabled);
        bottom.Controls.Add(new Label { Text = "Brillo general:", AutoSize = true, Margin = new Padding(24, 4, 4, 0) });
        bottom.Controls.Add(_brightness);
        bottom.Controls.Add(_brightnessLabel);
        bottom.Controls.Add(_layers);

        var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        root.Controls.Add(top);
        root.Controls.Add(bottom);
        root.Controls.Add(_status);
        Controls.Add(root);

        // events
        for (var i = 0; i < _swatches.Length; i++)
        {
            var index = i;
            _swatches[i].Click += (_, _) => PickColor(index);
        }

        _layers.Click += (_, _) => OpenLayers();
        _list.SelectedIndexChanged += (_, _) => LoadEditor();
        _selectAll.Click += (_, _) => SelectAll();
        _identify.Click += (_, _) => Identify();
        _rename.Click += (_, _) => Rename();
        _list.DoubleClick += (_, _) => Rename();
        _up.Click += (_, _) => MoveSelected(-1);
        _down.Click += (_, _) => MoveSelected(1);

        foreach (var radio in new[] { _rainbow, _colors, _static, _off, _fanControl, _temperature, _motion })
        {
            radio.CheckedChanged += (_, _) => { if (((RadioButton)radio).Checked) EditorChanged(); };
        }

        _colorCount.ValueChanged += (_, _) => EditorChanged();
        _sensor.SelectedIndexChanged += (_, _) => EditorChanged();
        _minTemp.ValueChanged += (_, _) => EditorChanged();
        _maxTemp.ValueChanged += (_, _) => EditorChanged();
        foreach (var (id, name) in _sensors)
        {
            _sensor.Items.Add(name);
        }
        _animation.SelectedIndexChanged += (_, _) => EditorChanged();
        _across.CheckedChanged += (_, _) => EditorChanged();
        _motionKind.SelectedIndexChanged += (_, _) => EditorChanged();
        _motionSync.SelectedIndexChanged += (_, _) => EditorChanged();
        _width.ValueChanged += (_, _) => EditorChanged();
        _mirror.CheckedChanged += (_, _) => EditorChanged();
        _speed.ValueChanged += (_, _) => EditorChanged();
        _enabled.CheckedChanged += (_, _) => GlobalChanged();
        _brightness.ValueChanged += (_, _) => GlobalChanged();
        _saveTimer.Tick += (_, _) => Save();
        _identifyTimer.Tick += (_, _) => EndIdentify();

        _enabled.Checked = _state.Enabled;
        _brightness.Value = _state.Brightness;
        _brightnessLabel.Text = $"{_state.Brightness} %";
        FillList();
        if (_list.Items.Count > 0)
        {
            _list.SelectedIndex = 0;
        }

        _loading = false;
        LoadEditor();

        _status.Text = _state.Order.Count > 0
            ? $"Los cambios se guardan solos ({LightingFile.ConfigPath}) y FanControl los aplica en ~1 s."
            : "El plugin aún no ha publicado sus elementos: abre FanControl con el plugin actualizado y vuelve a abrir esta ventana.";
    }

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

    private List<string> SelectedIds => _list.SelectedIndices.Cast<int>().Select(i => _state.Order[i]).ToList();

    private void FillList(IReadOnlyCollection<string>? select = null)
    {
        var previous = _loading;
        _loading = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var id in _state.Order)
        {
            _list.Items.Add($"{_state.DisplayName(id)}  ·  {Describe(_state.Elements[id])}");
        }

        if (select is not null)
        {
            for (var i = 0; i < _state.Order.Count; i++)
            {
                _list.SetSelected(i, select.Contains(_state.Order[i]));
            }
        }

        _list.EndUpdate();
        _loading = previous;
    }

    private static string Describe(ElementSettings s) => s.Mode switch
    {
        LightingMode.Rainbow => "arcoíris",
        LightingMode.Colors => s.Animation switch
        {
            ColorsAnimation.Fade => $"fundido {s.ColorCount} colores",
            ColorsAnimation.Still => $"degradado {s.ColorCount} colores",
            _ => $"onda {s.ColorCount} colores",
        },
        LightingMode.Off => "apagado",
        LightingMode.Motion => s.Kind switch
        {
            MotionKind.Scanner => "escáner",
            MotionKind.Comet => "cometa",
            MotionKind.Sparkle => "destellos",
            MotionKind.Fire => "fuego",
            _ => "ola",
        },
        LightingMode.FanControl => $"FanControl {s.ColorCount} colores",
        LightingMode.Temperature => $"temperatura {s.MinTemperature:0.#}-{s.MaxTemperature:0.#} °C",
        _ => $"fijo {LightingFile.Hex(s.Colors[0])}",
    };

    private void LoadEditor()
    {
        if (_loading)
        {
            return;
        }

        var ids = SelectedIds;
        var enabled = ids.Count > 0;
        foreach (Control c in new Control[] { _rainbow, _colors, _static, _off, _fanControl, _temperature, _motion, _motionKind, _motionSync, _width, _mirror, _sensor, _minTemp, _maxTemp, _colorCount, _animation, _across, _speed, _swatches[0], _swatches[1], _swatches[2] })
        {
            c.Enabled = enabled;
        }

        if (!enabled)
        {
            _editorTitle.Text = "Elige uno o varios elementos";
            return;
        }

        _editorTitle.Text = ids.Count == 1 ? _state.DisplayName(ids[0]) : $"{ids.Count} elementos seleccionados";

        var s = _state.Elements[ids[0]];
        _loading = true;
        _rainbow.Checked = s.Mode == LightingMode.Rainbow;
        _colors.Checked = s.Mode == LightingMode.Colors;
        _static.Checked = s.Mode == LightingMode.Static;
        _off.Checked = s.Mode == LightingMode.Off;
        _fanControl.Checked = s.Mode == LightingMode.FanControl;
        _temperature.Checked = s.Mode == LightingMode.Temperature;
        _motion.Checked = s.Mode == LightingMode.Motion;
        _motionKind.SelectedIndex = (int)s.Kind;
        _motionSync.SelectedIndex = (int)s.MotionSync;
        _width.Value = Math.Clamp(s.Width, _width.Minimum, _width.Maximum);
        _mirror.Checked = s.Mirror;
        _sensor.SelectedIndex = _sensors.FindIndex(x => string.Equals(x.Id, s.TemperatureSource, StringComparison.OrdinalIgnoreCase));
        _minTemp.Value = (decimal)Math.Clamp(s.MinTemperature, 0, 120);
        _maxTemp.Value = (decimal)Math.Clamp(s.MaxTemperature, 0, 120);
        _colorCount.Value = Math.Clamp(s.ColorCount, 1, 3);
        _animation.SelectedIndex = (int)s.Animation;
        _across.Checked = s.Across;
        _speed.Value = Math.Clamp(s.PeriodSeconds, _speed.Minimum, _speed.Maximum);
        _loading = false;
        UpdateEditorUi(s);
    }

    /// <summary>The editor's values, built on top of the first selected element (keeps its unused colors).</summary>
    private ElementSettings ReadEditor()
    {
        var s = _state.Elements[SelectedIds[0]].Clone();
        s.Mode = _rainbow.Checked ? LightingMode.Rainbow : _colors.Checked ? LightingMode.Colors : _off.Checked ? LightingMode.Off
            : _fanControl.Checked ? LightingMode.FanControl : _temperature.Checked ? LightingMode.Temperature
            : _motion.Checked ? LightingMode.Motion : LightingMode.Static;
        var twoColorsAtLeast = s.Mode is LightingMode.FanControl or LightingMode.Temperature;
        s.ColorCount = twoColorsAtLeast ? Math.Max(2, (int)_colorCount.Value) : (int)_colorCount.Value;
        if (_sensor.SelectedIndex >= 0)
        {
            s.TemperatureSource = _sensors[_sensor.SelectedIndex].Id;
        }
        else if (s.Mode == LightingMode.Temperature && s.TemperatureSource is null && _sensors.Count > 0)
        {
            s.TemperatureSource = _sensors[0].Id;
        }

        s.MinTemperature = (double)_minTemp.Value;
        s.MaxTemperature = (double)_maxTemp.Value;
        s.Animation = (ColorsAnimation)Math.Max(0, _animation.SelectedIndex);
        s.Across = _across.Checked;
        s.Kind = (MotionKind)Math.Max(0, _motionKind.SelectedIndex);
        s.MotionSync = (MotionSync)Math.Max(0, _motionSync.SelectedIndex);
        s.Width = _width.Value;
        s.Mirror = _mirror.Checked;
        s.PeriodSeconds = _speed.Value;
        return s;
    }

    private void EditorChanged()
    {
        if (_loading || SelectedIds.Count == 0)
        {
            return;
        }

        ApplyToSelection(ReadEditor());
    }

    private void ApplyToSelection(ElementSettings settings)
    {
        var ids = SelectedIds;
        foreach (var id in ids)
        {
            var clone = settings.Clone();
            clone.GroupId = _state.Elements[id].GroupId; // editing never changes group membership
            _state.Elements[id] = clone;
        }

        UpdateEditorUi(settings);
        FillList(ids);
        ScheduleSave();
    }

    private void UpdateEditorUi(ElementSettings s)
    {
        var temperatureMode = s.Mode == LightingMode.Temperature;
        var fanControlMode = s.Mode == LightingMode.FanControl || temperatureMode;
        var motionMode = s.Mode == LightingMode.Motion;
        var colorsMode = s.Mode == LightingMode.Colors || fanControlMode || motionMode;
        _motionKindLabel.Visible = _motionKind.Visible = _motionSyncLabel.Visible = _motionSync.Visible = motionMode;
        var hasWidth = motionMode && s.Kind is MotionKind.Wave or MotionKind.Scanner or MotionKind.Comet;
        _widthTitle.Visible = _width.Parent!.Visible = hasWidth;
        _widthLabel.Text = $"{_width.Value} % del recorrido";
        _mirror.Visible = motionMode && s.Kind != MotionKind.Sparkle && s.Kind != MotionKind.Fire;
        _sensorLabel.Visible = _sensor.Visible = temperatureMode;
        _rangeLabel.Visible = _minTemp.Parent!.Visible = temperatureMode;
        var staticMode = s.Mode == LightingMode.Static;
        var wasLoading = _loading;
        _loading = true; // changing Minimum may clamp the value: not a user edit
        _colorCount.Minimum = fanControlMode ? 2 : 1;
        _loading = wasLoading;
        var count = staticMode ? 1 : (int)_colorCount.Value;

        _colorsLabel.Text = staticMode ? "Color:" : "Colores:";
        _colorsLabel.Visible = _swatches[0].Parent!.Visible = colorsMode || staticMode;
        _countLabel.Visible = _colorCount.Visible = colorsMode;
        for (var i = 0; i < _swatches.Length; i++)
        {
            _swatches[i].BackColor = s.Colors[i];
            _swatches[i].Visible = i < count;
        }

        _animationLabel.Visible = _animation.Visible = s.Mode == LightingMode.Colors;
        var moving = motionMode || s.Mode == LightingMode.Rainbow || (s.Mode == LightingMode.Colors && s.Animation != ColorsAnimation.Still);
        _across.Visible = s.Mode == LightingMode.Rainbow || (s.Mode == LightingMode.Colors && s.Animation != ColorsAnimation.Fade);
        _fanControlHint.Visible = fanControlMode;
        _fanControlHint.Text = temperatureMode
            ? (_sensors.Count == 0
                ? "Abre CorsairLink Controller una vez para que publique la lista de sensores."
                : "Temperatura mínima = primer color, máxima = último color; en medio se mezclan. Lo aplica CorsairLink Controller.")
            : "En FanControl aparecerá el control \"Luz: <nombre>\" (FanControl recarga el plugin un segundo). "
              + "Asígnale una curva, por ejemplo con la temperatura del líquido: 0 % = primer color, 100 % = último color.";
        _speedLabelTitle.Visible = _speed.Parent!.Visible = moving;
        _speedLabel.Text = motionMode ? $"Ciclo de {_speed.Value} s" : $"Una vuelta cada {_speed.Value} s";
        if (motionMode && s.Kind == MotionKind.Fire)
        {
            _fanControlHint.Visible = true;
            _fanControlHint.Text = "Con 1 color se usan las llamas clásicas; con 2 o 3 colores, tu propia paleta (de apagado a brillante).";
        }
    }

    private void PickColor(int index)
    {
        var ids = SelectedIds;
        if (ids.Count == 0)
        {
            return;
        }

        var current = ReadEditor();
        using var dialog = new ColorDialog { Color = current.Colors[index], FullOpen = true, AnyColor = true };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            current.Colors[index] = dialog.Color;
            ApplyToSelection(current);
        }
    }

    private void GlobalChanged()
    {
        if (_loading)
        {
            return;
        }

        _state.Enabled = _enabled.Checked;
        _state.Brightness = _brightness.Value;
        _brightnessLabel.Text = $"{_brightness.Value} %";
        ScheduleSave();
    }

    private void OpenLayers()
    {
        using var form = new LayersForm(_state, ScheduleSave);
        form.ShowDialog(this);
        ScheduleSave();
    }

    private void SelectAll()
    {
        _loading = true;
        for (var i = 0; i < _list.Items.Count; i++)
        {
            _list.SetSelected(i, true);
        }

        _loading = false;
        LoadEditor();
    }

    private void MoveSelected(int delta)
    {
        var ids = SelectedIds;
        if (ids.Count != 1)
        {
            return;
        }

        var i = _state.Order.IndexOf(ids[0]);
        var j = i + delta;
        if (j < 0 || j >= _state.Order.Count)
        {
            return;
        }

        (_state.Order[i], _state.Order[j]) = (_state.Order[j], _state.Order[i]);
        FillList(ids);
        ScheduleSave();
    }

    private void Rename()
    {
        var ids = SelectedIds;
        if (ids.Count != 1)
        {
            return;
        }

        var id = ids[0];
        var name = Prompt.Show(this, "Renombrar", $"Nombre para {LightingFile.DefaultName(id)}:", _state.DisplayName(id));
        if (name is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(name) || name == LightingFile.DefaultName(id))
        {
            _state.Names.Remove(id);
        }
        else
        {
            _state.Names[id] = name.Trim();
        }

        FillList(ids);
        LoadEditor();
        ScheduleSave();
    }

    private void Identify()
    {
        var ids = SelectedIds;
        if (ids.Count == 0)
        {
            return;
        }

        _saveTimer.Stop();
        try
        {
            LightingFile.SaveIdentify(ids, _state.Order);
            _status.ForeColor = SystemColors.GrayText;
            _status.Text = "Identificando: solo lo seleccionado se enciende en blanco durante 3 s…";
            _identify.Enabled = false;
            _identifyTimer.Start();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void EndIdentify()
    {
        _identifyTimer.Stop();
        _identify.Enabled = true;
        Save();
    }

    private void ScheduleSave()
    {
        if (_identifyTimer.Enabled)
        {
            return; // saved when identify ends
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Save()
    {
        _saveTimer.Stop();
        try
        {
            LightingFile.Save(_state);
            _status.ForeColor = SystemColors.GrayText;
            _status.Text = $"Guardado {DateTime.Now:HH:mm:ss}. FanControl lo aplica en ~1 s.";
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void ShowError(Exception ex)
    {
        _status.ForeColor = Color.Firebrick;
        _status.Text = ex is UnauthorizedAccessException
            ? $"Sin permiso para escribir {LightingFile.ConfigPath}. Abre FanControl una vez con el plugin actualizado (crea la carpeta con permisos)."
            : $"No se pudo guardar: {ex.Message}";
    }

    /// <summary>Restores the real settings after "identify" and saves a pending change (call when the host closes).</summary>
    public void Flush()
    {
        if (_identifyTimer.Enabled || _saveTimer.Enabled)
        {
            _identifyTimer.Stop();
            Save();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Flush();
            _saveTimer.Dispose();
            _identifyTimer.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>Minimal text input dialog.</summary>
internal static class Prompt
{
    public static string? Show(IWin32Window owner, string title, string text, string value)
    {
        using var form = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12),
            Font = new Font("Segoe UI", 10f),
        };
        var box = new TextBox { Text = value, Width = 320 };
        var ok = new Button { Text = "Aceptar", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, AutoSize = true };
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
        panel.Controls.Add(new Label { Text = text, AutoSize = true });
        panel.Controls.Add(box);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        panel.Controls.Add(buttons);
        form.Controls.Add(panel);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        return form.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}
