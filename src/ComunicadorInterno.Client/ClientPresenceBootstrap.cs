using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Garante serviço de presença + identidade em ProgramData após update automático
/// (roda como SYSTEM via --apply-pending a cada 1 min).
/// </summary>
internal static class ClientPresenceBootstrap
{
    /// <summary>
    /// Idempotente: instala/atualiza serviço, sobe se parado, espelha identidade.
    /// Sem throw — update automático não pode falhar por isso.
    /// </summary>
    public static void EnsureAll(string? exePath = null)
    {
        try
        {
            ClientServiceConstants.EnsureInstallDirAcl();
            var exe = exePath ?? ClientServiceConstants.InstalledExePath;
            if (!File.Exists(exe))
                exe = Environment.ProcessPath ?? exe;
            if (!File.Exists(exe))
                return;

            MirrorIdentityFromRoaming();
            try { ClientApplyTask.Ensure(exe); } catch { /* ignore */ }
            try { ClientUpdateCheckTask.Ensure(exe); } catch { /* ignore */ }
            try
            {
                AutostartHelper.SetEnabled(
                    ClientServiceConstants.LegacyTaskName, exe, arguments: "--agent",
                    enabled: true, keepAliveEveryMinute: true);
            }
            catch { /* ignore */ }

            EnsureService(exe);
            StartService();
        }
        catch
        {
            // best-effort — frota migra no próximo tick SYSTEM
        }
    }

    public static void MirrorIdentityFromRoaming()
    {
        try
        {
            var machine = MachineIdentityStore.Load();
            if (machine.PersonId is not null
                && !string.IsNullOrWhiteSpace(machine.FullName)
                && AppConstants.IsAllowedClientSector(machine.SectorName))
                return;

            var roaming = LocalStore.Load("Client");
            if (string.IsNullOrWhiteSpace(roaming.FullName)
                && string.IsNullOrWhiteSpace(machine.FullName))
                return;

            if (machine.PersonId is null && roaming.PersonId is not null)
                machine.PersonId = roaming.PersonId;
            if (string.IsNullOrWhiteSpace(machine.FullName) && !string.IsNullOrWhiteSpace(roaming.FullName))
                machine.FullName = roaming.FullName;
            if (string.IsNullOrWhiteSpace(machine.SectorName) && !string.IsNullOrWhiteSpace(roaming.SectorName))
                machine.SectorName = roaming.SectorName;
            if (!machine.IsManager && roaming.IsManager)
                machine.IsManager = roaming.IsManager;
            if (string.IsNullOrWhiteSpace(machine.PreferredInstanceId))
                machine.PreferredInstanceId = roaming.PreferredInstanceId;
            if (string.IsNullOrWhiteSpace(machine.ManualServerUrl))
                machine.ManualServerUrl = roaming.ManualServerUrl;

            MachineIdentityStore.Save(machine);
        }
        catch
        {
            // ignore
        }
    }

    public static void EnsureService(string exePath)
    {
        var binPathArg = $"\"{exePath} --service\"";
        try
        {
            using var existing = new ServiceController(ClientServiceConstants.ServiceName);
            _ = existing.Status;
            RunSc($"config \"{ClientServiceConstants.ServiceName}\" binPath= {binPathArg}");
            RunSc($"config \"{ClientServiceConstants.ServiceName}\" start= auto");
            RunSc($"description \"{ClientServiceConstants.ServiceName}\" \"{ClientServiceConstants.ServiceDescription}\"");
            ApplyServiceSecurity();
            return;
        }
        catch
        {
            // create
        }

        var create = RunSc(
            $"create \"{ClientServiceConstants.ServiceName}\" binPath= {binPathArg} start= auto DisplayName= \"{ClientServiceConstants.ServiceDisplayName}\"");
        if (create != 0)
            throw new InvalidOperationException("Falha ao criar o serviço Windows (sc create).");
        RunSc($"description \"{ClientServiceConstants.ServiceName}\" \"{ClientServiceConstants.ServiceDescription}\"");
        RunSc($"failure \"{ClientServiceConstants.ServiceName}\" reset= 60 actions= restart/5000");
        ApplyServiceSecurity();
    }

    public static void StartService()
    {
        try
        {
            using var sc = new ServiceController(ClientServiceConstants.ServiceName);
            if (sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
                return;
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        }
        catch (InvalidOperationException)
        {
            // serviço ausente
        }
    }

    private static void ApplyServiceSecurity()
    {
        var code = RunSc(
            $"sdset \"{ClientServiceConstants.ServiceName}\" \"{ClientServiceConstants.ServiceSddl}\"");
        if (code != 0)
            throw new InvalidOperationException("Falha ao aplicar ACL do serviço (sc sdset).");
    }

    private static int RunSc(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo
        {
            FileName = "sc.exe",
            Arguments = arguments,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        if (p is null) return -1;
        p.WaitForExit(15000);
        return p.ExitCode;
    }
}
