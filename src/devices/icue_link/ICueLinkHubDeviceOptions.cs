namespace CorsairLink.Devices.ICueLink;

public class ICueLinkHubDeviceOptions
{
    public static readonly int MinimumPumpPowerDefault = 50;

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
    /// Switch the hub back to hardware mode on disconnect (stored profile takes over when Fan Control closes).
    /// </summary>
    public bool? RestoreHardwareModeOnDisconnect { get; set; }

    /// <summary>
    /// Light the AIO pump LEDs 16-19 that sit under an installed LCD cap (default false, as OpenLinkHub:
    /// they are hidden by the screen).
    /// </summary>
    public bool? LightPumpLedsUnderLcd { get; set; }

    /// <summary>
    /// Own color for the AIO pump LEDs 16-19 under an LCD cap (null = same as the rest).
    /// </summary>
    public RgbColor? PumpLedsUnderLcdColor { get; set; }
}
