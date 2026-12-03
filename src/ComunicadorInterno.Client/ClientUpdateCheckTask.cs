using System.Diagnostics;
using System.IO;
using System.Text;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Tarefa SYSTEM periódica: Client.exe --check-update (gate GetRelease + Install UNC).
/// </summary>
internal static class ClientUpdateCheckTask
{
    public const string TaskName = "ComunicadorInternoClientUpdate";

    public static void Ensure(string exePath)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var cmd = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
            ? exePath
            : ClientServiceConstants.InstalledExePath;
        if (!File.Exists(cmd))
            cmd = Path.Combine(SilentInstallUpdate.DefaultShareRoot, "Install.exe");

        // Sempre --local quando for Install: evita SYSTEM depender do UNC no relaunch
        var args = File.Exists(cmd) && cmd.EndsWith("Install.exe", StringComparison.OrdinalIgnoreCase)
            ? "--quiet --update --app client --local"
            : "--check-update";

        var xmlPath = Path.Combine(Path.GetTempPath(), $"ci-upd-{Guid.NewGuid():N}.xml");
        try
        {
            var exeEsc = System.Security.SecurityElement.Escape(cmd);
            var argsEsc = System.Security.SecurityElement.Escape(args);
            var xml =
                $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo>
                    <Description>Comunicador Interno — update silencioso (check-update / Install UNC)</Description>
                  </RegistrationInfo>
                  <Triggers>
                    <TimeTrigger>
                      <Repetition>
                        <Interval>PT30M</Interval>
                        <StopAtDurationEnd>false</StopAtDurationEnd>
                      </Repetition>
                      <StartBoundary>2020-01-01T00:00:00</StartBoundary>
                      <Enabled>true</Enabled>
                    </TimeTrigger>
                    <BootTrigger>
                      <Enabled>true</Enabled>
                      <Delay>PT2M</Delay>
                    </BootTrigger>
                    <CalendarTrigger>
                      <StartBoundary>2020-01-01T12:30:00</StartBoundary>
                      <Enabled>true</Enabled>
                      <ScheduleByDay>
                        <DaysInterval>1</DaysInterval>
                      </ScheduleByDay>
                    </CalendarTrigger>
                  </Triggers>
                  <Principals>
                    <Principal id="Author">
                      <UserId>S-1-5-18</UserId>
                      <RunLevel>HighestAvailable</RunLevel>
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
                    <ExecutionTimeLimit>PT15M</ExecutionTimeLimit>
                  </Settings>
                  <Actions Context="Author">
                    <Exec>
                      <Command>{exeEsc}</Command>
                      <Arguments>{argsEsc}</Arguments>
                    </Exec>
                  </Actions>
                </Task>
                """;
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
        }
        catch { /* best-effort */ }
        finally
        {
            try { File.Delete(xmlPath); } catch { /* ignore */ }
        }
    }

    public static void RunNow(bool force = false)
    {
        // Preferir tarefa SYSTEM (escreve ProgramData / aplica quiet com Install local fresco).
        // Fallback: TryStart no processo atual (user costuma ter UNC; HTTP cobre SYSTEM).
        SilentInstallUpdate.TryRefreshLocal();
        RunSchtasks($"/Run /TN \"{TaskName}\"");
        if (force)
            SilentInstallUpdate.TryStart("client");
    }

    public static void Delete()
    {
        RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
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
            p?.WaitForExit(10000);
        }
        catch { /* ignore */ }
    }
}
