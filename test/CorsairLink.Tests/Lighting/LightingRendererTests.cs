using CorsairLink.Lighting;

namespace CorsairLink.Tests.Lighting;

[Collection("GlobalLighting")]
public class LightingRendererTests
{
    private static readonly RgbColor Orange = new(255, 128, 0);

    private static byte[] Render(LightingSettings settings, IReadOnlyList<LightingZone> zones, double t)
    {
        var renderer = new LightingRenderer(settings, zones);
        var frame = new byte[renderer.FrameLength];
        renderer.Render(t, frame);
        return frame;
    }

    private static string Led(byte[] frame, int led) => frame.AsSpan(led * 3, 3).ToArray().ToHexString();

    [Fact]
    public void ZonesInNoGroup_UseDefaultColor_WithGlobalBrightness()
    {
        var frame = Render(new LightingSettings(Orange, 50), new[] { new LightingZone("core.port1", 2) }, 0);

        Assert.Equal("804000", Led(frame, 0)); // 255*0.5=128, 128*0.5=64
        Assert.Equal("804000", Led(frame, 1));
    }

    [Fact]
    public void StaticAndOffGroups_ApplyOnlyToTheirZones_ZoneMatchIsCaseInsensitive()
    {
        var settings = new LightingSettings(Orange, 100, new[]
        {
            new LightingGroup(new[] { "CORE.PORT2" }, LightingEffect.Static) { Color = new RgbColor(0, 0, 255) },
            new LightingGroup(new[] { "core.port3" }, LightingEffect.Off),
        });

        var frame = Render(settings, new[] { new LightingZone("core.port1", 1), new LightingZone("core.port2", 1), new LightingZone("core.port3", 1) }, 0);

        Assert.Equal("FF8000", Led(frame, 0));
        Assert.Equal("0000FF", Led(frame, 1));
        Assert.Equal("000000", Led(frame, 2));
    }

    [Fact]
    public void StaticOnly_IsNotAnimated()
    {
        var renderer = new LightingRenderer(new LightingSettings(Orange, 100, new[] { new LightingGroup(new[] { "a" }, LightingEffect.Gradient) { Colors = new[] { Orange, new RgbColor(0, 0, 255) } } }), new[] { new LightingZone("a", 8) });

        Assert.False(renderer.IsAnimated);
        Assert.Equal(0, renderer.FrameIntervalMs);
    }

    [Fact]
    public void RainbowWave_IsAnimated_AtGroupFps_AndMovesOverTime()
    {
        var settings = new LightingSettings(Orange, 100, new[] { new LightingGroup(new[] { "a" }, LightingEffect.RainbowWave) { PeriodSeconds = 6, Fps = 10 } });
        var zones = new[] { new LightingZone("a", 8) };
        var renderer = new LightingRenderer(settings, zones);

        Assert.True(renderer.IsAnimated);
        Assert.Equal(100, renderer.FrameIntervalMs);
        Assert.NotEqual(Led(Render(settings, zones, 0), 0), Led(Render(settings, zones, 1.5), 0));
        // a full period later the frame is identical
        Assert.Equal(Render(settings, zones, 0.7), Render(settings, zones, 6.7));
    }

    [Fact]
    public void RainbowWave_Together_SameColorsOnEveryElement()
    {
        var settings = new LightingSettings(Orange, 100, new[] { new LightingGroup(new[] { "a", "b" }, LightingEffect.RainbowWave) { Sync = LightingSync.Together } });

        var frame = Render(settings, new[] { new LightingZone("a", 8), new LightingZone("b", 8) }, 2.0);

        Assert.Equal(frame.AsSpan(0, 24).ToArray(), frame.AsSpan(24, 24).ToArray());
    }

    [Fact]
    public void RainbowWave_Across_IsContinuousAcrossDevices_SharingTheClock()
    {
        // same group spread over two controllers: each renders only its own zones
        var group = new LightingGroup(new[] { "core.port1", "link.ch1" }, LightingEffect.RainbowWave) { Sync = LightingSync.Across };
        var settings = new LightingSettings(Orange, 100, new[] { group });

        var core = Render(settings, new[] { new LightingZone("core.port1", 2) }, 0);
        var link = Render(settings, new[] { new LightingZone("link.ch1", 2) }, 0);
        var oneStrip = Render(new LightingSettings(Orange, 100, new[] { group }), new[] { new LightingZone("core.port1", 2), new LightingZone("link.ch1", 2) }, 0);

        Assert.Equal(oneStrip.AsSpan(0, 6).ToArray(), core);
        Assert.Equal(oneStrip.AsSpan(6, 6).ToArray(), link);
        Assert.NotEqual(core, link);
    }

    [Fact]
    public void Breathing_GoesFromMinToFullBrightness()
    {
        var settings = new LightingSettings(Orange, 100, new[] { new LightingGroup(new[] { "a" }, LightingEffect.Breathing) { Color = new RgbColor(0, 0, 200), PeriodSeconds = 4, MinBrightness = 0 } });
        var zones = new[] { new LightingZone("a", 1) };

        Assert.Equal("000000", Led(Render(settings, zones, 0), 0));
        Assert.Equal("0000C8", Led(Render(settings, zones, 2), 0));
    }

    [Fact]
    public void Gradient_Static_GoesFromFirstToLastColor()
    {
        var settings = new LightingSettings(Orange, 100, new[] { new LightingGroup(new[] { "a" }, LightingEffect.Gradient) { Colors = new[] { new RgbColor(255, 0, 0), new RgbColor(0, 0, 255) } } });

        var frame = Render(settings, new[] { new LightingZone("a", 2) }, 0);

        Assert.Equal("BF0040", Led(frame, 0)); // pos 0.25
        Assert.Equal("4000BF", Led(frame, 1)); // pos 0.75
    }

    [Fact]
    public void ColorCycle_AllLedsSameColor_FadingThroughColors()
    {
        var settings = new LightingSettings(Orange, 100, new[] { new LightingGroup(new[] { "a" }, LightingEffect.ColorCycle) { Colors = new[] { new RgbColor(255, 0, 0), new RgbColor(0, 0, 255) }, PeriodSeconds = 4 } });
        var zones = new[] { new LightingZone("a", 3) };

        var start = Render(settings, zones, 0);
        Assert.Equal("FF0000", Led(start, 0));
        Assert.Equal(Led(start, 0), Led(start, 2));                 // same color on every LED
        Assert.Equal("0000FF", Led(Render(settings, zones, 2), 1));  // half period: second color
        Assert.Equal("800080", Led(Render(settings, zones, 1), 1));  // quarter: midway red->blue
    }

    [Fact]
    public void Controlled_PicksColorFromExternalValue_AndNeedsTimerAtLowFps()
    {
        var group = new LightingGroup(new[] { "test.controlled" }, LightingEffect.Controlled) { Colors = new[] { new RgbColor(0, 0, 255), new RgbColor(255, 0, 0) } };
        var settings = new LightingSettings(Orange, 100, new[] { group });
        var zones = new[] { new LightingZone("test.controlled", 1) };

        var renderer = new LightingRenderer(settings, zones);
        Assert.True(renderer.IsAnimated);
        Assert.Equal(1000 / LightingGroup.ControlledFps, renderer.FrameIntervalMs);

        LightingInputs.Clear("test.controlled");
        Assert.Equal("0000FF", Led(Render(settings, zones, 0), 0)); // not set yet: first color
        LightingInputs.Set("test.controlled", 50);
        Assert.Equal("800080", Led(Render(settings, zones, 0), 0));
        LightingInputs.Set("test.controlled", 100);
        Assert.Equal("FF0000", Led(Render(settings, zones, 0), 0));
        LightingInputs.Clear("test.controlled");
    }

    [Fact]
    public void WildcardZone_MatchesEveryZone()
    {
        var settings = new LightingSettings(Orange, 100, new[] { new LightingGroup(new[] { "*" }, LightingEffect.Static) { Color = new RgbColor(0, 255, 0) } });

        var frame = Render(settings, new[] { new LightingZone("core.port1", 1), new LightingZone("link.ch14.lcd", 1) }, 0);

        Assert.Equal("00FF00", Led(frame, 0));
        Assert.Equal("00FF00", Led(frame, 1));
    }

    [Fact]
    public void FrameStats_ReportsOncePerPeriod_WithIntervals()
    {
        var stats = new LightingFrameStats(reportIntervalMs: 1000);

        for (var t = 0; t <= 1000; t += 50)
        {
            stats.RecordFrame(t, 2.0);
        }
        stats.RecordSkipped();

        var report = stats.TryReport(1000);
        Assert.NotNull(report);
        Assert.Contains("21 sent", report);
        Assert.Contains("interval avg 50 ms / max 50 ms", report);
        Assert.Contains("skipped ticks 1", report);
        Assert.Null(stats.TryReport(1001)); // new period started
    }

    [Fact]
    public void PacketBuffer_ReportsChanges_AndKeepsHeader()
    {
        var buffer = new LightingPacketBuffer(new byte[] { 0x12, 0x00 }, 144, 93);

        Assert.Equal(2, buffer.Chunks.Count);
        Assert.Equal("920000001200", buffer.Chunks[0].AsSpan(0, 6).ToArray().ToHexString());

        var frame = new byte[144];
        frame[0] = 0xAA;
        frame[143] = 0xBB;
        Assert.True(buffer.Update(frame));
        Assert.False(buffer.Update(frame));
        Assert.Equal(0xAA, buffer.Chunks[0][6]);
        Assert.Equal(0xBB, buffer.Chunks[1][^1]);

        frame[143] = 0xCC;
        Assert.True(buffer.Update(frame));
        Assert.Equal(0xCC, buffer.Chunks[1][^1]);
    }

    private static int Red(byte[] frame, int led) => frame[led * 3];

    [Fact]
    public void Wave_TravelsAcrossLeds_AndLeavesTheRestDark()
    {
        var group = new LightingGroup(new[] { "a" }, LightingEffect.Wave) { Color = new RgbColor(255, 0, 0), PeriodSeconds = 4, Width = 0.25 };
        var settings = new LightingSettings(Orange, 100, new[] { group });
        var zones = new[] { new LightingZone("a", 20) };

        var early = Render(settings, zones, 0.6);  // head near the start
        var late = Render(settings, zones, 3.2);   // head near the end

        Assert.True(Red(early, 1) > 100);
        Assert.Equal(0, Red(early, 18));
        Assert.True(Red(late, 18) > 100);
        Assert.Equal(0, Red(late, 1));
    }

    [Fact]
    public void Wave_AcrossTwoFans_PassesFromTheFirstToTheSecond()
    {
        var group = new LightingGroup(new[] { "a", "b" }, LightingEffect.Wave) { Color = new RgbColor(255, 0, 0), PeriodSeconds = 4, Width = 0.3, Sync = LightingSync.Across };
        var settings = new LightingSettings(Orange, 100, new[] { group });
        var zones = new[] { new LightingZone("a", 10), new LightingZone("b", 10) };

        var t1 = Render(settings, zones, 0.8);
        var t2 = Render(settings, zones, 3.0);

        Assert.True(t1.Take(30).Where((_, i) => i % 3 == 0).Max() > t1.Skip(30).Where((_, i) => i % 3 == 0).Max());
        Assert.True(t2.Skip(30).Where((_, i) => i % 3 == 0).Max() > t2.Take(30).Where((_, i) => i % 3 == 0).Max());
    }

    [Fact]
    public void Stagger_StartsEachFanLaterThanThePrevious()
    {
        var group = new LightingGroup(new[] { "a", "b" }, LightingEffect.Breathing) { Color = new RgbColor(255, 0, 0), PeriodSeconds = 4, MinBrightness = 0, Sync = LightingSync.Stagger };
        var settings = new LightingSettings(Orange, 100, new[] { group });
        var zones = new[] { new LightingZone("a", 1), new LightingZone("b", 1) };

        var frame = Render(settings, zones, 2.0); // fan a at its peak, fan b half a half-cycle behind

        Assert.True(Red(frame, 0) > Red(frame, 1));
    }

    [Fact]
    public void Layer_AddsOverTheBase_WithoutReplacingIt()
    {
        var settings = new LightingSettings(Orange, 100, new[]
        {
            new LightingGroup(new[] { "a" }, LightingEffect.Static) { Color = new RgbColor(0, 0, 100) },
            new LightingGroup(new[] { "a" }, LightingEffect.Static) { Color = new RgbColor(100, 0, 0), IsOverlay = true, Blend = LightingBlend.Add, Opacity = 50 },
        });

        var frame = Render(settings, new[] { new LightingZone("a", 1) }, 0);

        Assert.Equal("320064", Led(frame, 0)); // red 100*0.5 added to the blue base
    }

    [Fact]
    public void Layers_AreNotExclusive_ButBaseGroupsStillAre()
    {
        var settings = new LightingSettings(Orange, 100, new[]
        {
            new LightingGroup(new[] { "a" }, LightingEffect.Static) { Color = new RgbColor(0, 255, 0) },
            new LightingGroup(new[] { "a" }, LightingEffect.Static) { Color = new RgbColor(255, 0, 0) }, // second base: ignored (first wins)
        });

        var frame = Render(settings, new[] { new LightingZone("a", 1) }, 0);

        Assert.Equal("00FF00", Led(frame, 0));
    }

    [Fact]
    public void AnimatedLayerOverStaticBase_MakesTheRendererAnimated()
    {
        var settings = new LightingSettings(Orange, 100, new[]
        {
            new LightingGroup(new[] { "a" }, LightingEffect.Static) { Color = new RgbColor(0, 0, 255) },
            new LightingGroup(new[] { "a" }, LightingEffect.Comet) { IsOverlay = true, Blend = LightingBlend.Add },
        });

        var renderer = new LightingRenderer(settings, new[] { new LightingZone("a", 10) });

        Assert.True(renderer.IsAnimated);
        Assert.True(renderer.FrameIntervalMs > 0);
    }

    [Fact]
    public void Comet_HasABrightHeadAndAFadingTail()
    {
        var group = new LightingGroup(new[] { "a" }, LightingEffect.Comet) { Color = new RgbColor(255, 0, 0), PeriodSeconds = 4, Width = 0.5 };
        var frame = Render(new LightingSettings(Orange, 100, new[] { group }), new[] { new LightingZone("a", 20) }, 1.6); // head ~0.6 of the way

        var head = Red(frame, 11);
        var tail = Red(frame, 8);
        Assert.True(head > tail);
        Assert.True(tail > 0);
        Assert.Equal(0, Red(frame, 19)); // nothing ahead of the head
    }

    [Fact]
    public void Mirror_StartsInTheMiddle()
    {
        var group = new LightingGroup(new[] { "a" }, LightingEffect.Wave) { Color = new RgbColor(255, 0, 0), PeriodSeconds = 4, Width = 0.2, Mirror = true };
        var frame = Render(new LightingSettings(Orange, 100, new[] { group }), new[] { new LightingZone("a", 20) }, 0.4);

        Assert.True(Red(frame, 9) > 100 && Red(frame, 10) > 100);
        Assert.Equal(0, Red(frame, 0));
    }

    [Fact]
    public void Fire_And_Sparkle_AreDeterministic_AndAnimated()
    {
        foreach (var effect in new[] { LightingEffect.Fire, LightingEffect.Sparkle })
        {
            var settings = new LightingSettings(Orange, 100, new[] { new LightingGroup(new[] { "a" }, effect) { Color = new RgbColor(255, 255, 255), Density = 0.5 } });
            var zones = new[] { new LightingZone("a", 16) };

            Assert.True(new LightingRenderer(settings, zones).IsAnimated);
            Assert.Equal(Render(settings, zones, 1.234), Render(settings, zones, 1.234));
            Assert.NotEqual(Render(settings, zones, 1.0), Render(settings, zones, 1.7));
        }
    }

    [Fact]
    public void Reverse_RunsTheWaveFromTheOtherEnd()
    {
        var zones = new[] { new LightingZone("a", 20) };
        LightingSettings Settings(bool reverse) => new(Orange, 100, new[] { new LightingGroup(new[] { "a" }, LightingEffect.Wave) { Color = new RgbColor(255, 0, 0), PeriodSeconds = 4, Width = 0.25, Reverse = reverse } });

        var forward = Render(Settings(false), zones, 0.6);   // head near the start
        var reversed = Render(Settings(true), zones, 0.6);   // the same moment, heading the other way: near the end

        Assert.True(Red(forward, 1) > 100 && Red(forward, 18) == 0);
        Assert.True(Red(reversed, 18) > 100 && Red(reversed, 1) == 0);
    }

    [Fact]
    public void TwoLayersWithOppositeDirections_LightDifferentLeds()
    {
        var zones = new[] { new LightingZone("a", 20) };
        LightingGroup Comet(bool reverse, RgbColor color) => new(new[] { "a" }, LightingEffect.Comet) { Color = color, PeriodSeconds = 4, Width = 0.3, Reverse = reverse, IsOverlay = true, Blend = LightingBlend.Add, Opacity = 100 };
        var settings = new LightingSettings(Orange, 100, new[]
        {
            new LightingGroup(new[] { "a" }, LightingEffect.Static) { Color = new RgbColor(0, 0, 0) },
            Comet(false, new RgbColor(255, 0, 0)),   // layer 1: red, forward
            Comet(true, new RgbColor(0, 0, 255)),    // layer 2: blue, the other way
        });

        var frame = Render(settings, zones, 1.0); // forward head at ~0.325, reversed head at ~0.675

        Assert.True(frame[6 * 3] > 100 && frame[6 * 3 + 2] == 0);        // red where the forward comet is
        Assert.True(frame[13 * 3 + 2] > 100 && frame[13 * 3] == 0);      // blue where the reversed one is
    }

    [Fact]
    public void GroupsInOneLayer_CanHaveTheirOwnOrder()
    {
        // same elements, listed in a different order: the wave crosses them in the other sequence
        var zones = new[] { new LightingZone("a", 1), new LightingZone("b", 1) };
        LightingSettings Order(params string[] order) => new(Orange, 100, new[]
        {
            new LightingGroup(order, LightingEffect.Wave) { Color = new RgbColor(255, 0, 0), PeriodSeconds = 4, Width = 0.3, Sync = LightingSync.Across },
        });

        var ab = Render(Order("a", "b"), zones, 0.8);
        var ba = Render(Order("b", "a"), zones, 0.8);

        Assert.True(Red(ab, 0) != Red(ba, 0));
        Assert.Equal(Red(ab, 0), Red(ba, 1));
        Assert.Equal(Red(ab, 1), Red(ba, 0));
    }
}
