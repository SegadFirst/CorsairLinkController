namespace CorsairLink.Lighting;

public enum LightingEffect
{
    Static,
    Off,
    RainbowWave,
    Breathing,
    Gradient,

    /// <summary>All LEDs show the same color, fading through the group's colors over time.</summary>
    ColorCycle,

    /// <summary>
    /// Color picked from the group's colors by an external 0-100 % value per zone (a Fan Control curve):
    /// 0 % = first color, 100 % = last color.
    /// </summary>
    Controlled,

    /// <summary>A soft pulse of the group's color(s) travelling along the strip (width, bounce and mirror options).</summary>
    Wave,

    /// <summary>A bright head with a fading tail running along the strip (a ring, or across several fans).</summary>
    Comet,

    /// <summary>Random LEDs twinkle and fade.</summary>
    Sparkle,

    /// <summary>Flickering flame: per-LED noise mapped over the group's colors (default red-orange-yellow).</summary>
    Fire,
}

public enum LightingBlend
{
    /// <summary>Alpha-over: the layer covers what is below by its intensity x opacity.</summary>
    Normal,

    /// <summary>Adds light to what is below (glows on top of a base).</summary>
    Add,

    /// <summary>Like Add but never clips harshly.</summary>
    Screen,

    /// <summary>Darkens what is below by the layer color.</summary>
    Multiply,

    /// <summary>Keeps the brighter of the two, per channel.</summary>
    Lighten,
}

public enum LightingSync
{
    /// <summary>Every element of the group shows the same pattern at the same time.</summary>
    Together,

    /// <summary>The pattern runs across the elements of the group, in list order, as one strip.</summary>
    Across,

    /// <summary>Every element shows the same pattern, each one started a bit later than the previous (a ripple from fan to fan).</summary>
    Stagger,
}

/// <summary>
/// One effect applied to a set of zones (elements), e.g. "core.port1", "link.ch14.lcd".
/// </summary>
public sealed class LightingGroup
{
    public const int DefaultFps = 20;
    public const int MaxFps = 30;

    /// <summary>Upper limit of every group's frame rate (the Performance setting).</summary>
    public static int GlobalFpsCap { get; set; } = MaxFps;
    public const double DefaultRainbowPeriodSeconds = 6;
    public const double DefaultBreathingPeriodSeconds = 4;

    public LightingGroup(IReadOnlyList<string> zones, LightingEffect effect)
    {
        Zones = zones;
        Effect = effect;
    }

    public IReadOnlyList<string> Zones { get; }
    public LightingEffect Effect { get; }
    public RgbColor Color { get; set; } = new RgbColor(255, 255, 255);
    public IReadOnlyList<RgbColor> Colors { get; set; } = Array.Empty<RgbColor>();

    /// <summary>Seconds per cycle. Null = effect default (gradient: static).</summary>
    public double? PeriodSeconds { get; set; }

    public LightingSync Sync { get; set; } = LightingSync.Across;
    public bool Reverse { get; set; }

    /// <summary>Wave/Comet: length of the pulse as a fraction of the strip (0.05-1).</summary>
    public double Width { get; set; } = 0.3;

    /// <summary>Wave: goes back and forth instead of running one way (scanner).</summary>
    public bool Bounce { get; set; }

    /// <summary>Mirrors the strip around its middle: patterns start in the center and spread out (or the reverse).</summary>
    public bool Mirror { get; set; }

    /// <summary>Sparkle: share of the LEDs lit in each twinkle cycle (0-1).</summary>
    public double Density { get; set; } = 0.15;

    /// <summary>Color shown where the effect is dark (Wave, Comet, Sparkle) when this group is the base. Default black.</summary>
    public RgbColor Background { get; set; } = new RgbColor(0, 0, 0);

    /// <summary>
    /// A layer drawn on top of the zone's base group instead of replacing it. Any number of layers can
    /// list the same zone; they are applied in file order.
    /// </summary>
    public bool IsOverlay { get; set; }

    public LightingBlend Blend { get; set; } = LightingBlend.Normal;

    /// <summary>Layer opacity, percent.</summary>
    public int Opacity { get; set; } = 100;

    /// <summary>Breathing: lowest brightness, percent.</summary>
    public int MinBrightness { get; set; } = 5;

    /// <summary>Frames per second set in lighting.json ("fps"); null = chosen from the effect speed.</summary>
    public int? Fps { get; set; }

    /// <summary>
    /// Controlled effect driven by a temperature (CorsairLink Controller): sensor id and range.
    /// Null source: the value comes from a Fan Control control instead.
    /// </summary>
    public string? TemperatureSource { get; set; }
    public double MinTemperature { get; set; } = 30;
    public double MaxTemperature { get; set; } = 40;

    /// <summary>0-100 % for a temperature within [min, max].</summary>
    public double TemperatureToPercent(double temperature) =>
        MaxTemperature <= MinTemperature ? (temperature >= MaxTemperature ? 100 : 0)
        : Math.Max(0, Math.Min(100, (temperature - MinTemperature) * 100 / (MaxTemperature - MinTemperature)));

    public double EffectivePeriodSeconds => Effect switch
    {
        LightingEffect.RainbowWave => PeriodSeconds is > 0 ? PeriodSeconds.Value : DefaultRainbowPeriodSeconds,
        LightingEffect.Breathing => PeriodSeconds is > 0 ? PeriodSeconds.Value : DefaultBreathingPeriodSeconds,
        LightingEffect.Gradient => PeriodSeconds is > 0 ? PeriodSeconds.Value : 0,
        LightingEffect.ColorCycle => PeriodSeconds is > 0 ? PeriodSeconds.Value : DefaultRainbowPeriodSeconds,
        LightingEffect.Wave => PeriodSeconds is > 0 ? PeriodSeconds.Value : 3,
        LightingEffect.Comet => PeriodSeconds is > 0 ? PeriodSeconds.Value : 2.5,
        LightingEffect.Sparkle => PeriodSeconds is > 0 ? PeriodSeconds.Value : 1.5,
        LightingEffect.Fire => PeriodSeconds is > 0 ? PeriodSeconds.Value : 0.6,
        _ => 0,
    };

    public const int ControlledFps = 5;

    public bool IsAnimated => EffectivePeriodSeconds > 0;

    /// <summary>Needs periodic rendering: animated, or following an external value.</summary>
    public bool NeedsTimer => IsAnimated || Effect == LightingEffect.Controlled;

    /// <summary>Slowest automatic rate for an animated effect (below this a slow fade shows its steps).</summary>
    public const int MinAutoFps = 10;

    /// <summary>Automatic rate: about this many frames per effect cycle (a 6 s rainbow keeps 20 fps).</summary>
    private const double AutoFramesPerCycle = 120;

    /// <summary>
    /// Controlled: low rate (the value changes ~once a second; unchanged frames are not sent).
    /// Animated without an explicit fps: just enough for the cycle to look smooth, so slow effects
    /// (a 15-30 s color cycle) don't send 20 USB frames a second.
    /// </summary>
    public int EffectiveFps => Math.Min(UncappedFps, Math.Max(1, GlobalFpsCap));

    private int UncappedFps
    {
        get
        {
            if (Effect == LightingEffect.Controlled && !IsAnimated)
            {
                return ControlledFps;
            }

            if (Fps is int fps)
            {
                return Utils.Clamp(fps, 1, MaxFps);
            }

            var auto = (int)Math.Ceiling(AutoFramesPerCycle / EffectivePeriodSeconds);
            return Utils.Clamp(auto, MinAutoFps, DefaultFps);
        }
    }
}

/// <summary>
/// Whole lighting configuration: global brightness, default color for zones in no group, groups.
/// </summary>
public sealed class LightingSettings
{
    public LightingSettings(RgbColor defaultColor, int brightness, IReadOnlyList<LightingGroup>? groups = null)
    {
        DefaultColor = defaultColor;
        Brightness = Utils.Clamp(brightness, 0, 100);
        Groups = groups ?? Array.Empty<LightingGroup>();
    }

    public RgbColor DefaultColor { get; }
    public int Brightness { get; }
    public IReadOnlyList<LightingGroup> Groups { get; }

    public static LightingSettings Solid(RgbColor color, int brightness) => new(color, brightness);

    /// <summary>Position of the zone in the group's list (a "*" entry counts as 0), or -1.</summary>
    private static int IndexOf(LightingGroup group, string zoneId)
    {
        for (var i = 0; i < group.Zones.Count; i++)
        {
            if (string.Equals(group.Zones[i], zoneId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }

            if (group.Zones[i] == "*")
            {
                return 0; // every zone (no cross-element order known)
            }
        }

        return -1;
    }

    /// <summary>First base (non-layer) group that lists the zone, and the zone's position in that group's list.</summary>
    public (LightingGroup? Group, int Index) FindGroup(string zoneId)
    {
        foreach (var group in Groups)
        {
            if (group.IsOverlay)
            {
                continue;
            }

            var index = IndexOf(group, zoneId);
            if (index >= 0)
            {
                return (group, index);
            }
        }

        return (null, -1);
    }

    /// <summary>Layers that list the zone, in file order (drawn on top of the base).</summary>
    public IReadOnlyList<(LightingGroup Group, int Index)> FindOverlays(string zoneId)
    {
        var result = new List<(LightingGroup, int)>();
        foreach (var group in Groups)
        {
            if (group.IsOverlay && IndexOf(group, zoneId) is var index and >= 0)
            {
                result.Add((group, index));
            }
        }

        return result;
    }
}

/// <summary>A zone (element) of a device frame: id and LED count. Zones are laid out back to back.</summary>
public readonly struct LightingZone
{
    public LightingZone(string id, int ledCount)
    {
        Id = id;
        LedCount = ledCount;
    }

    public string Id { get; }
    public int LedCount { get; }

    public override string ToString() => $"{Id}:{LedCount}";
}
