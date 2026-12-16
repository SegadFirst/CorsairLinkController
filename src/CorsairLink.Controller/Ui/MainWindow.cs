using CorsairLink.LightingUi;

namespace CorsairLink.Controller.Ui;

/// <summary>Single window: Fans (live + settings), Curves (graphical editor), Lighting.</summary>
public sealed class MainWindow : Form
{
    public const int FansTab = 0;
    public const int CurvesTab = 1;
    public const int LightingTab = 2;

    private readonly ControllerService _service;
    private readonly FanDraft _draft;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly FansPanel _fans;
    private readonly CurvesPanel _curves;
    private readonly LightingPanel _lighting = new();
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(0, 8, 0, 0), MaximumSize = new Size(820, 0) };
    private readonly Button _save = new() { Text = "Guardar cambios", AutoSize = true, Enabled = false };
    private readonly Button _discard = new() { Text = "Descartar", AutoSize = true, Enabled = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };

    public MainWindow(ControllerService service)
    {
        _service = service;
        _draft = new FanDraft(service.EditableConfig());
        _fans = new FansPanel(_draft);
        _curves = new CurvesPanel(_draft);

        Text = "CorsairLink Controller";
        Font = new Font("Segoe UI", 9.5f);
        Size = new Size(1080, 780);
        MinimumSize = new Size(900, 640);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppPaths.AppIcon;

        AddTab("Ventiladores", _fans);
        AddTab("Curvas", _curves);
        var lightingPage = new TabPage("Iluminación") { AutoScroll = true };
        lightingPage.Controls.Add(_lighting);
        _tabs.TabPages.Add(lightingPage);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8), WrapContents = false };
        bottom.Controls.Add(_save);
        bottom.Controls.Add(_discard);
        bottom.Controls.Add(_status);

        Controls.Add(_tabs);
        Controls.Add(bottom);

        _save.Click += (_, _) => Save();
        _discard.Click += (_, _) => Discard();
        _draft.Changed += UpdateButtons;
        _tabs.SelectedIndexChanged += (_, _) => UpdateButtons();
        _timer.Tick += (_, _) => ShowStatus();
        _timer.Start();
        ShowStatus();
    }

    private void AddTab(string title, Control content)
    {
        var page = new TabPage(title);
        page.Controls.Add(content);
        _tabs.TabPages.Add(page);
    }

    public void SelectTab(int index) => _tabs.SelectedIndex = index;

    private void UpdateButtons()
    {
        var fanTabs = _tabs.SelectedIndex != LightingTab;
        _save.Visible = _discard.Visible = fanTabs;
        _save.Enabled = _discard.Enabled = _draft.Dirty;
        Text = _draft.Dirty ? "CorsairLink Controller  ·  cambios sin guardar" : "CorsairLink Controller";
    }

    private void ShowStatus()
    {
        var status = _service.Status;
        if (status is null)
        {
            _status.Text = "Arrancando…";
            return;
        }

        _fans.ShowStatus(status);
        _curves.ShowStatus(status);

        if (_tabs.SelectedIndex == LightingTab)
        {
            _status.Text = "La iluminación se guarda sola al cambiar algo.";
            _status.ForeColor = SystemColors.GrayText;
            return;
        }

        _status.Text = status.Problem is not null ? $"⚠ {status.Problem}"
            : _draft.Dirty ? "Hay cambios sin guardar: los ventiladores siguen con la configuración anterior."
            : $"{status.Time:HH:mm:ss} · {string.Join(" · ", status.Devices)}";
        _status.ForeColor = status.Problem is not null ? Color.Firebrick : _draft.Dirty ? Color.DarkOrange : SystemColors.GrayText;
    }

    private bool Save()
    {
        var errors = _service.ApplyFanConfig(_draft.Config.Clone());
        if (errors.Count > 0)
        {
            MessageBox.Show(this, "No se ha guardado. Corrige esto primero:\n\n• " + string.Join("\n• ", errors), "Guardar", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        _draft.Reset(_service.EditableConfig());
        ShowStatus();
        return true;
    }

    private void Discard()
    {
        _draft.Reset(_service.EditableConfig());
        ShowStatus();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_draft.Dirty && e.CloseReason == CloseReason.UserClosing)
        {
            var answer = MessageBox.Show(this, "Hay cambios de ventiladores sin guardar. ¿Guardarlos?", "CorsairLink Controller", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel || (answer == DialogResult.Yes && !Save()))
            {
                e.Cancel = true;
                return;
            }
        }

        _lighting.Flush();
        _timer.Stop();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        MemoryRelease.AfterWindowClosed();
    }
}
