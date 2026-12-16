namespace CorsairLink.Devices;

public class CommanderCoreDeviceOptions
{
    public static readonly bool IsFirstChannelExtDefault = false;
    public static readonly int PacketSizeDefault = 64;
    public static readonly int MinimumPumpPowerDefault = 50;

    public bool? IsFirstChannelExt { get; set; }

    public int? PacketSize { get; set; }

    public int? MinimumPumpPower { get; set; }

    /// <summary>
    /// Software lighting color. When null, lighting is not written (original plugin behavior).
    /// </summary>
    public RgbColor? LightingColor { get; set; }

    /// <summary>
    /// Full lighting configuration (effects per zone). Takes precedence over <see cref="LightingColor"/>.
    /// </summary>
    public CorsairLink.Lighting.LightingSettings? Lighting { get; set; }

    public int? LightingBrightness { get; set; }

    /// <summary>
    /// Switch the device back to hardware mode on disconnect, so it falls back to the
    /// profile stored on the device when Fan Control closes.
    /// </summary>
    public bool? RestoreHardwareModeOnDisconnect { get; set; }

    /// <summary>
    /// Diagnostic: paint each RGB port a distinct color instead of <see cref="LightingColor"/>.
    /// </summary>
    public bool? LightingPortTest { get; set; }

    /// <summary>
    /// Diagnostic layout: false = fixed 34-LED slot per port (OpenRGB), true = ports back to back with reported LED counts.
    /// </summary>
    public bool? LightingPortTestPacked { get; set; }

    /// <summary>
    /// Diagnostic: port N lights only its first N LEDs (white), instead of one color per port.
    /// </summary>
    public bool? LightingPortTestCount { get; set; }
}