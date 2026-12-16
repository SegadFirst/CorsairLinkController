using CorsairLink.FanEngine;
using CorsairLink.Lighting;

namespace CorsairLink.Tests.FanEngineTests;

[Collection("GlobalLighting")]
public class PerformanceTests
{
    private static CurveConfig Graph(string name, string source) => new() { Name = name, Type = CurveType.Graph, Source = source, Points = { new[] { 30.0, 20 }, new[] { 80.0, 100 } } };

    private static FanConfig Config()
    {
        var config = new FanConfig();
        config.Curves.Add(Graph("CPU", "/intelcpu/0/temperature/18"));
        config.Curves.Add(Graph("GPU", "/gpu-nvidia/0/temperature/0"));
        config.Curves.Add(Graph("Liquid", "corsair/link/temperature/14"));
        config.Curves.Add(new CurveConfig { Name = "Radiator mix", Type = CurveType.Mix, Mix = MixFunction.Max, Curves = { "CPU", "Liquid" } });
        config.Curves.Add(new CurveConfig { Name = "Front", Type = CurveType.Mix, Mix = MixFunction.Max, Curves = { "GPU", "Liquid" } });
        config.Controls.Add(new ControlConfig { Name = "Radiator 1", Device = DeviceKind.Link, Channel = 1, Curve = "Radiator mix" });
        config.Controls.Add(new ControlConfig { Name = "Front 1", Device = DeviceKind.Core, Channel = 1, Curve = "Front" });
        return config;
    }

    [Fact]
    public void SensorsUsedBy_FollowsMixesDown_ToTheGraphSources()
    {
        var radiator = Config().SensorsUsedBy(c => c.Device == DeviceKind.Link);

        Assert.Equal(2, radiator.Count);
        Assert.Contains("/intelcpu/0/temperature/18", radiator); // the CPU feeds the radiator through the mix
        Assert.Contains("corsair/link/temperature/14", radiator);
        Assert.DoesNotContain("/gpu-nvidia/0/temperature/0", radiator); // the GPU only feeds the front fans
    }

    [Fact]
    public void SensorsUsedBy_IgnoresDisabledControls_AndSurvivesCycles()
    {
        var config = Config();
        config.Controls[0].Enabled = false;
        config.Curves.First(c => c.Name == "Front").Curves.Add("Front"); // a mix that contains itself

        Assert.Empty(config.SensorsUsedBy(c => c.Device == DeviceKind.Link));
        Assert.Equal(2, config.SensorsUsedBy(c => c.Device == DeviceKind.Core).Count);
    }

    [Fact]
    public void LightingFpsCap_LimitsEveryGroup_AndNeverRaisesIt()
    {
        var group = new LightingGroup(new[] { "a" }, LightingEffect.RainbowWave) { PeriodSeconds = 6 }; // automatic rate: 20 fps
        var slow = new LightingGroup(new[] { "a" }, LightingEffect.Breathing) { PeriodSeconds = 30 };   // automatic rate: 10 fps
        var before = LightingGroup.GlobalFpsCap;
        try
        {
            LightingGroup.GlobalFpsCap = 30;
            Assert.Equal(20, group.EffectiveFps);

            LightingGroup.GlobalFpsCap = 12;
            Assert.Equal(12, group.EffectiveFps);
            Assert.Equal(10, slow.EffectiveFps);

            LightingGroup.GlobalFpsCap = 5;
            Assert.Equal(5, group.EffectiveFps);
        }
        finally
        {
            LightingGroup.GlobalFpsCap = before;
        }
    }
}
