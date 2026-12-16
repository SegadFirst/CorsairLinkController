using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CorsairLink.Lighting;

namespace CorsairLink.Controller;

/// <summary>
/// Resource settings (performance.json): how often CPU/GPU sensors are read and the frame rate of the lighting.
/// Sensors that feed the iCUE LINK fans and pump (the radiator) are always read every second.
/// </summary>
public sealed class PerformanceSettings
{
    public const int MinSensorSeconds = 1;
    public const int MaxSensorSeconds = 5;
    public const int MinLightingFps = 5;
    public const int MaxLightingFps = LightingGroup.MaxFps;

    /// <summary>Seconds between CPU/GPU sensor reads (1 = every second, the default).</summary>
    public int SensorSeconds { get; set; } = MinSensorSeconds;

    /// <summary>Upper limit of the lighting frame rate.</summary>
    public int LightingFps { get; set; } = LightingGroup.DefaultFps;

    private static string FilePath => Path.Combine(AppPaths.DataDirectory, "performance.json");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public PerformanceSettings Normalized()
    {
        SensorSeconds = Math.Clamp(SensorSeconds, MinSensorSeconds, MaxSensorSeconds);
        LightingFps = Math.Clamp(LightingFps, MinLightingFps, MaxLightingFps);
        return this;
    }

    public static PerformanceSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? (JsonSerializer.Deserialize<PerformanceSettings>(File.ReadAllText(FilePath), Json) ?? new()).Normalized() : new();
        }
        catch
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(Normalized(), Json));
    }
}

/// <summary>CPU time of the calling thread (user + kernel), to tell real CPU work from waiting.</summary>
internal static class ThreadCpu
{
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    public static double Seconds() => GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user) ? (kernel + user) / 1e7 : 0;
}

/// <summary>
/// Wall time and thread CPU time per phase of the control loop, reported to the log once a minute, so the cost
/// of the sensors, the USB writes and reads and the engine can be told apart.
/// </summary>
public sealed class PhaseTimings
{
    public readonly record struct Mark(long Wall, double Cpu);

    private sealed class Acc
    {
        public long Count;
        public double WallMs;
        public double CpuMs;
        public double MaxWallMs;
        public double MaxCpuMs;
    }

    private readonly Dictionary<string, Acc> _phases = new();
    private readonly object _lock = new();
    private long _periodStart = Stopwatch.GetTimestamp();

    public static Mark Now() => new(Stopwatch.GetTimestamp(), ThreadCpu.Seconds());

    public void Add(string phase, Mark since)
    {
        var wall = (Stopwatch.GetTimestamp() - since.Wall) * 1000.0 / Stopwatch.Frequency;
        var cpu = (ThreadCpu.Seconds() - since.Cpu) * 1000.0;
        lock (_lock)
        {
            if (!_phases.TryGetValue(phase, out var acc))
            {
                _phases[phase] = acc = new Acc();
            }

            acc.Count++;
            acc.WallMs += wall;
            acc.CpuMs += cpu;
            acc.MaxWallMs = Math.Max(acc.MaxWallMs, wall);
            acc.MaxCpuMs = Math.Max(acc.MaxCpuMs, cpu);
        }
    }

    /// <summary>A report line once per period (then starts a new period), or null.</summary>
    public string? TryReport(TimeSpan period)
    {
        var seconds = (Stopwatch.GetTimestamp() - _periodStart) / (double)Stopwatch.Frequency;
        if (seconds < period.TotalSeconds)
        {
            return null;
        }

        lock (_lock)
        {
            if (_phases.Count == 0)
            {
                return null;
            }

            var sb = new StringBuilder($"Loop timing ({seconds:0} s), CPU ms per call avg/max (wall avg): ");
            foreach (var (name, acc) in _phases.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                sb.Append($"{name}={acc.CpuMs / acc.Count:0.0}/{acc.MaxCpuMs:0.0} ({acc.WallMs / acc.Count:0.0}) x{acc.Count}; ");
            }

            var cpuPerSecond = _phases.TryGetValue("tick", out var tick) ? tick.CpuMs / seconds / 10 : 0;
            sb.Append($"loop thread CPU: {cpuPerSecond:0.00} % of a core.");
            _phases.Clear();
            _periodStart = Stopwatch.GetTimestamp();
            return sb.ToString();
        }
    }
}
