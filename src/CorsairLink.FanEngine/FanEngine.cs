namespace CorsairLink.FanEngine;

/// <summary>Reads current temperatures by sensor id; null when unavailable.</summary>
public interface ITemperatureSource
{
    double? Get(string sensorId);
}

/// <summary>Latest result of a curve (for the editor's live marker).</summary>
public sealed record CurveValue(double? Temperature, double Percent, bool FailSafe);

/// <summary>Result of one control for one tick.</summary>
public sealed record ControlOutput(ControlConfig Control, double? CurvePercent, double Percent, bool FailSafe, string? Reason);

/// <summary>
/// Evaluates curves and controls once per tick (Fan Control semantics: graph curves with hysteresis and
/// response time, mixes, offset, min/max, start/stop, step per tick).
/// Fail-safe: a missing/invalid temperature makes the curves using it return 100 %, applied immediately.
/// </summary>
public sealed class FanEngine
{
    public const double FailSafePercent = 100;
    public const double PumpMinimumPercent = 50;
    private const double MinValidTemperature = -20;
    private const double MaxValidTemperature = 150;

    private readonly FanConfig _config;
    private readonly Dictionary<string, CurveConfig> _curves;
    private readonly Dictionary<string, GraphState> _graphStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ControlConfig, double> _applied = new();

    public FanEngine(FanConfig config)
    {
        _config = config;
        _curves = config.Curves.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
    }

    public FanConfig Config => _config;

    /// <summary>Starts from the speeds another engine applied (by control name), so a config change doesn't jump.</summary>
    public void SeedFrom(FanEngine previous)
    {
        foreach (var (control, percent) in previous._applied)
        {
            var match = _config.Controls.FirstOrDefault(c => string.Equals(c.Name, control.Name, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                _applied[match] = percent;
            }
        }
    }

    /// <summary>Curve results of the last tick (only curves used by enabled controls).</summary>
    public IReadOnlyDictionary<string, CurveValue> LastCurves { get; private set; } = new Dictionary<string, CurveValue>();

    /// <summary>Runs one tick. <paramref name="nowSeconds"/> is a monotonic clock.</summary>
    public IReadOnlyList<ControlOutput> Tick(ITemperatureSource temperatures, double nowSeconds)
    {
        var cache = new Dictionary<string, CurveResult>(StringComparer.OrdinalIgnoreCase);
        var outputs = new List<ControlOutput>(_config.Controls.Count);

        foreach (var control in _config.Controls.Where(c => c.Enabled))
        {
            CurveResult result;
            if (control.Manual is double manual)
            {
                result = new CurveResult(manual, false, null);
            }
            else if (control.Curve is null || !_curves.ContainsKey(control.Curve))
            {
                result = new CurveResult(FailSafePercent, true, $"curve '{control.Curve}' not found");
            }
            else
            {
                result = Evaluate(control.Curve, temperatures, nowSeconds, cache, depth: 0);
            }

            outputs.Add(Apply(control, result));
        }

        LastCurves = cache.ToDictionary(
            kv => kv.Key,
            kv => new CurveValue(_curves.TryGetValue(kv.Key, out var c) && c.Type == CurveType.Graph && c.Source is not null ? temperatures.Get(c.Source) : null, kv.Value.Percent, kv.Value.FailSafe),
            StringComparer.OrdinalIgnoreCase);

        return outputs;
    }

    private ControlOutput Apply(ControlConfig control, CurveResult result)
    {
        double target;
        if (result.FailSafe)
        {
            target = FailSafePercent; // no step limit: go to full speed now
        }
        else
        {
            target = Clamp(result.Percent + control.Offset, control.MinPercent, control.MaxPercent);
            if (control.Stop > 0 && target < control.Stop)
            {
                target = 0;
            }

            if (_applied.TryGetValue(control, out var previous))
            {
                if (previous <= 0 && target > 0 && control.Start > target)
                {
                    target = control.Start; // spin-up kick
                }
                else
                {
                    var delta = target - previous;
                    if (control.StepUp > 0 && delta > control.StepUp)
                    {
                        target = previous + control.StepUp;
                    }
                    else if (control.StepDown > 0 && -delta > control.StepDown)
                    {
                        target = previous - control.StepDown;
                    }
                }
            }
        }

        if (control.IsPump)
        {
            target = Math.Max(target, PumpMinimumPercent);
        }

        target = Clamp(target, 0, 100);
        _applied[control] = target;
        return new ControlOutput(control, result.FailSafe ? null : result.Percent, target, result.FailSafe, result.Reason);
    }

    private CurveResult Evaluate(string name, ITemperatureSource temperatures, double now, Dictionary<string, CurveResult> cache, int depth)
    {
        if (cache.TryGetValue(name, out var cached))
        {
            return cached;
        }

        if (depth > 16 || !_curves.TryGetValue(name, out var curve))
        {
            return new CurveResult(FailSafePercent, true, depth > 16 ? $"curve '{name}': cycle" : $"curve '{name}' not found");
        }

        CurveResult result;
        switch (curve.Type)
        {
            case CurveType.Flat:
                result = new CurveResult(curve.Value ?? FailSafePercent, curve.Value is null, curve.Value is null ? $"curve '{name}' has no value" : null);
                break;

            case CurveType.Mix:
                {
                    var children = curve.Curves.Select(c => Evaluate(c, temperatures, now, cache, depth + 1)).ToList();
                    var failed = children.FirstOrDefault(c => c.FailSafe);
                    if (children.Count == 0)
                    {
                        result = new CurveResult(FailSafePercent, true, $"mix '{name}' has no curves");
                    }
                    else if (failed is not null)
                    {
                        result = failed; // any input missing: full speed
                    }
                    else
                    {
                        var values = children.Select(c => c.Percent).ToList();
                        result = new CurveResult(curve.Mix switch
                        {
                            MixFunction.Min => values.Min(),
                            MixFunction.Average => values.Average(),
                            _ => values.Max(),
                        }, false, null);
                    }

                    break;
                }

            default:
                {
                    var temperature = curve.Source is null ? null : temperatures.Get(curve.Source);
                    if (temperature is not double t || double.IsNaN(t) || t < MinValidTemperature || t > MaxValidTemperature)
                    {
                        result = new CurveResult(FailSafePercent, true, $"sensor '{curve.Source}' unavailable");
                    }
                    else
                    {
                        var state = _graphStates.TryGetValue(name, out var s) ? s : _graphStates[name] = new GraphState();
                        var applied = state.Update(curve, t, now);
                        result = new CurveResult(Interpolate(curve.Points, applied), false, null);
                    }

                    break;
                }
        }

        cache[name] = result;
        return result;
    }

    /// <summary>Linear between points, flat outside them.</summary>
    public static double Interpolate(IReadOnlyList<double[]> points, double temperature)
    {
        if (points.Count == 0)
        {
            return FailSafePercent;
        }

        if (temperature <= points[0][0])
        {
            return points[0][1];
        }

        for (var i = 1; i < points.Count; i++)
        {
            if (temperature <= points[i][0])
            {
                var (t0, p0, t1, p1) = (points[i - 1][0], points[i - 1][1], points[i][0], points[i][1]);
                return t1 <= t0 ? p1 : p0 + (p1 - p0) * (temperature - t0) / (t1 - t0);
            }
        }

        return points[^1][1];
    }

    private static double Clamp(double v, double min, double max) => v < min ? min : v > max ? max : v;

    private sealed record CurveResult(double Percent, bool FailSafe, string? Reason);

    /// <summary>
    /// Hysteresis: the temperature used by the curve only follows the sensor when it moved by at least
    /// Up/Down degrees and stayed there for the response time; at the curve limits it follows at once (optional).
    /// </summary>
    private sealed class GraphState
    {
        private double? _applied;
        private double? _upSince;
        private double? _downSince;

        public double Update(CurveConfig curve, double temperature, double now)
        {
            if (_applied is not double applied)
            {
                _applied = temperature;
                return temperature;
            }

            var h = curve.Hysteresis;
            var atLimits = h.IgnoreAtLimits && curve.Points.Count > 0 && (temperature >= curve.Points[^1][0] || temperature <= curve.Points[0][0]);

            if (temperature >= applied + h.Up && temperature > applied)
            {
                _downSince = null;
                _upSince ??= now;
                if (atLimits || now - _upSince.Value >= h.ResponseUpSeconds)
                {
                    _applied = temperature;
                    _upSince = null;
                }
            }
            else if (temperature <= applied - h.Down && temperature < applied)
            {
                _upSince = null;
                _downSince ??= now;
                if (atLimits || now - _downSince.Value >= h.ResponseDownSeconds)
                {
                    _applied = temperature;
                    _downSince = null;
                }
            }
            else
            {
                _upSince = null;
                _downSince = null;
            }

            return _applied.Value;
        }
    }
}
