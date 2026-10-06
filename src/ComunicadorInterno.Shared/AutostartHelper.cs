using System.Diagnostics;
using System.IO;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Task Scheduler: no logon (Admin/Admin Simple) ou logon + keep-alive 1 min (Client/--agent).
/// Keep-alive só no Client — no Admin o 2º start a cada minuto reabre a janela via SingleInstanceGuard.
/// </summary>
public static class AutostartHelper
{
    public static void SetEnabled(string taskName, string exePath, bool enabled) =>
        SetEnabled(taskName, exePath, arguments: null, enabled, keepAliveEveryMinute: false);

    public static void SetEnabled(string taskName, string exePath, string? arguments, bool enabled) =>
        SetEnabled(taskName, exePath, arguments, enabled, keepAliveEveryMinute: false);

    public static void SetEnabled(
        string taskName,
        string exePath,
        string? arguments,
        bool enabled,
        bool keepAliveEveryMinute)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !OperatingSystem.IsWindows())
            return;

        if (!enabled)
        {
            RunSchtasks($"/Delete /TN \"{taskName}\" /F");
            return;
        }

        var xmlPath = Path.Combine(Path.GetTempPath(), $"ci-task-{Guid.NewGuid():N}.xml");
        try
        {
            var argsXml = string.IsNullOrWhiteSpace(arguments)
                ? ""
                : $"<Arguments>{System.Security.SecurityElement.Escape(arguments)}</Arguments>";
            var keepAliveTrigger = keepAliveEveryMinute
                ? """
                    <CalendarTrigger>
                      <Repetition>
                        <Interval>PT1M</Interval>
                        <StopAtDurationEnd>false</StopAtDurationEnd>
                      </Repetition>
                      <StartBoundary>2020-01-01T00:00:00</StartBoundary>
                      <Enabled>true</Enabled>
                      <ScheduleByDay>
                        <DaysInterval>1</DaysInterval>
                      </ScheduleByDay>
                    </CalendarTrigger>
                  """
                : "";
            var description = keepAliveEveryMinute
                ? "Comunicador Interno — agente no logon e keep-alive"
                : "Comunicador Interno — iniciar no logon";
            var xml =
                $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo>
                    <Description>{description}</Description>
                  </RegistrationInfo>
                  <Triggers>
                    <LogonTrigger>
                      <Enabled>true</Enabled>
                    </LogonTrigger>
                    {keepAliveTrigger}
                  </Triggers>
                  <Principals>
                    <Principal id="Author">
                      <GroupId>S-1-5-32-545</GroupId>
                      <RunLevel>LeastPrivilege</RunLevel>
                    </Principal>
                  </Principals>
                  <Settings>
                    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <AllowHardTerminate>false</AllowHardTerminate>
                    <StartWhenAvailable>true</StartWhenAvailable>
                    <Hidden>true</Hidden>
                    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                    <AllowStartOnDemand>true</AllowStartOnDemand>
                    <Enabled>true</Enabled>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                  </Settings>
                  <Actions Context="Author">
                    <Exec>
                      <Command>{System.Security.SecurityElement.Escape(exePath)}</Command>
                      {argsXml}
                    </Exec>
                  </Actions>
                </Task>
                """;
            File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode);
            RunSchtasks($"/Create /TN \"{taskName}\" /XML \"{xmlPath}\" /F");
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { /* ignore */ }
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
            p?.WaitForExit(8000);
        }
        catch
        {
            // Autostart is best-effort on locked-down machines.
        }
    }
}
