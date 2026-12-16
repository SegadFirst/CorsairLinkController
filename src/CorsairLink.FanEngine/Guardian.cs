namespace CorsairLink.FanEngine;

/// <summary>Watchdog thresholds (fans.json "guardian").</summary>
public sealed class GuardianConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>Liquid at or above this: radiator and pump to 100 % until it drops to <see cref="LiquidClear"/>.</summary>
    public double LiquidWarning { get; set; } = 42;
    public double LiquidClear { get; set; } = 40;

    /// <summary>CPU at or above this for a few seconds: radiator and pump to 100 % until <see cref="CpuClear"/>.</summary>
    public double CpuCritical { get; set; } = 95;
    public double CpuClear { get; set; } = 88;

    /// <summary>Pump below this RPM (while asked for at least 50 %): critical, every fan to 100 %.</summary>
    public int PumpMinRpm { get; set; } = 1000;

    /// <summary>A fan asked for at least 35 % but reporting 0 RPM this long is considered stopped.</summary>
    public double StallSeconds { get; set; } = 10;

    /// <summary>
    /// Beast mode: in normal operation every fan stays under its cap (maxPercent); when a risk shows up,
    /// all ventilation (case, radiator, pump, graphics card) goes to 100 % ignoring the caps.
    /// </summary>
    public bool BeastEnabled { get; set; } = true;
    public double BeastCpu { get; set; } = 92;
    public double BeastGpu { get; set; } = 80;
    public double BeastLiquid { get; set; } = 38;

    /// <summary>A temperature must stay above its threshold this long to trigger (ignores spikes).</summary>
    public double BeastTriggerSeconds { get; set; } = 8;

    /// <summary>Beast mode lasts at least this long once triggered.</summary>
    public double BeastMinSeconds { get; set; } = 60;

    /// <summary>To leave, everything must stay this many degrees under its threshold (liquid: a third of it) for <see cref="BeastClearSeconds"/>.</summary>
    public double BeastClearMargin { get; set; } = 6;
    public double BeastClearSeconds { get; set; } = 30;
}

/// <summary>Beast mode state for the UI.</summary>
public sealed record BeastState(bool Active, bool Manual, string? Reason, DateTime? Since);

public enum AlertLevel
{
    Info,
    Warning,
    Critical,
}

/// <summary>An active problem: what happened and what the watchdog is doing about it.</summary>
public sealed record GuardianAlert(string Key, AlertLevel Level, string Title, string Detail, string? Action, DateTime Since);

/// <summary>Inputs of one watchdog evaluation.</summary>
public sealed record GuardianInput(
    IReadOnlyList<ControlOutput> Outputs,
    Func<ControlConfig, int?> Rpm,
    double? CpuTemperature,
    double? LiquidTemperature,
    IReadOnlyList<(string Name, bool Healthy)> Devices,
    double? GpuTemperature = null);

/// <summary>
/// Rule-based watchdog: looks at temperatures, pump and fan RPM, sensors and controllers every tick,
/// raises alerts and returns minimum speeds that override the curves while a problem lasts.
/// Never lowers a speed: it can only add cooling.
/// </summary>
public sealed class Guardian
{
    private const double CpuHoldSeconds = 3;
    private const double PumpHoldSeconds = 5;
    private readonly Dictionary<string, double> _pendingSince = new();
    private readonly Dictionary<string, GuardianAlert> _active = new();
    private bool _liquidHot;
    private bool _cpuHot;
    private double? _beastSince;
    private DateTime? _beastSinceTime;
    private string? _beastReason;

    /// <summary>Beast mode forced by the user (until switched off).</summary>
    public bool ManualBeast { get; set; }

    public BeastState Beast => new(_beastSince is not null || ManualBeast, ManualBeast, ManualBeast ? "Activado a mano" : _beastReason, _beastSinceTime);

    public Guardian(GuardianConfig config)
    {
        Config = config;
    }

    public GuardianConfig Config { get; }

    public IReadOnlyList<GuardianAlert> Alerts => _active.Values.OrderByDescending(a => a.Level).ThenBy(a => a.Since).ToList();

    /// <summary>Alerts that appeared in the last evaluation (to notify once).</summary>
    public IReadOnlyList<GuardianAlert> NewAlerts { get; private set; } = Array.Empty<GuardianAlert>();

    /// <summary>Evaluates the rules; returns the minimum percent per control (only for controls that must be boosted).</summary>
    public IReadOnlyDictionary<ControlConfig, (double Percent, string Reason)> Evaluate(GuardianInput input, double now)
    {
        var raised = new Dictionary<string, GuardianAlert>();
        var boosts = new Dictionary<ControlConfig, (double, string)>();

        if (!Config.Enabled)
        {
            Commit(raised);
            return boosts;
        }

        var controls = input.Outputs.Select(o => o.Control).ToList();
        var cooling = controls.Where(c => c.IsPump || c.Device == DeviceKind.Link).ToList(); // radiator fans + pump

        void Boost(IEnumerable<ControlConfig> targets, string reason)
        {
            foreach (var c in targets)
            {
                boosts[c] = (100, reason);
            }
        }

        // liquid too hot (with hysteresis)
        if (input.LiquidTemperature is double liquid)
        {
            _liquidHot = _liquidHot ? liquid > Config.LiquidClear : liquid >= Config.LiquidWarning;
            if (_liquidHot)
            {
                Raise(raised, "liquid", AlertLevel.Warning, "Líquido caliente", $"{liquid:0.0} °C (límite {Config.LiquidWarning:0} °C)", "Radiador y bomba al 100 %");
                Boost(cooling, "líquido caliente");
            }
        }

        // CPU critical for a few seconds (with hysteresis)
        if (input.CpuTemperature is double cpu)
        {
            var over = cpu >= Config.CpuCritical && Held("cpu", true, now, CpuHoldSeconds);
            if (cpu < Config.CpuCritical)
            {
                Held("cpu", false, now, CpuHoldSeconds);
            }

            _cpuHot = _cpuHot ? cpu > Config.CpuClear : over;
            if (_cpuHot)
            {
                Raise(raised, "cpu", AlertLevel.Critical, "CPU muy caliente", $"{cpu:0} °C (límite {Config.CpuCritical:0} °C)", "Radiador y bomba al 100 %");
                Boost(cooling, "CPU muy caliente");
            }
        }

        foreach (var output in input.Outputs)
        {
            var control = output.Control;
            var rpm = input.Rpm(control);

            // pump stopped or too slow
            if (control.IsPump)
            {
                var slow = output.Percent >= 50 && rpm is int r && r < Config.PumpMinRpm;
                if (Held($"pump:{control.Name}", slow, now, PumpHoldSeconds))
                {
                    Raise(raised, $"pump:{control.Name}", AlertLevel.Critical, "Bomba parada o lenta", $"{control.Name}: {rpm} RPM con {output.Percent:0} %", "Todos los ventiladores al 100 %");
                    Boost(controls, "bomba lenta");
                }

                continue;
            }

            // fan stopped while it should spin: the fans sharing its curve compensate
            var stalled = output.Percent >= 35 && rpm == 0;
            if (Held($"stall:{control.Name}", stalled, now, Config.StallSeconds))
            {
                var partners = controls.Where(c => !ReferenceEquals(c, control) && !c.IsPump && c.Curve == control.Curve).ToList();
                Raise(raised, $"stall:{control.Name}", AlertLevel.Warning, "Ventilador parado", $"{control.Name}: 0 RPM con {output.Percent:0} %",
                    partners.Count > 0 ? $"Compensan al 100 %: {string.Join(", ", partners.Select(p => p.Name))}" : "Revisa el cable o el ventilador");
                Boost(partners, $"compensa a {control.Name}");
            }

            if (output.FailSafe)
            {
                Raise(raised, $"sensor:{control.Name}", AlertLevel.Warning, "Sensor sin dato", $"{control.Name}: {output.Reason}", "Ese ventilador va al 100 %");
            }
        }

        foreach (var (name, healthy) in input.Devices.Where(d => !d.Healthy))
        {
            Raise(raised, $"device:{name}", AlertLevel.Critical, "Controlador sin respuesta", name, "Reintentando la conexión");
        }

        // beast mode: everything to 100 % (caps ignored) while a risk lasts
        if (EvaluateBeast(input, raised, now) is { } beastReason)
        {
            Raise(raised, "beast", AlertLevel.Critical, "Modo bestia", beastReason, "Toda la ventilación al 100 %");
            Boost(controls, "modo bestia");
        }

        Commit(raised);
        return boosts;
    }

    /// <summary>Returns the reason while beast mode is on, null otherwise.</summary>
    private string? EvaluateBeast(GuardianInput input, Dictionary<string, GuardianAlert> raised, double now)
    {
        if (ManualBeast)
        {
            return "Activado a mano";
        }

        if (!Config.BeastEnabled)
        {
            _beastSince = null;
            return null;
        }

        string? trigger = null;
        if (input.CpuTemperature is double cpu && Held("beast:cpu", cpu >= Config.BeastCpu, now, Config.BeastTriggerSeconds))
        {
            trigger = $"CPU {cpu:0} °C (≥ {Config.BeastCpu:0} °C {Config.BeastTriggerSeconds:0} s)";
        }
        else if (input.GpuTemperature is double gpu && Held("beast:gpu", gpu >= Config.BeastGpu, now, Config.BeastTriggerSeconds))
        {
            trigger = $"GPU {gpu:0} °C (≥ {Config.BeastGpu:0} °C {Config.BeastTriggerSeconds:0} s)";
        }
        else if (input.LiquidTemperature is double liquid && liquid >= Config.BeastLiquid)
        {
            trigger = $"Líquido {liquid:0.0} °C (≥ {Config.BeastLiquid:0} °C)";
        }
        else if (raised.Values.FirstOrDefault(a => a.Level == AlertLevel.Critical && a.Key != "beast") is { } critical)
        {
            trigger = critical.Title;
        }

        if (input.CpuTemperature is double c && c < Config.BeastCpu)
        {
            Held("beast:cpu", false, now, 0);
        }

        if (input.GpuTemperature is double g && g < Config.BeastGpu)
        {
            Held("beast:gpu", false, now, 0);
        }

        if (trigger is not null)
        {
            if (_beastSince is null)
            {
                _beastSince = now;
                _beastSinceTime = DateTime.Now;
            }

            _beastReason = trigger;
            Held("beast:calm", false, now, 0);
            return trigger;
        }

        if (_beastSince is null)
        {
            return null;
        }

        // leave only after the minimum time and when everything is clearly calm for a while
        var calm = (input.CpuTemperature ?? 0) < Config.BeastCpu - Config.BeastClearMargin
            && (input.GpuTemperature ?? 0) < Config.BeastGpu - Config.BeastClearMargin
            && (input.LiquidTemperature ?? 0) < Config.BeastLiquid - Config.BeastClearMargin / 3;
        var calmLongEnough = Held("beast:calm", calm, now, Config.BeastClearSeconds);
        if (now - _beastSince.Value >= Config.BeastMinSeconds && calmLongEnough)
        {
            _beastSince = null;
            _beastSinceTime = null;
            _beastReason = null;
            return null;
        }

        return _beastReason + " · esperando a que baje";
    }

    /// <summary>True when the condition has held continuously for the given time.</summary>
    private bool Held(string key, bool condition, double now, double seconds)
    {
        if (!condition)
        {
            _pendingSince.Remove(key);
            return false;
        }

        if (!_pendingSince.TryGetValue(key, out var since))
        {
            _pendingSince[key] = since = now;
        }

        return now - since >= seconds;
    }

    private void Raise(Dictionary<string, GuardianAlert> raised, string key, AlertLevel level, string title, string detail, string? action)
    {
        var since = _active.TryGetValue(key, out var existing) ? existing.Since : DateTime.Now;
        raised[key] = new GuardianAlert(key, level, title, detail, action, since);
    }

    private void Commit(Dictionary<string, GuardianAlert> raised)
    {
        NewAlerts = raised.Values.Where(a => !_active.ContainsKey(a.Key)).ToList();
        _active.Clear();
        foreach (var kv in raised)
        {
            _active[kv.Key] = kv.Value;
        }
    }
}
