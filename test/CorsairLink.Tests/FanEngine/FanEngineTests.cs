using CorsairLink.FanEngine;
using Engine = CorsairLink.FanEngine.FanEngine;

namespace CorsairLink.Tests.FanEngineTests;

[Collection("GlobalLighting")]
public class FanEngineTests
{
    private sealed class Temps : ITemperatureSource
    {
        public Dictionary<string, double?> Values { get; } = new();
        public double? Get(string sensorId) => Values.TryGetValue(sensorId, out var v) ? v : null;
    }

    private static CurveConfig Graph(string name, string source, double up = 0, double down = 0, double respUp = 0, double respDown = 0, params (double T, double P)[] points) => new()
    {
        Name = name,
        Type = CurveType.Graph,
        Source = source,
        Points = points.Select(p => new[] { p.T, p.P }).ToList(),
        Hysteresis = new HysteresisConfig { Up = up, Down = down, ResponseUpSeconds = respUp, ResponseDownSeconds = respDown, IgnoreAtLimits = false },
    };

    private static ControlConfig Control(string curve, double stepUp = 100, double stepDown = 100, bool pump = false) =>
        new() { Name = "c", Device = DeviceKind.Link, Channel = 1, Curve = curve, StepUp = stepUp, StepDown = stepDown, IsPump = pump };

    [Theory]
    [InlineData(20, 25)]
    [InlineData(55, 30)]
    [InlineData(60, 37.5)]
    [InlineData(86, 100)]
    [InlineData(95, 100)]
    public void Interpolate_IsLinearBetweenPoints_AndFlatOutside(double t, double expected)
    {
        var points = new List<double[]> { new[] { 30.0, 25 }, new[] { 55.0, 30 }, new[] { 65.0, 45 }, new[] { 86.0, 100 } };
        Assert.Equal(expected, Engine.Interpolate(points, t), 3);
    }

    [Fact]
    public void Mix_TakesMax_AndControlFollowsIt()
    {
        var config = new FanConfig
        {
            Curves =
            {
                Graph("cpu", "/cpu", points: new[] { (50.0, 30.0), (90.0, 100.0) }),
                Graph("liq", "corsair/link/temperature/14", points: new[] { (30.0, 30.0), (37.0, 100.0) }),
                new CurveConfig { Name = "mix", Type = CurveType.Mix, Curves = { "cpu", "liq" } },
            },
            Controls = { Control("mix") },
        };
        var temps = new Temps { Values = { ["/cpu"] = 70, ["corsair/link/temperature/14"] = 31 } };

        var output = new Engine(config).Tick(temps, 0).Single();

        Assert.Equal(65, output.Percent, 3); // cpu 65 % > liquid 40 %
        Assert.False(output.FailSafe);
    }

    [Fact]
    public void MissingSensor_GoesTo100_Immediately_EvenWithStepLimit()
    {
        var config = new FanConfig
        {
            Curves = { Graph("cpu", "/cpu", points: new[] { (50.0, 30.0), (90.0, 100.0) }) },
            Controls = { Control("cpu", stepUp: 5) },
        };
        var temps = new Temps { Values = { ["/cpu"] = 50 } };
        var engine = new Engine(config);

        Assert.Equal(30, engine.Tick(temps, 0).Single().Percent, 3);
        temps.Values["/cpu"] = null;
        var output = engine.Tick(temps, 1).Single();

        Assert.True(output.FailSafe);
        Assert.Equal(100, output.Percent);
    }

    [Fact]
    public void ImplausibleTemperature_IsTreatedAsMissing()
    {
        var config = new FanConfig { Curves = { Graph("cpu", "/cpu", points: new[] { (50.0, 30.0) }) }, Controls = { Control("cpu") } };

        var output = new Engine(config).Tick(new Temps { Values = { ["/cpu"] = 255 } }, 0).Single();

        Assert.True(output.FailSafe);
        Assert.Equal(100, output.Percent);
    }

    [Fact]
    public void StepUp_LimitsChangePerTick()
    {
        var config = new FanConfig { Curves = { Graph("cpu", "/cpu", points: new[] { (40.0, 20.0), (80.0, 100.0) }) }, Controls = { Control("cpu", stepUp: 20, stepDown: 4) } };
        var temps = new Temps { Values = { ["/cpu"] = 40 } };
        var engine = new Engine(config);

        Assert.Equal(20, engine.Tick(temps, 0).Single().Percent, 3);
        temps.Values["/cpu"] = 80;
        Assert.Equal(40, engine.Tick(temps, 1).Single().Percent, 3);
        Assert.Equal(60, engine.Tick(temps, 2).Single().Percent, 3);
        temps.Values["/cpu"] = 40;
        Assert.Equal(56, engine.Tick(temps, 3).Single().Percent, 3); // down 4 per tick
    }

    [Fact]
    public void Hysteresis_WaitsForResponseTime_AndThreshold()
    {
        var config = new FanConfig { Curves = { Graph("liq", "/l", up: 0.5, down: 0.5, respUp: 2, respDown: 6, points: new[] { (30.0, 0.0), (40.0, 100.0) }) }, Controls = { Control("liq") } };
        var temps = new Temps { Values = { ["/l"] = 32 } };
        var engine = new Engine(config);

        Assert.Equal(20, engine.Tick(temps, 0).Single().Percent, 3);
        temps.Values["/l"] = 32.3; // below threshold: ignored
        Assert.Equal(20, engine.Tick(temps, 1).Single().Percent, 3);
        temps.Values["/l"] = 34;
        Assert.Equal(20, engine.Tick(temps, 2).Single().Percent, 3); // response time starts
        Assert.Equal(20, engine.Tick(temps, 3).Single().Percent, 3);
        Assert.Equal(40, engine.Tick(temps, 4).Single().Percent, 3); // 2 s later: applied
    }

    [Fact]
    public void Pump_NeverBelowMinimum()
    {
        var config = new FanConfig { Curves = { new CurveConfig { Name = "flat", Type = CurveType.Flat, Value = 10 } }, Controls = { Control("flat", pump: true) } };

        Assert.Equal(Engine.PumpMinimumPercent, new Engine(config).Tick(new Temps(), 0).Single().Percent);
    }

    [Fact]
    public void Stop_And_Start_AreApplied()
    {
        var c = Control("cpu");
        c.Stop = 10;
        c.Start = 35;
        var config = new FanConfig { Curves = { Graph("cpu", "/cpu", points: new[] { (40.0, 0.0), (80.0, 100.0) }) }, Controls = { c } };
        var temps = new Temps { Values = { ["/cpu"] = 42 } }; // 5 %: below stop
        var engine = new Engine(config);

        Assert.Equal(0, engine.Tick(temps, 0).Single().Percent);
        temps.Values["/cpu"] = 48; // 20 %: starts with the kick
        Assert.Equal(35, engine.Tick(temps, 1).Single().Percent);
        Assert.Equal(20, engine.Tick(temps, 2).Single().Percent);
    }

    [Fact]
    public void Validate_RejectsCyclesDuplicatesAndOutOfRangePoints()
    {
        var config = new FanConfig
        {
            Curves =
            {
                new CurveConfig { Name = "a", Type = CurveType.Mix, Curves = { "b" } },
                new CurveConfig { Name = "b", Type = CurveType.Mix, Curves = { "a" } },
                Graph("dup", "/cpu", points: new[] { (40.0, 30.0) }),
                Graph("DUP", "/cpu", points: new[] { (40.0, 130.0) }),
            },
            Controls = { new ControlConfig { Name = "x", Curve = "a", MinPercent = 60, MaxPercent = 40 } },
        };

        var errors = config.Validate();

        Assert.Contains(errors, e => e.Contains("includes itself"));
        Assert.Contains(errors, e => e.Contains("Two curves are named"));
        Assert.Contains(errors, e => e.Contains("out of range"));
        Assert.Contains(errors, e => e.Contains("minimum above maximum"));
    }

    [Fact]
    public void SeedFrom_ContinuesFromPreviousSpeeds_NoJump()
    {
        var config = new FanConfig { Curves = { Graph("cpu", "/cpu", points: new[] { (40.0, 20.0), (80.0, 100.0) }) }, Controls = { Control("cpu", stepUp: 10, stepDown: 10) } };
        var temps = new Temps { Values = { ["/cpu"] = 40 } };
        var first = new Engine(config);
        Assert.Equal(20, first.Tick(temps, 0).Single().Percent, 3);

        var edited = config.Clone();
        edited.Curves[0].Points = new List<double[]> { new[] { 40.0, 80.0 } }; // much higher curve
        var second = new Engine(edited);
        second.SeedFrom(first);

        Assert.Equal(30, second.Tick(temps, 1).Single().Percent, 3); // 20 + step 10, not a jump to 80
    }

    [Theory]
    [InlineData(25, 0)]
    [InlineData(30, 0)]
    [InlineData(35, 50)]
    [InlineData(40, 100)]
    [InlineData(45, 100)]
    public void TemperatureLighting_MapsRangeToPercent(double t, double expected)
    {
        var group = new CorsairLink.Lighting.LightingGroup(new[] { "z" }, CorsairLink.Lighting.LightingEffect.Controlled) { TemperatureSource = "/x", MinTemperature = 30, MaxTemperature = 40 };
        Assert.Equal(expected, group.TemperatureToPercent(t), 3);
    }

    [Fact]
    public void Importer_MapsFanControlIds()
    {
        Assert.Equal("/intelcpu/0/temperature/18", FanControlImporter.MapSensorId("/intelcpu/0/temperature/18"));
        Assert.Equal("/gpu-nvidia/0/temperature/0", FanControlImporter.MapSensorId("NVApiWrapper/0-AD102-A/sensor/0"));
        Assert.Equal("corsair/link/temperature/14", FanControlImporter.MapSensorId("CorsairLink/CorsairLink/\\\\?\\hid#vid_1b1c&pid_0c3f&mi_00#8&2c834873&0&0000#{4d1e55b2}/TemperatureSensor/14"));
        Assert.True(FanControlImporter.TryParseCorsairChannel("CorsairLink/CorsairLink/\\\\?\\hid#vid_1b1c&pid_0c1c&mi_00#8&1d8190ed#{x}/SpeedController/5", "SpeedController", out var device, out var channel));
        Assert.Equal(DeviceKind.Core, device);
        Assert.Equal(5, channel);
    }

    [Fact]
    public void Importer_ReadsFanControlFile_EnabledCorsairAndGpuControls_AndTheirCurves()
    {
        const string json = """
        {
          "FanControl": {
            "Controls": [
              { "NickName": "GPU", "Identifier": "NVApiWrapper/0-AD102-A/control/0", "Enable": true, "SelectedFanCurve": { "Name": "gpu" } },
              { "NickName": "Unused", "Identifier": "CorsairLink/CorsairLink/x&pid_0c1c&y/SpeedController/0", "Enable": false, "SelectedFanCurve": null },
              { "NickName": "Radiador 1", "Identifier": "CorsairLink/CorsairLink/x&pid_0c3f&y/SpeedController/1", "Enable": true, "SelectedFanCurve": { "Name": "MIX Radiador" },
                "SelectedOffset": 0, "MinimumPercent": 0, "MaximumPercent": 100, "SelectedCommandStepUp": 20, "SelectedCommandStepDown": 4, "SelectedStart": 0, "SelectedStop": 0, "ManualControl": false },
              { "NickName": "Bomba Titan", "Identifier": "CorsairLink/CorsairLink/x&pid_0c3f&y/SpeedController/14", "Enable": true, "SelectedFanCurve": { "Name": "Bomba - CPU" } }
            ],
            "FanCurves": [
              { "Name": "gpu", "Points": ["50,0"], "SelectedTempSource": { "Identifier": "NVApiWrapper/0-AD102-A/sensor/0" } },
              { "Name": "Rad - CPU", "Points": ["55,30", "86,100"], "SelectedTempSource": { "Identifier": "/intelcpu/0/temperature/18" },
                "HysteresisConfig": { "ResponseTimeUp": 1, "ResponseTimeDown": 6, "HysteresisValueUp": 1, "HysteresisValueDown": 4, "IgnoreHysteresisAtLimits": true } },
              { "Name": "Rad - Liquido", "Points": ["30,30", "37,100"], "SelectedTempSource": { "Identifier": "CorsairLink/CorsairLink/x&pid_0c3f&y/TemperatureSensor/14" } },
              { "Name": "MIX Radiador", "SelectedFanCurves": [ { "Name": "Rad - CPU" }, { "Name": "Rad - Liquido" } ], "SelectedMixFunction": 0 },
              { "Name": "Bomba - CPU", "Points": ["55,70", "72,100"], "SelectedTempSource": { "Identifier": "/intelcpu/0/temperature/18" } }
            ]
          }
        }
        """;
        var path = Path.GetTempFileName();
        File.WriteAllText(path, json);
        try
        {
            var config = FanControlImporter.Import(path, out _);

            Assert.Equal(new[] { "GPU", "Radiador 1", "Bomba Titan" }, config.Controls.Select(c => c.Name));
            Assert.Equal(DeviceKind.Gpu, config.Controls[0].Device);
            Assert.Equal(0, config.Controls[0].Channel);
            Assert.Equal(20, config.Controls[1].StepUp);
            Assert.True(config.Controls[2].IsPump);
            Assert.Equal(DeviceKind.Link, config.Controls[2].Device);
            Assert.Equal(14, config.Controls[2].Channel);
            Assert.Equal("/gpu-nvidia/0/temperature/0", config.Curves.Single(c => c.Name == "gpu").Source);

            // a fans.json without GPU controls gets them merged once
            var old = new FanConfig { Curves = { config.Curves.Single(c => c.Name == "Bomba - CPU") }, Controls = { config.Controls[2] } };
            Assert.Equal(1, FanControlImporter.MergeGpuControls(old, path));
            Assert.Contains(old.Controls, c => c.Device == DeviceKind.Gpu);
            Assert.Contains(old.Curves, c => c.Name == "gpu");
            Assert.Equal(0, FanControlImporter.MergeGpuControls(old, path));
            var mix = config.Curves.Single(c => c.Name == "MIX Radiador");
            Assert.Equal(CurveType.Mix, mix.Type);
            var liquid = config.Curves.Single(c => c.Name == "Rad - Liquido");
            Assert.Equal("corsair/link/temperature/14", liquid.Source);
            Assert.Equal(6, config.Curves.Single(c => c.Name == "Rad - CPU").Hysteresis.ResponseDownSeconds);
            Assert.Empty(config.Validate());

            // round trip through fans.json
            var saved = Path.GetTempFileName();
            config.Save(saved);
            var reloaded = FanConfig.Load(saved);
            Assert.Equal(config.Curves.Count, reloaded.Curves.Count);
            Assert.Equal(CurveType.Mix, reloaded.Curves.Single(c => c.Name == "MIX Radiador").Type);
            File.Delete(saved);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Importer_ReadsTheRealV6Configuration_WhenPresent()
    {
        const string v6 = @"F:\FanControl-Sergio-Titan-v6.json";
        if (!File.Exists(v6))
        {
            return; // only on the dev machine
        }

        var config = FanControlImporter.Import(v6, out var notes);

        Assert.Equal(12, config.Controls.Count); // 6 Commander CORE + 3 radiator + pump + 2 RTX 4090 fans
        Assert.Equal(2, config.Controls.Count(c => c.Device == DeviceKind.Gpu));
        Assert.Empty(config.Validate());
        Assert.Contains(config.Curves, c => c.Source == "/intelcpu/0/temperature/18");
        Assert.Contains(config.Curves, c => c.Source == "corsair/link/temperature/14");
    }
}
