using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using CorsairLink.LightingUi;

namespace CorsairLink.Controller;

public sealed class LcdSettings
{
    public bool Enabled { get; set; }
    public int Brightness { get; set; } = 80;
    public int Rotation { get; set; } // quarter turns
    public string Layout { get; set; } = "Líquido";

    private static string FilePath => Path.Combine(LightingConfig.ConfigDirectory, "lcd.json");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public static LcdSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<LcdSettings>(File.ReadAllText(FilePath), Json) ?? new() : new();
        }
        catch
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(LightingConfig.ConfigDirectory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}

/// <summary>
/// Draws and sends the Titan LCD image once a second on its own thread (its own USB device, so the fan
/// and LED loops are never delayed). Off until enabled; on errors it lets go of the screen and retries
/// every 30 s; on exit the screen goes back to its own view.
/// </summary>
public sealed class LcdService : IDisposable
{
    private const string LOG = "LCD";
    private readonly FileLogger _logger;
    private readonly Func<LcdValues> _values;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly AutoResetEvent _wake = new(false);
    private LcdScreen? _screen;
    private LcdSettings _settings;
    private bool _settingsDirty = true;
    private int _failures;
    private DateTime _retryAt = DateTime.MinValue;

    public LcdService(FileLogger logger, Func<LcdValues> values)
    {
        _logger = logger;
        _values = values;
        _settings = LcdSettings.Load();
        try
        {
            LcdLayouts.EnsureTemplates();
        }
        catch (Exception ex)
        {
            _logger.Warning(LOG, "Could not write the starting designs.", ex);
        }
        try
        {
            Model = LcdScreen.Find()?.Name;
        }
        catch (Exception ex)
        {
            _logger.Warning(LOG, "Could not look for the LCD.", ex);
        }

        _logger.Info(LOG, Model is null ? "No LCD screen found." : $"{Model} found (screen {(_settings.Enabled ? "on" : "off until enabled")}).");
        _lastUsed = _live;
        _thread = new Thread(Run) { IsBackground = true, Name = "LCD", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Null when there is no screen.</summary>
    public string? Model { get; }

    public LcdSettings Settings => _settings;

    private byte[]? _lastImage;
    private string? _lastKey;
    private readonly object _renderLock = new();

    /// <summary>
    /// What the screen shows (the editor preview). While the screen is off nothing is drawn in the
    /// background: the image is drawn here, only when someone asks for it.
    /// </summary>
    public byte[]? LastImage
    {
        get
        {
            try
            {
                return RenderCurrent(_settings.Layout); // usually the cached JPEG of this second, or the animation's current frame
            }
            catch
            {
                return _lastImage;
            }
        }
    }

    /// <summary>
    /// Draws the design, or hands back the previous JPEG when nothing on it can have changed
    /// (same design file, same values, same minute): most seconds the temperatures are the same.
    /// </summary>
    private byte[] RenderCached(string layoutName)
    {
        lock (_renderLock)
        {
            var layout = CurrentLayout(layoutName);
            var values = _values();
            var key = ValuesKey(layoutName, values);
            if (_lastImage is not null && key == _lastKey)
            {
                return _lastImage;
            }

            var image = LcdLayoutRenderer.RenderJpeg(layout, values);
            _lastImage = image;
            _lastKey = key;
            return image;
        }
    }

    // ------------------------------------------------ animated backgrounds

    /// <summary>One animation being loaded or played: the live screen has one slot, the editor preview another.</summary>
    private sealed class AnimSlot
    {
        public string? Key;
        public LcdAnimation? Anim;
        public CancellationTokenSource? Cts;
        public string Status = string.Empty;
        public string? Stamp;
        public DateTime StampAt;
    }

    private readonly object _animLock = new();
    private readonly AnimSlot _live = new();
    private readonly AnimSlot _previewSlot = new();
    private AnimSlot _lastUsed;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Bitmap? _overlay;
    private string? _overlayKey;

    /// <summary>What the animation is doing (preparing, ready, error) for the editor; empty for still backgrounds.</summary>
    public string AnimationStatus
    {
        get
        {
            lock (_animLock)
            {
                return _lastUsed.Status;
            }
        }
    }

    private static string StampOf(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return Directory.Exists(full) ? $"d{Directory.GetLastWriteTimeUtc(full).Ticks}"
                : File.Exists(full) ? $"f{new FileInfo(full).Length}-{File.GetLastWriteTimeUtc(full).Ticks}" : "missing";
        }
        catch
        {
            return "invalid";
        }
    }

    /// <summary>
    /// The ready animation of a layout, or null while it is being prepared (the screen then shows the layers over black)
    /// or when the layout has no animated background. Preparing runs on a worker thread, once per source.
    /// </summary>
    private LcdAnimation? GetAnimation(LcdLayout layout, AnimSlot slot)
    {
        lock (_animLock)
        {
            _lastUsed = slot;
            var bg = layout.Background;
            if (bg.Type != "animation" || string.IsNullOrWhiteSpace(bg.Image))
            {
                Drop(slot);
                return null;
            }

            var fps = Math.Clamp(bg.Fps, 1, 30);
            var seconds = Math.Clamp(bg.MaxSeconds, 1, 300);
            if (slot.Stamp is null || DateTime.UtcNow - slot.StampAt > TimeSpan.FromSeconds(2))
            {
                slot.Stamp = StampOf(bg.Image);
                slot.StampAt = DateTime.UtcNow;
            }

            var key = $"{bg.Image}|{fps}|{seconds}|{slot.Stamp}";
            if (key == slot.Key)
            {
                return slot.Anim;
            }

            // the editor preview reuses what the screen already has
            if (slot == _previewSlot && _live.Key == key && _live.Anim is { } shared)
            {
                slot.Key = key;
                slot.Anim = shared;
                slot.Status = _live.Status;
                return shared;
            }

            slot.Cts?.Cancel();
            var cts = slot.Cts = new CancellationTokenSource();
            slot.Key = key;
            slot.Anim = null;
            slot.Status = "Preparando la animación…";
            var path = bg.Image;
            _ = Task.Run(() =>
            {
                try
                {
                    var anim = LcdAnimationLoader.Load(path, fps, seconds, text =>
                    {
                        lock (_animLock)
                        {
                            if (slot.Key == key)
                            {
                                slot.Status = text;
                            }
                        }
                    }, cts.Token);
                    lock (_animLock)
                    {
                        if (slot.Key == key)
                        {
                            slot.Anim = anim;
                            slot.Status = $"Lista · {anim.Count} fotogramas · {anim.Duration:0.#} s · {anim.Bytes / 1048576.0:0.#} MB";
                        }
                    }

                    _logger.Info(LOG, $"Animation ready: {path} ({anim.Count} frames, {anim.Duration:0.#} s, {anim.Bytes / 1048576.0:0.#} MB).");
                }
                catch (OperationCanceledException)
                {
                    // replaced by another source
                }
                catch (Exception ex)
                {
                    lock (_animLock)
                    {
                        if (slot.Key == key)
                        {
                            slot.Status = "Error: " + ex.Message;
                        }
                    }

                    _logger.Warning(LOG, $"Could not prepare the animation {path}.", ex);
                }
            });
            return null;
        }
    }

    private void Drop(AnimSlot slot)
    {
        if (slot.Key is null)
        {
            return;
        }

        slot.Cts?.Cancel();
        slot.Cts = null;
        slot.Key = null;
        slot.Anim = null;
        slot.Status = string.Empty;
        if (slot == _live)
        {
            _overlay?.Dispose();
            _overlay = null;
            _overlayKey = null;
        }
    }

    /// <summary>The image for the screen now: the animation's current frame (with the layers on top) or the still design.</summary>
    private byte[] RenderCurrent(string layoutName)
    {
        var layout = CurrentLayout(layoutName);
        if (layout.Background.Type == "animation" && GetAnimation(layout, _live) is { } anim)
        {
            return RenderFrame(layout, layoutName, anim);
        }

        return RenderCached(layoutName);
    }

    private byte[] RenderFrame(LcdLayout layout, string layoutName, LcdAnimation anim)
    {
        lock (_renderLock)
        {
            var frame = anim.FrameAt(_clock.Elapsed.TotalSeconds);
            if (!LcdLayoutRenderer.HasOverlay(layout))
            {
                return frame;
            }

            // the layers are drawn once per change of values (about once a second) and laid over every frame
            var values = _values();
            var key = ValuesKey(layoutName, values);
            if (_overlay is null || key != _overlayKey)
            {
                _overlay?.Dispose();
                _overlay = LcdLayoutRenderer.RenderOverlay(layout, values);
                _overlayKey = key;
            }

            return LcdLayoutRenderer.ComposeJpeg(frame, _overlay);
        }
    }

    private long _statFrames;
    private double _statMs;
    private long _statStart = Stopwatch.GetTimestamp();

    private void RecordFrame(double ms, int targetFps)
    {
        _statFrames++;
        _statMs += ms;
        var seconds = (Stopwatch.GetTimestamp() - _statStart) / (double)Stopwatch.Frequency;
        if (seconds >= 60)
        {
            _logger.Info(LOG, $"Animation: {_statFrames / seconds:0.0} fps sent (target {targetFps}), {_statMs / _statFrames:0.0} ms per frame (draw + USB).");
            _statFrames = 0;
            _statMs = 0;
            _statStart = Stopwatch.GetTimestamp();
        }
    }

    private string ValuesKey(string layoutName, LcdValues v)
    {
        var sb = new System.Text.StringBuilder(256);
        sb.Append(layoutName).Append('|').Append(_layoutStamp.Ticks).Append('|')
          .Append(DateTime.Now.ToString("yyyyMMddHHmm", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
          .Append(v.Liquid?.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
          .Append(v.Cpu?.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
          .Append(v.Gpu?.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
          .Append(v.Alert).Append('|');
        if (v.Sensors is not null)
        {
            foreach (var kv in v.Sensors)
            {
                sb.Append(kv.Key).Append('=').Append(kv.Value?.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(';');
            }
        }

        return sb.ToString();
    }

    public string State { get; private set; } = "off";

    public void Apply(LcdSettings settings)
    {
        _settings = settings;
        _settingsDirty = true;
        _failures = 0;
        _retryAt = DateTime.MinValue;
        settings.Save();
        _wake.Set();
    }

    private void Run()
    {
        while (!_stop.IsSet)
        {
            var settings = _settings;
            var wait = 1000;
            try
            {
                if (Model is not null && settings.Enabled && DateTime.UtcNow >= _retryAt)
                {
                    // the screen still gets a frame every second (it falls back to its own view otherwise),
                    // but it is only drawn again when something on it changed; an animation plays at its own rate
                    var started = Stopwatch.GetTimestamp();
                    Send(settings, RenderCurrent(settings.Layout));
                    var layout = CurrentLayout(settings.Layout);
                    if (layout.Background.Type == "animation")
                    {
                        var fps = Math.Clamp(layout.Background.Fps, 1, 30);
                        var elapsed = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                        LcdAnimation? anim;
                        lock (_animLock)
                        {
                            anim = _live.Anim;
                        }

                        if (anim is null)
                        {
                            wait = 500; // still preparing: look again soon
                        }
                        else if (anim.Count > 1)
                        {
                            wait = Math.Max(1, (int)(1000.0 / fps - elapsed));
                            RecordFrame(elapsed, fps);
                        }
                    }
                }
                else if (!settings.Enabled && _screen is not null)
                {
                    ReleaseScreen();
                    State = "off";
                }
            }
            catch (Exception ex)
            {
                _failures++;
                _logger.Warning(LOG, $"Write failed ({_failures}).", ex);
                ReleaseScreen();
                if (_failures >= 3)
                {
                    _retryAt = DateTime.UtcNow.AddSeconds(30);
                    State = "error";
                    _failures = 0;
                }
            }

            WaitHandle.WaitAny([_stop.WaitHandle, _wake], wait);
        }

        ReleaseScreen();
    }

    private LcdLayout? _layout;
    private string? _layoutName;
    private DateTime _layoutStamp;

    /// <summary>The chosen design, reloaded when its file changes; falls back to the built-in Líquido.</summary>
    private LcdLayout CurrentLayout(string name)
    {
        var file = LcdLayouts.FileFor(name);
        var stamp = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
        if (_layout is null || _layoutName != name || stamp != _layoutStamp)
        {
            _layout = LcdLayouts.Load(name) ?? LcdTemplates.Liquid();
            _layoutName = name;
            _layoutStamp = stamp;
        }

        return _layout;
    }

    /// <summary>Draws any design with the live values (for the editor preview).</summary>
    public byte[] Preview(LcdLayout layout)
    {
        lock (_renderLock)
        {
            if (layout.Background.Type == "animation" && GetAnimation(layout, _previewSlot) is { } anim)
            {
                var frame = anim.FrameAt(_clock.Elapsed.TotalSeconds);
                if (!LcdLayoutRenderer.HasOverlay(layout))
                {
                    return frame;
                }

                using var overlay = LcdLayoutRenderer.RenderOverlay(layout, _values());
                return LcdLayoutRenderer.ComposeJpeg(frame, overlay);
            }

            return LcdLayoutRenderer.RenderJpeg(layout, _values());
        }
    }

    private void Send(LcdSettings settings, byte[] image)
    {
        if (_screen is null)
        {
            _screen = LcdScreen.Find() ?? throw new InvalidOperationException("LCD not found");
            _screen.Open();
            _settingsDirty = true;
            _logger.Info(LOG, "Screen taken (volatile images, nothing saved on the device).");
        }

        if (_settingsDirty)
        {
            _screen.SetBrightness(settings.Brightness);
            _screen.SetRotation(settings.Rotation);
            _settingsDirty = false;
        }

        _screen.SendJpeg(image);
        _failures = 0;
        State = "on";
    }

    private void ReleaseScreen()
    {
        if (_screen is null)
        {
            return;
        }

        try
        {
            _screen.Release();
            _logger.Info(LOG, "Screen handed back to its own view.");
        }
        catch (Exception ex)
        {
            _logger.Warning(LOG, "Release failed.", ex);
        }

        _screen = null;
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(TimeSpan.FromSeconds(3));
        lock (_animLock)
        {
            Drop(_live);
            Drop(_previewSlot);
        }
    }
}
