namespace CorsairLink;

using CorsairLink.Lighting;
using System.Globalization;
using System.IO;
#if NET8_0_OR_GREATER
using System.Security.AccessControl;
using System.Security.Principal;
#endif
#if NET8_0_OR_GREATER
using System.Text.Json;
#endif

/// <summary>
/// Software lighting settings, read from "lighting.json" next to the plugin DLL (Fan Control "Plugins" folder).
/// Missing or invalid file => lighting disabled, plugin behaves like the original.
/// </summary>
/// <example>
/// {
///   "enabled": true,
///   "color": "#FF8000",          // or "255,128,0"
///   "brightness": 60,            // 0-100
///   "restoreHardwareModeOnExit": true,
///   "pumpLedsUnderLcd": false    // AIO pump LEDs 16-19, hidden under the LCD cap
/// }
/// </example>
public sealed class LightingConfig
{
    public const string FileName = "lighting.json";
    private const string LOGGER_CATEGORY = "Lighting";

    public RgbColor Color { get; private set; } = new RgbColor(255, 255, 255);
    public int Brightness { get; private set; } = 100;
    public bool RestoreHardwareModeOnExit { get; private set; } = true;
    public bool PumpLedsUnderLcd { get; private set; }
    public RgbColor? PumpLedsUnderLcdColor { get; private set; }

    /// <summary>Effects per zone; zones in no group use <see cref="Color"/>.</summary>
    public IReadOnlyList<LightingGroup> Groups { get; private set; } = Array.Empty<LightingGroup>();

    public LightingSettings Settings => new(Color, Brightness, Groups);

    /// <summary>User names for zones (set in the settings window), used for the Fan Control control names.</summary>
    public IReadOnlyDictionary<string, string> Names { get; private set; } = new Dictionary<string, string>();

    /// <summary>Zones whose color is driven by a Fan Control control (effect "fanControl"), in group order.</summary>
    public IReadOnlyList<string> ControlledZones => Groups
        .Where(g => g.Effect == LightingEffect.Controlled && g.TemperatureSource is null)
        .SelectMany(g => g.Zones)
        .Where(z => z != "*")
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>Diagnostic: "ports" (34-LED slots) or "ports-packed". Paints each Commander CORE port a distinct color.</summary>
    public string? Diagnostic { get; private set; }

    /// <summary>Graphics card lighting (CorsairLink Controller, MSI RTX 40): off unless the user turns it on.</summary>
    public bool GpuLighting { get; private set; }

    public const string ZonesFileName = "zones.json";

    /// <summary>Writable by the user (no admin needed): C:\ProgramData\FanControl.CorsairLink</summary>
    public static string ConfigDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FanControl.CorsairLink");

    public static string ConfigPath => Path.Combine(ConfigDirectory, FileName);

    private static string? LegacyPath
    {
        get
        {
            var dir = Path.GetDirectoryName(typeof(LightingConfig).Assembly.Location);
            return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, FileName);
        }
    }

    /// <summary>
    /// Creates the config folder (writable by Users, so the settings window needs no admin rights)
    /// and migrates the old Plugins\lighting.json once. Returns the path to read.
    /// </summary>
    public static string? ResolvePath(ILogger logger)
    {
        try
        {
            var dir = Directory.CreateDirectory(ConfigDirectory);
#if NET8_0_OR_GREATER
            try
            {
                var security = dir.GetAccessControl();
                var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
                security.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                dir.SetAccessControl(security);
            }
            catch (Exception ex)
            {
                logger.Warning(LOGGER_CATEGORY, $"Could not grant write access on {ConfigDirectory}. The settings window may need admin rights.", ex);
            }
#endif
            if (!File.Exists(ConfigPath) && LegacyPath is { } legacy && File.Exists(legacy))
            {
                File.Copy(legacy, ConfigPath);
                logger.Info(LOGGER_CATEGORY, $"Migrated {legacy} to {ConfigPath}");
            }

            return ConfigPath;
        }
        catch (Exception ex)
        {
            logger.Warning(LOGGER_CATEGORY, $"Could not use {ConfigDirectory}, falling back to the Plugins folder.", ex);
            return LegacyPath;
        }
    }

    public static LightingConfig? Load(ILogger logger) => Load(logger, out _);

    /// <param name="readOk">false when the file exists but could not be read or parsed (caller may keep its current settings).</param>
    public static LightingConfig? Load(ILogger logger, out bool readOk)
    {
        readOk = true;
        var path = ResolvePath(logger);
        if (path is null)
        {
            return null;
        }

        if (!File.Exists(path))
        {
            logger.Info(LOGGER_CATEGORY, $"No {FileName} found ({path}) - lighting disabled.");
            return null;
        }

#if NET8_0_OR_GREATER
        try
        {
            using var doc = JsonDocument.Parse(ReadAllTextShared(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            var root = doc.RootElement;
            var config = new LightingConfig();

            if (root.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.False)
            {
                logger.Info(LOGGER_CATEGORY, $"{FileName}: enabled=false - lighting disabled.");
                return null;
            }

            if (root.TryGetProperty("color", out var colorElement))
            {
                if (colorElement.ValueKind != JsonValueKind.String || !TryParseColor(colorElement.GetString(), out var color))
                {
                    readOk = false;
                    logger.Error(LOGGER_CATEGORY, $"{FileName}: invalid \"color\" (use \"#RRGGBB\" or \"R,G,B\") - lighting disabled.");
                    return null;
                }

                config.Color = color!;
            }

            if (root.TryGetProperty("brightness", out var brightness))
            {
                if (brightness.ValueKind != JsonValueKind.Number || !brightness.TryGetInt32(out var value))
                {
                    readOk = false;
                    logger.Error(LOGGER_CATEGORY, $"{FileName}: invalid \"brightness\" (0-100) - lighting disabled.");
                    return null;
                }

                config.Brightness = Utils.Clamp(value, 0, 100);
            }

            if (root.TryGetProperty("gpuLighting", out var gpuLighting) && gpuLighting.ValueKind == JsonValueKind.True)
            {
                config.GpuLighting = true;
            }

            if (root.TryGetProperty("restoreHardwareModeOnExit", out var restore) && restore.ValueKind == JsonValueKind.False)
            {
                config.RestoreHardwareModeOnExit = false;
            }

            if (root.TryGetProperty("pumpLedsUnderLcd", out var pumpLeds) && pumpLeds.ValueKind == JsonValueKind.True)
            {
                config.PumpLedsUnderLcd = true;
            }

            if (root.TryGetProperty("names", out var namesElement) && namesElement.ValueKind == JsonValueKind.Object)
            {
                config.Names = namesElement.EnumerateObject()
                    .Where(n => n.Value.ValueKind == JsonValueKind.String)
                    .ToDictionary(n => n.Name, n => n.Value.GetString()!, StringComparer.OrdinalIgnoreCase);
            }

            if (root.TryGetProperty("groups", out var groupsElement) && groupsElement.ValueKind == JsonValueKind.Array)
            {
                var groups = new List<LightingGroup>();
                var n = 0;
                foreach (var g in groupsElement.EnumerateArray())
                {
                    n++;
                    if (g.ValueKind == JsonValueKind.Object && g.TryGetProperty("enabled", out var groupEnabled) && groupEnabled.ValueKind == JsonValueKind.False)
                    {
                        logger.Info(LOGGER_CATEGORY, $"Group #{n}: switched off (\"enabled\": false).");
                        continue;
                    }

                    var (group, error) = ParseGroup(g);
                    if (group is null)
                    {
                        logger.Error(LOGGER_CATEGORY, $"{FileName}: group #{n} ignored: {error}");
                        continue;
                    }

                    groups.Add(group);
                    logger.Info(LOGGER_CATEGORY, $"Group #{n}: {group.Effect} -> {string.Join(", ", group.Zones)}");
                }

                config.Groups = groups;
            }

            if (root.TryGetProperty("diagnostic", out var diagnostic) && diagnostic.ValueKind == JsonValueKind.String)
            {
                var value = diagnostic.GetString();
                if (value == "ports" || value == "ports-packed" || value == "ports-count")
                {
                    config.Diagnostic = value;
                }
            }

            if (root.TryGetProperty("pumpLedsUnderLcdColor", out var pumpColorElement))
            {
                if (pumpColorElement.ValueKind != JsonValueKind.String || !TryParseColor(pumpColorElement.GetString(), out var pumpColor))
                {
                    readOk = false;
                    logger.Error(LOGGER_CATEGORY, $"{FileName}: invalid \"pumpLedsUnderLcdColor\" (use \"#RRGGBB\" or \"R,G,B\") - lighting disabled.");
                    return null;
                }

                config.PumpLedsUnderLcdColor = pumpColor;
            }

            logger.Info(LOGGER_CATEGORY, $"Loaded {FileName}: color={config.Color.R},{config.Color.G},{config.Color.B} brightness={config.Brightness}% restoreHardwareModeOnExit={config.RestoreHardwareModeOnExit} pumpLedsUnderLcd={config.PumpLedsUnderLcd} pumpLedsUnderLcdColor={(config.PumpLedsUnderLcdColor is { } pc ? $"{pc.R},{pc.G},{pc.B}" : "-")} diagnostic={config.Diagnostic ?? "-"}");
            return config;
        }
        catch (Exception ex)
        {
            readOk = false;
            logger.Error(LOGGER_CATEGORY, $"Failed to read {FileName} - lighting disabled.", ex);
            return null;
        }
#else
        logger.Warning(LOGGER_CATEGORY, $"{FileName} is only supported by the .NET 8 build - lighting disabled.");
        return null;
#endif
    }

#if NET8_0_OR_GREATER
    private static (LightingGroup? Group, string? Error) ParseGroup(JsonElement g)
    {
        if (g.ValueKind != JsonValueKind.Object)
        {
            return (null, "not an object");
        }

        if (!g.TryGetProperty("zones", out var zonesElement) || zonesElement.ValueKind != JsonValueKind.Array)
        {
            return (null, "missing \"zones\" list");
        }

        var zones = zonesElement.EnumerateArray()
            .Where(z => z.ValueKind == JsonValueKind.String)
            .Select(z => z.GetString()!.Trim())
            .Where(z => z.Length > 0)
            .ToList();
        if (zones.Count == 0)
        {
            return (null, "empty \"zones\" list");
        }

        var effectName = g.TryGetProperty("effect", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : "static";
        LightingEffect effect;
        switch (effectName?.Trim().ToLowerInvariant())
        {
            case "static": effect = LightingEffect.Static; break;
            case "off": effect = LightingEffect.Off; break;
            case "rainbowwave":
            case "rainbow": effect = LightingEffect.RainbowWave; break;
            case "breathing": effect = LightingEffect.Breathing; break;
            case "gradient": effect = LightingEffect.Gradient; break;
            case "colorcycle":
            case "fade": effect = LightingEffect.ColorCycle; break;
            case "fancontrol":
            case "controlled":
            case "temperature": effect = LightingEffect.Controlled; break;
            case "wave": effect = LightingEffect.Wave; break;
            case "scanner": effect = LightingEffect.Wave; break;
            case "comet": effect = LightingEffect.Comet; break;
            case "sparkle":
            case "twinkle": effect = LightingEffect.Sparkle; break;
            case "fire":
            case "flame": effect = LightingEffect.Fire; break;
            default: return (null, $"unknown effect \"{effectName}\" (static, off, rainbowWave, breathing, gradient, colorCycle, wave, scanner, comet, sparkle, fire)");
        }

        var group = new LightingGroup(zones, effect);
        if (string.Equals(effectName?.Trim(), "scanner", StringComparison.OrdinalIgnoreCase))
        {
            group.Bounce = true;
            group.Width = 0.2;
        }

        if (g.TryGetProperty("color", out var c))
        {
            if (c.ValueKind != JsonValueKind.String || !TryParseColor(c.GetString(), out var color))
            {
                return (null, "invalid \"color\"");
            }

            group.Color = color!;
        }

        if (g.TryGetProperty("colors", out var cs) && cs.ValueKind == JsonValueKind.Array)
        {
            var colors = new List<RgbColor>();
            foreach (var item in cs.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !TryParseColor(item.GetString(), out var color))
                {
                    return (null, "invalid entry in \"colors\"");
                }

                colors.Add(color!);
            }

            group.Colors = colors;
        }

        if (g.TryGetProperty("period", out var period) && period.ValueKind == JsonValueKind.Number)
        {
            group.PeriodSeconds = Math.Max(0, period.GetDouble());
        }

        if (g.TryGetProperty("sync", out var sync) && sync.ValueKind == JsonValueKind.String)
        {
            var syncName = sync.GetString();
            group.Sync = string.Equals(syncName, "together", StringComparison.OrdinalIgnoreCase) ? LightingSync.Together
                : string.Equals(syncName, "stagger", StringComparison.OrdinalIgnoreCase) ? LightingSync.Stagger
                : LightingSync.Across;
        }

        if (g.TryGetProperty("width", out var width) && width.ValueKind == JsonValueKind.Number)
        {
            group.Width = Math.Max(0.02, Math.Min(1, width.GetDouble()));
        }

        if (g.TryGetProperty("bounce", out var bounce) && (bounce.ValueKind == JsonValueKind.True || bounce.ValueKind == JsonValueKind.False))
        {
            group.Bounce = bounce.ValueKind == JsonValueKind.True;
        }

        if (g.TryGetProperty("mirror", out var mirror) && mirror.ValueKind == JsonValueKind.True)
        {
            group.Mirror = true;
        }

        if (g.TryGetProperty("density", out var density) && density.ValueKind == JsonValueKind.Number)
        {
            group.Density = Math.Max(0, Math.Min(1, density.GetDouble()));
        }

        if (g.TryGetProperty("background", out var bg))
        {
            if (bg.ValueKind != JsonValueKind.String || !TryParseColor(bg.GetString(), out var bgColor))
            {
                return (null, "invalid \"background\"");
            }

            group.Background = bgColor!;
        }

        // layers: drawn on top of the zone's base group
        if (g.TryGetProperty("layer", out var layer) && layer.ValueKind == JsonValueKind.True)
        {
            group.IsOverlay = true;
        }

        if (g.TryGetProperty("blend", out var blend) && blend.ValueKind == JsonValueKind.String)
        {
            group.IsOverlay = true;
            switch (blend.GetString()?.Trim().ToLowerInvariant())
            {
                case "add": group.Blend = LightingBlend.Add; break;
                case "screen": group.Blend = LightingBlend.Screen; break;
                case "multiply": group.Blend = LightingBlend.Multiply; break;
                case "lighten": group.Blend = LightingBlend.Lighten; break;
                case "normal": group.Blend = LightingBlend.Normal; break;
                default: return (null, $"unknown blend \"{blend.GetString()}\" (normal, add, screen, multiply, lighten)");
            }
        }

        if (g.TryGetProperty("opacity", out var opacity) && opacity.ValueKind == JsonValueKind.Number)
        {
            group.IsOverlay = true;
            group.Opacity = Utils.Clamp((int)Math.Round(opacity.GetDouble()), 0, 100);
        }

        if (g.TryGetProperty("direction", out var dir) && dir.ValueKind == JsonValueKind.String)
        {
            group.Reverse = string.Equals(dir.GetString(), "reverse", StringComparison.OrdinalIgnoreCase);
        }

        if (g.TryGetProperty("minBrightness", out var minB) && minB.ValueKind == JsonValueKind.Number && minB.TryGetInt32(out var minValue))
        {
            group.MinBrightness = Utils.Clamp(minValue, 0, 100);
        }

        if (g.TryGetProperty("source", out var tempSource) && tempSource.ValueKind == JsonValueKind.String)
        {
            group.TemperatureSource = tempSource.GetString();
        }

        if (g.TryGetProperty("minTemp", out var minT) && minT.ValueKind == JsonValueKind.Number)
        {
            group.MinTemperature = minT.GetDouble();
        }

        if (g.TryGetProperty("maxTemp", out var maxT) && maxT.ValueKind == JsonValueKind.Number)
        {
            group.MaxTemperature = maxT.GetDouble();
        }

        if (g.TryGetProperty("fps", out var fps) && fps.ValueKind == JsonValueKind.Number && fps.TryGetInt32(out var fpsValue))
        {
            group.Fps = Utils.Clamp(fpsValue, 1, LightingGroup.MaxFps);
        }

        return (group, null);
    }
#endif

    /// <summary>Reads while another process may be writing (retries briefly on sharing violations).</summary>
    private static string ReadAllTextShared(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(100);
            }
        }
    }

    public static bool TryParseColor(string? value, out RgbColor? color)
    {
        color = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        value = value!.Trim();

        if (value.StartsWith("#", StringComparison.Ordinal))
        {
            var hex = value.Substring(1);
            if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            {
                return false;
            }

            color = new RgbColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }

        return RgbColor.TryParse(value.Replace(" ", string.Empty), out color);
    }
}
