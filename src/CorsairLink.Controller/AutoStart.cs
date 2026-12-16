using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace CorsairLink.Controller;

/// <summary>
/// Start with Windows through a scheduled task (at logon, highest privileges: no UAC prompt every boot),
/// plus the state of Fan Control's and iCUE's own autostart, which would fight for the controllers.
/// </summary>
public static class AutoStart
{
    public const string TaskName = "Comet";
    private const string OldTaskName = "CorsairLink Controller"; // the app's name before it was renamed
    private const string FanControlTask = "FanControl";

    public sealed record StartupState(bool Enabled, string FanControl, string Icue);

    public static StartupState State() => new(TaskExists(TaskName), FanControlState(), IcueAutorunState());

    public static bool IsEnabled() => TaskExists(TaskName);

    /// <summary>Creates (or updates) the logon task pointing at this executable.</summary>
    public static void Enable()
    {
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "CorsairLinkController.exe");
        var user = WindowsIdentity.GetCurrent().Name;
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Comet: ventiladores e iluminación</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId><Delay>PT15S</Delay></LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>"{SecurityElement.Escape(exe)}"</Command><WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exe)!)}</WorkingDirectory></Exec>
              </Actions>
            </Task>
            """;
        var file = Path.Combine(Path.GetTempPath(), $"corsairlink-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            Run($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F");
        }
        finally
        {
            File.Delete(file);
        }
    }

    public static void Disable()
    {
        if (TaskExists(TaskName))
        {
            Run($"/Delete /TN \"{TaskName}\" /F");
        }
    }

    /// <summary>If the task exists but points at another copy of the app (moved/updated), point it here.</summary>
    public static void RefreshPathIfEnabled()
    {
        // renamed app: move the old logon task to the new name (so it does not start twice or get lost)
        if (TaskExists(OldTaskName))
        {
            Enable();
            Run($"/Delete /TN \"{OldTaskName}\" /F", throwOnError: false);
            return;
        }

        var exe = Environment.ProcessPath;
        if (exe is null || !TaskExists(TaskName))
        {
            return;
        }

        var (_, output) = Run($"/Query /TN \"{TaskName}\" /XML", throwOnError: false);
        if (!output.Contains(exe, StringComparison.OrdinalIgnoreCase))
        {
            Enable();
        }
    }

    /// <summary>"enabled", "disabled" or "missing".</summary>
    public static string FanControlState()
    {
        var (code, output) = Run($"/Query /TN \"{FanControlTask}\" /FO CSV /NH", throwOnError: false);
        if (code != 0)
        {
            return "missing";
        }

        return output.Contains("Disabled", StringComparison.OrdinalIgnoreCase) || output.Contains("Deshabilitad", StringComparison.OrdinalIgnoreCase) ? "disabled" : "enabled";
    }

    /// <summary>Turns Fan Control's own autostart task off/on (the task is kept, so it can be undone).</summary>
    public static void SetFanControlStartup(bool enabled) => Run($"/Change /TN \"{FanControlTask}\" {(enabled ? "/ENABLE" : "/DISABLE")}");

    /// <summary>iCUE launcher in the Run key: "enabled", "disabled" (turned off in Windows' startup apps) or "missing".</summary>
    public static string IcueAutorunState()
    {
        const string name = "Corsair iCUE5 Software";
        using var run = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
        if (run?.GetValue(name) is null)
        {
            return "missing";
        }

        using var approved = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        return approved?.GetValue(name) is byte[] { Length: > 0 } flags && (flags[0] & 1) == 1 ? "disabled" : "enabled";
    }

    private static bool TaskExists(string name) => Run($"/Query /TN \"{name}\"", throwOnError: false).Code == 0;

    private static (int Code, string Output) Run(string arguments, bool throwOnError = true)
    {
        using var p = Process.Start(new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(10000);
        if (throwOnError && p.ExitCode != 0)
        {
            throw new InvalidOperationException($"schtasks {arguments.Split(' ')[0]}: {output.Trim()}");
        }

        return (p.ExitCode, output);
    }
}
