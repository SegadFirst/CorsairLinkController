using CorsairLink.Lighting;
using FanControl.Plugins;

namespace FanControl.CorsairLink;

/// <summary>
/// A Fan Control "control" that drives the color of one lighting zone (effect "fanControl"):
/// the percentage set by a Fan Control curve picks the color between the zone's colors.
/// </summary>
public sealed class CorsairLinkLightingControl : IPluginControlSensor
{
    private readonly string _zoneId;
    private float? _value;

    public CorsairLinkLightingControl(string zoneId, string displayName)
    {
        _zoneId = zoneId;
        Id = $"CorsairLink/Lighting/{zoneId}";
        Name = $"Luz: {displayName}";
    }

    public string Id { get; }

    public string Name { get; }

    public float? Value { get; private set; }

    public void Set(float val)
    {
        _value = val;
        LightingInputs.Set(_zoneId, val);
    }

    public void Reset()
    {
        _value = null;
        LightingInputs.Clear(_zoneId);
    }

    public void Update()
    {
        Value = _value;
    }
}
