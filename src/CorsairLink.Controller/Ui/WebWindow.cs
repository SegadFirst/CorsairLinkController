using System.Diagnostics;
using CorsairLink.FanEngine;
using CorsairLink.LightingUi;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CorsairLink.Controller.Ui;

/// <summary>
/// Modern window: the HTML/CSS/SVG interface in ui\ rendered by WebView2.
/// Bridge (JSON messages):
///   app → ui: init (fans.json, lighting, sensors), status (1 s), leds (~10/s while requested), saved, toast
///   ui → app: ready, saveFans, saveLighting, identify, leds {on}, saveProfile, applyProfile, deleteProfile
/// </summary>
public sealed class WebWindow : Form
{
    private const string Host = "corsairlink.app";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, // a NaN sensor must not break the UI
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly ControllerService _service;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(7, 8, 13) };
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _ledTimer = new() { Interval = 100 };
    private readonly System.Windows.Forms.Timer _identifyTimer = new() { Interval = 3000 };
    private LightingState? _lighting;
    private bool _ready;

    public WebWindow(ControllerService service)
    {
        _service = service;
        Text = "CorsairLink";
        Icon = AppPaths.AppIcon;
        Size = new Size(1440, 920);
        MinimumSize = new Size(1100, 720);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(7, 8, 13);
        Controls.Add(_web);

        _statusTimer.Tick += (_, _) => SendStatus();
        _ledTimer.Tick += (_, _) => SendLeds();
        _identifyTimer.Tick += (_, _) => EndIdentify();
        Load += async (_, _) => await InitializeAsync();
        Updater.UpdateFound += OnUpdateFound;
        FormClosed += (_, _) => Updater.UpdateFound -= OnUpdateFound;
    }

    private void OnUpdateFound(UpdateInfo info)
    {
        if (IsHandleCreated && !IsDisposed)
        {
            BeginInvoke(() => Post(new { type = "update", update = info }));
        }
    }

    /// <summary>True when the WebView2 runtime is available (otherwise the classic window is used).</summary>
    public static bool IsSupported()
    {
        try
        {
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch
        {
            return false;
        }
    }

    private async Task InitializeAsync()
    {
        try
        {
            var dataDir = Path.Combine(AppPaths.DataDirectory, "webview");
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
#if !DEBUG
            core.Settings.AreDevToolsEnabled = false;
#endif
            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.DenyCors);
            core.WebMessageReceived += OnMessage;
            core.NewWindowRequested += (_, e) => e.Handled = true; // stay inside the app
            core.Navigate($"https://{Host}/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"No se pudo iniciar la interfaz (WebView2):\n{ex.Message}", "CorsairLink", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private void Post(object message)
    {
        if (_ready && _web.CoreWebView2 is { } core)
        {
            core.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));
        }
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = JsonNode.Parse(e.WebMessageAsJson) as JsonObject;
            switch (msg?["type"]?.GetValue<string>())
            {
                case "ready":
                    _ready = true;
                    SendInit();
                    SendStatus();
                    _statusTimer.Start();
                    Post(VersionMessage());
                    break;

                case "checkUpdate":
                    _ = CheckUpdateAsync();
                    break;

                case "setAutoUpdate":
                    Updater.SetAutoCheck(msg["on"]?.GetValue<bool>() == true);
                    Post(VersionMessage());
                    break;

                case "openData":
                    Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.DataDirectory) { UseShellExecute = true });
                    break;

                case "openLog":
                    Process.Start(new ProcessStartInfo(AppPaths.LogPath) { UseShellExecute = true });
                    break;

                case "openRepo":
                    Process.Start(new ProcessStartInfo($"https://github.com/{Updater.Repo}") { UseShellExecute = true });
                    break;

                case "installUpdate":
                    _ = InstallUpdateAsync();
                    break;

                case "leds":
                    if (msg["on"]?.GetValue<bool>() == true)
                    {
                        _ledTimer.Start();
                    }
                    else
                    {
                        _ledTimer.Stop();
                    }

                    break;

                case "saveFans":
                    SaveFans(msg["config"]!.ToJsonString());
                    break;

                case "saveLighting":
                    SaveLighting(msg["state"]!.AsObject());
                    break;

                case "identify":
                    Identify(msg["zones"]!.AsArray().Select(z => z!.GetValue<string>()).ToList());
                    break;

                case "saveProfile":
                    {
                        var kind = msg["kind"]?.GetValue<string>() ?? ProfileStore.Full;
                        var profile = ProfileStore.Save(msg["name"]!.GetValue<string>(), kind, kind == ProfileStore.Full ? _service.EditableConfig().ToJson() : null);
                        Post(new { type = "profiles", profiles = ProfileStore.List() });
                        Post(new { type = "toast", kind = "ok", text = $"Perfil \"{profile.Name}\" guardado" });
                        break;
                    }

                case "applyProfile":
                    ApplyProfile(msg["id"]!.GetValue<string>());
                    break;

                case "autostart":
                    if (msg["on"]?.GetValue<bool>() == true)
                    {
                        AutoStart.Enable();
                    }
                    else
                    {
                        AutoStart.Disable();
                    }

                    Post(new { type = "startup", startup = AutoStart.State() });
                    Post(new { type = "toast", kind = "ok", text = AutoStart.IsEnabled() ? "La app arrancará al iniciar sesión en Windows" : "Ya no arrancará con Windows" });
                    break;

                case "fanControlStartup":
                    AutoStart.SetFanControlStartup(msg["on"]?.GetValue<bool>() == true);
                    Post(new { type = "startup", startup = AutoStart.State() });
                    break;

                case "lcd":
                {
                    var lcd = new LcdSettings
                    {
                        Enabled = msg["enabled"]?.GetValue<bool>() == true,
                        Brightness = Math.Clamp(msg["brightness"]?.GetValue<int>() ?? 80, 0, 100),
                        Rotation = (msg["rotation"]?.GetValue<int>() ?? 0) & 3,
                        Layout = msg["layout"]?.GetValue<string>() ?? _service.Lcd.Settings.Layout,
                    };
                    _service.Lcd.Apply(lcd);
                    Post(new { type = "lcd", lcd = LcdDto() });
                    break;
                }

                case "fanTest":
                    _service.Fans.Override(Kind(msg), msg["channel"]!.GetValue<int>(), msg["percent"]?.GetValue<int>() ?? 100, TimeSpan.FromSeconds(msg["seconds"]?.GetValue<int>() ?? 15));
                    break;

                case "fanTestStop":
                    _service.Fans.ClearOverride(Kind(msg), msg["channel"]!.GetValue<int>());
                    break;

                case "fanIgnore":
                    FanTools.Ignore(FanTools.Key(Kind(msg), msg["channel"]!.GetValue<int>()));
                    SendStatus();
                    break;

                case "fanCalibrate":
                {
                    var kind = Kind(msg);
                    var channel = msg["channel"]!.GetValue<int>();
                    var key = FanTools.Key(kind, channel);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var result = await _service.Fans.Calibrate(kind, channel, msg["isPump"]?.GetValue<bool>() ?? false, () => _service.ChannelRpm(kind, channel),
                                (text, pct) => BeginInvoke(() => Post(new { type = "calib", key, text, pct })), CancellationToken.None);
                            BeginInvoke(() => Post(new { type = "calibDone", key, result }));
                        }
                        catch (Exception ex)
                        {
                            BeginInvoke(() => Post(new { type = "calibDone", key, error = ex.Message }));
                        }
                    });
                    break;
                }

                case "addFanToProfiles":
                {
                    var n = msg["control"] is System.Text.Json.Nodes.JsonObject control ? ProfileStore.AddControlToFullProfiles(control) : 0;
                    if (n > 0)
                    {
                        Post(new { type = "toast", kind = "ok", text = $"Añadido también a {n} perfil{(n == 1 ? "" : "es")} completo{(n == 1 ? "" : "s")}" });
                    }

                    break;
                }

                case "lcdLayouts":
                    Post(new { type = "lcdLayouts", layouts = LcdLayouts.List(), fonts = LcdFonts.Names() });
                    break;

                case "lcdRender":
                {
                    var layout = msg["layout"] is { } node ? LcdLayouts.Parse(node.ToJsonString()) : null;
                    if (layout is not null)
                    {
                        Post(new { type = "lcdRendered", seq = msg["seq"]?.GetValue<int>() ?? 0, image = "data:image/jpeg;base64," + Convert.ToBase64String(_service.Lcd.Preview(layout)), anim = _service.Lcd.AnimationStatus });
                    }

                    break;
                }

                case "lcdSaveLayout":
                {
                    var layout = msg["layout"] is { } node ? LcdLayouts.Parse(node.ToJsonString()) : null;
                    if (layout is null || string.IsNullOrWhiteSpace(layout.Name))
                    {
                        Post(new { type = "toast", kind = "bad", text = "Diseño no válido" });
                        break;
                    }

                    layout.Name = layout.Name.Trim();
                    var old = msg["oldName"]?.GetValue<string>();
                    LcdLayouts.Save(layout);
                    if (old is not null && !old.Equals(layout.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        LcdLayouts.Delete(old);
                        if (_service.Lcd.Settings.Layout.Equals(old, StringComparison.OrdinalIgnoreCase))
                        {
                            var st = _service.Lcd.Settings;
                            _service.Lcd.Apply(new LcdSettings { Enabled = st.Enabled, Brightness = st.Brightness, Rotation = st.Rotation, Layout = layout.Name });
                        }
                    }

                    Post(new { type = "lcdLayouts", layouts = LcdLayouts.List(), saved = layout.Name });
                    Post(new { type = "lcd", lcd = LcdDto() });
                    Post(new { type = "toast", kind = "ok", text = $"Diseño «{layout.Name}» guardado" });
                    break;
                }

                case "lcdDeleteLayout":
                {
                    var name = msg["name"]?.GetValue<string>();
                    if (name is not null)
                    {
                        LcdLayouts.Delete(name);
                        if (_service.Lcd.Settings.Layout.Equals(name, StringComparison.OrdinalIgnoreCase))
                        {
                            var st = _service.Lcd.Settings;
                            _service.Lcd.Apply(new LcdSettings { Enabled = st.Enabled, Brightness = st.Brightness, Rotation = st.Rotation, Layout = LcdLayouts.List().FirstOrDefault()?.Name ?? "Líquido" });
                        }
                    }

                    Post(new { type = "lcdLayouts", layouts = LcdLayouts.List() });
                    Post(new { type = "lcd", lcd = LcdDto() });
                    break;
                }

                case "lcdPreview":
                    Post(new { type = "lcdPreview", image = _service.Lcd.LastImage is { } img ? "data:image/jpeg;base64," + Convert.ToBase64String(img) : null, state = _service.Lcd.State, anim = _service.Lcd.AnimationStatus });
                    break;

                case "lcdPickMedia":
                {
                    string? picked = null;
                    if (msg["folder"]?.GetValue<bool>() == true)
                    {
                        using var folder = new FolderBrowserDialog { Description = "Carpeta con las imágenes de la animación (se usan por orden de nombre)", UseDescriptionForTitle = true };
                        picked = folder.ShowDialog(this) == DialogResult.OK ? folder.SelectedPath : null;
                    }
                    else
                    {
                        using var file = new OpenFileDialog
                        {
                            Title = "Animación para la pantalla",
                            Filter = "GIF y vídeos|*.gif;*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.mpg;*.mpeg|Todos los archivos|*.*",
                        };
                        picked = file.ShowDialog(this) == DialogResult.OK ? file.FileName : null;
                    }

                    if (picked is not null)
                    {
                        Post(new { type = "lcdMedia", path = picked });
                    }

                    break;
                }

                case "reinit":
                    SendInit();
                    break;

                case "beast":
                    _service.SetManualBeast(msg["on"]?.GetValue<bool>() == true);
                    SendStatus();
                    break;

                case "saveGradient":
                    GradientStore.Save(msg["name"]!.GetValue<string>(), msg["colors"]!.AsArray().Select(c => c!.GetValue<string>()).ToList());
                    Post(new { type = "gradients", gradients = GradientStore.ToDto() });
                    Post(new { type = "toast", kind = "ok", text = "Degradado guardado" });
                    break;

                case "deleteGradient":
                    GradientStore.Delete(msg["name"]!.GetValue<string>());
                    Post(new { type = "gradients", gradients = GradientStore.ToDto() });
                    break;

                case "deleteProfile":
                    ProfileStore.Delete(msg["id"]!.GetValue<string>());
                    Post(new { type = "profiles", profiles = ProfileStore.List() });
                    break;
            }
        }
        catch (Exception ex)
        {
            Post(new { type = "toast", kind = "error", text = $"Error: {ex.Message}" });
        }
    }

    // --- updates ---

    private async Task CheckUpdateAsync()
    {
        var info = await Updater.CheckAsync();
        BeginInvoke(() => Post(new { type = "updateChecked", update = info, version = Updater.CurrentText, lastChecked = Updater.LastChecked }));
    }

    private static object VersionMessage() => new
    {
        type = "version",
        version = Updater.CurrentText,
        update = Updater.Latest,
        autoUpdate = Updater.AutoCheck,
        lastChecked = Updater.LastChecked,
        repo = Updater.Repo,
        dataDir = AppPaths.DataDirectory,
    };

    private async Task InstallUpdateAsync()
    {
        if (Updater.Latest is not { } info)
        {
            return;
        }

        try
        {
            var progress = new Progress<int>(pct => Post(new { type = "updateProgress", pct }));
            await Updater.StageAndLaunchAsync(info, progress);
            Post(new { type = "updateProgress", pct = 100, restarting = true });
            await Task.Delay(800);
            Application.Exit(); // controllers go back to hardware mode; the installer script restarts the app
        }
        catch (Exception ex)
        {
            Post(new { type = "updateError", text = ex.Message });
        }
    }

    // --- app → ui ---

    private void SendInit()
    {
        _lighting = LightingFile.Load(LightingFile.ReadZones());
        var fansJson = JsonNode.Parse(_service.EditableConfig().ToJson());
        Post(new { type = "init", fans = fansJson, lighting = LightingToDto(_lighting), profiles = ProfileStore.List(), gradients = GradientStore.ToDto(), gpuRgb = _service.GpuRgbModel, startup = AutoStart.State(), lcd = LcdDto() });
    }

    private void SendStatus()
    {
        if (_service.Status is { } status)
        {
            Post(new { type = "status", status, newFans = _service.UnconfiguredFans(), calibrating = _service.Fans.Calibrating });
        }
    }

    private void SendLeds() => Post(new { type = "leds", zones = _service.ZoneColorsHex() });

    // --- ui → app ---

    private void SaveFans(string configJson)
    {
        FanConfig config;
        try
        {
            config = FanConfig.Parse(configJson);
        }
        catch (Exception ex)
        {
            Post(new { type = "saved", ok = false, errors = new[] { $"Configuración no válida: {ex.Message}" } });
            return;
        }

        var errors = _service.ApplyFanConfig(config);
        Post(new { type = "saved", ok = errors.Count == 0, errors, fans = errors.Count == 0 ? JsonNode.Parse(_service.EditableConfig().ToJson()) : null });
    }

    private void SaveLighting(JsonObject dto)
    {
        _lighting = LightingFromDto(dto);
        if (!_identifyTimer.Enabled)
        {
            LightingFile.Save(_lighting);
        }
    }

    private void ApplyProfile(string id)
    {
        var (kind, fansJson, lightingJson) = ProfileStore.Load(id);
        if (fansJson is not null)
        {
            var errors = _service.ApplyFanConfig(FanConfig.Parse(fansJson));
            if (errors.Count > 0)
            {
                Post(new { type = "toast", kind = "error", text = "El perfil no se ha aplicado:\n• " + string.Join("\n• ", errors) });
                return;
            }
        }

        ProfileStore.WriteLighting(lightingJson);
        System.Threading.Thread.Sleep(150); // let the lighting file settle before re-reading it
        SendInit();
        Post(new { type = "toast", kind = "ok", text = kind == ProfileStore.Full ? "Perfil aplicado: ventiladores e iluminación" : "Perfil de iluminación aplicado" });
    }

    private void Identify(IReadOnlyCollection<string> zones)
    {
        if (_lighting is null || zones.Count == 0)
        {
            return;
        }

        LightingFile.SaveIdentify(zones, _lighting.Order);
        _identifyTimer.Stop();
        _identifyTimer.Start();
    }

    private void EndIdentify()
    {
        _identifyTimer.Stop();
        if (_lighting is not null)
        {
            LightingFile.Save(_lighting);
        }

        Post(new { type = "identified" });
    }

    // --- lighting DTO (same model as the classic lighting window) ---

    private static string ModeName(LightingMode m) => m switch
    {
        LightingMode.Rainbow => "rainbow",
        LightingMode.Colors => "colors",
        LightingMode.Off => "off",
        LightingMode.FanControl => "fanControl",
        LightingMode.Temperature => "temperature",
        _ => "static",
    };

    private static LightingMode ParseMode(string? s) => s switch
    {
        "rainbow" => LightingMode.Rainbow,
        "colors" => LightingMode.Colors,
        "off" => LightingMode.Off,
        "fanControl" => LightingMode.FanControl,
        "temperature" => LightingMode.Temperature,
        _ => LightingMode.Static,
    };

    private static object LightingToDto(LightingState state) => new
    {
        enabled = state.Enabled,
        brightness = state.Brightness,
        gpuLighting = state.GpuLighting,
        groups = state.GroupNames.Where(g => state.Elements.Values.Any(e => e.GroupId == g.Key)).Select(g => new { id = g.Key, name = g.Value }).ToList(),
        elements = state.Order.Select(id =>
        {
            var e = state.Elements[id];
            return new
            {
                id,
                name = state.DisplayName(id),
                defaultName = LightingFile.DefaultName(id),
                group = e.GroupId,
                mode = ModeName(e.Mode),
                colors = e.Colors.Select(LightingFile.Hex).ToArray(),
                colorCount = e.ColorCount,
                animation = e.Animation.ToString().ToLowerInvariant(),
                across = e.Across,
                period = e.PeriodSeconds,
                source = e.TemperatureSource,
                minTemp = e.MinTemperature,
                maxTemp = e.MaxTemperature,
            };
        }).ToList(),
    };

    private static LightingState LightingFromDto(JsonObject dto)
    {
        var state = new LightingState
        {
            Enabled = dto["enabled"]?.GetValue<bool>() ?? true,
            Brightness = Math.Clamp(dto["brightness"]?.GetValue<int>() ?? 60, 0, 100),
            GpuLighting = dto["gpuLighting"]?.GetValue<bool>() ?? false,
        };

        foreach (var node in dto["elements"]!.AsArray())
        {
            var e = node!.AsObject();
            var id = e["id"]!.GetValue<string>();
            state.Order.Add(id);
            var name = e["name"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(name) && name != LightingFile.DefaultName(id))
            {
                state.Names[id] = name!.Trim();
            }

            var s = new ElementSettings
            {
                Mode = ParseMode(e["mode"]?.GetValue<string>()),
                ColorCount = Math.Clamp(e["colorCount"]?.GetValue<int>() ?? 2, 1, ElementSettings.MaxColors),
                GroupId = e["group"]?.GetValue<string>(),
                Animation = (e["animation"]?.GetValue<string>()) switch { "fade" => ColorsAnimation.Fade, "still" => ColorsAnimation.Still, _ => ColorsAnimation.Wave },
                Across = e["across"]?.GetValue<bool>() ?? true,
                PeriodSeconds = Math.Clamp(e["period"]?.GetValue<int>() ?? 6, 2, 30),
                TemperatureSource = e["source"]?.GetValue<string>(),
                MinTemperature = e["minTemp"]?.GetValue<double>() ?? 30,
                MaxTemperature = e["maxTemp"]?.GetValue<double>() ?? 40,
            };

            var colors = e["colors"]?.AsArray().Select(c => c!.GetValue<string>()).ToList() ?? new List<string>();
            for (var i = 0; i < Math.Min(ElementSettings.MaxColors, colors.Count); i++)
            {
                if (TryHex(colors[i], out var color))
                {
                    s.Colors[i] = color;
                }
            }

            state.Elements[id] = s;
        }

        if (dto["groups"] is JsonArray groups)
        {
            foreach (var g in groups.OfType<JsonObject>())
            {
                var gid = g["id"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(gid))
                {
                    state.GroupNames[gid!] = g["name"]?.GetValue<string>() ?? gid!;
                }
            }
        }

        return state;
    }

    private static bool TryHex(string s, out Color color)
    {
        color = default;
        s = s.Trim().TrimStart('#');
        if (s.Length != 6 || !int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            return false;
        }

        color = Color.FromArgb((rgb >> 16) & 0xff, (rgb >> 8) & 0xff, rgb & 0xff);
        return true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _statusTimer.Stop();
        _ledTimer.Stop();
        if (_identifyTimer.Enabled)
        {
            EndIdentify();
        }

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _web.Dispose(); // ends the msedgewebview2 processes now, not at the next GC
        MemoryRelease.AfterWindowClosed();
    }

    private object LcdDto() => new { model = _service.Lcd.Model, enabled = _service.Lcd.Settings.Enabled, brightness = _service.Lcd.Settings.Brightness, rotation = _service.Lcd.Settings.Rotation, layout = _service.Lcd.Settings.Layout, layouts = LcdLayouts.List().Select(l => l.Name).ToList() };

    private static CorsairLink.FanEngine.DeviceKind Kind(System.Text.Json.Nodes.JsonObject msg) =>
        Enum.Parse<CorsairLink.FanEngine.DeviceKind>(msg["device"]!.GetValue<string>(), ignoreCase: true);
}
