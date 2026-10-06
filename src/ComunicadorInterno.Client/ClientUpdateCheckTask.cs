using System.Diagnostics;
using System.IO;
using System.Text;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Tarefa SYSTEM periódica: dispara Install.exe --quiet --update --app client (sem UI).
/// </summary>
internal static class ClientUpdateCheckTask
{
    public const string TaskName = "ComunicadorInternoClientUpdate";

    public static void Ensure(string exePath)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var installExe = SilentInstallUpdate.ResolveInstallExe()
                         ?? SilentInstallUpdate.LocalInstallExePath;
        // Se ainda não há Install local, a tarefa aponta para o share (resolve no Run)
        var cmd = File.Exists(installExe)
            ? installExe
            : Path.Combine(SilentInstallUpdate.DefaultShareRoot, "Install.exe");

        var xmlPath = Path.Combine(Path.GetTempPath(), $"ci-upd-{Guid.NewGuid():N}.xml");
        try
        {
            var exeEsc = System.Security.SecurityElement.Escape(cmd);
            var xml =
                $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo>
                    <Description>Comunicador Interno — update silencioso via Install.exe</Description>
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
                      <Arguments>--quiet --update --app client --local</Arguments>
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

        _ = exePath;
    }

    public static void RunNow(bool force = false)
    {
        _ = force;
        // Prefere o launcher compartilhado (copia Install se preciso)
        if (SilentInstallUpdate.TryStart("client"))
            return;

        RunSchtasks($"/Run /TN \"{TaskName}\"");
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
