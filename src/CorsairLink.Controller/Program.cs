using CorsairLink.FanEngine;
using System.Diagnostics;

namespace CorsairLink.Controller;

internal static class Program
{
    private const string Title = "Comet";
    private static ControllerService? _service;

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // used by the installer: register the start-with-Windows task and leave
        if (args.Contains("--enable-startup", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                AutoStart.Enable();
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        using var single = new Mutex(true, @"Global\CorsairLinkController", out var first);
        if (!first)
        {
            MessageBox.Show("Comet ya está en marcha (icono junto al reloj).", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        // Fan Control and this app must not drive the same controllers at the same time
        if (Process.GetProcessesByName("FanControl").Length > 0)
        {
            MessageBox.Show("FanControl está abierto. Ciérralo del todo (también el icono junto al reloj) y vuelve a abrir Comet.\n\nNo se ha tocado ningún ventilador.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }

        var logger = new FileLogger(AppPaths.LogPath);
        logger.Info("App", "Starting");

        FanConfig config;
        try
        {
            config = LoadOrImportConfig(logger);
        }
        catch (Exception ex)
        {
            logger.Error("App", "No fan configuration", ex);
            MessageBox.Show($"No se pudo cargar ni importar la configuración de ventiladores:\n{ex.Message}", Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            CrashDiagnostics.OnUnhandled(e.ExceptionObject as Exception);
            logger.Error("App", "Unhandled exception: handing the controllers back to hardware mode", (Exception)e.ExceptionObject);
            StopService();
        };
        Application.ThreadException += (_, e) => logger.Error("App", "UI exception", e.Exception);
        Application.ApplicationExit += (_, _) => StopService();

        try
        {
            AutoStart.RefreshPathIfEnabled(); // the app was moved/updated: keep the logon task pointing here
        }
        catch (Exception ex)
        {
            logger.Warning("App", "Could not check the autostart task.", ex);
        }

        if (Process.GetProcessesByName("iCUE").Length > 0)
        {
            logger.Warning("App", "iCUE is running: it competes for the Corsair controllers.");
            MessageBox.Show("iCUE está abierto y compite por los controladores Corsair. Ciérralo (y el servicio Corsair) para que Comet los controle bien.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        Updater.Start(logger);
        _service = new ControllerService(logger, config);
        MemoryRelease.Schedule(TimeSpan.FromSeconds(30)); // drop what start-up (import, hardware scan) left behind

        var mcpSettings = McpSettings.Load();
        using var mcp = new McpServer(_service, logger, mcpSettings);
        if (mcpSettings.Enabled)
        {
            try
            {
                mcp.Start();
            }
            catch (Exception ex)
            {
                logger.Warning("App", "MCP server not started (port in use?).", ex);
            }
        }

        CrashDiagnostics.Start(logger);
        Application.Run(new TrayApp(_service, mcp, mcpSettings));
        mcp.Stop();
        StopService();
        CrashDiagnostics.Stop();
        logger.Info("App", "Stopped");
        return 0;
    }

    private static void StopService()
    {
        var service = Interlocked.Exchange(ref _service, null);
        service?.Dispose();
    }

    private static FanConfig LoadOrImportConfig(FileLogger logger)
    {
        if (File.Exists(AppPaths.FanConfigPath))
        {
            var existing = FanConfig.Load(AppPaths.FanConfigPath);

            // configs imported before GPU support: add the graphics card fans from Fan Control once
            if (AppPaths.FindFanControlConfig() is { } fanControl && FanControlImporter.MergeGpuControls(existing, fanControl) is var added and > 0)
            {
                existing.Save(AppPaths.FanConfigPath);
                logger.Info("Import", $"Added {added} GPU fan controls from {fanControl}");
            }

            return existing;
        }

        var source = AppPaths.FindFanControlConfig();
        if (source is null)
        {
            // a fresh install (no Fan Control to import from): start with sensible curves; the fans found
            // are offered one by one in the app, with the first curve suggested
            var fresh = FanConfig.CreateDefault();
            fresh.Save(AppPaths.FanConfigPath);
            logger.Info("Import", $"No Fan Control configuration found: created the default curves in {AppPaths.FanConfigPath}");
            return fresh;
        }

        var config = FanControlImporter.Import(source, out var notes);
        foreach (var note in notes)
        {
            logger.Info("Import", note);
        }

        config.Save(AppPaths.FanConfigPath);
        logger.Info("Import", $"Imported {config.Controls.Count} controls and {config.Curves.Count} curves from {source} into {AppPaths.FanConfigPath}");
        MessageBox.Show($"Curvas importadas de FanControl:\n{source}\n\n{config.Controls.Count} ventiladores/bomba y {config.Curves.Count} curvas.\nGuardadas en {AppPaths.FanConfigPath}.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return config;
    }
}
