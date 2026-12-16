using System.Text.Json;
using System.Text.Json.Nodes;

namespace CorsairLink.LightingUi;

public enum LightingMode
{
    Rainbow,
    Colors,
    Static,
    Off,

    /// <summary>Color chosen by a Fan Control curve: 0 % first color, 100 % last color.</summary>
    FanControl,

    /// <summary>Color from a temperature (CorsairLink Controller): min temperature first color, max last color.</summary>
    Temperature,

    /// <summary>Moving patterns: wave, scanner, comet, sparkle, fire.</summary>
    Motion,
}

public enum MotionKind
{
    Wave,
    Scanner,
    Comet,
    Sparkle,
    Fire,
}

public enum MotionSync
{
    /// <summary>Every element runs the same pattern at the same time.</summary>
    Together,

    /// <summary>One continuous pattern across all the elements.</summary>
    Across,

    /// <summary>Same pattern on each element, each starting a bit after the previous one.</summary>
    Stagger,
}

public enum ColorsAnimation
{
    /// <summary>Colors travel across the elements (moving gradient).</summary>
    Wave,

    /// <summary>All LEDs change color at the same time.</summary>
    Fade,

    /// <summary>Gradient that does not move.</summary>
    Still,
}

/// <summary>Effect of one element (zone).</summary>
public sealed class ElementSettings
{
    public LightingMode Mode { get; set; } = LightingMode.Static;
    public const int MaxColors = 10;

    /// <summary>Up to 10 gradient stops; the first <see cref="ColorCount"/> are used.</summary>
    public Color[] Colors { get; } =
    {
        Color.FromArgb(255, 128, 0), Color.FromArgb(0, 64, 255), Color.FromArgb(0, 255, 64), Color.FromArgb(255, 0, 128), Color.FromArgb(255, 220, 0),
        Color.FromArgb(0, 220, 255), Color.FromArgb(160, 0, 255), Color.FromArgb(255, 60, 0), Color.FromArgb(0, 255, 180), Color.FromArgb(255, 255, 255),
    };

    public int ColorCount { get; set; } = 2; // 1..10

    /// <summary>
    /// Elements with the same group id share one effect and one continuous animation.
    /// Null: independent element (its own pattern, even if its settings equal another element's).
    /// </summary>
    public string? GroupId { get; set; }
    public ColorsAnimation Animation { get; set; } = ColorsAnimation.Wave;
    public bool Across { get; set; } = true;
    public int PeriodSeconds { get; set; } = 6;

    /// <summary>Runs the pattern the other way along the elements (wave, comet, rainbow, moving colors).</summary>
    public bool Reverse { get; set; }

    public MotionKind Kind { get; set; } = MotionKind.Wave;
    public MotionSync MotionSync { get; set; } = MotionSync.Across;

    /// <summary>Pulse length, percent of the strip (wave, scanner, comet).</summary>
    public int Width { get; set; } = 30;

    public bool Mirror { get; set; }
    public string? TemperatureSource { get; set; }
    public double MinTemperature { get; set; } = 30;
    public double MaxTemperature { get; set; } = 40;

    public ElementSettings Clone()
    {
        var c = new ElementSettings
        {
            Mode = Mode, ColorCount = ColorCount, Animation = Animation, Across = Across, PeriodSeconds = PeriodSeconds,
            TemperatureSource = TemperatureSource, MinTemperature = MinTemperature, MaxTemperature = MaxTemperature,
            GroupId = GroupId, Kind = Kind, MotionSync = MotionSync, Width = Width, Mirror = Mirror, Reverse = Reverse,
        };
        Array.Copy(Colors, c.Colors, Colors.Length);
        return c;
    }

    /// <summary>Elements with the same key share one group (so a wave runs continuously across them).</summary>
    public string Key() => Mode switch
    {
        LightingMode.Off => "off",
        LightingMode.Static => $"static|{LightingFile.Hex(Colors[0])}",
        LightingMode.Rainbow => $"rainbow|{PeriodSeconds}|{Across}",
        LightingMode.FanControl => $"fancontrol|{string.Join(",", Colors.Take(Math.Max(2, ColorCount)).Select(LightingFile.Hex))}",
        LightingMode.Temperature => $"temperature|{TemperatureSource}|{MinTemperature}|{MaxTemperature}|{string.Join(",", Colors.Take(Math.Max(2, ColorCount)).Select(LightingFile.Hex))}",
        LightingMode.Motion => $"motion|{Kind}|{MotionSync}|{Width}|{Mirror}|{Reverse}|{PeriodSeconds}|{string.Join(",", Colors.Take(ColorCount).Select(LightingFile.Hex))}",
        _ => $"colors|{Animation}|{PeriodSeconds}|{Across}|{string.Join(",", Colors.Take(ColorCount).Select(LightingFile.Hex))}",
    };
}

public sealed class LightingState
{
    public bool Enabled { get; set; } = true;
    public int Brightness { get; set; } = 60;

    /// <summary>Graphics card lighting switch (only CorsairLink Controller uses it).</summary>
    public bool GpuLighting { get; set; }

    /// <summary>Elements in display order (also the order the wave follows).</summary>
    public List<string> Order { get; } = new();
    public Dictionary<string, ElementSettings> Elements { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Layers drawn on top of the elements' base effects, in drawing order (first = lowest).</summary>
    public List<LayerEntry> Layers { get; } = new();

    /// <summary>Display names of the element groups (group id → name).</summary>
    public Dictionary<string, string> GroupNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string DisplayName(string id) => Names.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name) ? name : LightingFile.DefaultName(id);
}

/// <summary>
/// One group of a layer: an effect over some elements, in the order the pattern runs across them.
/// The original JSON is kept and only patched, so settings this window cannot edit survive a save.
/// </summary>
public sealed class LayerGroup
{
    private JsonObject? _raw;

    public ElementSettings Settings { get; set; } = new() { Mode = LightingMode.Motion, Kind = MotionKind.Wave, PeriodSeconds = 4, MotionSync = MotionSync.Across, ColorCount = 1 };

    /// <summary>Elements in the order the pattern runs across them (each group has its own order).</summary>
    public List<string> Zones { get; } = new();

    /// <summary>The effect was edited here: rebuild it instead of keeping the original JSON.</summary>
    public bool EffectDirty { get; set; }

    /// <summary>Wave, scanner, comet, sparkle, fire, rainbow, moving colors, solid color.</summary>
    public bool EffectEditable => _raw is null || Settings.Mode is LightingMode.Motion or LightingMode.Rainbow or LightingMode.Colors or LightingMode.Static;

    public static LayerGroup FromJson(JsonObject g)
    {
        var group = new LayerGroup { _raw = (JsonObject)g.DeepClone(), Settings = LightingFile.FromGroup(g) };
        if (g["zones"] is JsonArray zones)
        {
            group.Zones.AddRange(zones.Select(z => z?.GetValueKind() == JsonValueKind.String ? z.GetValue<string>() : null).Where(z => z is not null).Select(z => z!));
        }

        return group;
    }

    public LayerGroup Clone()
    {
        var copy = new LayerGroup { _raw = (JsonObject?)_raw?.DeepClone(), Settings = Settings.Clone(), EffectDirty = EffectDirty };
        copy.Zones.AddRange(Zones);
        return copy;
    }

    internal JsonObject ToJson(LayerEntry layer)
    {
        var json = _raw is null || EffectDirty ? LightingFile.ToGroup(Settings, Zones) : (JsonObject)_raw.DeepClone();
        json["zones"] = new JsonArray(Zones.Select(z => (JsonNode?)JsonValue.Create(z)).ToArray());
        json["layer"] = true;
        json["layerId"] = layer.Id;
        if (string.IsNullOrWhiteSpace(layer.Name))
        {
            json.Remove("layerName");
        }
        else
        {
            json["layerName"] = layer.Name;
        }

        json["blend"] = layer.Blend;
        json["opacity"] = layer.Opacity;

        // a switched-off layer, or a group with no elements yet, is kept in the file but skipped by the lighting engine
        if (!layer.Enabled)
        {
            json["layerEnabled"] = false;
            json["enabled"] = false;
        }
        else
        {
            json.Remove("layerEnabled");
            if (Zones.Count == 0)
            {
                json["enabled"] = false;
            }
            else
            {
                json.Remove("enabled");
            }
        }

        return json;
    }
}

/// <summary>
/// A layer of lighting.json: a whole lighting arrangement drawn over the base effect. It has its own groups
/// (each with its own effect, elements, order and direction), a blend mode and an opacity. In the file a layer is
/// a run of consecutive groups with the same "layerId".
/// </summary>
public sealed class LayerEntry
{
    public static readonly string[] BlendIds = { "normal", "add", "screen", "multiply", "lighten" };

    public string Id { get; set; } = "L" + Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public string Blend { get; set; } = "add";
    public int Opacity { get; set; } = 80;
    public bool Enabled { get; set; } = true;
    public List<LayerGroup> Groups { get; } = new();

    public static LayerEntry FromJson(JsonObject g)
    {
        var entry = new LayerEntry
        {
            Id = g["layerId"]?.GetValueKind() == JsonValueKind.String ? g["layerId"]!.GetValue<string>() : "L" + Guid.NewGuid().ToString("N")[..8],
            Name = g["layerName"]?.GetValueKind() == JsonValueKind.String ? g["layerName"]!.GetValue<string>() : string.Empty,
            Blend = g["blend"]?.GetValueKind() == JsonValueKind.String ? g["blend"]!.GetValue<string>().ToLowerInvariant() : "normal",
            Opacity = g["opacity"]?.GetValueKind() == JsonValueKind.Number ? Math.Clamp((int)Math.Round(g["opacity"]!.GetValue<double>()), 0, 100) : 100,
        };
        if (!BlendIds.Contains(entry.Blend))
        {
            entry.Blend = "normal";
        }

        var group = LayerGroup.FromJson(g);
        entry.Enabled = g["layerEnabled"]?.GetValueKind() == JsonValueKind.False
            ? false
            : !(g["layerEnabled"] is null && g["enabled"]?.GetValueKind() == JsonValueKind.False && group.Zones.Count > 0);
        entry.Groups.Add(group);
        return entry;
    }

    public LayerEntry Clone()
    {
        var copy = new LayerEntry { Id = Id, Name = Name, Blend = Blend, Opacity = Opacity, Enabled = Enabled };
        copy.Groups.AddRange(Groups.Select(g => g.Clone()));
        return copy;
    }

    /// <summary>The groups as lighting.json groups, in drawing order.</summary>
    public IEnumerable<JsonObject> ToJson() => Groups.Select(g => g.ToJson(this));
}

public static class LightingFile
{
    public static string Directory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FanControl.CorsairLink");
    public static string ConfigPath => Path.Combine(Directory, "lighting.json");
    public static string ZonesPath => Path.Combine(Directory, "zones.json");
    public static string SensorsPath => Path.Combine(Directory, "sensors.json");

    /// <summary>Temperature sensors published by CorsairLink Controller (sensors.json): id and display name.</summary>
    public static List<(string Id, string Name)> ReadSensors()
    {
        var result = new List<(string, string)>();
        try
        {
            if (File.Exists(SensorsPath) && JsonNode.Parse(File.ReadAllText(SensorsPath))?["sensors"] is JsonArray sensors)
            {
                foreach (var s in sensors)
                {
                    var id = s?["id"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        result.Add((id!, s?["name"]?.GetValue<string>() ?? id!));
                    }
                }
            }
        }
        catch
        {
            // ignore
        }

        return result;
    }

    private static readonly JsonDocumentOptions ReadOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static string DefaultName(string id)
    {
        var parts = id.Split('.');
        if (id == "gpu.rgb")
        {
            return "RTX 4090";
        }

        if (parts.Length >= 2 && parts[0] == "core")
        {
            return parts[1] == "pump" ? "Commander · bomba" : parts[1].StartsWith("port") ? $"Commander · puerto {parts[1][4..]}" : id;
        }

        if (parts.Length >= 2 && parts[0] == "link" && parts[1].StartsWith("ch"))
        {
            var ch = parts[1][2..];
            return parts.Length == 3 && parts[2] == "pump" ? $"LINK {ch} · anillo de la bomba"
                : parts.Length == 3 && parts[2] == "lcd" ? $"LINK {ch} · anillo de la LCD"
                : $"LINK · canal {ch}";
        }

        return id;
    }

    public static JsonObject ReadRaw()
    {
        try
        {
            if (File.Exists(ConfigPath) && JsonNode.Parse(File.ReadAllText(ConfigPath), documentOptions: ReadOptions) is JsonObject obj)
            {
                return obj;
            }
        }
        catch
        {
            // unreadable/invalid: start from defaults
        }

        return new JsonObject();
    }

    /// <summary>Zone ids published by the plugin (zones.json), in frame order; empty if not available yet.</summary>
    public static List<string> ReadZones()
    {
        var result = new List<string>();
        try
        {
            if (File.Exists(ZonesPath) && JsonNode.Parse(File.ReadAllText(ZonesPath))?["zones"] is JsonArray zones)
            {
                foreach (var z in zones)
                {
                    var id = z?["id"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        result.Add(id!);
                    }
                }
            }
        }
        catch
        {
            // ignore
        }

        return result;
    }

    public static LightingState Load(IReadOnlyList<string> detectedZones)
    {
        var raw = ReadRaw();
        var state = new LightingState
        {
            Enabled = raw["enabled"]?.GetValueKind() != JsonValueKind.False,
            Brightness = Math.Clamp(TryInt(raw["brightness"]) ?? 60, 0, 100),
            GpuLighting = raw["gpuLighting"]?.GetValueKind() == JsonValueKind.True,
        };

        if (raw["names"] is JsonObject names)
        {
            foreach (var (id, value) in names)
            {
                if (value?.GetValueKind() == JsonValueKind.String)
                {
                    state.Names[id] = value.GetValue<string>();
                }
            }
        }

        // order: saved order first (only zones still detected), then any new ones
        var saved = (raw["order"] as JsonArray)?.Select(n => n?.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null).Where(s => s is not null).Select(s => s!).ToList() ?? new List<string>();
        foreach (var id in saved.Where(s => detectedZones.Contains(s, StringComparer.OrdinalIgnoreCase)))
        {
            state.Order.Add(id);
        }

        foreach (var id in detectedZones.Where(z => !state.Order.Contains(z, StringComparer.OrdinalIgnoreCase)))
        {
            state.Order.Add(id);
        }

        // default for elements in no group: the file's color, static
        var defaultSettings = new ElementSettings { Mode = LightingMode.Static };
        if (TryColor(raw["color"]) is { } defaultColor)
        {
            defaultSettings.Colors[0] = defaultColor;
        }

        foreach (var id in state.Order)
        {
            state.Elements[id] = defaultSettings.Clone();
        }

        if (raw["groups"] is JsonArray groups)
        {
            if (raw["groupNames"] is JsonObject groupNames)
            {
                foreach (var (gid, value) in groupNames)
                {
                    if (value?.GetValueKind() == JsonValueKind.String)
                    {
                        state.GroupNames[gid] = value.GetValue<string>();
                    }
                }
            }

            // first group listing a zone wins (same rule as the plugin)
            var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var autoGroup = 0;
            foreach (var g in groups.OfType<JsonObject>())
            {
                if (IsLayer(g))
                {
                    var layerId = g["layerId"]?.GetValueKind() == JsonValueKind.String ? g["layerId"]!.GetValue<string>() : null;
                    if (layerId is not null && state.Layers.Count > 0 && state.Layers[^1].Id == layerId)
                    {
                        state.Layers[^1].Groups.Add(LayerGroup.FromJson(g));
                    }
                    else
                    {
                        state.Layers.Add(LayerEntry.FromJson(g));
                    }

                    continue;
                }

                var settings = FromGroup(g);
                var link = g["link"]?.GetValueKind() == JsonValueKind.String ? g["link"]!.GetValue<string>() : null;
                var zoneCount = (g["zones"] as JsonArray)?.Count ?? 0;
                if (link is null && zoneCount > 1)
                {
                    // older files: a multi-element group becomes an explicit group
                    link = $"g{++autoGroup}";
                    state.GroupNames.TryAdd(link, $"Grupo {autoGroup}");
                }

                settings.GroupId = link;
                var zones = (g["zones"] as JsonArray)?.Select(n => n?.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null).Where(s => s is not null).Select(s => s!).ToList() ?? new List<string>();
                var targets = zones.Contains("*") ? state.Order : zones;
                foreach (var id in targets.Where(z => state.Elements.ContainsKey(z) && assigned.Add(z)))
                {
                    state.Elements[id] = settings.Clone();
                }
            }
        }

        return state;
    }

    /// <summary>A group drawn on top of another one ("layer": true, or a "blend"/"opacity" key).</summary>
    private static bool IsLayer(JsonObject g) =>
        g["layer"]?.GetValueKind() == JsonValueKind.True || g.ContainsKey("blend") || g.ContainsKey("opacity");

    internal static ElementSettings FromGroup(JsonObject g)
    {
        var s = new ElementSettings
        {
            PeriodSeconds = Math.Clamp((int)Math.Round(TryDouble(g["period"]) ?? 6), 2, 30),
            Across = !string.Equals(g["sync"]?.GetValue<string>(), "together", StringComparison.OrdinalIgnoreCase),
        };
        s.MotionSync = string.Equals(g["sync"]?.GetValue<string>(), "together", StringComparison.OrdinalIgnoreCase) ? MotionSync.Together
            : string.Equals(g["sync"]?.GetValue<string>(), "stagger", StringComparison.OrdinalIgnoreCase) ? MotionSync.Stagger
            : MotionSync.Across;
        s.Width = Math.Clamp((int)Math.Round((TryDouble(g["width"]) ?? 0.3) * 100), 5, 100);
        s.Mirror = g["mirror"]?.GetValueKind() == JsonValueKind.True;
        s.Reverse = g["direction"]?.GetValueKind() == JsonValueKind.String && string.Equals(g["direction"]!.GetValue<string>(), "reverse", StringComparison.OrdinalIgnoreCase);

        var colors = (g["colors"] as JsonArray)?.Select(TryColor).Where(c => c is not null).Select(c => c!.Value).ToList() ?? new List<Color>();
        for (var i = 0; i < Math.Min(ElementSettings.MaxColors, colors.Count); i++)
        {
            s.Colors[i] = colors[i];
        }

        s.ColorCount = Math.Clamp(colors.Count, 1, ElementSettings.MaxColors);

        switch (g["effect"]?.GetValue<string>()?.ToLowerInvariant())
        {
            case "rainbowwave":
            case "rainbow":
                s.Mode = LightingMode.Rainbow;
                break;
            case "gradient":
                s.Mode = LightingMode.Colors;
                s.Animation = (TryDouble(g["period"]) ?? 0) > 0 ? ColorsAnimation.Wave : ColorsAnimation.Still;
                break;
            case "colorcycle":
            case "fade":
                s.Mode = LightingMode.Colors;
                s.Animation = ColorsAnimation.Fade;
                break;
            case "off":
                s.Mode = LightingMode.Off;
                break;
            case "wave":
            case "scanner":
            case "comet":
            case "sparkle":
            case "twinkle":
            case "fire":
            case "flame":
                s.Mode = LightingMode.Motion;
                var effectName = g["effect"]!.GetValue<string>().ToLowerInvariant();
                s.Kind = effectName switch
                {
                    "scanner" => MotionKind.Scanner,
                    "wave" when g["bounce"]?.GetValueKind() == JsonValueKind.True => MotionKind.Scanner,
                    "wave" => MotionKind.Wave,
                    "comet" => MotionKind.Comet,
                    "sparkle" or "twinkle" => MotionKind.Sparkle,
                    _ => MotionKind.Fire,
                };
                if (g["width"] is null && s.Kind == MotionKind.Scanner)
                {
                    s.Width = 20;
                }

                s.PeriodSeconds = Math.Clamp((int)Math.Round(TryDouble(g["period"]) ?? 3), 1, 30);
                break;
            case "fancontrol":
            case "controlled":
                s.Mode = LightingMode.FanControl;
                s.ColorCount = Math.Max(2, s.ColorCount);
                break;
            case "temperature":
                s.Mode = LightingMode.Temperature;
                s.ColorCount = Math.Max(2, s.ColorCount);
                s.TemperatureSource = g["source"]?.GetValue<string>();
                s.MinTemperature = TryDouble(g["minTemp"]) ?? 30;
                s.MaxTemperature = TryDouble(g["maxTemp"]) ?? 40;
                break;
            default:
                s.Mode = LightingMode.Static;
                if (TryColor(g["color"]) is { } c)
                {
                    s.Colors[0] = c;
                }

                break;
        }

        return s;
    }

    internal static JsonObject ToGroup(ElementSettings s, IEnumerable<string> zones)
    {
        var group = new JsonObject { ["zones"] = new JsonArray(zones.Select(z => (JsonNode?)JsonValue.Create(z)).ToArray()) };

        switch (s.Mode)
        {
            case LightingMode.Rainbow:
                group["effect"] = "rainbowWave";
                group["period"] = s.PeriodSeconds;
                group["sync"] = s.Across ? "across" : "together";
                break;

            case LightingMode.Colors:
                group["colors"] = new JsonArray(s.Colors.Take(Math.Clamp(s.ColorCount, 1, ElementSettings.MaxColors)).Select(c => (JsonNode?)JsonValue.Create(Hex(c))).ToArray());
                group["sync"] = s.Across ? "across" : "together";
                group["effect"] = s.Animation == ColorsAnimation.Fade ? "colorCycle" : "gradient";
                if (s.Animation != ColorsAnimation.Still)
                {
                    group["period"] = s.PeriodSeconds;
                }

                break;

            case LightingMode.Off:
                group["effect"] = "off";
                break;

            case LightingMode.Motion:
                group["effect"] = s.Kind switch
                {
                    MotionKind.Scanner => "scanner",
                    MotionKind.Comet => "comet",
                    MotionKind.Sparkle => "sparkle",
                    MotionKind.Fire => "fire",
                    _ => "wave",
                };
                group["period"] = s.PeriodSeconds;
                group["sync"] = s.MotionSync switch { MotionSync.Together => "together", MotionSync.Stagger => "stagger", _ => "across" };
                if (s.Kind is MotionKind.Wave or MotionKind.Scanner or MotionKind.Comet)
                {
                    group["width"] = Math.Round(s.Width / 100.0, 2);
                }

                if (s.Mirror)
                {
                    group["mirror"] = true;
                }

                // fire with a single color keeps the classic flame palette
                if (s.Kind != MotionKind.Fire || s.ColorCount >= 2)
                {
                    group["colors"] = new JsonArray(s.Colors.Take(Math.Clamp(s.ColorCount, 1, ElementSettings.MaxColors)).Select(c => (JsonNode?)JsonValue.Create(Hex(c))).ToArray());
                }

                break;

            case LightingMode.Temperature:
                group["effect"] = "temperature";
                group["source"] = s.TemperatureSource;
                group["minTemp"] = s.MinTemperature;
                group["maxTemp"] = s.MaxTemperature;
                group["colors"] = new JsonArray(s.Colors.Take(Math.Clamp(s.ColorCount, 2, ElementSettings.MaxColors)).Select(c => (JsonNode?)JsonValue.Create(Hex(c))).ToArray());
                break;

            case LightingMode.FanControl:
                group["effect"] = "fanControl";
                group["colors"] = new JsonArray(s.Colors.Take(Math.Clamp(s.ColorCount, 2, ElementSettings.MaxColors)).Select(c => (JsonNode?)JsonValue.Create(Hex(c))).ToArray());
                break;

            default:
                group["effect"] = "static";
                group["color"] = Hex(s.Colors[0]);
                break;
        }

        if (s.Reverse && s.Mode is LightingMode.Rainbow or LightingMode.Colors or LightingMode.Motion)
        {
            group["direction"] = "reverse";
        }

        return group;
    }

    /// <summary>
    /// Writes one group per distinct effect (elements in display order), keeping the file's other keys.
    /// Atomic replace, so the plugin never reads a half-written file.
    /// </summary>
    public static void Save(LightingState state)
    {
        var raw = ReadRaw();
        raw["enabled"] = state.Enabled;
        raw["brightness"] = state.Brightness;
        raw["gpuLighting"] = state.GpuLighting;
        raw.Remove("diagnostic");

        var groups = new JsonArray();
        // one lighting group per explicit element group; independent elements get their own
        foreach (var bucket in state.Order.Where(state.Elements.ContainsKey).GroupBy(id => state.Elements[id].GroupId is { } gid ? "g:" + gid : "z:" + id))
        {
            var settings = state.Elements[bucket.First()];
            var group = ToGroup(settings, bucket);
            if (settings.GroupId is { } link)
            {
                group["link"] = link;
            }

            groups.Add(group);
        }

        var groupNames = new JsonObject();
        foreach (var (gid, name) in state.GroupNames.Where(g => state.Elements.Values.Any(e => e.GroupId == g.Key)))
        {
            groupNames[gid] = name;
        }

        raw["groupNames"] = groupNames;

        foreach (var layer in state.Layers)
        {
            foreach (var json in layer.ToJson())
            {
                groups.Add(json);
            }
        }

        raw["groups"] = groups;
        raw["order"] = new JsonArray(state.Order.Select(z => (JsonNode?)JsonValue.Create(z)).ToArray());
        var names = new JsonObject();
        foreach (var (id, name) in state.Names.Where(n => !string.IsNullOrWhiteSpace(n.Value)))
        {
            names[id] = name;
        }

        raw["names"] = names;
        Write(raw);
    }

    /// <summary>Temporary "identify" config: the given elements white at full brightness, everything else off.</summary>
    public static void SaveIdentify(IReadOnlyCollection<string> zones, IReadOnlyCollection<string> allZones)
    {
        var raw = ReadRaw();
        raw["enabled"] = true;
        raw["brightness"] = 100;
        var groups = new JsonArray
        {
            new JsonObject { ["zones"] = new JsonArray(zones.Select(z => (JsonNode?)JsonValue.Create(z)).ToArray()), ["effect"] = "static", ["color"] = "#FFFFFF" },
        };
        var others = allZones.Except(zones, StringComparer.OrdinalIgnoreCase).ToList();
        if (others.Count > 0)
        {
            groups.Add(new JsonObject { ["zones"] = new JsonArray(others.Select(z => (JsonNode?)JsonValue.Create(z)).ToArray()), ["effect"] = "off" });
        }

        raw["groups"] = groups;
        Write(raw);
    }

    /// <summary>Temporary color test: every element the same solid color at full brightness.</summary>
    public static void SaveSolid(IReadOnlyCollection<string> allZones, string hex)
    {
        var raw = ReadRaw();
        raw["enabled"] = true;
        raw["brightness"] = 100;
        raw["groups"] = new JsonArray
        {
            new JsonObject { ["zones"] = new JsonArray(allZones.Select(z => (JsonNode?)JsonValue.Create(z)).ToArray()), ["effect"] = "static", ["color"] = hex },
        };
        Write(raw);
    }

    private static void Write(JsonObject raw)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, raw.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, ConfigPath, overwrite: true);
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color? TryColor(JsonNode? node)
    {
        var s = node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>().Trim() : null;
        if (string.IsNullOrEmpty(s))
        {
            return null;
        }

        if (s.StartsWith('#') && s.Length == 7 && int.TryParse(s.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            return Color.FromArgb((rgb >> 16) & 0xff, (rgb >> 8) & 0xff, rgb & 0xff);
        }

        var parts = s.Split(',');
        return parts.Length == 3 && byte.TryParse(parts[0], out var r) && byte.TryParse(parts[1], out var g) && byte.TryParse(parts[2], out var b)
            ? Color.FromArgb(r, g, b)
            : null;
    }

    private static int? TryInt(JsonNode? node) => node?.GetValueKind() == JsonValueKind.Number ? (int)Math.Round(node.GetValue<double>()) : null;

    private static double? TryDouble(JsonNode? node) => node?.GetValueKind() == JsonValueKind.Number ? node.GetValue<double>() : null;
}
