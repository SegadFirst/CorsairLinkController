using System.Collections.Concurrent;
using System.Text.Json;
using CorsairLink.FanEngine;

namespace CorsairLink.Controller;

public sealed record NewFan(string Device, int Channel, int? Rpm, string Suggested);

public sealed record CalibrationResult(string Device, int Channel, int StartPercent, int StopPercent, int MaxRpm, int MinRpm, List<int[]> Points);

/// <summary>
/// Fans the controllers report that are not in fans.json (and the user has not set aside), a timed speed
/// override for the direction test, and calibration (start/stop percent, max RPM) of one channel.
/// </summary>
public sealed class FanTools
{
    private readonly ConcurrentDictionary<(DeviceKind Kind, int Channel), (int Percent, DateTime Until)> _overrides = new();
    private readonly FileLogger _logger;
    private static string IgnoredPath => Path.Combine(AppPaths.DataDirectory, "ignored-fans.json");

    public FanTools(FileLogger logger) => _logger = logger;

    public string? Calibrating { get; private set; }

    public static string Key(DeviceKind kind, int channel) => $"{kind.ToString().ToLowerInvariant()}:{channel}";

    public static HashSet<string> Ignored()
    {
        try
        {
            return File.Exists(IgnoredPath) ? new HashSet<string>(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(IgnoredPath)) ?? [], StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static void Ignore(string key)
    {
        var set = Ignored();
        set.Add(key);
        File.WriteAllText(IgnoredPath, JsonSerializer.Serialize(set.ToList()));
    }

    /// <summary>Hold a channel at a speed for a while (over whatever its curve says).</summary>
    public void Override(DeviceKind kind, int channel, int percent, TimeSpan duration) =>
        _overrides[(kind, channel)] = (Math.Clamp(percent, 0, 100), DateTime.UtcNow + duration);

    public bool IsOverridden(DeviceKind kind, int channel) =>
        _overrides.TryGetValue((kind, channel), out var o) && o.Until >= DateTime.UtcNow;

    public int? OverridePercent(DeviceKind kind, int channel) =>
        _overrides.TryGetValue((kind, channel), out var o) && o.Until >= DateTime.UtcNow ? o.Percent : null;

    public void ClearOverride(DeviceKind kind, int channel) => _overrides.TryRemove((kind, channel), out _);

    /// <summary>Called by the control loop after the normal speeds are written.</summary>
    public IEnumerable<(DeviceKind Kind, int Channel, int Percent)> ActiveOverrides()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in _overrides)
        {
            if (kv.Value.Until < now)
            {
                _overrides.TryRemove(kv.Key, out _);
                continue;
            }

            yield return (kv.Key.Kind, kv.Key.Channel, kv.Value.Percent);
        }
    }

    /// <summary>
    /// Like Fan Control's calibration: 100 % until the speed settles (max RPM), then down in steps, each held
    /// until the RPM settles (the full % → RPM table and the lowest % it keeps turning at), then up from
    /// stopped in 2 % steps to find where it starts. Checks the fan really follows the commands. ~2 min.
    /// </summary>
    public async Task<CalibrationResult> Calibrate(DeviceKind kind, int channel, bool isPump, Func<int?> rpm, Action<string, int> progress, CancellationToken ct)
    {
        if (Calibrating is not null)
        {
            throw new InvalidOperationException("Ya hay una calibración en marcha.");
        }

        Calibrating = Key(kind, channel);
        var points = new List<int[]>();
        var key = Calibrating;
        try
        {
            var before = rpm() ?? 0;
            _logger.Info("Calibrate", $"{key}: start (now {before} rpm)");

            // hold a speed until the RPM stops changing (3 readings within 3 % / 40 rpm), up to maxMs
            async Task<int> Settle(int percent, int minMs, int maxMs)
            {
                var started = DateTime.UtcNow;
                var samples = new List<int>();
                while (true)
                {
                    Override(kind, channel, percent, TimeSpan.FromSeconds(10));
                    await Task.Delay(1000, ct);
                    samples.Add(rpm() ?? 0);
                    var elapsed = (DateTime.UtcNow - started).TotalMilliseconds;
                    // the hub refreshes RPM about once a second, so compare a 5 s window:
                    // settled only when it moved less than 3 % (min 40 rpm) across those 5 s
                    if (elapsed >= minMs && samples.Count >= 5)
                    {
                        var last = samples.TakeLast(5).ToList();
                        var drift = Math.Abs(last[^1] - last[0]);
                        if (drift <= Math.Max(40, last.Average() * 0.03) && last.Max() - last.Min() <= Math.Max(60, last.Average() * 0.05))
                        {
                            break;
                        }
                    }

                    if (elapsed >= maxMs)
                    {
                        break;
                    }
                }

                var r = (int)Math.Round(samples.TakeLast(3).Average());
                if (percent == 100)
                {
                    r = samples.TakeLast(5).Max();
                }
                points.Add([percent, r]);
                _logger.Info("Calibrate", $"{key}: {percent} % → {r} rpm ({samples.Count} readings: {string.Join(", ", samples)})");
                return r;
            }

            // a pump is never stopped: only measured down to 50 %
            int[] down = isPump ? [100, 90, 80, 70, 60, 50] : [100, 90, 80, 70, 60, 50, 40, 35, 30, 25, 20, 16, 12, 10, 8, 6, 4, 2, 0];
            const int Spin = 150; // below this it counts as stopped (some GPUs report ~100 rpm when parked)
            var total = down.Length + 12;
            var step = 0;
            var max = await Settle(100, 8000, 30000);
            progress($"100 % → {max} rpm", ++step * 100 / total);

            // does it follow at all? (the speed at 100 % must clearly differ from the speed at 30 %)
            var stop = isPump ? 50 : 0;
            var spinning = true;
            foreach (var p in down.Skip(1))
            {
                var r = await Settle(p, 5000, p <= 20 ? 14000 : 12000);
                progress($"Bajando: {p} % → {r} rpm", ++step * 100 / total);
                if (r >= Spin)
                {
                    stop = p;
                }
                else
                {
                    spinning = false;
                    break;
                }
            }

            var at30 = points.FirstOrDefault(x => x[0] == (isPump ? 50 : 30))?[1] ?? max;
            if (max < 300 || max < at30 * 1.25)
            {
                throw new InvalidOperationException($"El ventilador no responde a los cambios de velocidad (100 % → {max} rpm, 30 % → {at30} rpm). No se ha cambiado nada.");
            }

            // let it stop, then come up in 2 % steps
            var start = stop;
            if (!isPump && (!spinning || stop > 0))
            {
                await Settle(0, 6000, 15000);
                start = 100;
                for (var p = 2; p <= 40; p += 2)
                {
                    var r = await Settle(p, 5000, 8000);
                    progress($"Arrancando: {p} % → {r} rpm", Math.Min(99, ++step * 100 / total));
                    if (r >= Spin)
                    {
                        start = p;
                        break;
                    }
                }
            }

            var minSpin = points.Where(x => x[1] >= Spin).Select(x => x[1]).DefaultIfEmpty(0).Min();
            var table = points.GroupBy(x => x[0]).Select(g => g.Last()).OrderBy(x => x[0]).ToList();
            var result = new CalibrationResult(kind.ToString().ToLowerInvariant(), channel, Math.Max(start, stop), stop, max, minSpin, table);
            _logger.Info("Calibrate", $"{key}: start {result.StartPercent} %, keeps turning down to {stop} %, max {max} rpm, slowest {minSpin} rpm");
            progress("Hecho", 100);
            return result;
        }
        finally
        {
            ClearOverride(kind, channel);
            Calibrating = null;
        }
    }
}
