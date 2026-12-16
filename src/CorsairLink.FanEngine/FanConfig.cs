using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CorsairLink.FanEngine;

/// <summary>
/// Fan configuration (fans.json): curves and the controls (fan/pump channels) they drive.
/// Imported once from a Fan Control configuration so the tuned curves are kept.
/// </summary>
public sealed class FanConfig
{
    public int Version { get; set; } = 1;
    public string? ImportedFrom { get; set; }
    public List<CurveConfig> Curves { get; set; } = new();
    public List<ControlConfig> Controls { get; set; } = new();

    /// <summary>Watchdog thresholds and switch.</summary>
    public GuardianConfig Guardian { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static FanConfig Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>
    /// Sensor ids read by the curves (through mixes too) of the enabled controls that match <paramref name="control"/>.
    /// Used to know which sensors must be read every second (those that drive the radiator fans and the pump).
    /// </summary>
    public HashSet<string> SensorsUsedBy(Func<ControlConfig, bool> control)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Walk(string? name)
        {
            var curve = name is null ? null : Curves.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (curve is null || !visited.Add(curve.Name))
            {
                return;
            }

            if (curve.Type == CurveType.Graph && curve.Source is not null)
            {
                result.Add(curve.Source);
            }

            foreach (var child in curve.Curves)
            {
                Walk(child);
            }
        }

        foreach (var c in Controls.Where(c => c.Enabled && control(c)))
        {
            Walk(c.Curve);
        }

        return result;
    }

    /// <summary>
    /// Curves for a new installation, driven by the automatic sensors ("auto:cpu", "auto:gpu", "auto:liquid"), and no
    /// controls: each fan the app finds is offered in the interface and starts on the first curve.
    /// </summary>
    public static FanConfig CreateDefault()
    {
        static CurveConfig Graph(string name, string source, params double[][] points) => new()
        {
            Name = name,
            Type = CurveType.Graph,
            Source = source,
            Points = points.ToList(),
        };

        return new FanConfig
        {
            Curves =
            {
                new CurveConfig { Name = "CPU y GPU", Type = CurveType.Mix, Mix = MixFunction.Max, Curves = { "CPU", "GPU" } },
                Graph("CPU", "auto:cpu", [30, 25], [50, 35], [65, 60], [75, 85], [85, 100]),
                Graph("GPU", "auto:gpu", [30, 25], [50, 35], [65, 60], [72, 85], [80, 100]),
                Graph("Líquido", "auto:liquid", [28, 30], [33, 45], [37, 70], [41, 100]),
            },
        };
    }

    public static FanConfig Parse(string json) =>
        JsonSerializer.Deserialize<FanConfig>(json, JsonOptions) ?? throw new InvalidDataException("Empty fan configuration.");

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>Deep copy (to edit without touching the configuration in use).</summary>
    public FanConfig Clone() => Parse(ToJson());

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson());
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Checks references: every control's curve and every mix's children must exist, no cycles.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        var names = Curves.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var curve in Curves)
        {
            if (string.IsNullOrWhiteSpace(curve.Name))
            {
                errors.Add("A curve has no name.");
            }

            if (curve.Points.Any(p => p.Length != 2 || p[1] < 0 || p[1] > 100 || p[0] < -20 || p[0] > 150))
            {
                errors.Add($"Curve '{curve.Name}' has a point out of range (0-100 %).");
            }

            switch (curve.Type)
            {
                case CurveType.Graph when curve.Points.Count == 0:
                    errors.Add($"Curve '{curve.Name}' has no points.");
                    break;
                case CurveType.Graph when string.IsNullOrWhiteSpace(curve.Source):
                    errors.Add($"Curve '{curve.Name}' has no temperature source.");
                    break;
                case CurveType.Mix:
                    errors.AddRange(curve.Curves.Where(n => !names.Contains(n)).Select(n => $"Mix '{curve.Name}' references unknown curve '{n}'."));
                    break;
            }
        }

        foreach (var control in Controls.Where(c => c.Curve is not null && !names.Contains(c.Curve)))
        {
            errors.Add($"Control '{control.Name}' references unknown curve '{control.Curve}'.");
        }

        foreach (var control in Controls.Where(c => c.MinPercent > c.MaxPercent))
        {
            errors.Add($"Control '{control.Name}': minimum above maximum.");
        }

        if (Curves.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            errors.Add($"Two curves are named '{duplicate.Key}'.");
        }

        foreach (var mix in Curves.Where(c => c.Type == CurveType.Mix && ReachesItself(c.Name, c.Name, 0)))
        {
            errors.Add($"Mix '{mix.Name}' includes itself.");
        }

        return errors;
    }

    private bool ReachesItself(string start, string current, int depth)
    {
        if (depth > 16)
        {
            return true;
        }

        var curve = Curves.FirstOrDefault(c => string.Equals(c.Name, current, StringComparison.OrdinalIgnoreCase));
        return curve is { Type: CurveType.Mix } && curve.Curves.Any(child =>
            string.Equals(child, start, StringComparison.OrdinalIgnoreCase) || ReachesItself(start, child, depth + 1));
    }
}

public enum CurveType
{
    Graph,
    Mix,
    Flat,
}

public enum MixFunction
{
    Max,
    Min,
    Average,
}

public sealed class CurveConfig
{
    public string Name { get; set; } = string.Empty;
    public CurveType Type { get; set; }

    /// <summary>Graph: temperature sensor id (LibreHardwareMonitor identifier, or "corsair/link/temperature/14").</summary>
    public string? Source { get; set; }

    /// <summary>Graph: [temperature °C, percent] points, sorted by temperature.</summary>
    public List<double[]> Points { get; set; } = new();

    public HysteresisConfig Hysteresis { get; set; } = new();

    /// <summary>Mix: child curve names.</summary>
    public List<string> Curves { get; set; } = new();

    public MixFunction Mix { get; set; } = MixFunction.Max;

    /// <summary>Flat: fixed percent.</summary>
    public double? Value { get; set; }
}

public sealed class HysteresisConfig
{
    public double Up { get; set; } = 1;
    public double Down { get; set; } = 1;
    public double ResponseUpSeconds { get; set; } = 1;
    public double ResponseDownSeconds { get; set; } = 1;
    public bool IgnoreAtLimits { get; set; } = true;
}

public enum DeviceKind
{
    /// <summary>Commander CORE (0x0C1C).</summary>
    Core,

    /// <summary>iCUE LINK System Hub (0x0C3F).</summary>
    Link,

    /// <summary>NVIDIA graphics card fans (through LibreHardwareMonitor / NVAPI); channel = fan index.</summary>
    Gpu,
}

public sealed class ControlConfig
{
    public string Name { get; set; } = string.Empty;
    public DeviceKind Device { get; set; }
    public int Channel { get; set; }
    public string? Curve { get; set; }
    public bool Enabled { get; set; } = true;
    public bool IsPump { get; set; }
    public double MinPercent { get; set; }
    public double MaxPercent { get; set; } = 100;
    public double Offset { get; set; }

    /// <summary>Max change per second when speeding up / slowing down (percent points).</summary>
    public double StepUp { get; set; } = 8;
    public double StepDown { get; set; } = 8;

    /// <summary>Percent applied for one tick when starting from 0 (spin-up).</summary>
    public double Start { get; set; }

    /// <summary>Below this the fan is stopped (0 %).</summary>
    public double Stop { get; set; }

    /// <summary>Manual percent; overrides the curve when set.</summary>
    public double? Manual { get; set; }
}

/// <summary>
/// Imports a Fan Control configuration file (the JSON Fan Control saves) into a <see cref="FanConfig"/>.
/// Only the Corsair (CorsairLink plugin) controls are imported; other controls (GPU, motherboard) are left to their owners.
/// </summary>
public static class FanControlImporter
{
    private const string PLUGIN_PREFIX = "CorsairLink/";

    public static FanConfig Import(string fanControlConfigPath, out List<string> notes)
    {
        notes = new List<string>();
        using var doc = JsonDocument.Parse(File.ReadAllText(fanControlConfigPath), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var fc = doc.RootElement.GetProperty("FanControl");
        var config = new FanConfig { ImportedFrom = fanControlConfigPath };

        foreach (var c in fc.GetProperty("Controls").EnumerateArray())
        {
            var id = c.GetProperty("Identifier").GetString() ?? string.Empty;
            if (!TryParseCorsairChannel(id, "SpeedController", out var device, out var channel) && !TryParseGpuControl(id, out device, out channel))
            {
                continue;
            }

            var enabled = c.TryGetProperty("Enable", out var en) && en.ValueKind == JsonValueKind.True;
            var curve = c.TryGetProperty("SelectedFanCurve", out var sc) && sc.ValueKind == JsonValueKind.Object ? sc.GetProperty("Name").GetString() : null;
            if (!enabled || curve is null)
            {
                notes.Add($"Skipped disabled control '{c.GetProperty("NickName").GetString()}'.");
                continue;
            }

            var name = c.GetProperty("NickName").GetString() ?? $"{device} {channel}";
            config.Controls.Add(new ControlConfig
            {
                Name = name,
                Device = device,
                Channel = channel,
                Curve = curve,
                // LINK channel 14 here is the Titan pump; the plugin also enforces a pump minimum
                IsPump = name.Contains("bomba", StringComparison.OrdinalIgnoreCase) || name.Contains("pump", StringComparison.OrdinalIgnoreCase),
                MinPercent = Num(c, "MinimumPercent", 0),
                MaxPercent = Num(c, "MaximumPercent", 100),
                Offset = Num(c, "SelectedOffset", 0),
                StepUp = Num(c, "SelectedCommandStepUp", 8),
                StepDown = Num(c, "SelectedCommandStepDown", 8),
                Start = Num(c, "SelectedStart", 0),
                Stop = Num(c, "SelectedStop", 0),
                Manual = c.TryGetProperty("ManualControl", out var mc) && mc.ValueKind == JsonValueKind.True ? Num(c, "ManualControlValue", 100) : null,
            });
        }

        // only the curves the imported controls use (directly or through mixes)
        var allCurves = fc.GetProperty("FanCurves").EnumerateArray().ToDictionary(e => e.GetProperty("Name").GetString()!, e => e, StringComparer.OrdinalIgnoreCase);
        var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Need(string name)
        {
            if (!needed.Add(name) || !allCurves.TryGetValue(name, out var e))
            {
                return;
            }

            if (e.TryGetProperty("SelectedFanCurves", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in children.EnumerateArray())
                {
                    Need(child.GetProperty("Name").GetString()!);
                }
            }
        }

        foreach (var control in config.Controls)
        {
            Need(control.Curve!);
        }

        foreach (var name in needed.Where(allCurves.ContainsKey))
        {
            var e = allCurves[name];
            if (e.TryGetProperty("SelectedFanCurves", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                var mix = e.TryGetProperty("SelectedMixFunction", out var mf) && mf.ValueKind == JsonValueKind.Number ? mf.GetInt32() : 0;
                config.Curves.Add(new CurveConfig
                {
                    Name = name,
                    Type = CurveType.Mix,
                    Curves = children.EnumerateArray().Select(x => x.GetProperty("Name").GetString()!).ToList(),
                    Mix = mix switch { 1 => MixFunction.Min, 2 => MixFunction.Average, _ => MixFunction.Max },
                });
                if (mix > 2)
                {
                    notes.Add($"Mix '{name}': unsupported mix function {mix}, using max.");
                }

                continue;
            }

            if (e.TryGetProperty("Points", out var points) && points.ValueKind == JsonValueKind.Array)
            {
                var source = e.TryGetProperty("SelectedTempSource", out var src) && src.ValueKind == JsonValueKind.Object ? src.GetProperty("Identifier").GetString() : null;
                var mapped = MapSensorId(source);
                if (mapped is null)
                {
                    notes.Add($"Curve '{name}': unknown temperature source '{source}'.");
                }

                var h = e.TryGetProperty("HysteresisConfig", out var hc) && hc.ValueKind == JsonValueKind.Object ? hc : default;
                config.Curves.Add(new CurveConfig
                {
                    Name = name,
                    Type = CurveType.Graph,
                    Source = mapped ?? source,
                    Points = points.EnumerateArray().Select(p => ParsePoint(p.GetString()!)).OrderBy(p => p[0]).ToList(),
                    Hysteresis = h.ValueKind == JsonValueKind.Object
                        ? new HysteresisConfig
                        {
                            Up = Num(h, "HysteresisValueUp", 1),
                            Down = Num(h, "HysteresisValueDown", 1),
                            ResponseUpSeconds = Num(h, "ResponseTimeUp", 1),
                            ResponseDownSeconds = Num(h, "ResponseTimeDown", 1),
                            IgnoreAtLimits = !h.TryGetProperty("IgnoreHysteresisAtLimits", out var ia) || ia.ValueKind != JsonValueKind.False,
                        }
                        : new HysteresisConfig(),
                });
                continue;
            }

            notes.Add($"Curve '{name}': type not supported, skipped.");
        }

        return config;
    }

    /// <summary>
    /// Fan Control ids → our sensor ids. LibreHardwareMonitor ids ("/intelcpu/0/temperature/18") are the same;
    /// Fan Control's NVIDIA wrapper maps to LibreHardwareMonitor's GPU core; CorsairLink plugin sensors to "corsair/...".
    /// </summary>
    public static string? MapSensorId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        if (id!.StartsWith("/", StringComparison.Ordinal))
        {
            return id;
        }

        if (id.StartsWith("NVApiWrapper/", StringComparison.Ordinal) && id.EndsWith("/sensor/0", StringComparison.Ordinal))
        {
            return "/gpu-nvidia/0/temperature/0";
        }

        if (TryParseCorsairChannel(id, "TemperatureSensor", out var device, out var channel))
        {
            return $"corsair/{device.ToString().ToLowerInvariant()}/temperature/{channel}";
        }

        return null;
    }

    /// <summary>"NVApiWrapper/0-AD102-A/control/1" → (Gpu, 1): Fan Control's NVIDIA fan controls.</summary>
    public static bool TryParseGpuControl(string id, out DeviceKind device, out int channel)
    {
        device = DeviceKind.Gpu;
        channel = -1;
        const string marker = "/control/";
        var i = id.LastIndexOf(marker, StringComparison.Ordinal);
        return id.StartsWith("NVApiWrapper/", StringComparison.Ordinal) && i > 0
            && int.TryParse(id.Substring(i + marker.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out channel);
    }

    /// <summary>
    /// Adds the GPU fan controls (and the curves they use) of a Fan Control configuration to an existing
    /// fans.json that has none (configs imported before GPU support). Returns how many controls were added.
    /// </summary>
    public static int MergeGpuControls(FanConfig target, string fanControlConfigPath)
    {
        if (target.Controls.Any(c => c.Device == DeviceKind.Gpu))
        {
            return 0;
        }

        var source = Import(fanControlConfigPath, out _);
        var gpu = source.Controls.Where(c => c.Device == DeviceKind.Gpu).ToList();
        if (gpu.Count == 0)
        {
            return 0;
        }

        var names = target.Curves.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Need(string? name)
        {
            if (name is null || !needed.Add(name))
            {
                return;
            }

            foreach (var child in source.Curves.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))?.Curves ?? new List<string>())
            {
                Need(child);
            }
        }

        foreach (var control in gpu)
        {
            Need(control.Curve);
        }

        target.Curves.AddRange(source.Curves.Where(c => needed.Contains(c.Name) && !names.Contains(c.Name)));
        target.Controls.AddRange(gpu);
        return gpu.Count;
    }

    /// <summary>"CorsairLink/CorsairLink/\\?\hid#vid_1b1c&amp;pid_0c3f...}/SpeedController/14" → (Link, 14).</summary>
    public static bool TryParseCorsairChannel(string id, string kind, out DeviceKind device, out int channel)
    {
        device = default;
        channel = -1;
        if (!id.StartsWith(PLUGIN_PREFIX, StringComparison.Ordinal))
        {
            return false;
        }

        var marker = $"/{kind}/";
        var i = id.LastIndexOf(marker, StringComparison.Ordinal);
        if (i < 0 || !int.TryParse(id.Substring(i + marker.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out channel))
        {
            return false;
        }

        var path = id.ToLowerInvariant();
        if (path.Contains("pid_0c1c"))
        {
            device = DeviceKind.Core;
            return true;
        }

        if (path.Contains("pid_0c3f"))
        {
            device = DeviceKind.Link;
            return true;
        }

        return false;
    }

    /// <summary>Fan Control point "51,30" (temperature,percent); temperatures may use '.' decimals.</summary>
    private static double[] ParsePoint(string s)
    {
        var i = s.LastIndexOf(',');
        return new[]
        {
            double.Parse(s.Substring(0, i), NumberStyles.Float, CultureInfo.InvariantCulture),
            double.Parse(s.Substring(i + 1), NumberStyles.Float, CultureInfo.InvariantCulture),
        };
    }

    private static double Num(JsonElement e, string name, double fallback) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
}
