using HidSharp;

namespace CorsairLink.Controller;

/// <summary>
/// iCUE LINK AIO LCD Screen Module (1B1C:0C4E): a separate HID device. Images are 480x480 JPEG sent in
/// 1024-byte output reports (id 0x02); brightness/rotation are 32-byte feature reports (id 0x03).
/// Protocol as in OpenLinkHub. Nothing is stored on the device: images and settings are volatile.
/// </summary>
public sealed class LcdScreen : IDisposable
{
    public const int Size = 480;
    private const int VendorId = 0x1B1C;
    private static readonly int[] ProductIds = [0x0C4E];
    private const int ReportLength = 1024;
    private const int HeaderLength = 8;
    private const int ChunkLength = ReportLength - HeaderLength;

    private readonly HidDevice _device;
    private HidStream? _stream;
    private readonly object _lock = new();

    private LcdScreen(HidDevice device) => _device = device;

    public string Name => Safe(() => _device.GetProductName()) ?? "LCD";
    public string Serial => Safe(() => _device.GetSerialNumber()) ?? "?";

    public static LcdScreen? Find()
    {
        var device = DeviceList.Local.GetHidDevices(VendorId)
            .FirstOrDefault(d => ProductIds.Contains(d.ProductID) && d.GetMaxOutputReportLength() == ReportLength);
        return device is null ? null : new LcdScreen(device);
    }

    public void Open()
    {
        lock (_lock)
        {
            _stream ??= _device.Open();
            _stream.WriteTimeout = 1000;
        }
    }

    /// <summary>0-100. 0 also turns the backlight off.</summary>
    public void SetBrightness(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        Feature(0x0B, (byte)percent);
    }

    /// <summary>0 = 0°, 1 = 90°, 2 = 180°, 3 = 270°.</summary>
    public void SetRotation(int quarterTurns) => Feature(0x0C, (byte)(quarterTurns & 3));

    public void SendJpeg(byte[] jpeg)
    {
        lock (_lock)
        {
            var stream = _stream ?? throw new InvalidOperationException("LCD not open");
            var buffer = new byte[ReportLength];
            var chunks = (jpeg.Length + ChunkLength - 1) / ChunkLength;
            for (var i = 0; i < chunks; i++)
            {
                var offset = i * ChunkLength;
                var length = Math.Min(ChunkLength, jpeg.Length - offset);
                Array.Clear(buffer);
                buffer[0] = 0x02;
                buffer[1] = 0x05;
                buffer[2] = 0x01;
                buffer[3] = (byte)(i == chunks - 1 ? 0x01 : 0x00); // last packet: render
                buffer[4] = (byte)i;
                buffer[6] = (byte)length;
                buffer[7] = (byte)(length >> 8);
                Buffer.BlockCopy(jpeg, offset, buffer, HeaderLength, length);
                stream.Write(buffer);
            }
        }
    }

    /// <summary>Hands the screen back to its own default view (same as OpenLinkHub on exit) and closes.</summary>
    public void Release()
    {
        lock (_lock)
        {
            if (_stream is null)
            {
                return;
            }

            try
            {
                FeatureUnlocked(0x1E, 0x01);
                FeatureUnlocked(0x1D, 0x00);
            }
            catch
            {
                // closing anyway
            }

            _stream.Dispose();
            _stream = null;
        }
    }

    public void Dispose() => Release();

    private void Feature(byte command, byte value)
    {
        lock (_lock)
        {
            FeatureUnlocked(command, value);
        }
    }

    private void FeatureUnlocked(byte command, byte value)
    {
        var stream = _stream ?? throw new InvalidOperationException("LCD not open");
        var report = new byte[Math.Max(4, _device.GetMaxFeatureReportLength())];
        report[0] = 0x03;
        report[1] = command;
        report[2] = value;
        report[3] = 0x01;
        stream.SetFeature(report);
    }

    private static string? Safe(Func<string> f)
    {
        try
        {
            return f();
        }
        catch
        {
            return null;
        }
    }
}
