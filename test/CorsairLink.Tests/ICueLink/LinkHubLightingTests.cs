using CorsairLink.Devices.ICueLink;
using System.Text;

namespace CorsairLink.Tests.ICueLink;

public class LinkHubLightingTests
{
    private const byte RX_RGB = 0x0f;
    private const byte TITAN = 0x11;
    private const byte LCD_CAP = 0x06;

    [Fact]
    public void CreateSolidColorLightingData_LaysOutSegmentsInOrder_AndMasksLcdLeds()
    {
        var segments = new[]
        {
            new LinkHubDataWriter.LightingSegment(8, false),
            new LinkHubDataWriter.LightingSegment(8, false),
            new LinkHubDataWriter.LightingSegment(8, false),
            new LinkHubDataWriter.LightingSegment(20, true),
        };

        var data = LinkHubDataWriter.CreateSolidColorLightingData(segments, 0x10, 0x20, 0x30, 100);

        Assert.Equal(44 * 3, data.Length);
        for (var led = 0; led < 44; led++)
        {
            var masked = led >= 24 + 16 && led < 24 + 20;
            var expected = masked ? "000000" : "102030";
            Assert.Equal(expected, data.AsSpan(led * 3, 3).ToArray().ToHexString());
        }
    }

    [Fact]
    public void Connect_WritesColorFrame_ForUserConfiguration_WithLcdLedsOff()
    {
        var hub = new FakeLinkHub((1, RX_RGB, 0), (2, RX_RGB, 0), (3, RX_RGB, 0), (13, LCD_CAP, 0), (14, TITAN, 5));
        var device = CreateDevice(hub, new RgbColor(0x10, 0x20, 0x30), restoreHardwareMode: false);

        Assert.True(device.Connect());

        Assert.Equal(new[] { "close", "open", "write" }, hub.GetLightingSequence());

        var write = hub.Writes.Single(w => w[3] == 0x06 && w[4] == 0x00);
        Assert.Equal(513, write.Length);
        // 3 RX * 8 + Titan (20 pump + 24 LCD ring) = 68 LEDs
        // 00 00 01 06 00 | len = 68*3+2 = 0x00CE LE | 00 00 | 12 00 | data
        Assert.Equal("0000010600CE00000012", write.AsSpan(0, 10).ToArray().ToHexString());
        var data = write.AsSpan(11, 68 * 3).ToArray();
        for (var led = 0; led < 68; led++)
        {
            var hidden = led >= 24 + 16 && led < 24 + 20; // Titan LEDs 16-19, under the LCD: off by default
            Assert.Equal(hidden ? "000000" : "102030", data.AsSpan(led * 3, 3).ToArray().ToHexString());
        }
        Assert.Equal(0, write[11 + 68 * 3]); // nothing after the frame
    }

    [Fact]
    public void Connect_LightsPumpLedsUnderLcd_WhenEnabled()
    {
        var hub = new FakeLinkHub((1, RX_RGB, 0), (2, RX_RGB, 0), (3, RX_RGB, 0), (13, LCD_CAP, 0), (14, TITAN, 5));
        var device = CreateDevice(hub, new RgbColor(0x10, 0x20, 0x30), restoreHardwareMode: false, lightPumpLedsUnderLcd: true);

        device.Connect();

        var write = hub.Writes.Single(w => w[3] == 0x06 && w[4] == 0x00);
        var data = write.AsSpan(11, 68 * 3).ToArray();
        Assert.All(Enumerable.Range(0, 68), led => Assert.Equal("102030", data.AsSpan(led * 3, 3).ToArray().ToHexString()));
    }

    [Fact]
    public void Connect_UsesOwnColorForPumpLedsUnderLcd_WhenConfigured()
    {
        var hub = new FakeLinkHub((1, RX_RGB, 0), (2, RX_RGB, 0), (3, RX_RGB, 0), (13, LCD_CAP, 0), (14, TITAN, 5));
        var device = new ICueLinkHubDevice(hub, new TestGuardManager(), new ICueLinkHubDeviceOptions
        {
            LightingColor = new RgbColor(0xff, 0x80, 0x00),
            LightingBrightness = 100,
            LightPumpLedsUnderLcd = true,
            PumpLedsUnderLcdColor = new RgbColor(0x00, 0x00, 0xff),
        }, new FakeLogger());

        device.Connect();

        var write = hub.Writes.Single(w => w[3] == 0x06 && w[4] == 0x00);
        var data = write.AsSpan(11, 68 * 3).ToArray();
        for (var led = 0; led < 68; led++)
        {
            var expected = led >= 40 && led < 44 ? "0000FF" : "FF8000";
            Assert.Equal(expected, data.AsSpan(led * 3, 3).ToArray().ToHexString());
        }
    }

    [Fact]
    public void Refresh_DoesNotResendOrReopen_WithinResendInterval()
    {
        var hub = new FakeLinkHub((1, RX_RGB, 0), (14, TITAN, 5));
        var device = CreateDevice(hub, new RgbColor(1, 2, 3), restoreHardwareMode: false);
        device.Connect();
        hub.Writes.Clear();

        device.Refresh();
        device.Refresh();

        Assert.Empty(hub.GetLightingSequence());
    }

    [Fact]
    public void Lighting_DoesNotMaskPumpLeds_WithoutLcd()
    {
        var hub = new FakeLinkHub((1, RX_RGB, 0), (14, TITAN, 5));
        var device = CreateDevice(hub, new RgbColor(1, 2, 3), restoreHardwareMode: false);

        device.Connect();

        var write = hub.Writes.Single(w => w[3] == 0x06 && w[4] == 0x00);
        var data = write.AsSpan(11, 28 * 3).ToArray();
        Assert.All(Enumerable.Range(0, 28), led => Assert.Equal("010203", data.AsSpan(led * 3, 3).ToArray().ToHexString()));
    }

    [Fact]
    public void Lighting_IsDisabled_WhenUnknownDeviceWouldShiftLayout_AndFansStillWork()
    {
        var hub = new FakeLinkHub((1, RX_RGB, 0), (2, 0x63, 0), (14, TITAN, 5));
        var device = CreateDevice(hub, new RgbColor(1, 2, 3), restoreHardwareMode: false);

        device.Connect();
        device.SetChannelPower(1, 70);
        device.Refresh();

        Assert.Empty(hub.GetLightingSequence());
        Assert.Contains(hub.Writes, w => w[3] == 0x06 && w[4] == 0x01 && w[9] == 0x07); // fan speed write on handle 0x01
    }

    [Fact]
    public void Lighting_NotWritten_WhenNotConfigured()
    {
        var hub = new FakeLinkHub((1, RX_RGB, 0), (14, TITAN, 5));
        var device = CreateDevice(hub, null, restoreHardwareMode: false);

        device.Connect();
        device.Refresh();

        Assert.Empty(hub.GetLightingSequence());
        Assert.DoesNotContain(hub.Writes, w => w[4] == 0x00 && (w[3] == 0x06 || w[3] == 0x0d));
    }

    [Fact]
    public void Lighting_RecoversByItself_AfterIncorrectModeError()
    {
        var hub = new FakeLinkHub((1, RX_RGB, 0)) { LightingModeErrors = 1 };
        var device = CreateDevice(hub, new RgbColor(1, 2, 3), restoreHardwareMode: false);

        device.Connect(); // first lighting write answered with error 03
        Assert.Equal(new[] { "close", "open", "write" }, hub.GetLightingSequence());

        Thread.Sleep(600); // short retry delay, not a failure
        hub.Writes.Clear();
        device.Refresh();

        // the mode is restored and the frame is written again (endpoint reopened)
        Assert.Contains(hub.Writes, w => w[3] == 0x01 && w[4] == 0x03 && w[6] == 0x02); // enter software mode
        Assert.Equal(new[] { "close", "open", "write" }, hub.GetLightingSequence());
    }

    [Fact]
    public void Disconnect_RestoresHardwareMode_WhenEnabled()
    {
        var hub = new FakeLinkHub((1, RX_RGB, 0));
        var device = CreateDevice(hub, new RgbColor(1, 2, 3), restoreHardwareMode: true);
        device.Connect();
        hub.Writes.Clear();

        device.Disconnect();

        Assert.Single(hub.Writes);
        Assert.Equal("0000010103000100", hub.Writes[0].AsSpan(0, 8).ToArray().ToHexString());
    }

    private static ICueLinkHubDevice CreateDevice(IHidDeviceProxy proxy, RgbColor? color, bool restoreHardwareMode, bool? lightPumpLedsUnderLcd = null) =>
        new(proxy, new TestGuardManager(), new ICueLinkHubDeviceOptions
        {
            LightPumpLedsUnderLcd = lightPumpLedsUnderLcd,
            LightingColor = color,
            LightingBrightness = 100,
            RestoreHardwareModeOnDisconnect = restoreHardwareMode,
        }, new FakeLogger());

    /// <summary>
    /// Fake iCUE LINK hub: firmware 2.4 (single sub-device read), answers reads based on the endpoint
    /// opened on the fan handle (0x01), records every packet written.
    /// </summary>
    private sealed class FakeLinkHub : IHidDeviceProxy
    {
        private readonly (int Channel, byte Type, byte Model)[] _subDevices;
        private byte _openEndpoint;
        private byte[]? _pendingCommand;

        public FakeLinkHub(params (int Channel, byte Type, byte Model)[] subDevices)
        {
            _subDevices = subDevices;
        }

        public List<byte[]> Writes { get; } = new();

        /// <summary>Number of lighting writes (06 00) to answer with error 03 (device left software mode).</summary>
        public int LightingModeErrors { get; set; }

        public List<string> GetLightingSequence()
        {
            var result = new List<string>();
            foreach (var w in Writes.Where(w => w.Length > 5))
            {
                if (w[3] == 0x05 && w[4] == 0x01 && w[5] == 0x00 && w[6] == 0x22) result.Add("close");
                else if (w[3] == 0x0d && w[4] == 0x00 && w[5] == 0x22) result.Add("open");
                else if (w[3] == 0x06 && w[4] == 0x00) result.Add("write");
                else if (w[3] == 0x07 && w[4] == 0x00) result.Add("cont");
            }

            return result;
        }

        public HidDeviceInfo GetDeviceInfo() => new("\\\\test-hub", 0x1b1c, 0x0c3f, "iCUE LINK System Hub", "HUB1");
        public (bool Opened, Exception? Exception) Open() => (true, null);
        public void OnReconnect(Action? reconnectAction) { }
        public void Close() { }
        public void WriteDirect(byte[] buffer) => Write(buffer);
        public void GetFeature(byte[] buffer) { }
        public void ClearEnqueuedReports() { }

        public void Write(byte[] buffer)
        {
            Writes.Add(buffer.ToArray());
            if (buffer[3] == 0x0d && buffer[4] == 0x01)
            {
                _openEndpoint = buffer[5];
            }

            _pendingCommand = buffer;
        }

        public void Read(byte[] buffer)
        {
            Array.Clear(buffer, 0, buffer.Length);
            var cmd = _pendingCommand!;

            // firmware: payload[4..7] = readBuf[5..8]
            if (cmd[3] == 0x02 && cmd[4] == 0x13)
            {
                buffer[5] = 2;
                buffer[6] = 4;
                return;
            }

            if (cmd[3] == 0x06 && cmd[4] == 0x00 && LightingModeErrors > 0)
            {
                LightingModeErrors--;
                buffer[4] = 0x03; // incorrect mode
                return;
            }

            if (cmd[3] != 0x08 || cmd[4] != 0x01)
            {
                return; // ok status for everything else
            }

            switch (_openEndpoint)
            {
                case 0x36: // sub devices, data type 21 00
                    buffer[5] = 0x21;
                    WriteSubDevices(buffer.AsSpan(7));
                    break;
                case 0x17: // speeds, data type 25 00, count 0
                    buffer[5] = 0x25;
                    break;
                case 0x21: // temperatures, data type 10 00, count 0
                    buffer[5] = 0x10;
                    break;
            }
        }

        private void WriteSubDevices(Span<byte> d)
        {
            var lastChannel = _subDevices.Max(x => x.Channel);
            d[0] = (byte)lastChannel;
            var i = 1;

            for (var ch = 1; ch <= lastChannel; ch++)
            {
                var sub = _subDevices.FirstOrDefault(x => x.Channel == ch);
                if (sub.Channel == 0)
                {
                    i += 8; // empty channel
                    continue;
                }

                var id = Encoding.ASCII.GetBytes($"DEV{ch:00}");
                d[i + 2] = sub.Type;
                d[i + 3] = sub.Model;
                d[i + 7] = (byte)id.Length;
                id.CopyTo(d.Slice(i + 8));
                i += 8 + id.Length;
            }
        }
    }
}
