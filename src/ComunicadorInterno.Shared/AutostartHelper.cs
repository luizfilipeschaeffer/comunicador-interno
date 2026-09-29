using System.Diagnostics;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Registers a logon Task Scheduler entry so the app starts minimized with Windows.
/// </summary>
public static class AutostartHelper
{
    public static void SetEnabled(string taskName, string exePath, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !OperatingSystem.IsWindows())
            return;

        if (enabled)
        {
            // /SC ONLOGON starts when the current user logs on.
            RunSchtasks(
                $"/Create /TN \"{taskName}\" /TR \"\\\"{exePath}\\\"\" /SC ONLOGON /RL LIMITED /F");
        }
        else
        {
            RunSchtasks($"/Delete /TN \"{taskName}\" /F");
        }
    }

    private static void RunSchtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks",
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(5000);
        }
        catch
        {
            // Autostart is best-effort on locked-down machines.
        }
    }
}
