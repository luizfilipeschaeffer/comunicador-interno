using System.Diagnostics;
using System.IO;
using System.Text;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Tarefa SYSTEM periódica: Install.exe --quiet --update --app client --local (sem UAC).
/// Preferir QuietUpdateTask; este Ensure mantém alias legado ComunicadorInternoClientUpdate.
/// </summary>
internal static class ClientUpdateCheckTask
{
    public const string TaskName = "ComunicadorInternoClientUpdate";

    public static void Ensure(string exePath)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var install = SilentInstallUpdate.LocalInstallExePath;
        if (File.Exists(install))
        {
            // Canônico: tarefa única SYSTEM (Install.exe --app all, com self-refresh).
            // EnsureAll remove este alias legado.
            QuietUpdateTask.EnsureAll(install);
            return;
        }

        // Sem Install.exe em cache: Client.exe --check-update como SYSTEM baixa o cache
        // (TryRefreshLocal elevated) e cria a tarefa única no próximo tick.
        var cmd = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
            ? exePath
            : ClientServiceConstants.InstalledExePath;
        if (!File.Exists(cmd) || !QuietUpdateTask.IsProcessElevated())
            return;
        if (!QuietUpdateTask.TaskExists(TaskName))
            EnsureLegacyCheckUpdateTask(cmd);
    }

    private static void EnsureLegacyCheckUpdateTask(string clientExe)
    {
        var xmlPath = Path.Combine(Path.GetTempPath(), $"ci-upd-{Guid.NewGuid():N}.xml");
        try
        {
            var exeEsc = System.Security.SecurityElement.Escape(clientExe);
            var xml =
                $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo>
                    <Description>Comunicador Interno — update silencioso (check-update)</Description>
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
                    <AllowStartOnDemand>true</AllowStartOnDemand>
                    <Enabled>true</Enabled>
                    <ExecutionTimeLimit>PT15M</ExecutionTimeLimit>
                  </Settings>
                  <Actions Context="Author">
                    <Exec>
                      <Command>{exeEsc}</Command>
                      <Arguments>--check-update</Arguments>
                    </Exec>
                  </Actions>
                </Task>
                """;
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            QuietUpdateTask.AllowAuthenticatedUsersToRun(TaskName);
        }
        catch { /* best-effort */ }
        finally
        {
            try { File.Delete(xmlPath); } catch { /* ignore */ }
        }
    }

    public static void RunNow(bool force = false)
    {
        // Só schtasks — a tarefa SYSTEM faz o self-refresh do Install.exe.
        _ = force;
        if (QuietUpdateTask.TryRun("all"))
            return;
        RunSchtasks($"/Run /TN \"{TaskName}\"");
    }

    public static void Delete()
    {
        RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
        QuietUpdateTask.Delete("client");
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
