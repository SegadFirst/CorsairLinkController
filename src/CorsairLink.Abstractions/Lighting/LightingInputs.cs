using System.Collections.Concurrent;

namespace CorsairLink.Lighting;

/// <summary>
/// External 0-100 % inputs per zone (set by Fan Control controls/curves) for the Controlled effect.
/// Process-wide: written by the Fan Control controls, read by the renderers.
/// </summary>
public static class LightingInputs
{
    private static readonly ConcurrentDictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);

    public static void Set(string zoneId, double percent) => _values[zoneId] = Math.Max(0, Math.Min(100, percent));

    public static void Clear(string zoneId) => _values.TryRemove(zoneId, out _);

    /// <summary>Current value in percent; 0 when Fan Control has not set it.</summary>
    public static double Get(string zoneId) => _values.TryGetValue(zoneId, out var value) ? value : 0;
}
