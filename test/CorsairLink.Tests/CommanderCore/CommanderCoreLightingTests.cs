using CorsairLink.Devices;
using CorsairLink.Devices.CommanderCore;

namespace CorsairLink.Tests.CommanderCore;

public class CommanderCoreLightingTests
{
    private const int PACKET_SIZE = 96;
    private const byte HANDLE = 0xfc;
    private const byte LIGHTING_HANDLE = 0x00;

    [Fact]
    public void CreateSolidColorLightingData_Returns699BytesOfRgb()
    {
        var data = CommanderCoreDataWriter.CreateSolidColorLightingData(0xff, 0x80, 0x00, 100);

        Assert.Equal(699, data.Length);
        for (var i = 0; i < data.Length; i += 3)
        {
            Assert.Equal(0xff, data[i]);
            Assert.Equal(0x80, data[i + 1]);
            Assert.Equal(0x00, data[i + 2]);
        }
    }

    [Theory]
    [InlineData(0, 0x00)]
    [InlineData(50, 0x80)]
    [InlineData(100, 0xff)]
    [InlineData(150, 0xff)]
    [InlineData(-10, 0x00)]
    public void CreateSolidColorLightingData_AppliesBrightness(int brightness, byte expected)
    {
        var data = CommanderCoreDataWriter.CreateSolidColorLightingData(0xff, 0xff, 0xff, brightness);

        Assert.Equal(expected, data[0]);
        Assert.Equal(expected, data[^1]);
    }

    [Fact]
    public void SplitWriteData_SplitsIntoPacketSizedChunks()
    {
        var writeBuf = CommanderCoreDataWriter.CreateWriteData(new byte[] { 0x12, 0x00 }, new byte[699]);

        var chunks = CommanderCoreDataWriter.SplitWriteData(writeBuf, 93);

        Assert.Equal(705, writeBuf.Length);
        Assert.Equal(8, chunks.Count);
        Assert.All(chunks.Take(7), c => Assert.Equal(93, c.Length));
        Assert.Equal(705 - 7 * 93, chunks[7].Length);
        // header: length = 699 + 2 = 0x02BD (LE), 00 00, data type 12 00
        Assert.Equal("BD0200001200", chunks[0].AsSpan(0, 6).ToArray().ToHexString());
    }

    [Fact]
    public void Refresh_WritesLightingFrame_WhenLightingConfigured()
    {
        var proxy = new RecordingCommanderCoreProxy();
        var device = CreateDevice(proxy, new RgbColor(0x10, 0x20, 0x30), restoreHardwareMode: false);

        Assert.True(device.Connect());

        var lightingWrites = proxy.GetLightingSequence();
        // packed layout from the LED counts (6 ports x 8 LEDs = 144 bytes) -> 2 packets
        // lighting has its own handle (0x00) and keeps the color endpoint open: no close after the write
        Assert.Equal(new[] { "close", "open", "write", "cont" }, lightingWrites);

        // first write packet: 00 08 06 00 | 92 00 00 00 | 12 00 | 10 20 30 ...
        var firstWrite = proxy.Writes.First(w => w[2] == 0x06 && w[3] == LIGHTING_HANDLE && w[8] == 0x12);
        Assert.Equal(PACKET_SIZE + 1, firstWrite.Length);
        Assert.Equal("00080600920000001200102030", firstWrite.AsSpan(0, 13).ToArray().ToHexString());

        // fan speeds are still written
        Assert.Contains(proxy.Writes, w => w[2] == 0x06 && w[3] == HANDLE && w[8] == 0x07);
    }

    [Fact]
    public void Refresh_DoesNotWriteLighting_WithinKeepaliveInterval()
    {
        var proxy = new RecordingCommanderCoreProxy();
        var device = CreateDevice(proxy, new RgbColor(1, 2, 3), restoreHardwareMode: false);
        device.Connect();
        proxy.Writes.Clear();

        device.Refresh();

        Assert.Empty(proxy.GetLightingSequence());
    }

    [Fact]
    public void Refresh_DoesNotWriteLighting_WhenNotConfigured()
    {
        var proxy = new RecordingCommanderCoreProxy();
        var device = CreateDevice(proxy, color: null, restoreHardwareMode: false);

        device.Connect();

        Assert.Empty(proxy.GetLightingSequence());
        Assert.DoesNotContain(proxy.Writes, w => w[2] == 0x07);
    }

    [Fact]
    public void Lighting_IsDisabledAfterRepeatedFailures_AndFansKeepWorking()
    {
        var proxy = new RecordingCommanderCoreProxy { FailLightingWrites = true };
        var device = CreateDevice(proxy, new RgbColor(1, 2, 3), restoreHardwareMode: false);

        device.Connect();      // failure 1
        device.Refresh();      // failure 2 (pending retry)
        device.Refresh();      // failure 3 -> disabled
        proxy.Writes.Clear();
        device.Refresh();
        device.SetChannelPower(1, 75);
        device.Refresh();

        Assert.Empty(proxy.GetLightingSequence());
        Assert.Contains(proxy.Writes, w => w[2] == 0x06 && w[3] == HANDLE && w[8] == 0x07);
    }

    [Fact]
    public void Disconnect_RestoresHardwareMode_WhenEnabled()
    {
        var proxy = new RecordingCommanderCoreProxy();
        var device = CreateDevice(proxy, new RgbColor(1, 2, 3), restoreHardwareMode: true);
        device.Connect();
        proxy.Writes.Clear();

        device.Disconnect();

        Assert.Single(proxy.Writes);
        Assert.Equal("000801030001", proxy.Writes[0].AsSpan(0, 6).ToArray().ToHexString());
    }

    [Fact]
    public void Disconnect_DoesNotSendAnything_WhenNotEnabledOrNotOpen()
    {
        var proxy = new RecordingCommanderCoreProxy();
        var device = CreateDevice(proxy, new RgbColor(1, 2, 3), restoreHardwareMode: true);

        device.Disconnect(); // never opened

        var device2 = CreateDevice(proxy, null, restoreHardwareMode: false);
        device2.Connect();
        proxy.Writes.Clear();
        device2.Disconnect();

        Assert.Empty(proxy.Writes);
    }

    [Fact]
    public void GetLedCounts_ParsesStatusAndCountPerChannel()
    {
        // payload: [0..2] header, [3..4] data type, [5] count=3, then (status, count) pairs LE
        var payload = new byte[] { 0x00, 0x00, 0x00, 0x0f, 0x00, 0x03, 0x01, 0x00, 0x00, 0x00, 0x02, 0x00, 0x08, 0x00, 0x02, 0x00, 0x22, 0x00 };

        var counts = CommanderCoreDataReader.GetLedCounts(payload);

        Assert.Equal(3, counts.Count);
        Assert.Equal((ushort)0, counts[0].LedCount);
        Assert.Equal(((ushort)2, (ushort)8), counts[1]);
        Assert.Equal((ushort)34, counts[2].LedCount);
    }

    [Fact]
    public void CreatePortTestLightingData_SlotLayout_Uses34LedsPerPort_AfterPump()
    {
        var data = CommanderCoreDataWriter.CreatePortTestLightingData(0, new[] { 8, 8, 8, 8, 8, 8 }, packed: false, 100);

        Assert.Equal(6 * 34 * 3, data.Length);
        Assert.Equal("FF0000", data.AsSpan(0, 3).ToArray().ToHexString());          // port1 first LED
        Assert.Equal("FF0000", data.AsSpan(33 * 3, 3).ToArray().ToHexString());     // port1 last slot
        Assert.Equal("00FF00", data.AsSpan(34 * 3, 3).ToArray().ToHexString());     // port2 first LED
        Assert.Equal("FF00FF", data.AsSpan(5 * 34 * 3, 3).ToArray().ToHexString()); // port6 first LED
    }

    [Fact]
    public void CreatePortTestLightingData_PackedLayout_UsesReportedCounts()
    {
        var data = CommanderCoreDataWriter.CreatePortTestLightingData(2, new[] { 8, 8, 8, 8, 8, 8 }, packed: true, 100);

        Assert.Equal((2 + 48) * 3, data.Length);
        Assert.Equal("FFFFFF", data.AsSpan(0, 3).ToArray().ToHexString());          // pump
        Assert.Equal("FF0000", data.AsSpan(2 * 3, 3).ToArray().ToHexString());      // port1 LED 0
        Assert.Equal("FF0000", data.AsSpan(9 * 3, 3).ToArray().ToHexString());      // port1 LED 7
        Assert.Equal("00FF00", data.AsSpan(10 * 3, 3).ToArray().ToHexString());     // port2 LED 0
    }

    [Fact]
    public void CreatePortTestLightingData_CountMode_LightsNLedsOnPortN()
    {
        var data = CommanderCoreDataWriter.CreatePortTestLightingData(0, new[] { 8, 8, 8, 8, 8, 8 }, packed: true, 100, countMode: true);

        Assert.Equal(48 * 3, data.Length);
        for (var port = 0; port < 6; port++)
        {
            for (var led = 0; led < 8; led++)
            {
                var expected = led <= port ? "FFFFFF" : "000000";
                Assert.Equal(expected, data.AsSpan((port * 8 + led) * 3, 3).ToArray().ToHexString());
            }
        }
    }

    [Fact]
    public void Connect_ReadsLedCounts_AndWritesPortTestFrame()
    {
        var proxy = new RecordingCommanderCoreProxy();
        var device = new CommanderCoreDevice(proxy, new TestGuardManager(), new CommanderCoreDeviceOptions
        {
            IsFirstChannelExt = true,
            PacketSize = PACKET_SIZE,
            LightingColor = new RgbColor(1, 2, 3),
            LightingBrightness = 100,
            LightingPortTest = true,
            LightingPortTestPacked = true,
        }, new FakeLogger());

        device.Connect();

        // 0x20 was read (opened on the fan handle)
        Assert.Contains(proxy.Writes, w => w[2] == 0x0d && w[3] == HANDLE && w[4] == 0x20);
        // packed frame from fake counts (pump 0, 6 ports x 8) = 48 LEDs -> two packets; first: 00 08 06 FC | 92 00 00 00 | 12 00 | FF 00 00
        Assert.Equal(new[] { "close", "open", "write", "cont" }, proxy.GetLightingSequence());
        var write = proxy.Writes.First(w => w[2] == 0x06 && w[3] == LIGHTING_HANDLE && w[8] == 0x12);
        Assert.Equal("000806009200000012" + "00" + "FF0000", write.AsSpan(0, 13).ToArray().ToHexString());
    }

    private static CommanderCoreDevice CreateDevice(IHidDeviceProxy proxy, RgbColor? color, bool restoreHardwareMode) =>
        new(proxy, new TestGuardManager(), new CommanderCoreDeviceOptions
        {
            IsFirstChannelExt = true,
            PacketSize = PACKET_SIZE,
            LightingColor = color,
            LightingBrightness = 100,
            RestoreHardwareModeOnDisconnect = restoreHardwareMode,
        }, new FakeLogger());

    /// <summary>
    /// Fake Commander CORE: records every written packet and answers reads with the data type
    /// of the currently opened endpoint (enough for the plugin's wait-for-data-type logic).
    /// </summary>
    private sealed class RecordingCommanderCoreProxy : IHidDeviceProxy
    {
        private byte _openEndpoint;
        private bool _lastWasRead;

        public List<byte[]> Writes { get; } = new();
        public bool FailLightingWrites { get; set; }

        public List<string> GetLightingSequence()
        {
            var result = new List<string>();
            byte endpoint = 0;
            foreach (var w in Writes)
            {
                if (w[2] == 0x05 || w[2] == 0x0d)
                {
                    // open: 0D FC ep | close: 05 01 FC ep
                    endpoint = w[2] == 0x05 ? w[5] : w[4];
                    if (endpoint == 0x22) result.Add(w[2] == 0x05 ? "close" : "open");
                }
                else if (endpoint == 0x22 && w[2] == 0x06) result.Add("write");
                else if (endpoint == 0x22 && w[2] == 0x07) result.Add("cont");
            }

            return result;
        }

        public HidDeviceInfo GetDeviceInfo() => new("\\\\test", 0x1b1c, 0x0c1c, "Commander CORE", "123");
        public (bool Opened, Exception? Exception) Open() => (true, null);
        public void OnReconnect(Action? reconnectAction) { }
        public void Close() { }
        public void WriteDirect(byte[] buffer) => Write(buffer);
        public void GetFeature(byte[] buffer) { }
        public void ClearEnqueuedReports() { }

        public void Write(byte[] buffer)
        {
            Writes.Add(buffer.ToArray());
            var command = buffer[2];
            if (command == 0x0d) _openEndpoint = buffer[4];
            if (FailLightingWrites && _openEndpoint == 0x22 && command == 0x06)
            {
                throw new IOException("simulated USB failure");
            }

            _lastWasRead = command == 0x08;
        }

        public void Read(byte[] buffer)
        {
            Array.Clear(buffer, 0, buffer.Length);
            if (!_lastWasRead)
            {
                return;
            }

            // buffer[4..5] = data type, buffer[6] = count
            switch (_openEndpoint)
            {
                case 0x1a: buffer[4] = 0x09; buffer[6] = 3; buffer[7] = 0x07; buffer[8] = 0x07; buffer[9] = 0x07; break;
                case 0x17: buffer[4] = 0x06; buffer[6] = 3; break;
                case 0x21: buffer[4] = 0x10; buffer[6] = 0; break;
                case 0x20:
                    // payload[5] = readBuf[6] = channel count (pump + 6 ports); entries from readBuf[7]: status, count (LE)
                    buffer[4] = 0x0f; buffer[6] = 7;
                    for (var ch = 0; ch < 7; ch++)
                    {
                        buffer[7 + ch * 4] = (byte)(ch == 0 ? 0 : 2);
                        buffer[9 + ch * 4] = (byte)(ch == 0 ? 0 : 8);
                    }
                    break;
            }
        }
    }
}
