namespace CorsairLink.Devices.ICueLink;

public sealed class KnownLinkDevice
{
    public KnownLinkDevice(LinkDeviceModel model, byte variant, string name, LinkDeviceFlags flags = LinkDeviceFlags.None, int? ledCount = 0)
    {
        Model = model;
        Variant = variant;
        Name = name;
        Flags = flags;
        LedCount = ledCount;
    }

    public LinkDeviceModel Model { get; }
    public byte Variant { get; }
    public string Name { get; }
    public LinkDeviceFlags Flags { get; }

    /// <summary>
    /// Number of LEDs this device takes in the hub color frame (per OpenLinkHub's device catalogue).
    /// 0 = no lighting, null = unknown/variable (lighting cannot be laid out safely).
    /// </summary>
    public int? LedCount { get; }

    /// <summary>
    /// AIO pump heads: with an LCD cap installed, LEDs 16-19 sit under the screen and are kept off.
    /// </summary>
    public bool IsAio =>
        Model == LinkDeviceModel.LiquidCoolerHSeries ||
        Model == LinkDeviceModel.LiquidCoolerTitanSeries;

    public bool IsPump =>
        Model == LinkDeviceModel.LiquidCoolerHSeries ||
        Model == LinkDeviceModel.LiquidCoolerTitanSeries ||
        Model == LinkDeviceModel.PumpXd5Series ||
        Model == LinkDeviceModel.PumpXd6Series;
}

public enum LinkDeviceModel : byte
{
    FanQxSeries = 0x01,
    FanLxSeries = 0x02,
    FanRxMaxRgbSeries = 0x03,
    FanRxMaxSeries = 0x04,
    LiquidCoolerHSeries = 0x07,
    WaterBlockXc7Series = 0x09,
    WaterBlockXg3Series = 0x0a,
    PsuHxiShiftSeries = 0x0b,
    PumpXd5Series = 0x0c,
    FanRxRgbSeries = 0x0f,
    CapSwapModuleVrmFan = 0x10,
    LiquidCoolerTitanSeries = 0x11,
    FanRxSeries = 0x13,
    PumpXd6Series = 0x19,
    CommanderDuoSeries = 0x1b,
}

[Flags]
public enum LinkDeviceFlags
{
    None = 0,
    ReportsTemperature = 1,
    ReportsSpeed = 2,
    ControlsSpeed = 4,
    All = ReportsTemperature | ReportsSpeed | ControlsSpeed,
}
