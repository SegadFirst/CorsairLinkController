namespace CorsairLink.LightingUi;

/// <summary>Standalone lighting window (the same panel the controller shows in its Lighting tab).</summary>
public sealed class LightingWindow : Form
{
    private readonly LightingPanel _panel = new();

    public LightingWindow()
    {
        Text = "CorsairLink Lighting";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_panel);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _panel.Flush();
        base.OnFormClosing(e);
    }
}
