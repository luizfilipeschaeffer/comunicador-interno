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

        // Canônico: QuietUpdateTask (Install.exe SYSTEM) — UAC só na 1ª instalação.
        QuietUpdateTask.Ensure("client");

        var install = SilentInstallUpdate.LocalInstallExePath;
        if (!File.Exists(install))
        {
            // Fallback legado: Client.exe --check-update se Install ainda não cacheado
            var cmd = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
                ? exePath
                : ClientServiceConstants.InstalledExePath;
            if (!File.Exists(cmd))
                return;
            EnsureLegacyCheckUpdateTask(cmd);
            return;
        }

        EnsureLegacyQuietInstallTask(install);
    }

    /// <summary>Mantém TN legado apontando para Install quiet (compat schtasks /Run antigos).</summary>
    private static void EnsureLegacyQuietInstallTask(string installExe)
    {
        var xmlPath = Path.Combine(Path.GetTempPath(), $"ci-upd-{Guid.NewGuid():N}.xml");
        try
        {
            var xml = QuietUpdateTask.BuildTaskXml("client", installExe)
                .Replace(
                    "Comunicador Interno — quiet update (client) sem UAC",
                    "Comunicador Interno — update silencioso (Install HTTPS / sem UAC)");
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
        // Só schtasks — sem TryStart/UAC no user.
        SilentInstallUpdate.TryRefreshLocal();
        if (QuietUpdateTask.TryRun("client"))
            return;
        RunSchtasks($"/Run /TN \"{TaskName}\"");
        _ = force; // force só garante refresh acima; elevação vem da tarefa SYSTEM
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
