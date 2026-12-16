using System.Buffers.Binary;

namespace CorsairLink.Devices.ICueLink;

public static class LinkHubDataWriter
{
    public static byte[] CreateSoftwareSpeedFixedPercentData(IReadOnlyDictionary<int, byte> channelSpeeds)
    {
        // data format:
        // [0] number of channels
        // [1,] channel data (only connected channels)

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

    public const int AioLcdMaskedLedStart = 16;
    public const int AioLcdMaskedLedCount = 4;

    /// <summary>
    /// One device in the hub color frame, in channel order.
    /// </summary>
    public readonly struct LightingSegment
    {
        public LightingSegment(int ledCount, bool maskLcdLeds, RgbColor? lcdLedsColor = null)
        {
            LedCount = ledCount;
            MaskLcdLeds = maskLcdLeds;
            LcdLedsColor = lcdLedsColor;
        }

        public int LedCount { get; }

        /// <summary>AIO with LCD cap: LEDs 16-19 are under the screen and are sent black (as OpenLinkHub does).</summary>
        public bool MaskLcdLeds { get; }

        /// <summary>AIO with LCD cap: own color for LEDs 16-19 (ignored when masked).</summary>
        public RgbColor? LcdLedsColor { get; }
    }

    /// <summary>
    /// Builds the color frame: R,G,B per LED, devices ordered by channel, each taking its own LED count, no gaps.
    /// </summary>
    public static byte[] CreateSolidColorLightingData(IReadOnlyList<LightingSegment> segments, byte r, byte g, byte b, int brightnessPercent)
    {
        var brightness = Utils.Clamp(brightnessPercent, 0, 100);
        var sr = ScaleBrightness(r, brightness);
        var sg = ScaleBrightness(g, brightness);
        var sb = ScaleBrightness(b, brightness);

        var totalLeds = 0;
        foreach (var segment in segments)
        {
            totalLeds += segment.LedCount;
        }

        var data = new byte[totalLeds * 3];
        var offset = 0;

        foreach (var segment in segments)
        {
            for (var led = 0; led < segment.LedCount; led++, offset += 3)
            {
                if (led >= AioLcdMaskedLedStart && led < AioLcdMaskedLedStart + AioLcdMaskedLedCount)
                {
                    if (segment.MaskLcdLeds)
                    {
                        continue; // stays 0,0,0
                    }

                    if (segment.LcdLedsColor is { } lcdColor)
                    {
                        data[offset] = ScaleBrightness(lcdColor.R, brightness);
                        data[offset + 1] = ScaleBrightness(lcdColor.G, brightness);
                        data[offset + 2] = ScaleBrightness(lcdColor.B, brightness);
                        continue;
                    }
                }

                data[offset] = sr;
                data[offset + 1] = sg;
                data[offset + 2] = sb;
            }
        }

        return data;
    }

    private static byte ScaleBrightness(byte value, int brightnessPercent) => (byte)((value * brightnessPercent + 50) / 100);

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
        const int HEADER_LENGTH = 3;

        // [0] = 0x00
        // [1] = 0x00
        // [2] = 0x01
        // [3,a] = command
        // [a+1,] = data

        var writeBuf = new byte[bufferSize];
        writeBuf[2] = 0x01;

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
