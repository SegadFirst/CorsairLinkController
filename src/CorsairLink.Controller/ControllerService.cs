using CorsairLink.FanEngine;
using CorsairLink.Lighting;
using System.Diagnostics;
using Engine = CorsairLink.FanEngine.FanEngine;

namespace CorsairLink.Controller;

public sealed record ControlStatus(string Name, string Curve, double? CurvePercent, double Percent, int? Rpm, bool FailSafe, string? Reason, string? Boost = null);

public sealed record SensorStatus(string Id, string Name, double? Value);

public sealed record ControllerStatus(
    DateTime Time,
    IReadOnlyList<ControlStatus> Controls,
    IReadOnlyList<SensorStatus> Sensors,
    IReadOnlyList<string> Devices,
    string? Problem,
    IReadOnlyDictionary<string, CurveValue> Curves,
    IReadOnlyList<SensorStatus> AllSensors,
    IReadOnlyList<GuardianAlert> Alerts,
    IReadOnlyList<string> Events,
    BeastState Beast);

/// <summary>
/// The fan control loop (1 s): read temperatures, evaluate the curves, set the speeds, refresh the controllers.
/// Also hosts the lighting (lighting.json, reloaded live when it changes).
/// </summary>
public sealed class ControllerService : IDisposable
{
    private const string LOG = "Controller";
    private readonly FileLogger _logger;
    private volatile Engine _engine;
    private Guardian _guardian;
    private readonly List<string> _events = new();
    private readonly Dictionary<DeviceKind, DateTime> _lastReconnect = new();

    /// <summary>New watchdog alerts (UI thread subscribes to notify).</summary>
    public event Action<GuardianAlert>? AlertRaised;
    private volatile LightingConfig? _lightingConfig;
    private readonly GpuLightingDevice? _gpuLighting;

    /// <summary>Model of the graphics card whose lighting can be controlled (null if none).</summary>
    public string? GpuRgbModel => _gpuLighting?.Model;
    private readonly LcdService _lcd;
    public FanTools Fans { get; }
    private (DeviceKind, int, int) _lastOverrideLogged;
    private readonly StudyMode _study;

    /// <summary>RPM of any Corsair channel (configured or not).</summary>
    public int? ChannelRpm(DeviceKind kind, int channel) => kind == DeviceKind.Gpu
        ? _sensors.GpuFanRpm(channel)
        : Find(kind)?.Device.SpeedSensors.FirstOrDefault(s => s.Channel == channel)?.Rpm;

    /// <summary>Fans the controllers see that fans.json does not control and the user has not set aside.</summary>
    public List<NewFan> UnconfiguredFans()
    {
        var config = _engine.Config;
        var ignored = FanTools.Ignored();
        var list = new List<NewFan>();
        foreach (var device in _devices)
        {
            foreach (var s in device.Device.SpeedSensors)
            {
                if (!s.SupportsControl || config.Controls.Any(c => c.Device == device.Kind && c.Channel == s.Channel) || ignored.Contains(FanTools.Key(device.Kind, s.Channel)))
                {
                    continue;
                }

                // a Commander port with nothing plugged in reads 0 rpm; LINK only lists what is connected
                if (device.Kind == DeviceKind.Core && (s.Rpm ?? 0) <= 0)
                {
                    continue;
                }

                var suggested = device.Kind == DeviceKind.Link
                    ? config.Controls.FirstOrDefault(c => c.Device == DeviceKind.Link && !c.IsPump)?.Curve
                    : config.Controls.FirstOrDefault(c => c.Device == DeviceKind.Core)?.Curve;
                list.Add(new NewFan(device.Kind.ToString().ToLowerInvariant(), s.Channel, s.Rpm, suggested ?? config.Curves.FirstOrDefault()?.Name ?? ""));
            }
        }

        return list;
    }
    public LcdService Lcd => _lcd;

    // --- resource settings ---
    private readonly PhaseTimings _timings = new();
    private PerformanceSettings _perf = new();

    public PerformanceSettings Performance => _perf;

    /// <summary>CPU/GPU hardware that is always read every second because it feeds the radiator (LINK fans and pump).</summary>
    public IReadOnlyList<string> ForcedFastSensors => _sensors.ForcedFastHardware();

    public IReadOnlyList<string> ReadableHardware => _sensors.ReadableHardware();

    private void UpdateFastSensors(FanConfig config) =>
        _sensors.SetFastSensors(config.SensorsUsedBy(c => c.Device == DeviceKind.Link));

    public void ApplyPerformance(PerformanceSettings settings)
    {
        settings.Normalized().Save();
        var fpsChanged = settings.LightingFps != _perf.LightingFps;
        _perf = settings;
        _sensors.SlowSeconds = settings.SensorSeconds;
        LightingGroup.GlobalFpsCap = settings.LightingFps;
        _logger.Info("Perf", $"Settings: CPU/GPU sensors every {settings.SensorSeconds} s (radiator sensors every second), lighting up to {settings.LightingFps} fps.");
        if (fpsChanged)
        {
            ReloadLighting(); // the renderers take their frame interval when they are created
        }
    }

    private double? LiquidTemperature() =>
        _sensors.Get("corsair/link/temperature/14") ?? _sensors.All().Where(s => s.Id.StartsWith("corsair/link/temperature/", StringComparison.OrdinalIgnoreCase)).Select(s => s.Value).FirstOrDefault();

    private LcdValues LcdValuesNow()
    {
        var beast = _guardian.Beast;
        var sensors = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _sensors.All())
        {
            sensors[s.Id] = s.Value;
        }

        return new LcdValues(LiquidTemperature(), CpuTemperature(), GpuTemperature(), beast.Active ? beast.Reason ?? "Ventilación al 100 %" : null, sensors);
    }

    private IEnumerable<ILightingDevice> LightingDevices =>
        _devices.Select(d => d.Device).OfType<ILightingDevice>().Concat(_gpuLighting is null ? Enumerable.Empty<ILightingDevice>() : new ILightingDevice[] { _gpuLighting });
    private bool _sensorsPublished;
    private readonly SensorHub _sensors;
    private volatile List<CorsairDevice> _devices;
    private DateTime _lastDiscovery = DateTime.UtcNow;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Dictionary<string, DateTime> _lastLogged = new();
    private FileSystemWatcher? _lightingWatcher;
    private System.Threading.Timer? _lightingReloadTimer;
    private volatile ControllerStatus? _status;

    public ControllerService(FileLogger logger, FanConfig config)
    {
        _logger = logger;
        _engine = new Engine(config);
        _guardian = new Guardian(config.Guardian);

        foreach (var error in config.Validate())
        {
            _logger.Error(LOG, $"fans.json: {error} (the affected fans will run at 100 %)");
        }

        var lighting = LightingConfig.Load(logger);
        _lightingConfig = lighting;
        _devices = CorsairDevices.Connect(logger, lighting);
        _sensors = new SensorHub(logger);
        _sensors.Timings = _timings;
        _perf = PerformanceSettings.Load();
        _sensors.SlowSeconds = _perf.SensorSeconds;
        LightingGroup.GlobalFpsCap = _perf.LightingFps;
        UpdateFastSensors(config);
        _sensors.SetCorsairDevices(_devices);

        foreach (var control in config.Controls.Where(c => c.Enabled && c.Device != DeviceKind.Gpu && Find(c.Device) is null))
        {
            _logger.Error(LOG, $"Control '{control.Name}': {control.Device} controller not connected.");
        }

        if (config.Controls.Any(c => c.Enabled && c.Device == DeviceKind.Gpu) && !_sensors.HasGpuFans)
        {
            _logger.Error(LOG, "GPU fan controls configured but no NVIDIA fan control found.");
        }

        try
        {
            if (MsiGpuRgb.Find() is { } rgb)
            {
                _gpuLighting = new GpuLightingDevice(rgb, logger);
                _gpuLighting.ApplyLighting(lighting?.GpuLighting == true ? lighting.Settings : null);
                _logger.Info("GPU RGB", $"{rgb.Model} found (lighting {(lighting?.GpuLighting == true ? "on" : "off until enabled")}).");
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("GPU RGB", "Graphics card lighting not available.", ex);
        }

        StartLightingWatcher();
        WriteLightingZones();

        Fans = new FanTools(logger);
        _study = new StudyMode(logger);
        _thread = new Thread(Run) { IsBackground = true, Name = "Fan control loop", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _lcd = new LcdService(logger, LcdValuesNow);
    }

    public ControllerStatus? Status => _status;

    private CorsairDevice? Find(DeviceKind kind) => _devices.FirstOrDefault(d => d.Kind == kind);

    /// <summary>Live LED colors per lighting zone, as hex "RRGGBB..." (what is being sent to the controllers).</summary>
    public Dictionary<string, string> ZoneColorsHex()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in LightingDevices)
        {
            foreach (var (zone, rgb) in device.SnapshotZoneColors())
            {
                result[zone] = Convert.ToHexString(rgb);
            }
        }

        return result;
    }

    /// <summary>A copy of the fan configuration in use, to edit.</summary>
    public FanConfig EditableConfig() => _engine.Config.Clone();

    /// <summary>Validates, saves fans.json and switches the loop to it (speeds continue from where they are).</summary>
    public IReadOnlyList<string> ApplyFanConfig(FanConfig config)
    {
        var errors = config.Validate();
        if (errors.Count > 0)
        {
            return errors;
        }

        config.Save(AppPaths.FanConfigPath);
        var engine = new Engine(config);
        engine.SeedFrom(_engine);
        _engine = engine;
        UpdateFastSensors(config);
        _guardian = new Guardian(config.Guardian) { ManualBeast = _manualBeast };
        _logger.Info(LOG, $"Fan configuration applied: {config.Controls.Count} controls, {config.Curves.Count} curves.");
        return errors;
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        var next = clock.Elapsed;

        while (!_stop.IsSet)
        {
            try
            {
                var tickMark = PhaseTimings.Now();
                Tick(clock.Elapsed.TotalSeconds);
                _timings.Add("tick", tickMark);
                if (_timings.TryReport(TimeSpan.FromSeconds(60)) is { } line)
                {
                    _logger.Info("Perf", line);
                }
            }
            catch (Exception ex)
            {
                LogLimited("tick", () => _logger.Error(LOG, "Control loop error", ex));
            }

            next += TimeSpan.FromSeconds(1);
            var wait = next - clock.Elapsed;
            if (wait < TimeSpan.Zero)
            {
                next = clock.Elapsed; // fell behind: don't burst
                wait = TimeSpan.Zero;
            }

            _stop.Wait(wait);
        }
    }

    private void Tick(double now)
    {
        var phase = PhaseTimings.Now();
        _sensors.Update();
        ApplyTemperatureLighting();
        _timings.Add("sensors", phase);
        phase = PhaseTimings.Now();
        var engine = _engine;
        var outputs = engine.Tick(_sensors, now);

        // watchdog: may raise speeds (never lowers them) while a problem lasts
        var guardian = _guardian;
        _study.Poll();
        if (_study.Active)
        {
            // study: no guardian boosts at all (they would spoil the data); only a hard emergency stop
            var emergency = _study.Emergency(CpuTemperature(), GpuTemperature(), LiquidTemperature());
            outputs = outputs.Select(o => emergency ? o with { Percent = 100 } : o).ToList();
            _boostReasons = emergency ? outputs.ToDictionary(o => o.Control.Name, _ => "emergencia del estudio", StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
            goto Apply;
        }

        var boosts = guardian.Evaluate(new GuardianInput(
            outputs,
            Rpm,
            CpuTemperature(),
            LiquidTemperature(),
            _devices.Select(d => (d.Device.Name, d.Healthy)).ToList(),
            GpuTemperature()), now);
        outputs = outputs.Select(o => boosts.TryGetValue(o.Control, out var b) && b.Percent > o.Percent ? o with { Percent = b.Percent } : o).ToList();
        _boostReasons = boosts.ToDictionary(kv => kv.Key.Name, kv => kv.Value.Reason, StringComparer.OrdinalIgnoreCase);

        foreach (var alert in guardian.NewAlerts)
        {
            AddEvent($"{alert.Title}: {alert.Detail}{(alert.Action is null ? string.Empty : $" → {alert.Action}")}");
            (alert.Level == AlertLevel.Critical ? (Action<string, string>)_logger.Error : _logger.Warning)("Guardian", $"{alert.Title}: {alert.Detail}. {alert.Action}");
            AlertRaised?.Invoke(alert);
        }

    Apply:
        _timings.Add("engine", phase);
        phase = PhaseTimings.Now();
        ReconnectUnhealthyDevices();
        DiscoverMissingDevices();

        foreach (var output in outputs)
        {
            if (Fans.IsOverridden(output.Control.Device, output.Control.Channel))
            {
                continue; // a test/calibration holds this channel
            }

            if (output.Control.Device == DeviceKind.Gpu)
            {
                try
                {
                    if (!_sensors.SetGpuFan(output.Control.Channel, output.Percent))
                    {
                        LogLimited($"gpu:{output.Control.Name}", () => _logger.Error(LOG, $"GPU fan {output.Control.Channel} not available for '{output.Control.Name}'."));
                    }
                }
                catch (Exception ex)
                {
                    LogLimited($"gpu:{output.Control.Name}", () => _logger.Error(LOG, $"Could not set GPU fan '{output.Control.Name}'", ex));
                }

                continue;
            }

            var device = Find(output.Control.Device);
            if (device is null)
            {
                continue;
            }

            try
            {
                device.Device.SetChannelPower(output.Control.Channel, (int)Math.Round(output.Percent));
            }
            catch (Exception ex)
            {
                LogLimited($"set:{output.Control.Name}", () => _logger.Error(LOG, $"Could not set '{output.Control.Name}' ({output.Control.Device} channel {output.Control.Channel})", ex));
            }

            if (output.FailSafe)
            {
                LogLimited($"failsafe:{output.Control.Name}", () => _logger.Warning(LOG, $"'{output.Control.Name}' at 100 % (fail-safe): {output.Reason}"));
            }
        }

        // study mode: holds from study.json (never while beast mode protects the PC)
        if (!_study.EmergencyActive)
        {
            foreach (var hold in _study.Holds)
            {
                Fans.Override(hold.Kind, hold.Channel, hold.Percent, TimeSpan.FromSeconds(4));
            }
        }
        else
        {
            foreach (var hold in _study.Holds)
            {
                Fans.ClearOverride(hold.Kind, hold.Channel);
            }
        }

        foreach (var (kind, channel, percent) in Fans.ActiveOverrides())
        {
            try
            {
                if (kind == DeviceKind.Gpu)
                {
                    if (!_sensors.SetGpuFan(channel, percent))
                    {
                        LogLimited("override-gpu", () => _logger.Error(LOG, $"Override: GPU fan {channel} not available"));
                    }
                    else if (_lastOverrideLogged != (kind, channel, percent))
                    {
                        _lastOverrideLogged = (kind, channel, percent);
                        _logger.Info(LOG, $"Holding GPU fan {channel} at {percent} % (test/calibration).");
                    }

                    continue;
                }

                var dev = Find(kind);
                if (dev is null)
                {
                    LogLimited($"override-missing:{kind}", () => _logger.Error(LOG, $"Override: no {kind} device"));
                    continue;
                }

                dev.Device.SetChannelPower(channel, percent);
                if (_lastOverrideLogged != (kind, channel, percent))
                {
                    _lastOverrideLogged = (kind, channel, percent);
                    _logger.Info(LOG, $"Holding {kind} channel {channel} at {percent} % (test/calibration).");
                }
            }
            catch (Exception ex)
            {
                LogLimited($"override:{kind}{channel}", () => _logger.Error(LOG, $"Could not hold {kind} channel {channel} at {percent} %", ex));
            }
        }

        _timings.Add("apply", phase);
        phase = PhaseTimings.Now();
        foreach (var device in _devices)
        {
            try
            {
                device.Device.Refresh();
                device.LastRefreshUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                LogLimited($"refresh:{device.Kind}", () => _logger.Error(LOG, $"Refresh failed: {device.Device.Name}", ex));
            }
        }

        _timings.Add("refresh", phase);
        phase = PhaseTimings.Now();
        _status = BuildStatus(outputs, engine);
        _study.Log(_status, _sensors, _study.EmergencyActive);
        _timings.Add("status", phase);

        if (!_sensorsPublished)
        {
            _sensorsPublished = true;
            PublishSensors();
        }
    }

    private int? Rpm(ControlConfig c) => c.Device == DeviceKind.Gpu
        ? _sensors.GpuFanRpm(c.Channel)
        : Find(c.Device)?.Device.SpeedSensors.FirstOrDefault(s => s.Channel == c.Channel)?.Rpm;

    private Dictionary<string, string> _boostReasons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>CPU package (or hottest CPU sensor) for the watchdog.</summary>
    private double? CpuTemperature()
    {
        var cpu = _sensors.All().Where(s => s.Id.Contains("cpu/", StringComparison.OrdinalIgnoreCase) && s.Value is not null).ToList();
        return cpu.FirstOrDefault(s => s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase)).Value ?? cpu.Select(s => s.Value).Max();
    }

    /// <summary>GPU core temperature for the watchdog.</summary>
    private double? GpuTemperature() =>
        _sensors.Get("/gpu-nvidia/0/temperature/0")
        ?? _sensors.All().Where(s => s.Id.StartsWith("/gpu-", StringComparison.OrdinalIgnoreCase) && s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)).Select(s => s.Value).FirstOrDefault();

    /// <summary>Beast mode by hand (all ventilation to 100 %) until switched off.</summary>
    public void SetManualBeast(bool on)
    {
        _guardian.ManualBeast = on;
        _manualBeast = on;
        AddEvent(on ? "Modo bestia activado a mano" : "Modo bestia manual desactivado");
        _logger.Info(LOG, on ? "Beast mode on (manual)." : "Beast mode off (manual).");
    }

    private bool _manualBeast;

    private void AddEvent(string text)
    {
        lock (_events)
        {
            _events.Insert(0, $"{DateTime.Now:HH:mm:ss} {text}");
            if (_events.Count > 30)
            {
                _events.RemoveAt(_events.Count - 1);
            }
        }
    }

    /// <summary>
    /// A controller that fans.json uses but that is not connected (at boot the LINK hub can still be starting up and
    /// show as "NO_NAME"): look for it again every 10 s.
    /// </summary>
    private void DiscoverMissingDevices()
    {
        var have = _devices.Select(d => d.Kind).ToHashSet();
        var missing = _engine.Config.Controls.Any(c => c.Enabled && c.Device is DeviceKind.Core or DeviceKind.Link && !have.Contains(c.Device));
        if (!missing || DateTime.UtcNow - _lastDiscovery < TimeSpan.FromSeconds(10))
        {
            return;
        }

        _lastDiscovery = DateTime.UtcNow;
        try
        {
            var found = CorsairDevices.Connect(_logger, _lightingConfig, have);
            if (found.Count > 0)
            {
                _devices = _devices.Concat(found).ToList();
                _sensors.SetCorsairDevices(_devices);
                foreach (var d in found)
                {
                    AddEvent($"Conectado {d.Device.Name}");
                }
            }
        }
        catch (Exception ex)
        {
            LogLimited("discover", () => _logger.Error(LOG, "Device discovery failed", ex));
        }
    }

    /// <summary>A controller silent for more than 10 s: reconnect it (at most every 30 s).</summary>
    private void ReconnectUnhealthyDevices()
    {
        foreach (var device in _devices.Where(d => !d.Healthy && d.LastRefreshUtc is { } t && DateTime.UtcNow - t > TimeSpan.FromSeconds(10)))
        {
            if (_lastReconnect.TryGetValue(device.Kind, out var last) && DateTime.UtcNow - last < TimeSpan.FromSeconds(30))
            {
                continue;
            }

            _lastReconnect[device.Kind] = DateTime.UtcNow;
            try
            {
                _logger.Warning(LOG, $"Reconnecting {device.Device.Name}…");
                var ok = device.Device.Connect();
                AddEvent(ok ? $"Reconectado {device.Device.Name}" : $"No se pudo reconectar {device.Device.Name}");
                if (ok)
                {
                    device.LastRefreshUtc = DateTime.UtcNow;
                }
            }
            catch (Exception ex)
            {
                _logger.Error(LOG, $"Reconnect failed: {device.Device.Name}", ex);
            }
        }
    }

    /// <summary>Lighting zones with a "temperature" effect: their color follows a sensor (0-100 % of the range).</summary>
    private void ApplyTemperatureLighting()
    {
        var config = _lightingConfig;
        if (config is null)
        {
            return;
        }

        foreach (var group in config.Groups.Where(g => g.Effect == LightingEffect.Controlled && g.TemperatureSource is not null))
        {
            var temperature = _sensors.Get(group.TemperatureSource!);
            foreach (var zone in group.Zones)
            {
                if (temperature is double t)
                {
                    LightingInputs.Set(zone, group.TemperatureToPercent(t));
                }
                else
                {
                    LightingInputs.Set(zone, 100); // unknown temperature: show the "hot" color
                }
            }
        }
    }

    /// <summary>sensors.json: the temperature sensors available to the lighting editor.</summary>
    private void PublishSensors()
    {
        try
        {
            var sensors = _sensors.All().Select(s => new { id = s.Id, name = s.Name }).ToList();
            var path = Path.Combine(LightingConfig.ConfigDirectory, "sensors.json");
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(new { sensors }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.Warning(LOG, "Could not write sensors.json.", ex);
        }
    }

    private ControllerStatus BuildStatus(IReadOnlyList<ControlOutput> outputs, Engine engine)
    {
        var controls = outputs.Select(o =>
        {
            var rpm = Rpm(o.Control);
            var held = Fans.OverridePercent(o.Control.Device, o.Control.Channel);
            // GPU at 0 % is handed to the driver's automatic mode: show the speed it actually runs at
            var driver = held is null && o.Control.Device == DeviceKind.Gpu && o.Percent < 1 ? _sensors.GpuFanAutoPercent(o.Control.Channel) : null;
            var reason = held is not null ? "Fijado por prueba/calibración/estudio" : driver is > 0 ? "Automático del driver (la curva pide 0 %)" : o.Reason;
            return new ControlStatus(o.Control.Name, held is not null ? "prueba" : o.Control.Manual is not null ? "manual" : o.Control.Curve ?? "-", o.CurvePercent, held ?? driver ?? o.Percent, rpm, o.FailSafe, reason,
                _boostReasons.TryGetValue(o.Control.Name, out var boost) ? boost : null);
        }).ToList();

        var sensorIds = engine.Config.Curves.Where(c => c.Source is not null).Select(c => c.Source!).Distinct(StringComparer.OrdinalIgnoreCase);
        var sensors = sensorIds.Select(id => new SensorStatus(id, _sensors.NameOf(id), _sensors.Get(id))).ToList();

        var devices = _devices.Select(d => $"{d.Device.Name}{(d.Healthy ? string.Empty : " (sin respuesta)")}").ToList();
        string? problem = _devices.Count == 0 ? "No se ha conectado ningún controlador Corsair."
            : _devices.Any(d => !d.Healthy) ? "Un controlador no responde."
            : controls.Any(c => c.FailSafe) ? "Algún sensor no está disponible: esos ventiladores van al 100 %."
            : null;

        var all = _sensors.All().Select(s => new SensorStatus(s.Id, s.Name, s.Value)).ToList();
        List<string> events;
        lock (_events)
        {
            events = _events.ToList();
        }

        return new ControllerStatus(DateTime.Now, controls, sensors, devices, problem, engine.LastCurves, all, _guardian.Alerts, events, _guardian.Beast);
    }

    private void LogLimited(string key, Action log)
    {
        lock (_lastLogged)
        {
            if (_lastLogged.TryGetValue(key, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(1))
            {
                return;
            }

            _lastLogged[key] = DateTime.UtcNow;
        }

        log();
    }

    // --- lighting ---

    private void StartLightingWatcher()
    {
        try
        {
            Directory.CreateDirectory(LightingConfig.ConfigDirectory);
            _lightingReloadTimer = new System.Threading.Timer(_ => ReloadLighting(), null, Timeout.Infinite, Timeout.Infinite);
            _lightingWatcher = new FileSystemWatcher(LightingConfig.ConfigDirectory, LightingConfig.FileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            FileSystemEventHandler onChange = (_, _) => _lightingReloadTimer?.Change(400, Timeout.Infinite);
            _lightingWatcher.Changed += onChange;
            _lightingWatcher.Created += onChange;
            _lightingWatcher.Deleted += onChange;
            _lightingWatcher.Renamed += (_, _) => _lightingReloadTimer?.Change(400, Timeout.Infinite);
            _lightingWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            _logger.Warning("Lighting", "Could not watch the lighting settings file.", ex);
        }
    }

    private void ReloadLighting()
    {
        try
        {
            var config = LightingConfig.Load(_logger, out var readOk);
            if (!readOk)
            {
                return;
            }

            _lightingConfig = config;

            foreach (var device in _devices.Select(d => d.Device).OfType<ILightingDevice>())
            {
                device.ApplyLighting(config?.Settings);
            }

            _gpuLighting?.ApplyLighting(config?.GpuLighting == true ? config.Settings : null);

            _logger.Info("Lighting", config is null ? "Lighting turned off by settings." : "Lighting settings applied.");
            WriteLightingZones();
        }
        catch (Exception ex)
        {
            _logger.Warning("Lighting", "Lighting reload failed.", ex);
        }
    }

    private void WriteLightingZones()
    {
        try
        {
            var zones = _devices.Where(d => d.Device is ILightingDevice)
                .SelectMany(d => ((ILightingDevice)d.Device).LightingZoneIds.Select(id => new { id, device = d.Device.Name }))
                .ToList();
            if (_gpuLighting is not null)
            {
                zones.AddRange(_gpuLighting.LightingZoneIds.Select(id => new { id, device = _gpuLighting.Model }));
            }
            if (zones.Count == 0)
            {
                return;
            }

            var path = Path.Combine(LightingConfig.ConfigDirectory, LightingConfig.ZonesFileName);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(new { zones }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.Warning("Lighting", "Could not write zones.json.", ex);
        }
    }

    /// <summary>Stops the loop and hands the controllers back to hardware mode (their stored profile).</summary>
    public void Dispose()
    {
        _lcd.Dispose();
        _stop.Set();
        _thread.Join(TimeSpan.FromSeconds(5));
        _lightingWatcher?.Dispose();
        _lightingReloadTimer?.Dispose();

        foreach (var device in _devices)
        {
            try
            {
                device.Device.Disconnect();
                _logger.Info(LOG, $"Disconnected {device.Device.Name} (hardware mode).");
            }
            catch (Exception ex)
            {
                _logger.Warning(LOG, $"Disconnect failed: {device.Device.Name}", ex);
            }
        }

        _gpuLighting?.Dispose();
        _sensors.ResetGpuFans();
        _logger.Info(LOG, "GPU fans back to automatic.");
        _sensors.Dispose();
    }
}
