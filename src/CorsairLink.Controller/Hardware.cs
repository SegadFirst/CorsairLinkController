using CorsairLink.Devices;
using CorsairLink.Devices.ICueLink;
using CorsairLink.FanEngine;
using CorsairLink.Hid;
using CorsairLink.Synchronization;
using HidSharp;
using LibreHardwareMonitor.Hardware;

namespace CorsairLink.Controller;

/// <summary>A connected Corsair controller and the time of its last successful refresh.</summary>
public sealed class CorsairDevice
{
    public CorsairDevice(DeviceKind kind, IDevice device)
    {
        Kind = kind;
        Device = device;
    }

    public DeviceKind Kind { get; }
    public IDevice Device { get; }
    public DateTime? LastRefreshUtc { get; set; }
    public bool Healthy => LastRefreshUtc is { } t && DateTime.UtcNow - t < TimeSpan.FromSeconds(5);
}

public static class CorsairDevices
{
    private const int CorsairVendorId = 0x1b1c;
    private const int CommanderCoreProductId = 0x0c1c;
    private const int LinkHubProductId = 0x0c3f;

    /// <summary>Finds and connects the Commander CORE and the iCUE LINK hub .</summary>
    public static List<CorsairDevice> Connect(ILogger logger, LightingConfig? lighting, ISet<DeviceKind>? skip = null)
    {
        var guard = new CorsairDevicesGuardManager();
        var result = new List<CorsairDevice>();
        var hidDevices = DeviceList.Local.GetHidDevices(vendorID: CorsairVendorId)
            .Where(d => d.GetMaxOutputReportLength() > 0)
            .ToList();

        foreach (var hid in hidDevices)
        {
            CorsairDevice? device = hid.ProductID switch
            {
                CommanderCoreProductId => new CorsairDevice(DeviceKind.Core, new CommanderCoreDevice(new HidSharpDeviceProxy(hid), guard, new CommanderCoreDeviceOptions
                {
                    IsFirstChannelExt = true,
                    PacketSize = 96,
                    LightingColor = lighting?.Color,
                    Lighting = lighting?.Settings,
                    LightingBrightness = lighting?.Brightness,
                    RestoreHardwareModeOnDisconnect = true, // on exit/crash the controller falls back to its own profile
                }, logger)),
                LinkHubProductId => new CorsairDevice(DeviceKind.Link, new ICueLinkHubDevice(new HidSharpDeviceProxy(hid), guard, new ICueLinkHubDeviceOptions
                {
                    LightingColor = lighting?.Color,
                    Lighting = lighting?.Settings,
                    LightingBrightness = lighting?.Brightness,
                    RestoreHardwareModeOnDisconnect = true,
                    LightPumpLedsUnderLcd = lighting?.PumpLedsUnderLcd,
                    PumpLedsUnderLcdColor = lighting?.PumpLedsUnderLcdColor,
                }, logger)),
                _ => null,
            };

            if (device is null || skip?.Contains(device.Kind) == true)
            {
                continue;
            }

            try
            {
                if (device.Device.Connect())
                {
                    device.LastRefreshUtc = DateTime.UtcNow;
                    logger.Info("Devices", $"Connected {device.Device.Name} (firmware {device.Device.GetFirmwareVersion()})");
                    result.Add(device);
                }
                else
                {
                    logger.Error("Devices", $"Could not connect {device.Device.Name}.");
                }
            }
            catch (Exception ex)
            {
                logger.Error("Devices", $"Error connecting {device.Device.Name}", ex);
            }
        }

        return result;
    }
}

/// <summary>
/// Temperatures for the curves: CPU and GPU from LibreHardwareMonitor (same ids as Fan Control),
/// Corsair liquid/temperature channels from the connected controllers ("corsair/link/temperature/14").
/// </summary>
public sealed class SensorHub : ITemperatureSource, IDisposable
{
    private readonly Computer _computer;
    // replaced as a whole on each update (never changed in place), so readers need no lock
    private Dictionary<string, (string Name, double? Value)> _values = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<(string Id, string Name, double? Value)> _sorted = Array.Empty<(string, string, double?)>();
    private IReadOnlyList<CorsairDevice> _corsair = Array.Empty<CorsairDevice>();

    public SensorHub(ILogger logger)
    {
        _computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
        try
        {
            _computer.Open();
            foreach (var hw in _computer.Hardware)
            {
                logger.Info("Sensors", $"Hardware: {hw.Name} ({hw.Identifier})");
            }
        }
        catch (Exception ex)
        {
            logger.Error("Sensors", "LibreHardwareMonitor failed to open: CPU/GPU temperatures unavailable (curves using them will run at 100 %).", ex);
        }
    }

    public void SetCorsairDevices(IReadOnlyList<CorsairDevice> devices) => _corsair = devices;

    // --- how often each LibreHardwareMonitor hardware (CPU, GPU) is read ---

    private sealed class HwState
    {
        public Dictionary<string, (string Name, double? Value)> Values = new(StringComparer.OrdinalIgnoreCase);
        public DateTime LastUpdate = DateTime.MinValue;
        public double? LastMax;
        public DateTime FastUntil = DateTime.MinValue;
    }

    private readonly Dictionary<IHardware, HwState> _hwState = new();
    private volatile HashSet<string> _fastSensors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Seconds between reads of CPU/GPU hardware that does not feed the radiator (1 = every tick).</summary>
    public int SlowSeconds { get; set; } = 1;

    public PhaseTimings? Timings { get; set; }

    /// <summary>Sensors that must be read every second (they drive the radiator fans and the pump).</summary>
    public void SetFastSensors(IEnumerable<string> ids) => _fastSensors = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);

    private bool IsForcedFast(IHardware hw)
    {
        var prefix = hw.Identifier + "/";
        return _fastSensors.Any(id => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static string ShortName(IHardware hw) => hw.HardwareType switch
    {
        HardwareType.Cpu => "cpu",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "gpu",
        _ => hw.HardwareType.ToString().ToLowerInvariant(),
    };

    /// <summary>Names of the hardware read every second because it feeds the radiator (for the Settings page).</summary>
    public IReadOnlyList<string> ForcedFastHardware() =>
        _computer.Hardware.Where(IsForcedFast).Select(h => ShortName(h).ToUpperInvariant()).Distinct().ToList();

    public IReadOnlyList<string> ReadableHardware() =>
        _computer.Hardware.Select(h => ShortName(h).ToUpperInvariant()).Distinct().ToList();

    private IHardware? NvidiaGpu => _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuNvidia);

    // NVIDIA fan sensors, looked up again only when the card's sensor list changes
    private ISensor[]? _gpuSensorsSource;
    private IReadOnlyList<ISensor> _gpuControls = Array.Empty<ISensor>();
    private IReadOnlyList<ISensor> _gpuFans = Array.Empty<ISensor>();

    private IReadOnlyList<ISensor> GpuSensors(SensorType type)
    {
        var sensors = NvidiaGpu?.Sensors;
        if (sensors is null)
        {
            return Array.Empty<ISensor>();
        }

        if (!ReferenceEquals(sensors, _gpuSensorsSource))
        {
            _gpuControls = sensors.Where(s => s.SensorType == SensorType.Control).OrderBy(s => s.Index).ToArray();
            _gpuFans = sensors.Where(s => s.SensorType == SensorType.Fan).OrderBy(s => s.Index).ToArray();
            _gpuSensorsSource = sensors;
        }

        return type switch
        {
            SensorType.Control => _gpuControls,
            SensorType.Fan => _gpuFans,
            _ => sensors.Where(s => s.SensorType == type).OrderBy(s => s.Index).ToList(),
        };
    }

    private readonly Dictionary<int, double> _gpuApplied = new();
    private DateTime _gpuLastWrite = DateTime.MinValue;

    /// <summary>Sets an NVIDIA fan (index = Fan Control channel) to a percent; only writes on change or every 10 s.</summary>
    public bool SetGpuFan(int index, double percent)
    {
        var controls = GpuSensors(SensorType.Control);
        if (index < 0 || index >= controls.Count || controls[index].Control is not { } control)
        {
            return false;
        }

        // NVIDIA never stops the fans in manual mode (0 % is raised to its ~30 % floor): for 0 % hand the
        // fan back to the driver, whose automatic mode parks them (zero-fan) while the card is cool
        if (percent < 1)
        {
            if (!_gpuApplied.TryGetValue(index, out var prev) || prev >= 0 || DateTime.UtcNow - _gpuLastWrite >= TimeSpan.FromSeconds(10))
            {
                control.SetDefault();
                _gpuApplied[index] = -1;
                _gpuLastWrite = DateTime.UtcNow;
            }

            return true;
        }

        var value = (float)Math.Round(Math.Clamp(percent, control.MinSoftwareValue, control.MaxSoftwareValue));
        if (_gpuApplied.TryGetValue(index, out var last) && last == value && DateTime.UtcNow - _gpuLastWrite < TimeSpan.FromSeconds(10))
        {
            return true;
        }

        control.SetSoftware(value);
        _gpuApplied[index] = value;
        _gpuLastWrite = DateTime.UtcNow;
        return true;
    }

    public int? GpuFanRpm(int index)
    {
        var fans = GpuSensors(SensorType.Fan);
        return index >= 0 && index < fans.Count && fans[index].Value is float v ? (int)Math.Round(v) : null;
    }

    /// <summary>
    /// The speed the driver is running a GPU fan at while it is handed back to automatic (a 0 % request):
    /// the fan may still spin there, so the requested 0 % is not what the card does. null when we control it.
    /// </summary>
    public double? GpuFanAutoPercent(int index)
    {
        if (!_gpuApplied.TryGetValue(index, out var applied) || applied >= 0)
        {
            return null;
        }

        var controls = GpuSensors(SensorType.Control);
        return index >= 0 && index < controls.Count && controls[index].Value is float v ? v : null;
    }

    public bool HasGpuFans => GpuSensors(SensorType.Control).Count > 0;

    /// <summary>Hands the NVIDIA fans back to the driver (automatic).</summary>
    public void ResetGpuFans()
    {
        foreach (var sensor in GpuSensors(SensorType.Control))
        {
            try
            {
                sensor.Control?.SetDefault();
            }
            catch
            {
                // ignore
            }
        }

        _gpuApplied.Clear();
    }

    /// <summary>
    /// Reads CPU/GPU hardware (call once per tick, before the curves). Hardware that does not feed the radiator is read
    /// every <see cref="SlowSeconds"/> seconds, but every second again while it is hot (75 °C or more) or its temperature jumps.
    /// </summary>
    public void Update()
    {
        var now = DateTime.UtcNow;
        var fresh = new Dictionary<string, (string Name, double? Value)>(_values.Count + 8, StringComparer.OrdinalIgnoreCase);

        foreach (var hw in _computer.Hardware)
        {
            if (!_hwState.TryGetValue(hw, out var state))
            {
                _hwState[hw] = state = new HwState();
            }

            var due = SlowSeconds <= 1 || IsForcedFast(hw) || now < state.FastUntil || (now - state.LastUpdate).TotalSeconds >= SlowSeconds - 0.25;
            if (due)
            {
                var mark = PhaseTimings.Now();
                var values = new Dictionary<string, (string Name, double? Value)>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    hw.Update();
                    Collect(hw, values);
                    foreach (var sub in hw.SubHardware)
                    {
                        sub.Update();
                        Collect(sub, values);
                    }
                }
                catch
                {
                    values.Clear(); // a hardware read error leaves its sensors missing (fail-safe)
                }

                Timings?.Add("sensors." + ShortName(hw), mark);
                state.Values = values;
                state.LastUpdate = now;

                var max = values.Values.Where(v => v.Value is not null).Select(v => v.Value!.Value).DefaultIfEmpty(double.NaN).Max();
                if (!double.IsNaN(max) && (max >= 75 || (state.LastMax is double previous && Math.Abs(max - previous) >= 3)))
                {
                    state.FastUntil = now + TimeSpan.FromSeconds(10);
                }

                state.LastMax = double.IsNaN(max) ? null : max;
            }

            foreach (var kv in state.Values)
            {
                fresh[kv.Key] = kv.Value;
            }
        }

        foreach (var device in _corsair)
        {
            var prefix = $"corsair/{device.Kind.ToString().ToLowerInvariant()}/temperature/";
            foreach (var t in device.Device.TemperatureSensors)
            {
                fresh[prefix + t.Channel] = ($"{device.Kind} {t.Name}", device.Healthy ? t.TemperatureCelsius : null);
            }
        }

        AddAutomaticSensors(fresh);

        // sorted once here instead of on every All() call (several per second)
        var sorted = new List<(string Id, string Name, double? Value)>(fresh.Count);
        foreach (var kv in fresh)
        {
            sorted.Add((kv.Key, kv.Value.Name, kv.Value.Value));
        }

        sorted.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        _values = fresh;
        _sorted = sorted;
    }

    /// <summary>Hardware-independent sensor ids for the default curves: the app picks the right CPU, GPU and liquid sensor.</summary>
    public const string AutoCpu = "auto:cpu";
    public const string AutoGpu = "auto:gpu";
    public const string AutoLiquid = "auto:liquid";

    private static void AddAutomaticSensors(Dictionary<string, (string Name, double? Value)> values)
    {
        double? cpu = null, gpu = null, liquid = null;
        double? anyCpu = null, anyGpu = null, anyLiquid = null;
        foreach (var (id, (name, value)) in values)
        {
            if (value is null)
            {
                continue;
            }

            if (id.Contains("cpu/", StringComparison.OrdinalIgnoreCase))
            {
                anyCpu = Math.Max(anyCpu ?? double.MinValue, value.Value);
                if (name.Contains("Package", StringComparison.OrdinalIgnoreCase) || name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) || name.Contains("Tdie", StringComparison.OrdinalIgnoreCase))
                {
                    cpu ??= value;
                }
            }
            else if (id.StartsWith("/gpu-", StringComparison.OrdinalIgnoreCase))
            {
                anyGpu ??= value;
                if (name.Contains("Core", StringComparison.OrdinalIgnoreCase) && !name.Contains("Hot", StringComparison.OrdinalIgnoreCase))
                {
                    gpu ??= value;
                }
            }
            else if (id.StartsWith("corsair/", StringComparison.OrdinalIgnoreCase) && id.Contains("/temperature/", StringComparison.OrdinalIgnoreCase))
            {
                anyLiquid = Math.Max(anyLiquid ?? double.MinValue, value.Value);
                if (id.StartsWith("corsair/link/", StringComparison.OrdinalIgnoreCase))
                {
                    liquid = Math.Max(liquid ?? double.MinValue, value.Value);
                }
            }
        }

        values[AutoCpu] = ("CPU (automático)", cpu ?? anyCpu);
        values[AutoGpu] = ("GPU (automático)", gpu ?? anyGpu);
        values[AutoLiquid] = ("Líquido (automático)", liquid ?? anyLiquid);
    }

    // "id" -> "hardware name sensor name", built once per sensor instead of every second
    private readonly Dictionary<ISensor, (string Id, string Name)> _labels = new();

    private void Collect(IHardware hw, Dictionary<string, (string Name, double? Value)> into)
    {
        foreach (var sensor in hw.Sensors)
        {
            if (sensor.SensorType != SensorType.Temperature)
            {
                continue;
            }

            if (!_labels.TryGetValue(sensor, out var label))
            {
                label = (sensor.Identifier.ToString(), $"{hw.Name} {sensor.Name}");
                _labels[sensor] = label;
            }

            into[label.Id] = (label.Name, sensor.Value);
        }
    }

    private readonly Dictionary<string, double?> _extras = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>CPU/GPU power, load and clocks (only for the study log; not usable by curves).</summary>
    public IReadOnlyDictionary<string, double?> Extras()
    {
        var map = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
        foreach (var hw in _computer.Hardware)
        {
            foreach (var s in hw.Sensors.Where(s => s.SensorType is SensorType.Power or SensorType.Load or SensorType.Clock))
            {
                map[$"{s.SensorType}:{hw.HardwareType}:{s.Name}"] = s.Value;
            }
        }

        return map;
    }

    public double? Get(string sensorId) => _values.TryGetValue(sensorId, out var v) ? v.Value : null;

    /// <summary>All temperature sensors seen in the last update, by name (read-only snapshot).</summary>
    public IReadOnlyList<(string Id, string Name, double? Value)> All() => _sorted;

    public string NameOf(string sensorId) => _values.TryGetValue(sensorId, out var v) ? v.Name : sensorId;

    public void Dispose()
    {
        try
        {
            _computer.Close();
        }
        catch
        {
            // ignore
        }
    }
}
