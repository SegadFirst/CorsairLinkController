namespace CorsairLink.Lighting;

/// <summary>
/// A device whose lighting can be reconfigured at runtime (no reconnect).
/// </summary>
public interface ILightingDevice
{
    /// <summary>Zone ids of this device, in frame order (empty until known).</summary>
    IReadOnlyList<string> LightingZoneIds { get; }

    /// <summary>Applies new settings; null turns software lighting off (LEDs black).</summary>
    void ApplyLighting(LightingSettings? settings);

    /// <summary>Copy of the colors last rendered for each zone (R,G,B per LED, brightness applied), for previews.</summary>
    IReadOnlyList<(string ZoneId, byte[] Rgb)> SnapshotZoneColors();
}
