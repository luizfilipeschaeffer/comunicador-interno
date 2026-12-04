using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Tarefas SYSTEM de quiet update: UAC só na 1ª instalação (Ensure);
/// updates futuros = schtasks /Run — sem novo prompt.
/// </summary>
public static class QuietUpdateTask
{
    public const string TaskNamePrefix = "ComunicadorInternoQuietUpdate-";

    public static readonly string[] Apps = ["client", "admin", "admin-simple"];

    public static string TaskName(string app) => TaskNamePrefix + NormalizeApp(app);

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

    /// <summary>XML da tarefa SYSTEM (também usado no self-check).</summary>
    public static string BuildTaskXml(string app, string installExePath)
    {
        var filter = NormalizeApp(app);
        if (filter is "all" or "*")
            filter = "all";

        var exeEsc = System.Security.SecurityElement.Escape(installExePath);
        var argsEsc = System.Security.SecurityElement.Escape(
            $"--quiet --update --app {filter} --local");

        return
            $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Comunicador Interno — quiet update ({filter}) sem UAC</Description>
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
    }

    public static void Ensure(string app, string? installExePath = null)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var filter = NormalizeApp(app);
        if (filter is "all" or "*")
        {
            EnsureAll(installExePath);
            return;
        }

        if (!Apps.Contains(filter, StringComparer.Ordinal))
            filter = "client";

        var exe = installExePath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            exe = SilentInstallUpdate.LocalInstallExePath;
        if (!File.Exists(exe!))
        {
            AppFileLog.Warn("Update", $"QuietUpdateTask.Ensure: Install.exe ausente ({filter})");
            return;
        }

        var xmlPath = Path.Combine(Path.GetTempPath(), $"ci-qu-{Guid.NewGuid():N}.xml");
        try
        {
            var name = TaskName(filter);
            File.WriteAllText(xmlPath, BuildTaskXml(filter, Path.GetFullPath(exe)), Encoding.Unicode);
            RunSchtasks($"/Create /TN \"{name}\" /XML \"{xmlPath}\" /F");
            // Sem isto, Users não conseguem schtasks /Run (Access Denied) — update pediria UAC de novo.
            AllowAuthenticatedUsersToRun(name);
            AppFileLog.Info("Update", $"QuietUpdateTask.Ensure ok {name}");
        }
        catch (Exception ex)
        {
            AppFileLog.Warn("Update", $"QuietUpdateTask.Ensure fail {filter}: {ex.Message}");
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// DACL: Admins/SYSTEM full; Authenticated Users read+execute (pode /Run sem ser admin).
    /// </summary>
    public static void AllowAuthenticatedUsersToRun(string taskName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(taskName))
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

    public static void EnsureAll(string? installExePath = null)
    {
        foreach (var app in Apps)
            Ensure(app, installExePath);
    }

    /// <summary>Dispara a tarefa SYSTEM; true se schtasks /Run aceitou.</summary>
    public static bool TryRun(string app)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var filter = NormalizeApp(app);
        if (filter is "all" or "*")
        {
            var any = false;
            foreach (var a in Apps)
                any |= TryRun(a);
            return any;
        }

        if (!Apps.Contains(filter, StringComparer.Ordinal))
            filter = "client";

        var name = TaskName(filter);
        try
        {
            // Não usar /Query como gate: Users levam Access Denied em tasks SYSTEM
            // mesmo com DACL de /Run (GRGX). Tenta /Run direto.
            if (RunSchtasks($"/Run /TN \"{name}\""))
            {
                AppFileLog.Info("Update", $"QuietUpdateTask.TryRun ok {name}");
                return true;
            }

            // Pode não existir ainda — Ensure só grava se elevated/SYSTEM
            Ensure(filter);
            var ok = RunSchtasks($"/Run /TN \"{name}\"");
            if (ok)
                AppFileLog.Info("Update", $"QuietUpdateTask.TryRun ok {name} (após Ensure)");
            else
                AppFileLog.Warn("Update", $"QuietUpdateTask.TryRun schtasks fail {name}");
            return ok;
        }
        catch (Exception ex)
        {
            AppFileLog.Error("Update", $"QuietUpdateTask.TryRun fail {name}: {ex.Message}");
            return false;
        }
    }

    public static void Delete(string app)
    {
        var filter = NormalizeApp(app);
        if (filter is "all" or "*")
        {
            foreach (var a in Apps)
                Delete(a);
            return;
        }

        RunSchtasks($"/Delete /TN \"{TaskName(filter)}\" /F");
    }

    public static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(id);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>ponytail: XML deve ser SYSTEM + quiet update; falha se a lógica quebrar.</summary>
    public static void SelfCheck()
    {
        var xml = BuildTaskXml("client", @"C:\ProgramData\ComunicadorInterno\Installer\Install.exe");
        if (!xml.Contains("S-1-5-18", StringComparison.Ordinal))
            throw new InvalidOperationException("QuietUpdateTask: XML sem SYSTEM (S-1-5-18).");
        if (!xml.Contains("--quiet --update", StringComparison.Ordinal))
            throw new InvalidOperationException("QuietUpdateTask: XML sem --quiet --update.");
        if (!xml.Contains("--app client", StringComparison.Ordinal))
            throw new InvalidOperationException("QuietUpdateTask: XML sem --app client.");
        if (!string.Equals(TaskName("admin-simple"), "ComunicadorInternoQuietUpdate-admin-simple",
                StringComparison.Ordinal))
            throw new InvalidOperationException("QuietUpdateTask: TaskName admin-simple inválido.");
        // ACL helper deve existir (chamado no Ensure) — smoke de API
        _ = nameof(AllowAuthenticatedUsersToRun);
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
