using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CorsairLink.Controller;

/// <summary>
/// Leaves a trace when the app dies or its window freezes: unclean-exit marker, UI-thread watchdog with a
/// minidump, and a log line for every way the process can end. Everything here must never throw.
/// </summary>
internal static class CrashDiagnostics
{
    private const int HangSeconds = 15;
    private const int KeepDumps = 5;

    private static FileLogger? _logger;
    private static Control? _ui;
    private static long _lastPongTicks;
    private static volatile bool _stopping;
    private static bool _cleanExit;

    private static string MarkerPath => Path.Combine(AppPaths.DataDirectory, "running.marker");
    private static string DumpDirectory => Path.Combine(AppPaths.DataDirectory, "dumps");

    /// <summary>Call once, from the UI thread, before <c>Application.Run</c>.</summary>
    public static void Start(FileLogger logger)
    {
        _logger = logger;
        try
        {
            if (File.Exists(MarkerPath))
            {
                logger.Warning("Diag", $"The previous run ended without a clean stop (process killed or crashed). Marker: {File.ReadAllText(MarkerPath).Trim()}");
            }

            File.WriteAllText(MarkerPath, $"pid={Environment.ProcessId} started={DateTime.UtcNow:O}");
        }
        catch (Exception ex)
        {
            logger.Warning("Diag", "Could not write the run marker.", ex);
        }

        try
        {
            _ui = new Control();
            _ = _ui.Handle; // created on the UI thread so BeginInvoke runs there
            _lastPongTicks = Environment.TickCount64;
            new Thread(WatchUi) { IsBackground = true, Name = "UiWatchdog" }.Start();
        }
        catch (Exception ex)
        {
            logger.Warning("Diag", "UI watchdog not started.", ex);
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            logger.Info("Diag", _cleanExit ? "Process exit (clean)." : "Process exit WITHOUT a clean stop.");
        TaskScheduler.UnobservedTaskException += (_, e) => logger.Warning("Diag", "Unobserved task exception.", e.Exception);
        Microsoft.Win32.SystemEvents.SessionEnding += (_, e) => logger.Info("Diag", $"Windows session ending ({e.Reason}).");
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) => logger.Info("Diag", $"Power mode changed: {e.Mode}.");
    }

    /// <summary>Call after a normal stop: removes the marker so the next start knows this one was clean.</summary>
    public static void Stop()
    {
        _stopping = true;
        _cleanExit = true;
        try
        {
            File.Delete(MarkerPath);
            _ui?.Dispose();
        }
        catch
        {
            // best effort
        }
    }

    public static void OnUnhandled(Exception? ex)
    {
        WriteDump("crash");
        _logger?.Error("Diag", $"Unhandled exception, dump in {DumpDirectory}.", ex ?? new Exception("unknown"));
    }

    public static void Warn(string message) => _logger?.Warning("Diag", message);

    private static void WatchUi()
    {
        var hung = false;
        var hungSince = 0L;
        while (!_stopping)
        {
            try
            {
                var ui = _ui;
                if (ui is { IsHandleCreated: true, IsDisposed: false })
                {
                    ui.BeginInvoke(() => Interlocked.Exchange(ref _lastPongTicks, Environment.TickCount64));
                }

                Thread.Sleep(5000);
                var silent = (Environment.TickCount64 - Interlocked.Read(ref _lastPongTicks)) / 1000;
                if (silent >= HangSeconds && !hung)
                {
                    hung = true;
                    hungSince = Environment.TickCount64;
                    using var p = Process.GetCurrentProcess();
                    _logger?.Warning("Diag", $"UI thread not responding for {silent} s (threads {p.Threads.Count}, memory {p.WorkingSet64 / 1048576} MB, handles {p.HandleCount}). Writing a dump.");
                    WriteDump("hang");
                }
                else if (silent < HangSeconds && hung)
                {
                    hung = false;
                    _logger?.Info("Diag", $"UI thread responsive again after {(Environment.TickCount64 - hungSince) / 1000 + HangSeconds} s.");
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger?.Debug("Diag", "Watchdog tick failed.", ex);
                Thread.Sleep(5000);
            }
        }
    }

    private static void WriteDump(string kind)
    {
        try
        {
            Directory.CreateDirectory(DumpDirectory);
            var path = Path.Combine(DumpDirectory, $"{kind}-{DateTime.Now:yyyyMMdd-HHmmss}.dmp");
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var p = Process.GetCurrentProcess())
            {
                // MiniDumpWithThreadInfo | MiniDumpWithHandleData: stacks of every thread, small file
                MiniDumpWriteDump(p.Handle, (uint)p.Id, fs.SafeFileHandle, 0x1000 | 0x4, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            }

            foreach (var old in new DirectoryInfo(DumpDirectory).GetFiles("*.dmp").OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepDumps))
            {
                old.Delete();
            }
        }
        catch
        {
            // diagnostics must never break the app
        }
    }

    [DllImport("dbghelp.dll", SetLastError = true)]
    private static extern bool MiniDumpWriteDump(IntPtr process, uint processId, Microsoft.Win32.SafeHandles.SafeFileHandle file, int dumpType, IntPtr exception, IntPtr userStream, IntPtr callback);
}
