using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Uma única tarefa SYSTEM de quiet update (<see cref="AllTaskName"/>, --app all):
/// Install.exe se autoatualiza (self-refresh) e aplica Client/Admin/AdminSimple instalados.
/// UAC só na 1ª instalação; usuários disparam com schtasks /Run (DACL GRGX para AU).
/// </summary>
public static class QuietUpdateTask
{
    public const string TaskNamePrefix = "ComunicadorInternoQuietUpdate-";
    public const string AllTaskName = TaskNamePrefix + "all";

    /// <summary>Tarefas antigas (uma por app + alias) — rodavam juntas e disputavam a troca do .exe.</summary>
    public static readonly string[] LegacyTaskNames =
    [
        TaskNamePrefix + "client",
        TaskNamePrefix + "admin",
        TaskNamePrefix + "admin-simple",
        "ComunicadorInternoClientUpdate",
    ];

    public static readonly string[] Apps = ["client", "admin", "admin-simple"];

    /// <summary>Todas as apps usam a tarefa única.</summary>
    public static string TaskName(string app) => AllTaskName;

    public static string NormalizeApp(string? app)
    {
        var a = (app ?? "client").Trim().ToLowerInvariant();
        return a switch
        {
            "adminsimple" => "admin-simple",
            "all" or "*" => "all",
            _ => a
        };
    }

    private static string StampPath =>
        Path.Combine(SilentInstallUpdate.InstallerDir, "quiet-task.sha256");

    /// <summary>XML da tarefa SYSTEM (também usado no self-check).</summary>
    public static string BuildTaskXml(string app, string installExePath)
    {
        var exeEsc = System.Security.SecurityElement.Escape(installExePath);
        var argsEsc = System.Security.SecurityElement.Escape("--quiet --update --app all --local");

        return
            $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Comunicador Interno — update automático (Client/Admin/AdminSimple) sem UAC</Description>
              </RegistrationInfo>
              <Triggers>
                <TimeTrigger>
                  <Repetition>
                    <Interval>PT30M</Interval>
                    <StopAtDurationEnd>false</StopAtDurationEnd>
                  </Repetition>
                  <StartBoundary>2020-01-01T00:00:00</StartBoundary>
                  <Enabled>true</Enabled>
                  <RandomDelay>PT5M</RandomDelay>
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
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <ExecutionTimeLimit>PT20M</ExecutionTimeLimit>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{exeEsc}</Command>
                  <Arguments>{argsEsc}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    /// <summary>Compat: qualquer app garante a tarefa única.</summary>
    public static void Ensure(string app, string? installExePath = null) => EnsureAll(installExePath);

    /// <summary>
    /// Cria/atualiza a tarefa única e remove as antigas. Só como SYSTEM/admin (usuário levaria
    /// Access Denied). Só regrava se o XML mudou — antes era recriada a cada minuto.
    /// </summary>
    public static void EnsureAll(string? installExePath = null)
    {
        if (!OperatingSystem.IsWindows() || !IsProcessElevated())
            return;

        var exe = installExePath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            exe = SilentInstallUpdate.LocalInstallExePath;
        if (!File.Exists(exe!))
        {
            AppFileLog.Warn("Update", "QuietUpdateTask.Ensure: Install.exe ausente");
            return;
        }

        var xml = BuildTaskXml("all", Path.GetFullPath(exe));
        var stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));
        if (IsStampCurrent(stamp))
            return;

        var xmlPath = Path.Combine(Path.GetTempPath(), $"ci-qu-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            if (!RunSchtasks($"/Create /TN \"{AllTaskName}\" /XML \"{xmlPath}\" /F"))
            {
                AppFileLog.Warn("Update", $"QuietUpdateTask.Ensure: schtasks /Create falhou {AllTaskName}");
                return;
            }

            // Sem isto, Users não conseguem schtasks /Run (Access Denied).
            AllowAuthenticatedUsersToRun(AllTaskName);
            foreach (var legacy in LegacyTaskNames)
                RunSchtasks($"/Delete /TN \"{legacy}\" /F");

            SilentInstallUpdate.EnsureInstallerDirAcl();
            File.WriteAllText(StampPath, stamp);
            AppFileLog.Info("Update", $"QuietUpdateTask.Ensure ok {AllTaskName} (legadas removidas)");
        }
        catch (Exception ex)
        {
            AppFileLog.Warn("Update", $"QuietUpdateTask.Ensure fail: {ex.Message}");
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { /* ignore */ }
        }
    }

    /// <summary>Stamp igual e verificado há menos de 1h → nada a fazer. Senão confere se a tarefa existe.</summary>
    private static bool IsStampCurrent(string stamp)
    {
        try
        {
            if (!File.Exists(StampPath))
                return false;
            if (!string.Equals(File.ReadAllText(StampPath).Trim(), stamp, StringComparison.OrdinalIgnoreCase))
                return false;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(StampPath) < TimeSpan.FromHours(1))
                return true;
            if (!TaskExists(AllTaskName))
                return false;
            File.SetLastWriteTimeUtc(StampPath, DateTime.UtcNow);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// DACL: Admins/SYSTEM full; Authenticated Users read+execute (pode /Run sem ser admin).
    /// </summary>
    public static void AllowAuthenticatedUsersToRun(string taskName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(taskName) || !IsProcessElevated())
            return;
        try
        {
            var t = Type.GetTypeFromProgID("Schedule.Service");
            if (t is null) return;
            dynamic service = Activator.CreateInstance(t)!;
            service.Connect();
            dynamic folder = service.GetFolder("\\");
            dynamic task = folder.GetTask(taskName);
            // GA = generic all; GR/GX = read/execute → Authenticated Users (AU) disparam /Run
            const string sddl =
                "D:P(A;;GA;;;BA)(A;;GA;;;SY)(A;;GRGX;;;AU)";
            task.SetSecurityDescriptor(sddl, 0);
        }
        catch (Exception ex)
        {
            AppFileLog.Warn("Update",
                $"QuietUpdateTask ACL {taskName}: {ex.Message}");
        }
    }

    /// <summary>Dispara a tarefa SYSTEM única; true se schtasks /Run aceitou.</summary>
    public static bool TryRun(string app = "all")
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            // Não usar /Query como gate: Users levam Access Denied em tasks SYSTEM.
            if (RunSchtasks($"/Run /TN \"{AllTaskName}\""))
            {
                AppFileLog.Info("Update", $"QuietUpdateTask.TryRun ok {AllTaskName} (pedido={NormalizeApp(app)})");
                return true;
            }

            // Instalação antiga (sem -all): tenta a tarefa legada do app — o Install.exe novo
            // instalado manualmente cria a -all; até lá a legada é o único caminho SYSTEM.
            foreach (var legacy in LegacyTaskNames)
            {
                if (RunSchtasks($"/Run /TN \"{legacy}\""))
                {
                    AppFileLog.Info("Update", $"QuietUpdateTask.TryRun ok legado {legacy}");
                    return true;
                }
            }

            EnsureAll();
            var ok = RunSchtasks($"/Run /TN \"{AllTaskName}\"");
            if (!ok)
                AppFileLog.Warn("Update", $"QuietUpdateTask.TryRun schtasks fail {AllTaskName}");
            return ok;
        }
        catch (Exception ex)
        {
            AppFileLog.Error("Update", $"QuietUpdateTask.TryRun fail {AllTaskName}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// "all" remove a tarefa única + legadas. App específico remove só a legada dele
    /// (a única segue: com nada instalado o quiet update é no-op).
    /// </summary>
    public static void Delete(string app)
    {
        var filter = NormalizeApp(app);
        if (filter is "all" or "*")
        {
            RunSchtasks($"/Delete /TN \"{AllTaskName}\" /F");
            foreach (var legacy in LegacyTaskNames)
                RunSchtasks($"/Delete /TN \"{legacy}\" /F");
            try { File.Delete(StampPath); } catch { /* ignore */ }
            return;
        }

        RunSchtasks($"/Delete /TN \"{TaskNamePrefix}{filter}\" /F");
    }

    public static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            if (id.IsSystem)
                return true;
            var principal = new WindowsPrincipal(id);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>ponytail: XML deve ser SYSTEM + quiet update all; falha se a lógica quebrar.</summary>
    public static void SelfCheck()
    {
        var xml = BuildTaskXml("client", @"C:\ProgramData\ComunicadorInterno\Installer\Install.exe");
        if (!xml.Contains("S-1-5-18", StringComparison.Ordinal))
            throw new InvalidOperationException("QuietUpdateTask: XML sem SYSTEM (S-1-5-18).");
        if (!xml.Contains("--quiet --update", StringComparison.Ordinal))
            throw new InvalidOperationException("QuietUpdateTask: XML sem --quiet --update.");
        if (!xml.Contains("--app all", StringComparison.Ordinal))
            throw new InvalidOperationException("QuietUpdateTask: XML sem --app all.");
        if (TaskName("admin-simple") != AllTaskName || TaskName("client") != AllTaskName)
            throw new InvalidOperationException("QuietUpdateTask: todas as apps devem usar a tarefa única.");
    }

    public static bool TaskExists(string taskName)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks",
                Arguments = $"/Query /TN \"{taskName}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p is null) return false;
            p.WaitForExit(8000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool RunSchtasks(string args)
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
            if (p is null) return false;
            p.WaitForExit(15000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
