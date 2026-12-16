namespace CorsairLink.LightingUi;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new LightingWindow());
    }
}
