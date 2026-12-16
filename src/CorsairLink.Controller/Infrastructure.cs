using CorsairLink;
using System.Text;
using System.Text.Json;

namespace CorsairLink.Controller;

public static class AppPaths
{
    private static Icon? _icon;

    /// <summary>The app icon (lightbulb with a fan); falls back to a system icon.</summary>
    public static Icon AppIcon
    {
        get
        {
            if (_icon is null)
            {
                try
                {
                    _icon = new Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
                }
                catch
                {
                    _icon = SystemIcons.Application;
                }
            }

            return _icon;
        }
    }

    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FanControl.CorsairLink");
    public static string FanConfigPath => Path.Combine(DataDirectory, "fans.json");
    public static string LogPath => Path.Combine(DataDirectory, "controller.log");

    /// <summary>The configuration Fan Control is using (to import its curves the first time).</summary>
    public static string? FindFanControlConfig()
    {
        foreach (var dir in new[] { @"C:\Program Files (x86)\FanControl\Configurations", @"C:\Program Files\FanControl\Configurations" })
        {
            var cache = Path.Combine(dir, "CACHE");
            if (!File.Exists(cache))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cache));
                var root = doc.RootElement;
                var name = root.TryGetProperty("CurrentConfigFileName", out var n) ? n.GetString() : null;
                var folder = root.TryGetProperty("CustomConfigFolder", out var f) && !string.IsNullOrWhiteSpace(f.GetString()) ? f.GetString()! : dir;
                if (name is not null && File.Exists(Path.Combine(folder, name)))
                {
                    return Path.Combine(folder, name);
                }
            }
            catch
            {
                // try the next location
            }
        }

        return null;
    }
}

/// <summary>File logger (controller.log), thread-safe, rotated at 5 MB. Errors raise <see cref="ErrorLogged"/>.</summary>
public sealed class FileLogger : ILogger
{
    private const long MaxSize = 5 * 1024 * 1024;
    private readonly object _lock = new();
    private readonly string _path;

    public FileLogger(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    }

    public event Action<string>? ErrorLogged;

    public bool DebugEnabled { get; set; }

    public void Info(string category, string message) => Write("INF", category, message);
    public void Warning(string category, string message) => Write("WRN", category, message);
    public void Warning(string category, Exception exception) => Write("WRN", category, exception.FormatForLogging());
    public void Warning(string category, string message, Exception exception) => Write("WRN", category, $"{message}{Environment.NewLine}{exception.FormatForLogging()}");
    public void Error(string category, string message) => Write("ERR", category, message);
    public void Error(string category, Exception exception) => Write("ERR", category, exception.FormatForLogging());
    public void Error(string category, string message, Exception exception) => Write("ERR", category, $"{message}{Environment.NewLine}{exception.FormatForLogging()}");

    public void Debug(string category, string message)
    {
        if (DebugEnabled)
        {
            Write("DBG", category, message);
        }
    }

    public void Debug(string category, Exception exception)
    {
        if (DebugEnabled)
        {
            Write("DBG", category, exception.FormatForLogging());
        }
    }

    public void Debug(string category, string message, Exception exception)
    {
        if (DebugEnabled)
        {
            Write("DBG", category, $"{message}{Environment.NewLine}{exception.FormatForLogging()}");
        }
    }

    public void Flush()
    {
    }

    private void Write(string level, string category, string message)
    {
        var line = $"{DateTime.UtcNow:O} [{level}] {category}: {message}{Environment.NewLine}";
        lock (_lock)
        {
            try
            {
                var info = new FileInfo(_path);
                if (info.Exists && info.Length > MaxSize)
                {
                    File.Move(_path, _path + ".1", overwrite: true);
                }

                File.AppendAllText(_path, line, Encoding.UTF8);
            }
            catch
            {
                // logging must never break fan control
            }
        }

        if (level == "ERR")
        {
            ErrorLogged?.Invoke($"{category}: {message}");
        }
    }
}

/// <summary>
/// Hands memory back to Windows after a burst (start-up, the window being closed): the app then only
/// runs its loops, so the heap and working set left by the interface are not needed any more.
/// </summary>
public static class MemoryRelease
{
    private static int _pending;

    /// <summary>A few seconds after the window closes (WebView2 and its objects are gone by then).</summary>
    public static void AfterWindowClosed() => Schedule(TimeSpan.FromSeconds(5));

    public static void Schedule(TimeSpan delay)
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1)
        {
            return; // one already queued
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay).ConfigureAwait(false);
                Volatile.Write(ref _pending, 0);
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
            }
            catch
            {
                Volatile.Write(ref _pending, 0);
            }
        });
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
