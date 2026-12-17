using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Security.Cryptography;
using System.Text;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Tarefa SYSTEM que aplica pending.json via rename (não depende só do watchdog).
/// Garante auto-reparo mesmo se o agente estiver morto / update travado.
/// </summary>
internal static class ClientApplyTask
{
    public const string TaskName = "ComunicadorInternoClientApply";

    public static void Ensure(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !OperatingSystem.IsWindows()
            || !QuietUpdateTask.IsProcessElevated())
            return;

        var xmlPath = Path.Combine(Path.GetTempPath(), $"ci-apply-{Guid.NewGuid():N}.xml");
        try
        {
            var exeEsc = System.Security.SecurityElement.Escape(exePath);
            // Repete a cada 1 min — desbloqueia pending preso e aplica update sem intervenção
            var xml =
                $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo>
                    <Description>Comunicador Interno — aplica update pendente do cliente</Description>
                  </RegistrationInfo>
                  <Triggers>
                    <TimeTrigger>
                      <Repetition>
                        <Interval>PT1M</Interval>
                        <StopAtDurationEnd>false</StopAtDurationEnd>
                      </Repetition>
                      <StartBoundary>2020-01-01T00:00:00</StartBoundary>
                      <Enabled>true</Enabled>
                    </TimeTrigger>
                    <BootTrigger>
                      <Enabled>true</Enabled>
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
                    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                    <AllowStartOnDemand>true</AllowStartOnDemand>
                    <Enabled>true</Enabled>
                    <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>
                  </Settings>
                  <Actions Context="Author">
                    <Exec>
                      <Command>{exeEsc}</Command>
                      <Arguments>--apply-pending</Arguments>
                    </Exec>
                  </Actions>
                </Task>
                """;
            // Rodava a cada minuto recriando a própria tarefa — só regrava se o XML mudou.
            var stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));
            var stampPath = Path.Combine(ClientServiceConstants.InstallDir, "apply-task.sha256");
            try
            {
                if (File.Exists(stampPath)
                    && string.Equals(File.ReadAllText(stampPath).Trim(), stamp, StringComparison.OrdinalIgnoreCase)
                    && DateTime.UtcNow - File.GetLastWriteTimeUtc(stampPath) < TimeSpan.FromHours(1))
                    return;
            }
            catch { /* recria */ }

            File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            try { File.WriteAllText(stampPath, stamp); } catch { /* ignore */ }
        }
        catch
        {
            // best-effort
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { /* ignore */ }
        }
    }

    public static void RunNow()
    {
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
        catch
        {
            // ignore
        }
    }
}
