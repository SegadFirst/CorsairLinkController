using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CorsairLink.Controller;

/// <summary>
/// An animation ready to play on the LCD: every frame already a 480x480 JPEG (decoded and scaled once, so
/// playing it is just sending bytes), and the time each frame starts at.
/// </summary>
public sealed class LcdAnimation
{
    private readonly byte[][] _frames;
    private readonly double[] _starts;

    public LcdAnimation(IReadOnlyList<byte[]> frames, IReadOnlyList<double> delays)
    {
        if (frames.Count == 0 || frames.Count != delays.Count)
        {
            throw new ArgumentException("An animation needs at least one frame and one delay per frame.");
        }

        _frames = frames.ToArray();
        _starts = new double[frames.Count];
        var t = 0.0;
        for (var i = 0; i < frames.Count; i++)
        {
            _starts[i] = t;
            t += Math.Max(0.01, delays[i]);
        }

        Duration = t;
        Bytes = _frames.Sum(f => (long)f.Length);
    }

    public int Count => _frames.Length;
    public double Duration { get; }
    public long Bytes { get; }

    /// <summary>The frame shown at a point in time; the animation loops.</summary>
    public byte[] FrameAt(double seconds)
    {
        if (_frames.Length == 1 || Duration <= 0)
        {
            return _frames[0];
        }

        var t = seconds % Duration;
        if (t < 0)
        {
            t += Duration;
        }

        var index = Array.BinarySearch(_starts, t);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return _frames[Math.Clamp(index, 0, _frames.Length - 1)];
    }
}

/// <summary>Builds an <see cref="LcdAnimation"/> from a GIF, a folder of images, or a video (converted once with ffmpeg).</summary>
public static class LcdAnimationLoader
{
    public const int MaxFrames = 900;
    public const long MaxBytes = 160L * 1024 * 1024;
    public const int JpegQuality = 85;

    public static readonly string[] VideoExtensions = [".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".mpg", ".mpeg"];
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp"];
    private const int Size = LcdScreen.Size;

    public static string CacheDirectory => Path.Combine(AppPaths.DataDirectory, "lcd-cache");

    /// <summary>Converts the source; slow for videos the first time (the result is kept on disk).</summary>
    /// <param name="status">Short progress text for the UI.</param>
    public static LcdAnimation Load(string path, int fps, int maxSeconds, Action<string> status, CancellationToken ct)
    {
        fps = Math.Clamp(fps, 1, 30);
        maxSeconds = Math.Clamp(maxSeconds, 1, 300);
        path = Path.GetFullPath(path);

        if (Directory.Exists(path))
        {
            return FromFolder(path, fps, maxSeconds, status, ct);
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException("No encuentro el archivo de la animación.", path);
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".gif")
        {
            return FromGif(path, maxSeconds, status, ct);
        }

        if (VideoExtensions.Contains(ext))
        {
            return FromVideo(path, fps, maxSeconds, status, ct);
        }

        throw new NotSupportedException($"Formato no admitido ({ext}). Usa un GIF, un vídeo (mp4, webm, mov…) o una carpeta con imágenes.");
    }

    // ---------------------------------------------------------------- GIF

    private static LcdAnimation FromGif(string path, int maxSeconds, Action<string> status, CancellationToken ct)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        using var gif = Image.FromStream(stream);
        var count = gif.GetFrameCount(FrameDimension.Time);
        var delays = ReadGifDelays(gif, count);

        var frames = new List<byte[]>();
        var times = new List<double>();
        double total = 0;
        long bytes = 0;
        for (var i = 0; i < count && frames.Count < MaxFrames && total < maxSeconds && bytes < MaxBytes; i++)
        {
            ct.ThrowIfCancellationRequested();
            gif.SelectActiveFrame(FrameDimension.Time, i);
            using var fitted = Fit(gif);
            var jpeg = LcdLayoutRenderer.EncodeJpeg(fitted, JpegQuality);
            frames.Add(jpeg);
            times.Add(delays[i]);
            total += delays[i];
            bytes += jpeg.Length;
            if (i % 10 == 0)
            {
                status($"Preparando GIF: {i + 1}/{count} fotogramas");
            }
        }

        return new LcdAnimation(frames, times);
    }

    /// <summary>Frame delays in seconds (the GIF stores 1/100 s; browsers treat 0-1 as 0.1 s, so do we).</summary>
    private static double[] ReadGifDelays(Image gif, int count)
    {
        var result = Enumerable.Repeat(0.1, count).ToArray();
        try
        {
            var item = gif.GetPropertyItem(0x5100); // PropertyTagFrameDelay
            if (item?.Value is { } value)
            {
                for (var i = 0; i < count && (i + 1) * 4 <= value.Length; i++)
                {
                    var hundredths = BitConverter.ToInt32(value, i * 4);
                    result[i] = hundredths <= 1 ? 0.1 : hundredths / 100.0;
                }
            }
        }
        catch (ArgumentException)
        {
            // no delay table: constant 10 fps
        }

        return result;
    }

    // ---------------------------------------------------------------- folder of images

    private static LcdAnimation FromFolder(string dir, int fps, int maxSeconds, Action<string> status, CancellationToken ct)
    {
        var files = Directory.GetFiles(dir)
            .Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => Regex.Replace(Path.GetFileName(f), @"\d+", m => m.Value.PadLeft(10, '0')), StringComparer.OrdinalIgnoreCase)
            .Take(Math.Min(MaxFrames, fps * maxSeconds))
            .ToList();
        if (files.Count == 0)
        {
            throw new InvalidDataException("La carpeta no tiene imágenes (png, jpg o bmp).");
        }

        var frames = new List<byte[]>();
        long bytes = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            using var img = Image.FromStream(new MemoryStream(File.ReadAllBytes(file)));
            using var fitted = Fit(img);
            var jpeg = LcdLayoutRenderer.EncodeJpeg(fitted, JpegQuality);
            bytes += jpeg.Length;
            if (bytes > MaxBytes)
            {
                break;
            }

            frames.Add(jpeg);
            if (frames.Count % 10 == 0)
            {
                status($"Preparando imágenes: {frames.Count}/{files.Count}");
            }
        }

        return new LcdAnimation(frames, Enumerable.Repeat(1.0 / fps, frames.Count).ToList());
    }

    // ---------------------------------------------------------------- video (ffmpeg)

    private static LcdAnimation FromVideo(string path, int fps, int maxSeconds, Action<string> status, CancellationToken ct)
    {
        var info = new FileInfo(path);
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{fps}|{maxSeconds}|v1")))[..16];
        var dir = Path.Combine(CacheDirectory, key);
        var done = Path.Combine(dir, "done");

        if (!File.Exists(done))
        {
            var ffmpeg = FindFfmpeg() ?? throw new FileNotFoundException(
                "Para usar vídeos hace falta ffmpeg. Instálalo con «winget install Gyan.FFmpeg» y vuelve a elegir el archivo (o usa un GIF).");
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }

            Directory.CreateDirectory(dir);
            RunFfmpeg(ffmpeg, path, dir, fps, maxSeconds, status, ct);
            File.WriteAllText(done, DateTime.UtcNow.ToString("o"));
            TrimCache(keep: 6, except: dir);
        }

        var files = Directory.GetFiles(dir, "f_*.jpg").OrderBy(f => f, StringComparer.Ordinal).Take(MaxFrames).ToList();
        if (files.Count == 0)
        {
            throw new InvalidDataException("ffmpeg no ha producido ningún fotograma (¿vídeo vacío o dañado?).");
        }

        var frames = new List<byte[]>();
        long bytes = 0;
        foreach (var file in files)
        {
            var jpeg = File.ReadAllBytes(file);
            bytes += jpeg.Length;
            if (bytes > MaxBytes)
            {
                break;
            }

            frames.Add(jpeg);
        }

        return new LcdAnimation(frames, Enumerable.Repeat(1.0 / fps, frames.Count).ToList());
    }

    private static void RunFfmpeg(string ffmpeg, string input, string outDir, int fps, int maxSeconds, Action<string> status, CancellationToken ct)
    {
        var start = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var arg in new[]
        {
            "-hide_banner", "-loglevel", "error", "-y", "-t", maxSeconds.ToString(), "-i", input, "-an",
            "-vf", $"fps={fps},scale={Size}:{Size}:force_original_aspect_ratio=increase,crop={Size}:{Size}",
            "-frames:v", Math.Min(MaxFrames, fps * maxSeconds).ToString(), "-q:v", "4", Path.Combine(outDir, "f_%05d.jpg"),
        })
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("No he podido iniciar ffmpeg.");
        var errors = new StringBuilder();
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null && errors.Length < 2000) { errors.AppendLine(e.Data); } };
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        var timer = Stopwatch.StartNew();
        while (!process.WaitForExit(300))
        {
            if (ct.IsCancellationRequested || timer.Elapsed > TimeSpan.FromMinutes(10))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // already gone
                }

                ct.ThrowIfCancellationRequested();
                throw new TimeoutException("ffmpeg ha tardado demasiado (más de 10 min).");
            }

            status($"Convirtiendo vídeo… {Directory.GetFiles(outDir, "f_*.jpg").Length} fotogramas");
        }

        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidDataException($"ffmpeg falló (código {process.ExitCode}): {errors.ToString().Trim()}");
        }
    }

    /// <summary>ffmpeg from PATH, from winget's links, or from a winget package folder.</summary>
    public static string? FindFfmpeg()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        if (File.Exists(bundled))
        {
            return bundled;
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // malformed PATH entry
            }
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var links = Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe");
        if (File.Exists(links))
        {
            return links;
        }

        try
        {
            var packages = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(packages))
            {
                foreach (var package in Directory.GetDirectories(packages, "*FFmpeg*"))
                {
                    var found = Directory.GetFiles(package, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
                    if (found is not null)
                    {
                        return found;
                    }
                }
            }
        }
        catch
        {
            // not readable: no ffmpeg
        }

        return null;
    }

    private static void TrimCache(int keep, string except)
    {
        try
        {
            foreach (var old in new DirectoryInfo(CacheDirectory).GetDirectories()
                         .Where(d => !d.FullName.Equals(except, StringComparison.OrdinalIgnoreCase))
                         .OrderByDescending(d => d.LastWriteTimeUtc).Skip(keep - 1))
            {
                old.Delete(true);
            }
        }
        catch
        {
            // keeping a few extra files is harmless
        }
    }

    // ---------------------------------------------------------------- scaling

    /// <summary>The image scaled to cover the 480x480 panel (cropped in the middle), on black.</summary>
    private static Bitmap Fit(Image source)
    {
        var bmp = new Bitmap(Size, Size, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var scale = Math.Max(Size / (float)source.Width, Size / (float)source.Height);
        var w = source.Width * scale;
        var h = source.Height * scale;
        g.DrawImage(source, (Size - w) / 2, (Size - h) / 2, w, h);
        return bmp;
    }
}
