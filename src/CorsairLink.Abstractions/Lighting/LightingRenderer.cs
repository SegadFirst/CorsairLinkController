using System.Diagnostics;

namespace CorsairLink.Lighting;

/// <summary>
/// Process-wide clock shared by all devices, so animations on different controllers stay in phase.
/// </summary>
public static class LightingClock
{
    private static readonly Stopwatch _clock = Stopwatch.StartNew();

    public static double Seconds => _clock.Elapsed.TotalSeconds;
}

/// <summary>
/// Renders the RGB frame (zones back to back, 3 bytes per LED) of one device for a point in time.
/// Zone/group resolution is done once; rendering allocates nothing.
/// </summary>
public sealed class LightingRenderer
{
    private readonly ZoneState[] _zones;
    private readonly double _brightness;

    public LightingRenderer(LightingSettings settings, IReadOnlyList<LightingZone> zones)
    {
        _brightness = settings.Brightness / 100.0;
        _zones = new ZoneState[zones.Count];

        var offset = 0;
        var maxFps = 0;

        for (var i = 0; i < zones.Count; i++)
        {
            var (group, index) = settings.FindGroup(zones[i].Id);
            var overlays = settings.FindOverlays(zones[i].Id).Select(o => new Layer(o.Group, o.Index, o.Group.Zones.Count)).ToArray();
            _zones[i] = new ZoneState(zones[i], offset, group, index, group?.Zones.Count ?? 1, settings.DefaultColor, overlays);
            offset += zones[i].LedCount * 3;

            foreach (var g in overlays.Select(o => o.Group).Append(group))
            {
                if (g is { NeedsTimer: true })
                {
                    maxFps = Math.Max(maxFps, g.EffectiveFps);
                }
            }
        }

        FrameLength = offset;
        IsAnimated = maxFps > 0;
        FrameIntervalMs = IsAnimated ? 1000 / maxFps : 0;
    }

    public int FrameLength { get; }
    public bool IsAnimated { get; }
    public int FrameIntervalMs { get; }

    public IEnumerable<string> DescribeZones()
    {
        foreach (var z in _zones)
        {
            var effect = z.Group is null ? "static (default color)" : $"{z.Group.Effect}{(z.Group.IsAnimated ? $" {z.Group.EffectivePeriodSeconds:0.#}s" : string.Empty)}";
            yield return $"{z.Zone.Id}={z.Zone.LedCount} LEDs, {effect}{(z.Overlays.Length > 0 ? $" + {z.Overlays.Length} layer(s)" : string.Empty)}";
        }
    }

    public void Render(double timeSeconds, Span<byte> frame)
    {
        if (frame.Length < FrameLength)
        {
            throw new ArgumentException("Frame buffer too small.", nameof(frame));
        }

        foreach (var z in _zones)
        {
            var n = z.Zone.LedCount;
            for (var led = 0; led < n; led++)
            {
                var (r, g, b) = RenderStack(z, led, n, timeSeconds);
                var o = z.Offset + led * 3;
                frame[o] = ToByte(r * _brightness);
                frame[o + 1] = ToByte(g * _brightness);
                frame[o + 2] = ToByte(b * _brightness);
            }
        }
    }

    /// <summary>Base group (or default color) first, then each layer blended on top.</summary>
    private static (double R, double G, double B) RenderStack(ZoneState z, int led, int ledCount, double t)
    {
        double r, g, b;
        if (z.Group is null)
        {
            (r, g, b) = (z.DefaultColor.R, z.DefaultColor.G, z.DefaultColor.B);
        }
        else
        {
            var (cr, cg, cb, a) = RenderLed(new Layer(z.Group, z.IndexInGroup, z.GroupSize), z.Zone.Id, led, ledCount, t);
            if (a >= 1)
            {
                (r, g, b) = (cr, cg, cb);
            }
            else
            {
                var bg = z.Group.Background;
                r = bg.R + (cr - bg.R) * a;
                g = bg.G + (cg - bg.G) * a;
                b = bg.B + (cb - bg.B) * a;
            }
        }

        foreach (var layer in z.Overlays)
        {
            var (sr, sg, sb, sa) = RenderLed(layer, z.Zone.Id, led, ledCount, t);
            sa *= Utils.Clamp(layer.Group.Opacity, 0, 100) / 100.0;
            if (sa <= 0)
            {
                continue;
            }

            r = BlendChannel(layer.Group.Blend, r, sr, sa);
            g = BlendChannel(layer.Group.Blend, g, sg, sa);
            b = BlendChannel(layer.Group.Blend, b, sb, sa);
        }

        return (r, g, b);
    }

    internal static double BlendChannel(LightingBlend mode, double below, double above, double alpha) => mode switch
    {
        LightingBlend.Add => Math.Min(255, below + above * alpha),
        LightingBlend.Screen => 255 - (255 - below) * (255 - above * alpha) / 255,
        LightingBlend.Multiply => below * (1 - alpha + alpha * above / 255),
        LightingBlend.Lighten => Math.Max(below, below + (above - below) * alpha),
        _ => below + (above - below) * alpha,
    };

    private static readonly RgbColor[] FirePalette = { new(110, 0, 0), new(255, 70, 0), new(255, 190, 30) };

    /// <summary>Color (0-255) and coverage (0-1) of one LED for one group. Coverage is 1 for the classic effects.</summary>
    private static (double R, double G, double B, double A) RenderLed(Layer layer, string zoneId, int led, int ledCount, double t)
    {
        var group = layer.Group;

        // position of the LED along the "strip": within the element (together/stagger) or across the group's elements
        var local = (led + 0.5) / ledCount;
        var pos = group.Sync == LightingSync.Across ? (layer.Index + local) / layer.Size : local;
        if (group.Mirror)
        {
            pos = Math.Abs(2 * pos - 1);
        }

        var period = group.EffectivePeriodSeconds;
        var phase = period > 0 ? t / period : 0;
        if (group.Sync == LightingSync.Stagger)
        {
            var delay = layer.Index / (double)layer.Size;
            phase += group.Reverse ? delay : -delay;
        }

        switch (group.Effect)
        {
            case LightingEffect.Wave:
                {
                    var width = Math.Max(0.02, Math.Min(1, group.Width));
                    var ph = Frac(phase);
                    if (group.Bounce)
                    {
                        ph = 1 - Math.Abs(2 * ph - 1);
                    }

                    var p = group.Reverse ? 1 - pos : pos;
                    var head = -width / 2 + ph * (1 + width); // runs from just outside one end to just outside the other
                    var d = Math.Abs(p - head) / (width / 2);
                    return Pulse(group, d >= 1 ? 0 : 0.5 * (1 + Math.Cos(Math.PI * d)));
                }

            case LightingEffect.Comet:
                {
                    var width = Math.Max(0.02, Math.Min(1, group.Width));
                    var p = group.Reverse ? 1 - pos : pos;
                    var head = Frac(phase) * (1 + width);
                    var behind = head - p;
                    var u = behind < 0 || behind > width ? 0 : Math.Pow(1 - behind / width, 2);
                    return Pulse(group, u);
                }

            case LightingEffect.Sparkle:
                {
                    var key = group.Sync == LightingSync.Together ? led : layer.Index * 131 + led;
                    var x = phase + Hash01(key, 0);
                    var cycle = Math.Floor(x);
                    var f = x - cycle;
                    var lit = Hash01(key, (int)cycle + 1) < Math.Max(0, Math.Min(1, group.Density));
                    var u = !lit ? 0 : f < 0.1 ? f / 0.1 : Math.Pow(1 - (f - 0.1) / 0.9, 2.5);
                    return Pulse(group, u);
                }

            case LightingEffect.Fire:
                {
                    var key = group.Sync == LightingSync.Together ? led : layer.Index * 131 + led;
                    var u = 0.65 * SmoothNoise(key, phase) + 0.35 * SmoothNoise(key + 7919, phase * 2.3);
                    var colors = group.Colors.Count >= 2 ? group.Colors : FirePalette;
                    var (r, g, b) = Interpolate(colors, Math.Min(u, 0.999999), cyclic: false);
                    return (r, g, b, 1);
                }
        }

        var (cr, cg, cb) = RenderClassic(group, layer, zoneId, pos, phase, period);
        return (cr, cg, cb, 1);
    }

    /// <summary>Pulse color for an intensity: one color, or the palette from the dim edge to the bright peak.</summary>
    private static (double R, double G, double B, double A) Pulse(LightingGroup group, double u)
    {
        if (u <= 0)
        {
            return (0, 0, 0, 0);
        }

        var colors = group.Colors;
        if (colors.Count >= 2)
        {
            var (r, g, b) = Interpolate(colors, Math.Min(u, 0.999999), cyclic: false);
            return (r, g, b, u);
        }

        var c = colors.Count == 1 ? colors[0] : group.Color;
        return (c.R, c.G, c.B, u);
    }

    private static double Hash01(int a, int b)
    {
        unchecked
        {
            var h = (uint)a * 374761393u + (uint)b * 668265263u + 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return h / 4294967296.0;
        }
    }

    /// <summary>Value noise in [0,1]: random values per integer step, smoothly interpolated.</summary>
    private static double SmoothNoise(int key, double x)
    {
        var i = Math.Floor(x);
        var f = x - i;
        f = f * f * (3 - 2 * f);
        var a = Hash01(key, (int)i);
        var b = Hash01(key, (int)i + 1);
        return a + (b - a) * f;
    }

    private static (double R, double G, double B) RenderClassic(LightingGroup group, Layer layer, string zoneId, double pos, double phase, double period)
    {
        switch (group.Effect)
        {
            case LightingEffect.Off:
                return (0, 0, 0);

            case LightingEffect.RainbowWave:
                {
                    var hue = Frac(group.Reverse ? pos + phase : pos - phase);
                    return Hsv(hue);
                }

            case LightingEffect.Breathing:
                {
                    var min = Utils.Clamp(group.MinBrightness, 0, 100) / 100.0;
                    var k = min + (1 - min) * 0.5 * (1 - Math.Cos(2 * Math.PI * phase));
                    return (group.Color.R * k, group.Color.G * k, group.Color.B * k);
                }

            case LightingEffect.Gradient:
                {
                    var colors = group.Colors;
                    if (colors.Count == 0)
                    {
                        return (group.Color.R, group.Color.G, group.Color.B);
                    }

                    if (colors.Count == 1)
                    {
                        return (colors[0].R, colors[0].G, colors[0].B);
                    }

                    return period > 0
                        ? Interpolate(colors, Frac(group.Reverse ? pos + phase : pos - phase), cyclic: true)
                        : Interpolate(colors, pos, cyclic: false);
                }

            case LightingEffect.Controlled:
                {
                    var colors = group.Colors;
                    if (colors.Count == 0)
                    {
                        return (group.Color.R, group.Color.G, group.Color.B);
                    }

                    if (colors.Count == 1)
                    {
                        return (colors[0].R, colors[0].G, colors[0].B);
                    }

                    return Interpolate(colors, Math.Min(LightingInputs.Get(zoneId) / 100.0, 0.999999), cyclic: false);
                }

            case LightingEffect.ColorCycle:
                {
                    var colors = group.Colors;
                    if (colors.Count == 0)
                    {
                        return (group.Color.R, group.Color.G, group.Color.B);
                    }

                    if (colors.Count == 1)
                    {
                        return (colors[0].R, colors[0].G, colors[0].B);
                    }

                    return Interpolate(colors, Frac(phase), cyclic: true);
                }

            default:
                return (group.Color.R, group.Color.G, group.Color.B);
        }
    }

    private static (double, double, double) Interpolate(IReadOnlyList<RgbColor> colors, double x, bool cyclic)
    {
        var segments = cyclic ? colors.Count : colors.Count - 1;
        var f = x * segments;
        var i = Math.Min((int)f, segments - 1);
        var u = f - i;
        var a = colors[i];
        var b = colors[(i + 1) % colors.Count];
        return (a.R + (b.R - a.R) * u, a.G + (b.G - a.G) * u, a.B + (b.B - a.B) * u);
    }

    /// <summary>Full saturation / value hue wheel, hue in [0,1).</summary>
    internal static (double R, double G, double B) Hsv(double hue)
    {
        var h = hue * 6;
        var i = (int)h % 6;
        var f = h - Math.Floor(h);
        var q = 1 - f;
        var (r, g, b) = i switch
        {
            0 => (1.0, f, 0.0),
            1 => (q, 1.0, 0.0),
            2 => (0.0, 1.0, f),
            3 => (0.0, q, 1.0),
            4 => (f, 0.0, 1.0),
            _ => (1.0, 0.0, q),
        };
        return (r * 255, g * 255, b * 255);
    }

    private static double Frac(double x) => x - Math.Floor(x);

    private static byte ToByte(double v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5);

    private sealed class ZoneState
    {
        public ZoneState(LightingZone zone, int offset, LightingGroup? group, int indexInGroup, int groupSize, RgbColor defaultColor, Layer[] overlays)
        {
            Overlays = overlays;
            Zone = zone;
            Offset = offset;
            Group = group;
            IndexInGroup = indexInGroup;
            GroupSize = Math.Max(groupSize, 1);
            DefaultColor = defaultColor;
        }

        public LightingZone Zone { get; }
        public int Offset { get; }
        public LightingGroup? Group { get; }
        public int IndexInGroup { get; }
        public int GroupSize { get; }
        public RgbColor DefaultColor { get; }
        public Layer[] Overlays { get; }
    }

    private readonly struct Layer
    {
        public Layer(LightingGroup group, int index, int size)
        {
            Group = group;
            Index = index;
            Size = Math.Max(size, 1);
        }

        public LightingGroup Group { get; }
        public int Index { get; }
        public int Size { get; }
    }
}

/// <summary>
/// Pre-allocated write packets for a fixed-length color frame:
/// [len u16 LE][00 00][data type][data], split into chunks for the first/continuation write commands.
/// <see cref="Update"/> copies a new frame in place and reports whether anything changed.
/// </summary>
public sealed class LightingPacketBuffer
{
    private const int HEADER_LENGTH = 4;
    private readonly byte[] _buffer;
    private readonly int _dataOffset;
    private readonly byte[][] _chunks;
    private bool _hasData;

    public LightingPacketBuffer(ReadOnlySpan<byte> dataType, int dataLength, int maxChunkLength)
    {
        if (maxChunkLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChunkLength));
        }

        _dataOffset = HEADER_LENGTH + dataType.Length;
        _buffer = new byte[_dataOffset + dataLength];
        _buffer[0] = (byte)((dataLength + 2) & 0xff);
        _buffer[1] = (byte)((dataLength + 2) >> 8);
        dataType.CopyTo(_buffer.AsSpan(HEADER_LENGTH));

        var count = (_buffer.Length + maxChunkLength - 1) / maxChunkLength;
        _chunks = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            _chunks[i] = new byte[Math.Min(maxChunkLength, _buffer.Length - i * maxChunkLength)];
        }

        MaxChunkLength = maxChunkLength;
        CopyToChunks();
    }

    public int MaxChunkLength { get; }
    public int DataLength => _buffer.Length - _dataOffset;
    public IReadOnlyList<byte[]> Chunks => _chunks;

    public bool Update(ReadOnlySpan<byte> data)
    {
        var target = _buffer.AsSpan(_dataOffset);
        if (_hasData && data.SequenceEqual(target))
        {
            return false;
        }

        data.CopyTo(target);
        _hasData = true;
        CopyToChunks();
        return true;
    }

    private void CopyToChunks()
    {
        var offset = 0;
        foreach (var chunk in _chunks)
        {
            _buffer.AsSpan(offset, chunk.Length).CopyTo(chunk);
            offset += chunk.Length;
        }
    }
}

/// <summary>
/// Frame timing statistics for animated lighting, reported once per period (cheap: a few counters).
/// </summary>
public sealed class LightingFrameStats
{
    private readonly long _reportIntervalMs;
    private long _periodStartMs = -1;
    private long _lastFrameMs = -1;
    private int _frames;
    private long _intervalSumMs;
    private long _intervalMaxMs;
    private double _writeSumMs;
    private double _writeMaxMs;
    private double _waitSumMs;
    private double _waitMaxMs;
    private int _skipped;

    public LightingFrameStats(long reportIntervalMs = 60000)
    {
        _reportIntervalMs = reportIntervalMs;
    }

    /// <summary>A timer tick that could not write because a previous write was still running.</summary>
    public void RecordSkipped() => _skipped++;

    /// <param name="writeMs">USB time (lock held).</param>
    /// <param name="lockWaitMs">Time spent waiting for the shared USB lock before writing.</param>
    public void RecordFrame(long nowMs, double writeMs, double lockWaitMs = 0)
    {
        _waitSumMs += lockWaitMs;
        _waitMaxMs = Math.Max(_waitMaxMs, lockWaitMs);

        if (_periodStartMs < 0)
        {
            _periodStartMs = nowMs;
        }

        if (_lastFrameMs >= 0)
        {
            var interval = nowMs - _lastFrameMs;
            _intervalSumMs += interval;
            _intervalMaxMs = Math.Max(_intervalMaxMs, interval);
        }

        _lastFrameMs = nowMs;
        _frames++;
        _writeSumMs += writeMs;
        _writeMaxMs = Math.Max(_writeMaxMs, writeMs);
    }

    /// <summary>Returns a report line once per period, then starts a new period.</summary>
    public string? TryReport(long nowMs)
    {
        if (_periodStartMs < 0 || nowMs - _periodStartMs < _reportIntervalMs || _frames < 2)
        {
            return null;
        }

        var seconds = (nowMs - _periodStartMs) / 1000.0;
        var report = $"Lighting frames ({seconds:0} s): {_frames} sent ({_frames / seconds:0.0} fps), interval avg {_intervalSumMs / (double)(_frames - 1):0} ms / max {_intervalMaxMs} ms, lock wait avg {_waitSumMs / _frames:0.0} ms / max {_waitMaxMs:0.0} ms, USB write avg {_writeSumMs / _frames:0.0} ms / max {_writeMaxMs:0.0} ms, skipped ticks {_skipped}";

        _periodStartMs = nowMs;
        _lastFrameMs = -1;
        _frames = 0;
        _intervalSumMs = _intervalMaxMs = 0;
        _writeSumMs = _writeMaxMs = 0;
        _waitSumMs = _waitMaxMs = 0;
        _skipped = 0;
        return report;
    }
}
