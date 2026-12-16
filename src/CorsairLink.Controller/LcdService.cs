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
                return RenderCached(_settings.Layout); // usually the cached JPEG of this second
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
            try
            {
                if (Model is not null && settings.Enabled && DateTime.UtcNow >= _retryAt)
                {
                    // the screen still gets a frame every second (it falls back to its own view otherwise),
                    // but it is only drawn again when something on it changed
                    Send(settings, RenderCached(settings.Layout));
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

            WaitHandle.WaitAny([_stop.WaitHandle, _wake], 1000);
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
    }
}
