using CorsairLink.Controller.Ui;

namespace CorsairLink.Controller;

/// <summary>Tray icon: live summary in the tooltip, status window, lighting window, exit.</summary>
public sealed class TrayApp : ApplicationContext
{
    private readonly ControllerService _service;
    private readonly NotifyIcon _icon;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private Form? _window;
    private readonly SynchronizationContext _ui;
    private string? _lastProblem;

    public TrayApp(ControllerService service, McpServer mcp, McpSettings mcpSettings)
    {
        _service = service;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Abrir CorsairLink…", null, (_, _) => ShowWindow(null));
        var autostart = new ToolStripMenuItem("Iniciar con Windows") { CheckOnClick = false };
        autostart.Click += (_, _) =>
        {
            try
            {
                if (AutoStart.IsEnabled())
                {
                    AutoStart.Disable();
                }
                else
                {
                    AutoStart.Enable();
                    if (AutoStart.FanControlState() == "enabled")
                    {
                        _icon.ShowBalloonTip(6000, "FanControl también arranca con Windows", "Desactiva su arranque en CorsairLink → Perfiles → Arranque para que no se peleen por los dispositivos.", ToolTipIcon.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "CorsairLink", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        menu.Opening += (_, _) => autostart.Checked = AutoStart.IsEnabled();
        menu.Items.Add(autostart);

        var mcpItem = new ToolStripMenuItem("Servidor MCP (conectar una IA)");
        mcpItem.Click += (_, _) =>
        {
            try
            {
                if (mcp.Running)
                {
                    mcp.Stop();
                    mcpSettings.Enabled = false;
                    mcpSettings.Save();
                }
                else
                {
                    mcpSettings.Enabled = true;
                    mcp.Start();
                    _icon.ShowBalloonTip(6000, "Servidor MCP activo", $"{mcp.Url}\nUsa \"Copiar configuración MCP\" para conectar tu IA.", ToolTipIcon.Info);
                }
            }
            catch (Exception ex)
            {
                mcpSettings.Enabled = false;
                MessageBox.Show($"No se pudo iniciar el servidor MCP (¿puerto {mcpSettings.Port} ocupado?):\n{ex.Message}", "CorsairLink", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        var mcpCopy = new ToolStripMenuItem("Copiar configuración MCP (Claude Code)");
        mcpCopy.Click += (_, _) =>
        {
            mcpSettings.EnsureToken();
            mcpSettings.Save();
            Clipboard.SetText($"claude mcp add --transport http corsairlink {mcp.Url} --header \"Authorization: Bearer {mcpSettings.Token}\"");
            _icon.ShowBalloonTip(4000, "Copiado", "Pega el comando en una terminal para conectar Claude Code.", ToolTipIcon.Info);
        };
        menu.Opening += (_, _) =>
        {
            mcpItem.Checked = mcp.Running;
            mcpCopy.Enabled = mcp.Running;
        };
        menu.Items.Add(mcpItem);
        menu.Items.Add(mcpCopy);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Salir (los controladores vuelven a su perfil guardado)", null, (_, _) => ExitThread());

        _icon = new NotifyIcon
        {
            Icon = AppPaths.AppIcon,
            Text = "CorsairLink Controller",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ShowWindow(null);
        _timer.Tick += (_, _) => UpdateIcon();

        // the menu (a control) exists now, so the WinForms context is installed: alerts come from the loop thread
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _service.AlertRaised += alert => _ui.Post(_ =>
        {
            if (alert.Level != FanEngine.AlertLevel.Info)
            {
                _icon.ShowBalloonTip(6000, alert.Title, $"{alert.Detail}{(alert.Action is null ? string.Empty : $"\n{alert.Action}")}",
                    alert.Level == FanEngine.AlertLevel.Critical ? ToolTipIcon.Error : ToolTipIcon.Warning);
            }
        }, null);
        Updater.UpdateFound += info => _ui.Post(_ =>
        {
            _icon.BalloonTipClicked += OpenFromBalloon;
            _icon.ShowBalloonTip(8000, "Actualización disponible", $"CorsairLink {info.Version} está lista. Pulsa para ver los cambios.", ToolTipIcon.Info);
        }, null);
        _timer.Start();
    }

    private void OpenFromBalloon(object? sender, EventArgs e)
    {
        _icon.BalloonTipClicked -= OpenFromBalloon;
        ShowWindow(null);
    }

    private void UpdateIcon()
    {
        var status = _service.Status;
        if (status is null)
        {
            return;
        }

        var cpu = status.Sensors.FirstOrDefault(s => s.Id.Contains("cpu", StringComparison.OrdinalIgnoreCase));
        var liquid = status.Sensors.FirstOrDefault(s => s.Id.StartsWith("corsair/link/temperature", StringComparison.OrdinalIgnoreCase));
        var text = $"CPU {Fmt(cpu?.Value)} · Líquido {Fmt(liquid?.Value)}";
        if (status.Problem is not null)
        {
            text = "⚠ " + text;
        }

        _icon.Text = text.Length > 63 ? text[..63] : text;

        if (status.Problem != _lastProblem)
        {
            _lastProblem = status.Problem;
            if (status.Problem is not null)
            {
                _icon.ShowBalloonTip(5000, "CorsairLink Controller", status.Problem, ToolTipIcon.Warning);
            }
        }
    }

    private static string Fmt(double? v) => v is double d ? $"{d:0.#} °C" : "—";

    private void ShowWindow(int? tab)
    {
        if (!WebWindow.IsSupported())
        {
            MessageBox.Show("Falta el componente WebView2 de Microsoft para mostrar la interfaz.\n\nInstálalo desde https://developer.microsoft.com/microsoft-edge/webview2 (Evergreen Runtime). El control de ventiladores sigue funcionando desde el icono junto al reloj.", "CorsairLink Controller", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (_window is not WebWindow || _window.IsDisposed)
        {
            _window?.Close();
            _window = new WebWindow(_service);
        }

        _window.Show();
        if (_window.WindowState == FormWindowState.Minimized)
        {
            _window.WindowState = FormWindowState.Normal;
        }

        _window.Activate();
    }

    protected override void ExitThreadCore()
    {
        _timer.Stop();
        _icon.Visible = false;
        _icon.Dispose();
        _window?.Close();
        base.ExitThreadCore();
    }
}
