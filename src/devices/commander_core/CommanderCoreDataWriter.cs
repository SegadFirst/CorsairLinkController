using System.Buffers.Binary;

namespace CorsairLink.Devices.CommanderCore;

public static class CommanderCoreDataWriter
{
    public static byte[] CreateSoftwareSpeedFixedPercentData(IReadOnlyDictionary<int, byte> channelSpeeds)
    {
        // data format:
        // [0] number of channels
        // [1,] channel data

        // channel data:
        // [0] = channel id
        // [1] = 0x00
        // [2] = percent
        // [3] = 0x00

        var data = new byte[channelSpeeds.Count * 4 + 1];
        data[0] = (byte)channelSpeeds.Count;
        var i = 1;

        foreach (var channel in channelSpeeds.Keys)
        {
            data[i] = (byte)channel;
            data[i + 2] = channelSpeeds[channel];
            i += 4;
        }

        return data;
    }

    // Color frame layout (per OpenRGB): pump/AIO zone first (29 LEDs), then 6 RGB ports
    // with a fixed slot of 34 LEDs each (max LEDs per port in "6 QL fan" mode).
    // 29 * 3 + 6 * 34 * 3 = 699 bytes, RGB order.
    public const int LightingPumpLedCount = 29;
    public const int LightingPortCount = 6;
    public const int LightingLedsPerPort = 34;
    public const int LightingTotalLedCount = LightingPumpLedCount + LightingPortCount * LightingLedsPerPort;
    public const int LightingDataLength = LightingTotalLedCount * 3;

    public static byte[] CreateSolidColorLightingData(byte r, byte g, byte b, int brightnessPercent)
    {
        var brightness = Utils.Clamp(brightnessPercent, 0, 100);
        var sr = ScaleBrightness(r, brightness);
        var sg = ScaleBrightness(g, brightness);
        var sb = ScaleBrightness(b, brightness);

        var data = new byte[LightingDataLength];
        for (var i = 0; i < LightingTotalLedCount; i++)
        {
            data[i * 3] = sr;
            data[i * 3 + 1] = sg;
            data[i * 3 + 2] = sb;
        }

        return data;
    }

    /// <summary>
    /// Diagnostic frame: one distinct color per RGB port (1 red, 2 green, 3 blue, 4 yellow, 5 cyan, 6 magenta),
    /// pump/AIO header white. Used to verify where each port starts in the color frame.
    /// </summary>
    /// <param name="pumpLedCount">LEDs reported for the pump header (frame starts with them, unpadded).</param>
    /// <param name="portLedCounts">LEDs reported per port (ports 1..6).</param>
    /// <param name="packed">false: each port takes a fixed 34-LED slot (OpenRGB layout); true: ports back to back with their reported count.</param>
    public static byte[] CreatePortTestLightingData(int pumpLedCount, IReadOnlyList<int> portLedCounts, bool packed, int brightnessPercent, bool countMode = false)
    {
        var portColors = new (byte R, byte G, byte B)[]
        {
            (255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 0), (0, 255, 255), (255, 0, 255),
        };

        var brightness = Utils.Clamp(brightnessPercent, 0, 100);
        var ledCount = pumpLedCount;
        for (var p = 0; p < LightingPortCount; p++)
        {
            ledCount += packed ? (p < portLedCounts.Count ? portLedCounts[p] : 0) : LightingLedsPerPort;
        }

        var data = new byte[ledCount * 3];
        var led = 0;

        void Put((byte R, byte G, byte B) c, int count, int litCount)
        {
            for (var i = 0; i < count; i++, led++)
            {
                if (i >= litCount)
                {
                    continue; // stays off
                }

                data[led * 3] = ScaleBrightness(c.R, brightness);
                data[led * 3 + 1] = ScaleBrightness(c.G, brightness);
                data[led * 3 + 2] = ScaleBrightness(c.B, brightness);
            }
        }

        Put((255, 255, 255), pumpLedCount, countMode ? 0 : int.MaxValue);
        for (var p = 0; p < LightingPortCount; p++)
        {
            // count mode: port N lights only its first N LEDs, in white (count them, no colors to tell apart)
            var color = countMode ? ((byte)255, (byte)255, (byte)255) : portColors[p];
            Put(color, packed ? (p < portLedCounts.Count ? portLedCounts[p] : 0) : LightingLedsPerPort, countMode ? p + 1 : int.MaxValue);
        }

        return data;
    }

    private static byte ScaleBrightness(byte value, int brightnessPercent) => (byte)((value * brightnessPercent + 50) / 100);

    /// <summary>
    /// Splits a write buffer (header + data) into chunks that fit in consecutive command packets.
    /// The first chunk goes with the WRITE command, the rest with the WRITE (continue) command.
    /// </summary>
    public static IReadOnlyList<byte[]> SplitWriteData(ReadOnlySpan<byte> writeBuf, int maxChunkLength)
    {
        if (maxChunkLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChunkLength));
        }

        var chunks = new List<byte[]>((writeBuf.Length + maxChunkLength - 1) / maxChunkLength);
        for (var offset = 0; offset < writeBuf.Length; offset += maxChunkLength)
        {
            var length = Math.Min(maxChunkLength, writeBuf.Length - offset);
            chunks.Add(writeBuf.Slice(offset, length).ToArray());
        }

        return chunks;
    }

    public static byte[] CreateWriteData(ReadOnlySpan<byte> dataType, ReadOnlySpan<byte> data)
    {
        const int HEADER_LENGTH = 4;

        // [0,1] = payload length
        // [2,3] = 0x00 0x00
        // [4,5] = data type
        // [6,]  = data

        var writeBuf = new byte[dataType.Length + data.Length + HEADER_LENGTH];
        BinaryPrimitives.WriteInt16LittleEndian(writeBuf.AsSpan(0, 2), (short)(data.Length + 2));
        dataType.CopyTo(writeBuf.AsSpan(HEADER_LENGTH, dataType.Length));
        data.CopyTo(writeBuf.AsSpan(HEADER_LENGTH + dataType.Length, data.Length));

        return writeBuf;
    }

    public static byte[] CreateCommandPacket(int bufferSize, ReadOnlySpan<byte> command, ReadOnlySpan<byte> data)
    {
        const int HEADER_LENGTH = 2;

        // [0] = 0x00
        // [1] = 0x08
        // [2,a] = command
        // [a+1,] = data

        var writeBuf = new byte[bufferSize];
        writeBuf[1] = 0x08;

        var commandSpan = writeBuf.AsSpan(HEADER_LENGTH, command.Length);
        command.CopyTo(commandSpan);

        if (data.Length > 0)
        {
            var dataSpan = writeBuf.AsSpan(HEADER_LENGTH + commandSpan.Length, data.Length);
            data.CopyTo(dataSpan);
        }

        return writeBuf;
    }
}
