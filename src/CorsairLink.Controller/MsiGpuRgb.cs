using CorsairLink.Lighting;
using System.Runtime.InteropServices;

namespace CorsairLink.Controller;

/// <summary>
/// Minimal NVAPI I2C access (the same calls OpenRGB uses): GPU port 1 is where the board's RGB controller sits.
/// </summary>
internal static class NvApiI2c
{
    private const uint ID_INITIALIZE = 0x0150E828;
    private const uint ID_ENUM_PHYSICAL_GPUS = 0xE5AC921F;
    private const uint ID_GET_PCI_IDENTIFIERS = 0x2DDFB66E;
    private const uint ID_I2C_WRITE_EX = 0x283AC65A;
    private const int MAX_GPUS = 64;

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitializeFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumPhysicalGpusFn([Out] IntPtr[] handles, out int count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPciIdentifiersFn(IntPtr gpu, out uint deviceId, out uint subSystemId, out uint revisionId, out uint extDeviceId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int I2cWriteExFn(IntPtr gpu, ref NvI2cInfoV3 info, out uint unknown);

    /// <summary>NV_I2C_INFO_V3 with natural alignment (64 bytes on x64), version = size | 3 &lt;&lt; 16.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NvI2cInfoV3
    {
        public uint Version;
        public uint DisplayMask;
        public byte IsDdcPort;
        public byte I2cDevAddress;
        public IntPtr RegAddress;
        public uint RegAddrSize;
        public IntPtr Data;
        public uint Size;
        public uint I2cSpeed;
        public uint I2cSpeedKhz;
        public byte PortId;
        public uint IsPortIdSet;
    }

    private static I2cWriteExFn? _write;
    private static GetPciIdentifiersFn? _pci;
    private static EnumPhysicalGpusFn? _enum;

    private static T? Get<T>(uint id) where T : Delegate
    {
        var p = QueryInterface(id);
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    public static bool Initialize()
    {
        if (_write is not null)
        {
            return true;
        }

        try
        {
            var init = Get<InitializeFn>(ID_INITIALIZE);
            _enum = Get<EnumPhysicalGpusFn>(ID_ENUM_PHYSICAL_GPUS);
            _pci = Get<GetPciIdentifiersFn>(ID_GET_PCI_IDENTIFIERS);
            _write = Get<I2cWriteExFn>(ID_I2C_WRITE_EX);
            return init is not null && _enum is not null && _pci is not null && _write is not null && init() == 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Physical GPUs with their PCI ids (device = dev &lt;&lt; 16 | vendor, subsystem = subdev &lt;&lt; 16 | subvendor).</summary>
    public static IEnumerable<(IntPtr Handle, uint Device, uint SubSystem)> Gpus()
    {
        var handles = new IntPtr[MAX_GPUS];
        if (_enum is null || _pci is null || _enum(handles, out var count) != 0)
        {
            yield break;
        }

        for (var i = 0; i < count; i++)
        {
            if (_pci(handles[i], out var device, out var subsystem, out _, out _) == 0)
            {
                yield return (handles[i], device, subsystem);
            }
        }
    }

    /// <summary>SMBus "write byte data": [register] = value, on port 1.</summary>
    public static int WriteByte(IntPtr gpu, byte address7, byte register, byte value)
    {
        var reg = Marshal.AllocHGlobal(1);
        var data = Marshal.AllocHGlobal(1);
        try
        {
            Marshal.WriteByte(reg, register);
            Marshal.WriteByte(data, value);
            var info = new NvI2cInfoV3
            {
                DisplayMask = 0,
                IsDdcPort = 0,
                I2cDevAddress = (byte)(address7 << 1),
                RegAddress = reg,
                RegAddrSize = 1,
                Data = data,
                Size = 1,
                I2cSpeed = 0xFFFF,   // deprecated field: "use the khz one"
                I2cSpeedKhz = 0,     // NVAPI_I2C_SPEED_DEFAULT
                PortId = 1,
                IsPortIdSet = 1,
            };
            info.Version = (uint)Marshal.SizeOf<NvI2cInfoV3>() | (3u << 16);
            return _write!(gpu, ref info, out _);
        }
        finally
        {
            Marshal.FreeHGlobal(reg);
            Marshal.FreeHGlobal(data);
        }
    }
}

/// <summary>
/// MSI RTX 40 "MSI GPU v2" (ITE9) RGB controller at I2C 0x68 (protocol as in OpenRGB).
/// Only volatile registers are written: mode, color, brightness, speed. The commit/save register (0x3F)
/// is never written, so nothing is stored on the card.
/// </summary>
public sealed class MsiGpuRgb
{
    private const byte Address = 0x68;
    private const byte RegUnknown = 0x2E, RegMode = 0x22, RegR = 0x30, RegG = 0x31, RegB = 0x32, RegBrightness = 0x36, RegSpeed = 0x38;
    private const byte ModeOff = 0x01, ModeRainbow = 0x08, ModeStatic = 0x13, ModeIdle = 0x1C;
    private const uint Rtx4090 = 0x268410DE;
    private static readonly ushort[] MsiRtx4090SubDevices = { 0x5102, 0x5103, 0x5104, 0x5105, 0x510B }; // Suprim X, Gaming X Trio, Suprim Liquid X, Suprim X Classic, Gaming X Slim

    private readonly IntPtr _gpu;

    private MsiGpuRgb(IntPtr gpu, string model)
    {
        _gpu = gpu;
        Model = model;
    }

    public string Model { get; }

    /// <summary>Finds a supported MSI RTX 4090 (by PCI ids only; nothing is written).</summary>
    public static MsiGpuRgb? Find()
    {
        if (!NvApiI2c.Initialize())
        {
            return null;
        }

        foreach (var (handle, device, subsystem) in NvApiI2c.Gpus())
        {
            var subVendor = subsystem & 0xFFFF;
            var subDevice = (ushort)(subsystem >> 16);
            if (device == Rtx4090 && subVendor == 0x1462 && MsiRtx4090SubDevices.Contains(subDevice))
            {
                var model = subDevice switch
                {
                    0x5102 => "MSI RTX 4090 Suprim X",
                    0x5103 => "MSI RTX 4090 Gaming X Trio",
                    0x5104 => "MSI RTX 4090 Suprim Liquid X",
                    0x5105 => "MSI RTX 4090 Suprim X Classic",
                    _ => "MSI RTX 4090 Gaming X Slim",
                };
                return new MsiGpuRgb(handle, model);
            }
        }

        return null;
    }

    private void Write(byte register, byte value)
    {
        var status = NvApiI2c.WriteByte(_gpu, Address, register, value);
        Thread.Sleep(20); // the controller needs time between bytes (OpenRGB does the same)
        if (status != 0)
        {
            throw new IOException($"NVAPI I2C write failed (status {status}) at register 0x{register:X2}.");
        }
    }

    public void SetStatic(byte r, byte g, byte b)
    {
        Write(RegUnknown, 0x00);
        Write(RegMode, ModeIdle);
        Write(RegR, r);
        Write(RegG, g);
        Write(RegB, b);
        Write(RegBrightness, 100); // full: brightness is already applied to the color
        Write(RegMode, ModeStatic);
    }

    public void SetRainbow(byte speed)
    {
        Write(RegUnknown, 0x00);
        Write(RegMode, ModeIdle);
        Write(RegBrightness, 100);
        Write(RegSpeed, speed);
        Write(RegMode, ModeRainbow);
    }

    public void SetOff()
    {
        Write(RegUnknown, 0x00);
        Write(RegMode, ModeIdle);
        Write(RegMode, ModeOff);
    }
}

/// <summary>
/// The graphics card as a lighting element ("gpu.rgb", one color). Writes are slow (~150-220 ms each update),
/// so a new color is sent as soon as the previous one is done, only when it changes, and drawn for the moment it
/// will show; the rainbow wave uses the card's own mode.
/// Disabled (no writes at all) until the user turns it on.
/// </summary>
public sealed class GpuLightingDevice : ILightingDevice, IDisposable
{
    public const string ZoneId = "gpu.rgb";
    // a color write is 7 I2C bytes with a pause after each (~150-220 ms in all): tick often and let a
    // tick that finds a write in progress drop, so the card updates as fast as the bus allows
    private const int UpdateMs = 100;
    private readonly MsiGpuRgb _rgb;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private readonly System.Threading.Timer _timer;
    private LightingRenderer? _renderer;
    private readonly byte[] _frame = new byte[3];
    private byte[]? _written;

    // the color on its way to the card, for the interface: read without waiting for an I2C write
    private volatile byte[]? _shown;
    private string? _hardwareMode;
    private bool _enabled;
    private int _failures;

    // how long a color write takes: the color is rendered for the moment it will show (its last byte),
    // so the card stays in step with the Corsair devices instead of trailing them
    private double _writeSeconds = 0.18;

    public GpuLightingDevice(MsiGpuRgb rgb, ILogger logger)
    {
        _rgb = rgb;
        _logger = logger;
        _timer = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public string Model => _rgb.Model;

    public IReadOnlyList<string> LightingZoneIds => _enabled ? new[] { ZoneId } : Array.Empty<string>();

    /// <summary>null = GPU lighting turned off in the settings: the card is left alone.</summary>
    public void ApplyLighting(LightingSettings? settings)
    {
        lock (_lock)
        {
            _enabled = settings is not null && _failures < 3;
            _renderer = _enabled ? new LightingRenderer(settings!, new[] { new LightingZone(ZoneId, 1) }) : null;
            _written = null;
            _hardwareMode = null;
            _shown = _enabled ? new byte[3] : null;
        }

        _timer.Change(_enabled ? 0 : Timeout.Infinite, _enabled ? UpdateMs : Timeout.Infinite);
    }

    public IReadOnlyList<(string ZoneId, byte[] Rgb)> SnapshotZoneColors()
    {
        var shown = _shown;
        return shown is null ? Array.Empty<(string, byte[])>() : new[] { (ZoneId, (byte[])shown.Clone()) };
    }

    private void Tick()
    {
        if (!Monitor.TryEnter(_lock))
        {
            return;
        }

        try
        {
            if (_renderer is null)
            {
                return;
            }

            _renderer.Render(LightingClock.Seconds + _writeSeconds, _frame);
            _shown = (byte[])_frame.Clone();
            var group = _renderer.DescribeZones().FirstOrDefault() ?? string.Empty;

            // a moving rainbow is done by the card itself (smooth); everything else is a color we send
            if (group.Contains("RainbowWave", StringComparison.Ordinal))
            {
                if (_hardwareMode != "rainbow")
                {
                    _rgb.SetRainbow(0x02);
                    _hardwareMode = "rainbow";
                    _written = null;
                    _logger.Info("GPU RGB", $"{_rgb.Model}: rainbow (hardware mode, volatile).");
                }

                return;
            }

            _hardwareMode = null;
            if (_written is not null && Math.Abs(_written[0] - _frame[0]) < 2 && Math.Abs(_written[1] - _frame[1]) < 2 && Math.Abs(_written[2] - _frame[2]) < 2)
            {
                return; // same color: no I2C traffic
            }

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_frame[0] == 0 && _frame[1] == 0 && _frame[2] == 0)
            {
                _rgb.SetOff();
            }
            else
            {
                _rgb.SetStatic(_frame[0], _frame[1], _frame[2]);
                var took = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;
                _writeSeconds = Math.Clamp(_writeSeconds * 0.8 + took * 0.2, 0.05, 0.5);
            }

            if (_written is null)
            {
                _logger.Info("GPU RGB", $"{_rgb.Model}: color {_frame[0]},{_frame[1]},{_frame[2]} (volatile, nothing saved on the card).");
            }

            _written = (byte[])_frame.Clone();
            _failures = 0;
        }
        catch (Exception ex)
        {
            _failures++;
            _written = null;
            _logger.Warning("GPU RGB", $"Write failed ({_failures}/3).", ex);
            if (_failures >= 3)
            {
                _renderer = null;
                _shown = null;
                _enabled = false;
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
                _logger.Error("GPU RGB", "GPU lighting disabled for this session after repeated failures.");
            }
        }
        finally
        {
            Monitor.Exit(_lock);
        }
    }

    public void Dispose() => _timer.Dispose();
}
