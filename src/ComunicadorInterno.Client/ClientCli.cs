using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

internal static class ClientCli
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static bool TryHandle(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0)
            return false;

        var mode = args[0].Trim().ToLowerInvariant();
        if (mode is not ("--install" or "--uninstall" or "--stop" or "--start" or "--status"
            or "--repair" or "install" or "uninstall" or "stop" or "start" or "status" or "repair"))
            return false;

        EnsureConsole();
        mode = mode.TrimStart('-');
        var key = GetArg(args, "--key") ?? GetArg(args, "-k") ?? GetArg(args, "--token") ?? GetArg(args, "-t");
        var name = GetArg(args, "--name");
        var sector = GetArg(args, "--sector");
        var gestor = ParseBoolArg(GetArg(args, "--gestor"));

        try
        {
            exitCode = mode switch
            {
                "install" => Install(key, name, sector, gestor),
                "uninstall" => Uninstall(key),
                "stop" => Stop(key),
                "start" => Start(key),
                "status" => Status(key),
                "repair" => Repair(key),
                _ => 1
            };
        }
        catch (Exception ex)
        {
            Fail("Falha na operação", ex.Message);
            exitCode = 1;
        }

        FlushConsole();
        return true;
    }

    private static void EnsureConsole()
    {
        var attached = AttachConsole(ATTACH_PARENT_PROCESS);
        if (!attached)
            AllocConsole();

        try
        {
            var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            Console.OutputEncoding = utf8;
            Console.InputEncoding = utf8;
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
            // sincroniza com o console do PowerShell antes de escrever
            Console.WriteLine();
            Console.Out.Flush();
        }
        catch { /* ignore */ }
    }

    private static void FlushConsole()
    {
        try
        {
            Console.Out.Flush();
            Console.Error.Flush();
        }
        catch { /* ignore */ }
        // WinExe + AttachConsole: dá tempo do PS consumir a saída antes do próximo prompt
        Thread.Sleep(250);
    }

    private static void Ok(string title, params string[] lines)
    {
        Console.WriteLine();
        Console.WriteLine("========================================");
        Console.WriteLine("OK — " + title);
        Console.WriteLine("========================================");
        foreach (var line in lines)
            Console.WriteLine(line);
        Console.WriteLine();
        FlushConsole();
        try
        {
            System.Windows.MessageBox.Show(
                string.Join(Environment.NewLine, lines),
                "OK — " + title,
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        }
        catch { /* headless */ }
    }

    private static void Fail(string title, string message)
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine("ERRO — " + title);
        Console.Error.WriteLine(message);
        Console.Error.WriteLine();
        FlushConsole();
        try
        {
            System.Windows.MessageBox.Show(
                message,
                "ERRO — " + title,
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
        catch { /* headless */ }
    }

    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern bool AllocConsole();

    private static int Install(string? key, string? name, string? sector, bool isManager)
    {
        RequireAdmin();
        if (!ClientServiceConstants.ValidateKey(key))
            throw new InvalidOperationException("Token inválido.");

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(sector))
            throw new InvalidOperationException(
                "Informe --name e --sector para instalação sem interação do usuário.");

        if (!AppConstants.IsAllowedClientSector(sector))
            throw new InvalidOperationException("Setor inválido. Use Suporte ou Desenvolvimento.");

        var sourceExe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Não foi possível localizar o executável atual.");

        ClientServiceConstants.EnsureInstallDirAcl();

        // Para o serviço/agente que seguram o .exe em ProgramData (reinstall)
        StopInstalledInstance();
        if (!string.Equals(
                Path.GetFullPath(sourceExe),
                Path.GetFullPath(ClientServiceConstants.InstalledExePath),
                StringComparison.OrdinalIgnoreCase))
            ClientUpdateApplier.ReplaceInstalledExe(sourceExe);

        var seed = new { FullName = name.Trim(), SectorName = sector.Trim(), Reassociate = true, IsManager = isManager };
        File.WriteAllText(ClientServiceConstants.SeedIdentityPath,
            JsonSerializer.Serialize(seed, JsonOptions));

        ClientServiceConstants.MarkInstalled();

        // Remove task antiga (se houver) e registra logon para qualquer usuário
        AutostartHelper.SetEnabled(ClientServiceConstants.LegacyTaskName,
            ClientServiceConstants.InstalledExePath, enabled: false);
        AutostartHelper.SetEnabled(
            ClientServiceConstants.LegacyTaskName,
            ClientServiceConstants.InstalledExePath,
            arguments: "--agent",
            enabled: true);

        EnsureService(ClientServiceConstants.InstalledExePath);
        ClientApplyTask.Ensure(ClientServiceConstants.InstalledExePath);
        StartService();
        DesktopShortcut.Ensure("Comunicador Interno", ClientServiceConstants.InstalledExePath);

        // Aguarda o watchdog subir o agente e tentar discovery
        Thread.Sleep(2500);
        var agentUp = SessionProcessLauncher.FindActiveSessionId() is not null;

        Ok(
            "Agente cliente instalado com sucesso",
            "Serviço: " + ClientServiceConstants.ServiceName + " (iniciado)",
            "Exe: " + ClientServiceConstants.InstalledExePath,
            "Identidade: " + name.Trim() + " / " + sector.Trim() + (isManager ? " (gestor)" : ""),
            agentUp
                ? "Agente em execução: vai detectar o servidor por broadcast e aparecer online no Admin."
                : "No próximo logon o agente sobe sozinho, detecta o servidor e fica online.",
            "Sobe sozinho no boot (serviço) e no logon (tarefa).");
        return 0;
    }

    /// <summary>Para serviço + agente para liberar o .exe em ProgramData.</summary>
    private static void StopInstalledInstance()
    {
        try { ClientServiceConstants.ArmCliStop(); } catch { /* ignore */ }
        try { SignalStopEvent(); } catch { /* ignore */ }
        try { StopService(); } catch { /* serviço pode não existir ainda */ }
        SessionProcessLauncher.KillAgents(ClientServiceConstants.InstalledExePath);
        Thread.Sleep(500);
        SessionProcessLauncher.KillAgents(ClientServiceConstants.InstalledExePath);
    }

    private static int Uninstall(string? key)
    {
        RequireAdmin();
        RequireServiceControlKey(key);
        ClientServiceConstants.ArmCliStop();
        StopService();
        DeleteService();
        AutostartHelper.SetEnabled(ClientServiceConstants.LegacyTaskName,
            ClientServiceConstants.InstalledExePath, enabled: false);
        ClientApplyTask.Delete();
        try
        {
            if (Directory.Exists(ClientServiceConstants.InstallDir))
                Directory.Delete(ClientServiceConstants.InstallDir, recursive: true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Aviso ao limpar pasta: " + ex.Message);
        }

        ClientServiceConstants.ClearRegistry();
        Ok("Agente cliente removido com sucesso",
            "Serviço " + ClientServiceConstants.ServiceName + " desinstalado.");
        return 0;
    }

    private static int Stop(string? key)
    {
        RequireAdmin();
        RequireServiceControlKey(key);
        ClientServiceConstants.ArmCliStop();
        StopService();
        Ok("Agente cliente parado",
            "Serviço " + ClientServiceConstants.ServiceName + " está parado.",
            "O colaborador não receberá avisos até --start.");
        return 0;
    }

    private static int Start(string? key)
    {
        RequireAdmin();
        RequireKey(key);
        StartService();
        Ok("Agente cliente iniciado",
            "Serviço " + ClientServiceConstants.ServiceName + " está em execução.");
        return 0;
    }

    private static int Status(string? key)
    {
        RequireKey(key);
        try
        {
            using var sc = new ServiceController(ClientServiceConstants.ServiceName);
            Ok("Status do agente cliente",
                "Serviço: " + sc.ServiceName,
                "Estado:  " + sc.Status,
                "Exe:     " + ClientServiceConstants.InstalledExePath,
                "Existe:  " + File.Exists(ClientServiceConstants.InstalledExePath));
            return 0;
        }
        catch
        {
            Fail("Status do agente cliente", "Serviço não instalado nesta máquina.");
            return 1;
        }
    }

    /// <summary>
    /// Desbloqueia cliente preso em update (pending.json) e atualiza o .exe do serviço.
    /// Use a partir do share: --repair --key TOKEN (como Admin).
    /// </summary>
    private static int Repair(string? key)
    {
        RequireAdmin();
        RequireKey(key);

        var sourceExe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Não foi possível localizar o executável atual.");

        StopInstalledInstance();

        // Limpa update travado
        try { File.Delete(ClientServiceConstants.PendingUpdatePath); } catch { /* ignore */ }
        try { File.Delete(ClientServiceConstants.IncomingExePath); } catch { /* ignore */ }
        try { File.Delete(ClientServiceConstants.InstalledExePath + ".old"); } catch { /* ignore */ }

        ClientServiceConstants.EnsureInstallDirAcl();
        if (!string.Equals(
                Path.GetFullPath(sourceExe),
                Path.GetFullPath(ClientServiceConstants.InstalledExePath),
                StringComparison.OrdinalIgnoreCase))
            ClientUpdateApplier.ReplaceInstalledExe(sourceExe);

        // Garante tarefa de logon + serviço auto
        AutostartHelper.SetEnabled(ClientServiceConstants.LegacyTaskName,
            ClientServiceConstants.InstalledExePath, enabled: false);
        AutostartHelper.SetEnabled(
            ClientServiceConstants.LegacyTaskName,
            ClientServiceConstants.InstalledExePath,
            arguments: "--agent",
            enabled: true);
        EnsureService(ClientServiceConstants.InstalledExePath);
        ClientApplyTask.Ensure(ClientServiceConstants.InstalledExePath);
        StartService();

        Thread.Sleep(2000);
        var agentUp = SessionProcessLauncher.IsAgentRunning(ClientServiceConstants.InstalledExePath)
                      || SessionProcessLauncher.FindActiveSessionId() is not null;

        Ok(
            "Cliente reparado e atualizado",
            "Pending limpo; exe novo; serviço + tarefa de apply ativos.",
            "Exe: " + ClientServiceConstants.InstalledExePath,
            agentUp
                ? "Agente deve aparecer online no Admin em instantes."
                : "No próximo logon (ou em até 5 min) o agente sobe sozinho.");
        return 0;
    }

    private static void RequireKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException(
                "Informe o token: --token (ou --key) com o segredo do dia (dia × mês × ano).");
        if (!ClientServiceConstants.ValidateKey(key))
            throw new InvalidOperationException("Token inválido.");
    }

    private static void RequireServiceControlKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException(
                "Informe o token: --token (ou --key) com dia × mês × ano × 22.");
        if (!ClientServiceConstants.ValidateServiceControlKey(key))
            throw new InvalidOperationException(
                "Token inválido para stop/uninstall (use dia × mês × ano × 22).");
    }

    private static void RequireAdmin()
    {
        if (!IsAdministrator())
            throw new InvalidOperationException("Execute como Administrador.");
    }

    private static bool IsAdministrator()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var principal = new System.Security.Principal.WindowsPrincipal(identity);
        return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    private static void EnsureService(string exePath)
    {
        var binPathArg = $"\"{exePath} --service\"";
        try
        {
            using var existing = new ServiceController(ClientServiceConstants.ServiceName);
            _ = existing.Status;
            Run("sc.exe", $"config \"{ClientServiceConstants.ServiceName}\" binPath= {binPathArg}");
            Run("sc.exe", $"config \"{ClientServiceConstants.ServiceName}\" start= auto");
            Run("sc.exe", $"description \"{ClientServiceConstants.ServiceName}\" \"{ClientServiceConstants.ServiceDescription}\"");
            ApplyServiceSecurity();
            return;
        }
        catch
        {
            // create
        }

        var create = Run("sc.exe",
            $"create \"{ClientServiceConstants.ServiceName}\" binPath= {binPathArg} start= auto DisplayName= \"{ClientServiceConstants.ServiceDisplayName}\"");
        if (create != 0)
            throw new InvalidOperationException("Falha ao criar o serviço Windows (sc create).");
        Run("sc.exe", $"description \"{ClientServiceConstants.ServiceName}\" \"{ClientServiceConstants.ServiceDescription}\"");
        Run("sc.exe", $"failure \"{ClientServiceConstants.ServiceName}\" reset= 60 actions= restart/5000");
        ApplyServiceSecurity();
    }

    /// <summary>Remove SERVICE_STOP de Administrators/Users — parar só via CLI (controle custom).</summary>
    private static void ApplyServiceSecurity()
    {
        var code = Run("sc.exe",
            $"sdset \"{ClientServiceConstants.ServiceName}\" \"{ClientServiceConstants.ServiceSddl}\"");
        if (code != 0)
            throw new InvalidOperationException("Falha ao aplicar ACL do serviço (sc sdset).");
    }

    private static void StartService()
    {
        using var sc = new ServiceController(ClientServiceConstants.ServiceName);
        if (sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
            return;
        sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
    }

    private static void StopService()
    {
        try
        {
            SignalStopEvent();
            using var sc = new ServiceController(ClientServiceConstants.ServiceName);
            sc.Refresh();
            if (sc.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)
            {
                if (sc.Status == ServiceControllerStatus.StopPending)
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                return;
            }

            // Não usa sc.Stop() — DACL nega SERVICE_STOP (services.msc = Acesso negado).
            sc.ExecuteCommand(ClientServiceConstants.CliStopControlCode);
            var deadline = DateTime.UtcNow.AddSeconds(45);
            while (DateTime.UtcNow < deadline)
            {
                sc.Refresh();
                if (sc.Status == ServiceControllerStatus.Stopped)
                    return;
                Thread.Sleep(250);
            }

            sc.Refresh();
            if (sc.Status != ServiceControllerStatus.Stopped)
                throw new InvalidOperationException("Timeout ao parar o serviço via CLI.");
        }
        catch (InvalidOperationException)
        {
            // service missing
        }
    }

    private static void DeleteService()
    {
        Run("sc.exe", $"delete \"{ClientServiceConstants.ServiceName}\"");
        Thread.Sleep(800);
    }

    private static void SignalStopEvent()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(ClientServiceConstants.StopEventName);
            ev.Set();
        }
        catch
        {
            // agent/service may not be up
        }
    }

    private static int Run(string fileName, string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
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

    private static string? GetArg(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return args[i + 1];
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return args[i][(name.Length + 1)..];
        }
        return null;
    }

    private static bool ParseBoolArg(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return value.Trim().ToLowerInvariant() is "1" or "true" or "s" or "sim" or "y" or "yes";
    }
}
