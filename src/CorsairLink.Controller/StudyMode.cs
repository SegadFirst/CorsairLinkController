using System.Text.Json;
using System.Text.Json.Nodes;
using CorsairLink.FanEngine;

namespace CorsairLink.Controller;

/// <summary>
/// Study mode for the ventilation study: study.json (written by a test script) holds fan channels at fixed
/// speeds until "untilUtc" (never while beast mode is on); while it is active every tick is appended to
/// study-log.jsonl (all temperatures, every fan's % and RPM, CPU/GPU power, load and clocks).
/// Deleting study.json, or "untilUtc" passing, hands everything back to the curves.
/// </summary>
public sealed class StudyMode(FileLogger logger)
{
    public sealed record Hold(DeviceKind Kind, int Channel, int Percent);

    private static string FilePath => Path.Combine(AppPaths.DataDirectory, "study.json");
    private static string LogPath => Path.Combine(AppPaths.DataDirectory, "study-log.jsonl");

    private DateTime _mtime;
    private DateTime _until;
    private string _tag = string.Empty;
    private List<Hold> _holds = new();

    public bool Active => DateTime.UtcNow < _until;

    public IReadOnlyList<Hold> Holds => Active ? _holds : Array.Empty<Hold>();

    private DateTime? _emergencySince;
    private DateTime _calmSince;

    public bool EmergencyActive => Active && _emergencySince is not null;

    /// <summary>
    /// The only protection while the study runs: CPU ≥ 100 °C, GPU ≥ 83 °C or liquid ≥ 45 °C puts everything at 100 %
    /// (holds off) until all are well under (CPU &lt; 90, GPU &lt; 76, liquid &lt; 42) for 30 s.
    /// </summary>
    public bool Emergency(double? cpu, double? gpu, double? liquid)
    {
        var hot = cpu >= 100 || gpu >= 83 || liquid >= 45;
        var calm = (cpu ?? 0) < 90 && (gpu ?? 0) < 76 && (liquid ?? 0) < 42;
        if (hot && _emergencySince is null)
        {
            _emergencySince = DateTime.UtcNow;
            logger.Error("Study", $"Emergency: CPU {cpu:0} °C, GPU {gpu:0} °C, liquid {liquid:0.0} °C → all at 100 %");
        }

        if (!calm)
        {
            _calmSince = DateTime.UtcNow;
        }
        else if (_emergencySince is not null && DateTime.UtcNow - _calmSince > TimeSpan.FromSeconds(30))
        {
            _emergencySince = null;
            logger.Info("Study", "Emergency over: back to the study.");
        }

        return _emergencySince is not null;
    }

    public void Poll()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                if (_until != default)
                {
                    logger.Info("Study", "study.json removed: back to the curves.");
                }

                _until = default;
                _mtime = default;
                _holds = new();
                return;
            }

            var mtime = File.GetLastWriteTimeUtc(FilePath);
            if (mtime == _mtime)
            {
                return;
            }

            _mtime = mtime;
            var json = JsonNode.Parse(File.ReadAllText(FilePath))!;
            // at most 30 min ahead, whatever the file says
            var until = json["untilUtc"]!.GetValue<DateTime>().ToUniversalTime();
            _until = until > DateTime.UtcNow.AddMinutes(30) ? DateTime.UtcNow.AddMinutes(30) : until;
            _tag = json["tag"]?.GetValue<string>() ?? string.Empty;
            _holds = (json["holds"] as JsonArray ?? new JsonArray())
                .Select(h => new Hold(
                    Enum.Parse<DeviceKind>(h!["device"]!.GetValue<string>(), ignoreCase: true),
                    h["channel"]!.GetValue<int>(),
                    Math.Clamp(h["percent"]!.GetValue<int>(), 0, 100)))
                .ToList();
            logger.Info("Study", $"Step '{_tag}' until {_until:HH:mm:ss} UTC: {string.Join(", ", _holds.Select(h => $"{h.Kind}{h.Channel}={h.Percent}%"))}");
        }
        catch (IOException)
        {
            // being written: next tick
        }
        catch (Exception ex)
        {
            logger.Warning("Study", "Bad study.json: ignored.", ex);
            _until = default;
            _holds = new();
        }
    }

    public void Log(ControllerStatus status, SensorHub sensors, bool beast)
    {
        if (!Active)
        {
            return;
        }

        try
        {
            var line = new
            {
                t = DateTime.Now.ToString("HH:mm:ss.f"),
                tag = _tag,
                beast,
                fans = status.Controls.ToDictionary(c => c.Name, c => new[] { Math.Round(c.Percent, 1), c.Rpm ?? -1 }),
                temps = status.AllSensors.Where(s => s.Value is not null).ToDictionary(s => s.Name, s => Math.Round(s.Value!.Value, 1)),
                extras = sensors.Extras().Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value!.Value, 1)),
            };
            File.AppendAllText(LogPath, JsonSerializer.Serialize(line) + Environment.NewLine);
        }
        catch (Exception ex)
        {
            logger.Warning("Study", "Could not write the study log.", ex);
        }
    }
}
