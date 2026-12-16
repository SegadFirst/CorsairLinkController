using CorsairLink.FanEngine;

namespace CorsairLink.Tests.FanEngineTests;

public class GuardianTests
{
    private static readonly ControlConfig Rad1 = new() { Name = "Radiador 1", Device = DeviceKind.Link, Channel = 1, Curve = "MIX Radiador" };
    private static readonly ControlConfig Rad2 = new() { Name = "Radiador 2", Device = DeviceKind.Link, Channel = 2, Curve = "MIX Radiador" };
    private static readonly ControlConfig Pump = new() { Name = "Bomba", Device = DeviceKind.Link, Channel = 14, Curve = "MIX Bomba", IsPump = true };
    private static readonly ControlConfig Front = new() { Name = "Frontal 1", Device = DeviceKind.Core, Channel = 1, Curve = "MIX Frontal" };

    private static GuardianInput Input(double? cpu, double? liquid, Dictionary<ControlConfig, int?>? rpm = null, double percent = 50, bool deviceOk = true) =>
        new(new[] { Rad1, Rad2, Pump, Front }.Select(c => new ControlOutput(c, percent, percent, false, null)).ToList(),
            c => rpm is not null && rpm.TryGetValue(c, out var r) ? r : 1500,
            cpu, liquid,
            new[] { ("LINK", deviceOk) });

    [Fact]
    public void HotLiquid_BoostsRadiatorAndPump_WithHysteresis()
    {
        var g = new Guardian(new GuardianConfig { BeastEnabled = false }); // the individual rule (beast mode is tested apart)

        var boosts = g.Evaluate(Input(60, 42.5), 0);
        Assert.Equal(new[] { "Bomba", "Radiador 1", "Radiador 2" }, boosts.Keys.Select(k => k.Name).OrderBy(x => x));
        Assert.All(boosts.Values, b => Assert.Equal(100, b.Percent));
        Assert.Single(g.NewAlerts);

        Assert.NotEmpty(g.Evaluate(Input(60, 41), 1)); // still above clear (40)
        Assert.Empty(g.NewAlerts);                     // not raised twice
        Assert.Empty(g.Evaluate(Input(60, 39.5), 2));
        Assert.Empty(g.Alerts);
    }

    [Fact]
    public void CpuCritical_NeedsToHold3Seconds()
    {
        var g = new Guardian(new GuardianConfig { BeastEnabled = false });

        Assert.Empty(g.Evaluate(Input(96, 33), 0));
        Assert.Empty(g.Evaluate(Input(96, 33), 2));
        Assert.NotEmpty(g.Evaluate(Input(96, 33), 3));
        Assert.Equal(AlertLevel.Critical, g.Alerts.Single().Level);
        Assert.NotEmpty(g.Evaluate(Input(90, 33), 4)); // above clear (88)
        Assert.Empty(g.Evaluate(Input(87, 33), 5));
    }

    [Fact]
    public void SlowPump_BoostsEveryFan_After5Seconds()
    {
        var g = new Guardian(new GuardianConfig());
        var rpm = new Dictionary<ControlConfig, int?> { [Pump] = 300 };

        Assert.Empty(g.Evaluate(Input(60, 33, rpm), 0));
        var boosts = g.Evaluate(Input(60, 33, rpm), 5);

        Assert.Equal(4, boosts.Count);
        Assert.Contains(g.Alerts, a => a.Title.Contains("Bomba"));
    }

    [Fact]
    public void StalledFan_PartnersOnSameCurveCompensate()
    {
        var g = new Guardian(new GuardianConfig { StallSeconds = 10 });
        var rpm = new Dictionary<ControlConfig, int?> { [Rad1] = 0 };

        Assert.Empty(g.Evaluate(Input(60, 33, rpm), 0));
        var boosts = g.Evaluate(Input(60, 33, rpm), 10);

        Assert.Equal(new[] { "Radiador 2" }, boosts.Keys.Select(k => k.Name));
        Assert.Contains(g.Alerts, a => a.Title == "Ventilador parado");
    }

    [Fact]
    public void UnknownRpm_IsNotAStall_AndDisabledGuardianDoesNothing()
    {
        var g = new Guardian(new GuardianConfig());
        var rpm = new Dictionary<ControlConfig, int?> { [Rad1] = null };
        Assert.Empty(g.Evaluate(Input(60, 33, rpm), 0));
        Assert.Empty(g.Evaluate(Input(60, 33, rpm), 20));

        var off = new Guardian(new GuardianConfig { Enabled = false });
        Assert.Empty(off.Evaluate(Input(99, 50), 0));
        Assert.Empty(off.Evaluate(Input(99, 50), 10));
        Assert.Empty(off.Alerts);
    }

    [Fact]
    public void UnhealthyDevice_RaisesCriticalAlert()
    {
        var g = new Guardian(new GuardianConfig());
        g.Evaluate(Input(60, 33, deviceOk: false), 0);
        Assert.Contains(g.Alerts, a => a.Level == AlertLevel.Critical && a.Title.Contains("Controlador"));
    }
}

public class BeastModeTests
{
    private static readonly ControlConfig Front = new() { Name = "Frontal", Device = DeviceKind.Core, Channel = 1, Curve = "f", MaxPercent = 75 };
    private static readonly ControlConfig Gpu = new() { Name = "GPU A", Device = DeviceKind.Gpu, Channel = 0, Curve = "g", MaxPercent = 80 };

    private static GuardianInput In(double cpu, double gpu, double liquid) =>
        new(new[] { Front, Gpu }.Select(c => new ControlOutput(c, 60, 60, false, null)).ToList(), _ => 1200, cpu, liquid, new[] { ("dev", true) }, gpu);

    [Fact]
    public void Spike_DoesNotTrigger_SustainedHeatDoes_AndBoostsEverything()
    {
        var g = new Guardian(new GuardianConfig());

        Assert.Empty(g.Evaluate(In(93, 60, 33), 0));
        Assert.Empty(g.Evaluate(In(85, 60, 33), 3));      // spike over: timer resets
        Assert.Empty(g.Evaluate(In(93, 60, 33), 4));
        var boosts = g.Evaluate(In(93, 60, 33), 12);       // 8 s above 92 °C

        Assert.True(g.Beast.Active);
        Assert.Equal(new[] { "Frontal", "GPU A" }, boosts.Keys.Select(k => k.Name).OrderBy(x => x));
        Assert.All(boosts.Values, b => Assert.Equal(100, b.Percent)); // ignores the 75/80 % caps
    }

    [Fact]
    public void StaysAtLeastMinimumTime_ThenLeavesWhenCalm()
    {
        var g = new Guardian(new GuardianConfig { BeastMinSeconds = 60, BeastClearSeconds = 30 });
        g.Evaluate(In(60, 60, 38.5), 0); // liquid triggers at once
        Assert.True(g.Beast.Active);

        Assert.NotEmpty(g.Evaluate(In(50, 50, 33), 10));
        Assert.NotEmpty(g.Evaluate(In(50, 50, 33), 45));  // calm 35 s but minimum 60 s not reached
        Assert.NotEmpty(g.Evaluate(In(50, 50, 33), 59));
        Assert.Empty(g.Evaluate(In(50, 50, 33), 61));     // past 60 s and calm > 30 s
        Assert.False(g.Beast.Active);
    }

    [Fact]
    public void GpuHeat_And_Manual_TriggerBeast()
    {
        var g = new Guardian(new GuardianConfig());
        g.Evaluate(In(60, 81, 33), 0);
        g.Evaluate(In(60, 81, 33), 8);
        Assert.True(g.Beast.Active);
        Assert.Contains("GPU", g.Beast.Reason);

        var m = new Guardian(new GuardianConfig()) { ManualBeast = true };
        Assert.Equal(2, m.Evaluate(In(40, 40, 30), 0).Count);
        Assert.True(m.Beast.Manual);
    }
}
