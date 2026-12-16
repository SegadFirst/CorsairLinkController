using CorsairLink.FanEngine;
using Engine = CorsairLink.FanEngine.FanEngine;

namespace CorsairLink.Tests.FanEngineTests;

public class DefaultConfigTests
{
    private sealed class Temps : ITemperatureSource
    {
        public Dictionary<string, double?> Values { get; } = new();
        public double? Get(string sensorId) => Values.TryGetValue(sensorId, out var v) ? v : null;
    }

    [Fact]
    public void DefaultConfig_IsValid_AndSurvivesARoundTrip()
    {
        var config = FanConfig.CreateDefault();

        Assert.Empty(config.Validate());
        Assert.Equal("CPU y GPU", config.Curves[0].Name); // the curve new fans start on
        Assert.Equal(config.Curves.Count, FanConfig.Parse(config.ToJson()).Curves.Count);
    }

    [Fact]
    public void DefaultCurves_FollowTheAutomaticSensors()
    {
        var config = FanConfig.CreateDefault();
        config.Controls.Add(new ControlConfig { Name = "f", Device = DeviceKind.Link, Channel = 1, Curve = "CPU y GPU", StepUp = 100, StepDown = 100 });
        var engine = new Engine(config);
        var temps = new Temps();
        temps.Values["auto:cpu"] = 30;
        temps.Values["auto:gpu"] = 80;

        var output = engine.Tick(temps, 0).Single();

        Assert.False(output.FailSafe);
        Assert.Equal(100, output.Percent, 3); // the hotter of the two decides
    }

    [Fact]
    public void DefaultCurves_FailSafe_WhenNoSensorIsAvailable()
    {
        var config = FanConfig.CreateDefault();
        config.Controls.Add(new ControlConfig { Name = "f", Device = DeviceKind.Link, Channel = 1, Curve = "CPU y GPU", StepUp = 100, StepDown = 100 });

        var output = new Engine(config).Tick(new Temps(), 0).Single();

        Assert.True(output.FailSafe);
    }
}
