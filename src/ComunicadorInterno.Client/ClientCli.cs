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
    private static bool Quiet;
    private static bool Force;

    public static bool TryHandle(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0)
            return false;

        var mode = args[0].Trim().ToLowerInvariant();
        if (mode is not ("--install" or "--uninstall" or "--stop" or "--start" or "--status"
            or "--repair" or "--fix" or "install" or "uninstall" or "stop" or "start" or "status"
            or "repair" or "fix"))
            return false;

        Quiet = HasFlag(args, "--quiet") || HasFlag(args, "-q");
        Force = HasFlag(args, "--force");
        EnsureConsole();
        mode = mode.TrimStart('-');
        var key = GetArg(args, "--key") ?? GetArg(args, "-k") ?? GetArg(args, "--token") ?? GetArg(args, "-t");
        var name = GetArg(args, "--name");
        var sector = GetArg(args, "--sector");
        var gestorRaw = GetArg(args, "--gestor");
        bool? gestor = gestorRaw is null ? null : ParseBoolArg(gestorRaw);
        var installDir = GetArg(args, "--install-dir") ?? GetArg(args, "--installdir");

        try
        {
            exitCode = mode switch
            {
                "install" => Install(key, name, sector, gestor, installDir),
                "uninstall" => Uninstall(key),
                "stop" => Stop(key),
                "start" => Start(key),
                "status" => Status(key),
                // repair = alias histórico; fix = verificar instalação quebrada e corrigir
                "repair" or "fix" => Fix(key, name, sector, gestor ?? false),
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
        // Instalador (ou qualquer pai) redirecionou stdout — nunca abrir janela de console.
        if (Console.IsOutputRedirected || Console.IsErrorRedirected)
            return;

        // --quiet sem console do pai: silencioso, sem AllocConsole (evita janela preta).
        if (Quiet)
            return;

        // CLI interativo a partir do PowerShell/cmd: anexar ao console do pai.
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
        // Só atrasa quando a saída vai para o console do PowerShell (não para o instalador).
        if (!Quiet && !Console.IsOutputRedirected)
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
        if (Quiet) return;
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
        if (Quiet) return;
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

    private static int Install(string? key, string? name, string? sector, bool? gestor, string? installDir)
    {
        RequireAdmin();
        if (!ClientServiceConstants.ValidateKey(key))
            throw new InvalidOperationException("Token inválido.");

        // Captura identidade antes de qualquer wipe (reinstall)
        var captured = TryCaptureIdentity();
        var reinstall = IsAnythingInstalled();

        if (string.IsNullOrWhiteSpace(name) && captured is not null)
            name = captured.Value.FullName;
        if (string.IsNullOrWhiteSpace(sector) && captured is not null)
            sector = captured.Value.SectorName;
        var isManager = gestor ?? captured?.IsManager ?? false;

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(sector))
            throw new InvalidOperationException(
                "Informe --name e --sector para instalação sem interação do usuário.");

        if (!AppConstants.IsAllowedClientSector(sector))
            throw new InvalidOperationException("Setor inválido. Use Suporte ou Desenvolvimento.");

        var sourceExe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Não foi possível localizar o executável atual.");

        var targetDir = string.IsNullOrWhiteSpace(installDir)
            ? null
            : Path.GetFullPath(installDir.Trim());
        var previousDirs = CollectPreviousClientInstallDirs();
        var migrating = targetDir is not null
            && previousDirs.Any(d =>
                !string.Equals(d, targetDir, StringComparison.OrdinalIgnoreCase)
                && (Directory.Exists(d)
                    || File.Exists(Path.Combine(d, "ComunicadorInterno.Client.exe"))));

        if (reinstall || migrating)
        {
            // Remove instalação antiga (serviço, PATH, pastas) antes de gravar o destino novo
            WipeInstallation(scheduleDeferred: false);
            foreach (var old in previousDirs)
            {
                if (targetDir is null
                    || !string.Equals(old, targetDir, StringComparison.OrdinalIgnoreCase))
                    DeleteTreeBestEffort(old);
            }
            Thread.Sleep(600);
        }

        if (targetDir is not null)
            ClientServiceConstants.SetInstallDirOverride(targetDir);

        ClientServiceConstants.EnsureInstallDirAcl();

        if (!string.Equals(
                Path.GetFullPath(sourceExe),
                Path.GetFullPath(ClientServiceConstants.InstalledExePath),
                StringComparison.OrdinalIgnoreCase))
            ClientUpdateApplier.ReplaceInstalledExe(sourceExe);
        else if (!File.Exists(ClientServiceConstants.InstalledExePath))
            throw new InvalidOperationException(
                "Exe instalado ausente. Execute Install.exe (GitHub Releases).");

        var seed = new { FullName = name.Trim(), SectorName = sector.Trim(), Reassociate = true, IsManager = isManager };
        File.WriteAllText(ClientServiceConstants.SeedIdentityPath,
            JsonSerializer.Serialize(seed, JsonOptions));

        ClientServiceConstants.MarkInstalled();

        // Serviço = presença no boot (Online · indisponível). Agente WPF sobe no logon.
        ClientPresenceBootstrap.EnsureService(ClientServiceConstants.InstalledExePath);
        ClientPresenceBootstrap.StartService();
        AutostartHelper.SetEnabled(ClientServiceConstants.LegacyTaskName,
            ClientServiceConstants.InstalledExePath, enabled: false);
        AutostartHelper.SetEnabled(
            ClientServiceConstants.LegacyTaskName,
            ClientServiceConstants.InstalledExePath,
            arguments: "--agent",
            enabled: true,
            keepAliveEveryMinute: true);

        ClientApplyTask.Ensure(ClientServiceConstants.InstalledExePath);
        ClientUpdateCheckTask.Ensure(ClientServiceConstants.InstalledExePath);
        ClientServiceConstants.EnsureMachinePath();
        // Espelha seed → ProgramData identity para o serviço registrar no Hub
        try { ClientPresenceBootstrap.MirrorIdentityFromRoaming(); } catch { /* best-effort */ }
        try
        {
            var machineId = MachineIdentityStore.Load();
            MachineIdentityStore.Save(machineId);
        }
        catch { /* best-effort */ }
        EnsureAgentRunning(ClientServiceConstants.InstalledExePath);
        DesktopShortcut.Ensure("Comunicador Interno", ClientServiceConstants.InstalledExePath);

        Thread.Sleep(1500);
        var agentUp = SessionProcessLauncher.IsAgentRunning(ClientServiceConstants.InstalledExePath);
        var (_, svcRunning, _, _) = ProbeService(ClientServiceConstants.InstalledExePath);

        Ok(
            reinstall ? "Cliente reinstalado com sucesso" : "Agente cliente instalado com sucesso",
            reinstall
                ? "Instalação anterior removida; instalação limpa aplicada."
                : "Primeira instalação nesta máquina.",
            "Exe: " + ClientServiceConstants.InstalledExePath,
            "PATH: " + ClientServiceConstants.InstallDir + " (máquina)",
            "Identidade: " + name.Trim() + " / " + sector.Trim() + (isManager ? " (gestor)" : "")
                + (reinstall && captured is not null ? " (preservada)" : ""),
            svcRunning
                ? "Serviço em execução: PC online no Admin mesmo antes do logon."
                : "Serviço instalado — inicia no próximo boot.",
            agentUp
                ? "Agente em execução na sessão: disponível para avisos."
                : "No próximo logon o agente sobe sozinho e fica disponível.",
            "CLI: abra um novo terminal e use ComunicadorInterno.Client.exe --status|--stop|--uninstall …");
        return 0;
    }

    /// <summary>Para agentes (e serviço) para liberar o .exe em ProgramData.</summary>
    private static void StopInstalledInstance()
    {
        try { SignalStopEvent(); } catch { /* ignore */ }
        try
        {
            ClientServiceConstants.ArmCliStop();
            StopService();
        }
        catch { /* ignore */ }
        SessionProcessLauncher.KillAllByName(ClientServiceConstants.InstalledExePath);
        Thread.Sleep(500);
        SessionProcessLauncher.KillAllByName(ClientServiceConstants.InstalledExePath);
    }

    private static int Uninstall(string? key)
    {
        RequireAdmin();
        // Wizard ARP / instalador: --quiet --force (já elevado) dispensa o token ×22
        if (!(Quiet && Force))
            RequireServiceControlKey(key);

        // Avisa o servidor antes de apagar identidade/pastas — Admin mostra "Desinstalado"
        TryNotifyServerUninstalled();

        WipeInstallation(scheduleDeferred: true);
        Ok("Agente cliente removido com sucesso",
            "Processos encerrados; pastas, PATH, atalhos e serviço legado removidos.");
        return 0;
    }

    private static void TryNotifyServerUninstalled()
    {
        try
        {
            NotifyServerUninstalledAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // Sem rede / servidor offline: desinstalação local segue; Admin fica Offline até o próximo ciclo
        }
    }

    private static async Task NotifyServerUninstalledAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var identity = LocalStore.Load("Client");
        using var discovery = new LanDiscoveryListener();
        var url = await ServerLocator.ResolveAsync(discovery, identity, attempts: 8, cts.Token);
        if (string.IsNullOrWhiteSpace(url))
            return;

        await using var hub = new HubClient();
        await hub.ConnectAsync(url, cts.Token);

        var machineId = AppConstants.MachineIdForRole(identity.MachineId, asAdmin: false);
        if (identity.PersonId is int id)
        {
            await hub.ReportUpdateStateAsync(id, "uninstalled", cts.Token);
            return;
        }

        var known = await hub.FindByMachineAsync(machineId, identity.MachineGuid, cts.Token);
        if (known is not null)
            await hub.ReportUpdateStateAsync(known.Id, "uninstalled", cts.Token);
        else
            await hub.ReportClientUninstalledAsync(machineId, cts.Token);
    }

    /// <summary>Remove serviço, tarefas, processos, pastas, PATH e registry.</summary>
    private static void WipeInstallation(bool scheduleDeferred)
    {
        try { ClientServiceConstants.ArmCliStop(); } catch { /* ignore */ }
        try { SignalStopEvent(); } catch { /* ignore */ }
        try { StopService(); } catch { /* ignore */ }
        DeleteService();
        AutostartHelper.SetEnabled(ClientServiceConstants.LegacyTaskName,
            ClientServiceConstants.InstalledExePath, enabled: false);
        ClientApplyTask.Delete();
        ClientUpdateCheckTask.Delete();
        SessionProcessLauncher.KillAllByName(ClientServiceConstants.InstalledExePath);
        Thread.Sleep(800);
        SessionProcessLauncher.KillAllByName(ClientServiceConstants.InstalledExePath);

        DesktopShortcut.Remove("Comunicador Interno");
        ClientServiceConstants.RemoveMachinePath();
        WipeGeneratedFolders();
        ClientServiceConstants.ClearRegistry();

        if (scheduleDeferred)
            ScheduleDeferredWipeIfNeeded();
    }

    private static bool IsAnythingInstalled()
    {
        if (ClientServiceConstants.IsMarkedInstalled())
            return true;
        if (File.Exists(ClientServiceConstants.InstalledExePath))
            return true;
        if (Directory.Exists(ClientServiceConstants.InstallDir))
            return true;
        if (File.Exists(Path.Combine(ClientServiceConstants.DefaultInstallDir,
                "ComunicadorInterno.Client.exe")))
            return true;
        try
        {
            using var sc = new ServiceController(ClientServiceConstants.ServiceName);
            _ = sc.Status;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Pastas onde o Client pode estar hoje (registry + default), para limpar na migração.</summary>
    private static HashSet<string> CollectPreviousClientInstallDirs()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try { set.Add(Path.GetFullPath(dir.Trim())); }
            catch { /* ignore */ }
        }

        Add(ClientServiceConstants.TryReadRegisteredInstallDir());
        Add(ClientServiceConstants.DefaultInstallDir);
        Add(ClientServiceConstants.InstallDir);
        return set;
    }

    private readonly record struct CapturedIdentity(string FullName, string SectorName, bool IsManager);

    private static CapturedIdentity? TryCaptureIdentity()
    {
        CapturedIdentity? best = null;
        DateTime bestTime = DateTime.MinValue;

        void Consider(string path, Func<JsonElement, CapturedIdentity?> parse)
        {
            try
            {
                if (!File.Exists(path)) return;
                var write = File.GetLastWriteTimeUtc(path);
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var id = parse(doc.RootElement);
                if (id is null) return;
                if (write >= bestTime)
                {
                    bestTime = write;
                    best = id;
                }
            }
            catch { /* ignore */ }
        }

        Consider(ClientServiceConstants.SeedIdentityPath, root =>
        {
            var n = root.TryGetProperty("FullName", out var fn) ? fn.GetString() : null;
            var s = root.TryGetProperty("SectorName", out var sn) ? sn.GetString() : null;
            if (string.IsNullOrWhiteSpace(n) || string.IsNullOrWhiteSpace(s)
                || !AppConstants.IsAllowedClientSector(s))
                return null;
            var mgr = root.TryGetProperty("IsManager", out var m) && m.ValueKind is JsonValueKind.True;
            return new CapturedIdentity(n.Trim(), s.Trim(), mgr);
        });

        foreach (var path in EnumerateIdentityJsonPaths())
        {
            Consider(path, root =>
            {
                var n = root.TryGetProperty("FullName", out var fn) ? fn.GetString() : null;
                var s = root.TryGetProperty("SectorName", out var sn) ? sn.GetString() : null;
                if (string.IsNullOrWhiteSpace(n) || string.IsNullOrWhiteSpace(s)
                    || !AppConstants.IsAllowedClientSector(s))
                    return null;
                var mgr = root.TryGetProperty("IsManager", out var m) && m.ValueKind is JsonValueKind.True;
                return new CapturedIdentity(n.Trim(), s.Trim(), mgr);
            });
        }

        return best;
    }

    /// <summary>Apaga ProgramData / LocalAppData / Roaming (todos os perfis) e atalhos .lnk.</summary>
    private static void WipeGeneratedFolders()
    {
        // Path customizado (fora de ProgramData) precisa ser removido explicitamente
        DeleteTreeBestEffort(ClientServiceConstants.InstallDir);
        DeleteTreeBestEffort(ClientServiceConstants.ProgramDataRoot);
        DeleteTreeBestEffort(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ComunicadorInterno"));
        DeleteTreeBestEffort(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ComunicadorInterno"));

        // Demais usuários da máquina (Admin costuma desinstalar de outra sessão)
        try
        {
            var usersRoot = Path.GetDirectoryName(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/'));
            if (string.IsNullOrWhiteSpace(usersRoot) || !Directory.Exists(usersRoot))
                return;

            foreach (var profile in Directory.EnumerateDirectories(usersRoot))
            {
                var leaf = Path.GetFileName(profile);
                if (leaf is "Public" or "Default" or "Default User" or "All Users")
                {
                    TryDeleteFile(Path.Combine(profile, "Desktop", "Comunicador Interno.lnk"));
                    continue;
                }

                DeleteTreeBestEffort(Path.Combine(profile, "AppData", "Local", "ComunicadorInterno"));
                DeleteTreeBestEffort(Path.Combine(profile, "AppData", "Roaming", "ComunicadorInterno"));
                TryDeleteFile(Path.Combine(profile, "Desktop", "Comunicador Interno.lnk"));
            }
        }
        catch
        {
            // best-effort
        }
    }

    private static void DeleteTreeBestEffort(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        for (var i = 0; i < 4; i++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(400);
                SessionProcessLauncher.KillAllByName(ClientServiceConstants.InstalledExePath);
            }
        }

        try
        {
            // Remove o que der arquivo a arquivo (alguns podem estar em uso pelo próprio processo)
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                catch { /* ignore */ }
            }

            foreach (var dir in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                try { Directory.Delete(dir, recursive: false); } catch { /* ignore */ }
            }

            try { Directory.Delete(path, recursive: true); } catch { /* ignore */ }
        }
        catch
        {
            // deferred wipe cobre o resto
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { /* ignore */ }
    }

    /// <summary>
    /// Se alguma pasta ficou presa (ex.: uninstall rodando do próprio .exe instalado),
    /// agenda rmdir após o processo sair.
    /// </summary>
    private static void ScheduleDeferredWipeIfNeeded()
    {
        try
        {
            var programData = ClientServiceConstants.ProgramDataRoot;
            var local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ComunicadorInterno");
            var roaming = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ComunicadorInterno");

            if (!Directory.Exists(programData) && !Directory.Exists(local) && !Directory.Exists(roaming))
                return;

            var script = Path.Combine(Path.GetTempPath(), $"ci-wipe-{Guid.NewGuid():N}.cmd");
            File.WriteAllText(script,
                $"""
                @echo off
                timeout /t 2 /nobreak >nul
                rmdir /s /q "{programData}" 2>nul
                rmdir /s /q "{local}" 2>nul
                rmdir /s /q "{roaming}" 2>nul
                del "%~f0" >nul 2>&1
                """);
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{script}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch
        {
            // best-effort
        }
    }

    private static int Stop(string? key)
    {
        RequireAdmin();
        RequireServiceControlKey(key);
        try { SignalStopEvent(); } catch { /* ignore */ }
        try { ClientServiceConstants.ArmCliStop(); StopService(); } catch { /* ignore */ }
        SessionProcessLauncher.KillAgents(ClientServiceConstants.InstalledExePath);
        Thread.Sleep(400);
        SessionProcessLauncher.KillAgents(ClientServiceConstants.InstalledExePath);
        Ok("Agente cliente parado",
            "Serviço e processo do agente encerrados.",
            "O colaborador não receberá avisos até --start (ou próximo boot/logon).");
        return 0;
    }

    private static int Start(string? key)
    {
        RequireAdmin();
        RequireKey(key);
        ClientPresenceBootstrap.EnsureService(ClientServiceConstants.InstalledExePath);
        ClientPresenceBootstrap.StartService();
        EnsureAgentRunning(ClientServiceConstants.InstalledExePath);
        Ok("Agente cliente iniciado",
            SessionProcessLauncher.IsAgentRunning(ClientServiceConstants.InstalledExePath)
                ? "Agente em execução na sessão do usuário."
                : "Sem sessão interativa — serviço online (indisponível); agente sobe no próximo logon.");
        return 0;
    }

    private static int Status(string? key)
    {
        RequireKey(key);
        var exe = ClientServiceConstants.InstalledExePath;
        var agentUp = SessionProcessLauncher.IsAgentRunning(exe);
        var taskOk = ScheduledTaskExists(ClientServiceConstants.LegacyTaskName);
        var (svcExists, svcRunning, _, _) = ProbeService(exe);
        Ok("Status do agente cliente",
            "Agente:  " + (agentUp ? "em execução (disponível se sessão aberta)" : "parado"),
            "Serviço: " + (svcExists
                ? (svcRunning ? "rodando (presença no boot)" : "parado")
                : "ausente"),
            "Tarefa:  " + (taskOk ? ClientServiceConstants.LegacyTaskName : "ausente"),
            "Exe:     " + exe,
            "Existe:  " + File.Exists(exe));
        return 0;
    }

    /// <summary>
    /// Verifica instalação incompleta/quebrada e corrige tudo para o cliente funcionar plenamente.
    /// Opcional: --name / --sector / --gestor regrava o seed de identidade.
    /// </summary>
    private static int Fix(string? key, string? name, string? sector, bool isManager)
    {
        RequireAdmin();
        RequireKey(key);

        var sourceExe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Não foi possível localizar o executável atual.");

        if (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(sector))
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(sector))
                throw new InvalidOperationException("Para regravar identidade informe --name e --sector juntos.");
            if (!AppConstants.IsAllowedClientSector(sector))
                throw new InvalidOperationException("Setor inválido. Use Suporte ou Desenvolvimento.");
        }

        var before = DiagnoseInstall();
        var actions = RemediateInstall(sourceExe, name, sector, isManager);

        Thread.Sleep(2500);
        var after = DiagnoseInstall();
        var stillBroken = after.Where(c => !c.Ok).ToList();

        var lines = new List<string>();
        if (before.All(c => c.Ok) && actions.Count == 0)
            lines.Add("Diagnóstico: instalação já estava íntegra.");
        else
        {
            lines.Add("Problemas detectados:");
            foreach (var c in before.Where(x => !x.Ok))
                lines.Add("  ✗ " + c.Name + " — " + c.Detail);
            if (actions.Count > 0)
            {
                lines.Add("Correções aplicadas:");
                foreach (var a in actions)
                    lines.Add("  → " + a);
            }
        }

        lines.Add("");
        lines.Add("Estado final:");
        foreach (var c in after)
            lines.Add((c.Ok ? "  ✓ " : "  ✗ ") + c.Name + " — " + c.Detail);

        if (stillBroken.Count > 0)
        {
            Fail("Correção incompleta", string.Join(Environment.NewLine, lines));
            return 1;
        }

        Ok("Instalação verificada e corrigida", lines.ToArray());
        return 0;
    }

    private readonly record struct CheckItem(string Name, bool Ok, string Detail);

    private static List<CheckItem> DiagnoseInstall()
    {
        var list = new List<CheckItem>();
        var exe = ClientServiceConstants.InstalledExePath;

        list.Add(Directory.Exists(ClientServiceConstants.InstallDir)
            ? new("Pasta ProgramData", true, ClientServiceConstants.InstallDir)
            : new("Pasta ProgramData", false, "ausente"));

        list.Add(File.Exists(exe)
            ? new("Executável", true, exe)
            : new("Executável", false, "ausente em " + exe));

        list.Add(ClientServiceConstants.IsMarkedInstalled()
            ? new("Registry", true, ClientServiceConstants.RegistryPath)
            : new("Registry", false, "InstallPath não gravado"));

        list.Add(ClientServiceConstants.IsMachinePathConfigured()
            ? new("PATH da máquina", true, ClientServiceConstants.InstallDir)
            : new("PATH da máquina", false, "pasta do client não está no PATH"));

        var pendingStuck = File.Exists(ClientServiceConstants.PendingUpdatePath);
        list.Add(!pendingStuck
            ? new("Update pendente", true, "nenhum pending.json")
            : new("Update pendente", false, "pending.json travado"));

        var (svcExists, svcRunning, _, _) = ProbeService(exe);
        list.Add(svcExists && svcRunning
            ? new("Serviço", true, ClientServiceConstants.ServiceName + " rodando (presença no boot)")
            : svcExists
                ? new("Serviço", false, ClientServiceConstants.ServiceName + " parado")
                : new("Serviço", false, "ausente — use --fix"));

        list.Add(ScheduledTaskExists(ClientServiceConstants.LegacyTaskName)
            ? new("Tarefa de logon", true, ClientServiceConstants.LegacyTaskName)
            : new("Tarefa de logon", false, "ausente"));

        list.Add(ScheduledTaskExists(ClientApplyTask.TaskName)
            ? new("Tarefa de apply", true, ClientApplyTask.TaskName)
            : new("Tarefa de apply", false, "ausente"));

        list.Add(ScheduledTaskExists(ClientUpdateCheckTask.TaskName)
            ? new("Tarefa de update", true, ClientUpdateCheckTask.TaskName + " (a cada 30 min)")
            : new("Tarefa de update", false, "ausente"));

        list.Add(HasClientIdentity()
            ? new("Identidade", true, "seed ou identity.json ok")
            : new("Identidade", false, "sem nome/setor (use --fix --name ... --sector ...)"));

        var agentUp = SessionProcessLauncher.IsAgentRunning(exe);
        var hasSession = SessionProcessLauncher.FindActiveSessionId() is not null;
        if (agentUp)
            list.Add(new("Agente", true, "em execução na sessão"));
        else if (!hasSession)
            list.Add(new("Agente", true, "sem sessão interativa (sobe no próximo logon)"));
        else
            list.Add(new("Agente", false, "sessão ativa mas agente não está rodando"));

        return list;
    }

    private static List<string> RemediateInstall(
        string sourceExe, string? name, string? sector, bool isManager)
    {
        var actions = new List<string>();
        var installed = ClientServiceConstants.InstalledExePath;
        var sameExe = string.Equals(
            Path.GetFullPath(sourceExe),
            Path.GetFullPath(installed),
            StringComparison.OrdinalIgnoreCase);

        ClientServiceConstants.EnsureInstallDirAcl();
        actions.Add("ACL da pasta de instalação garantida");

        var needReplace = !File.Exists(installed) || !sameExe;
        if (needReplace && sameExe && !File.Exists(installed))
            throw new InvalidOperationException(
                "Exe instalado ausente. Execute --fix via Install.exe (não do caminho vazio).");

        if (needReplace || File.Exists(ClientServiceConstants.PendingUpdatePath))
        {
            StopInstalledInstance();
            actions.Add("Serviço/agentes parados para correção");
        }

        var hadPending = File.Exists(ClientServiceConstants.PendingUpdatePath)
                         || File.Exists(ClientServiceConstants.IncomingExePath)
                         || File.Exists(installed + ".old");
        try { File.Delete(ClientServiceConstants.PendingUpdatePath); } catch { /* ignore */ }
        try { File.Delete(ClientServiceConstants.IncomingExePath); } catch { /* ignore */ }
        try { File.Delete(installed + ".old"); } catch { /* ignore */ }
        if (hadPending)
            actions.Add("Update pendente limpo");

        if (needReplace && !sameExe)
        {
            ClientUpdateApplier.ReplaceInstalledExe(sourceExe);
            actions.Add("Exe restaurado/atualizado em ProgramData");
        }

        if (!File.Exists(installed))
            throw new InvalidOperationException("Falha ao restaurar o executável em " + installed);

        if (!ClientServiceConstants.IsMarkedInstalled())
            actions.Add("Registry InstallPath gravado");
        ClientServiceConstants.MarkInstalled();

        if (!ClientServiceConstants.IsMachinePathConfigured())
            actions.Add("PATH da máquina atualizado");
        ClientServiceConstants.EnsureMachinePath();

        AutostartHelper.SetEnabled(ClientServiceConstants.LegacyTaskName, installed, enabled: false);
        AutostartHelper.SetEnabled(
            ClientServiceConstants.LegacyTaskName, installed, arguments: "--agent", enabled: true,
            keepAliveEveryMinute: true);
        actions.Add("Tarefa de logon recriada");

        ClientApplyTask.Ensure(installed);
        actions.Add("Tarefa de apply garantida");

        ClientUpdateCheckTask.Ensure(installed);
        actions.Add("Tarefa de update periódico garantida");

        ClientPresenceBootstrap.EnsureService(installed);
        ClientPresenceBootstrap.StartService();
        actions.Add("Serviço de presença instalado/iniciado");

        DesktopShortcut.Ensure("Comunicador Interno", installed);
        actions.Add("Atalho da área de trabalho");

        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(sector))
        {
            var seed = new { FullName = name.Trim(), SectorName = sector.Trim(), Reassociate = true, IsManager = isManager };
            File.WriteAllText(ClientServiceConstants.SeedIdentityPath,
                JsonSerializer.Serialize(seed, JsonOptions));
            try
            {
                var mid = MachineIdentityStore.Load();
                mid.FullName = name.Trim();
                mid.SectorName = sector.Trim();
                mid.IsManager = isManager;
                mid.PendingReassociate = true;
                MachineIdentityStore.Save(mid);
            }
            catch { /* best-effort */ }
            actions.Add("Identidade seed: " + name.Trim() + " / " + sector.Trim()
                        + (isManager ? " (gestor)" : ""));
        }

        EnsureAgentRunning(installed);
        if (SessionProcessLauncher.IsAgentRunning(installed))
            actions.Add("Agente em execução");
        else if (SessionProcessLauncher.FindActiveSessionId() is null)
            actions.Add("Sem sessão interativa — agente sobe no próximo logon");
        else
            actions.Add("Agente não subiu — verifique permissões / tarefa");

        return actions;
    }

    private static (bool Exists, bool Running, bool AutoStart, bool BinPathOk) ProbeService(string exePath)
    {
        try
        {
            using var sc = new ServiceController(ClientServiceConstants.ServiceName);
            sc.Refresh();
            var running = sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending;

            var auto = false;
            var binOk = false;
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\" + ClientServiceConstants.ServiceName);
                if (key is not null)
                {
                    auto = key.GetValue("Start") is int start && start == 2; // SERVICE_AUTO_START
                    var image = key.GetValue("ImagePath")?.ToString() ?? "";
                    binOk = image.Contains(exePath, StringComparison.OrdinalIgnoreCase)
                            || image.Contains(exePath.Replace("/", "\\"), StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { /* ignore */ }

            return (true, running, auto, binOk);
        }
        catch
        {
            return (false, false, false, false);
        }
    }

    private static bool ScheduledTaskExists(string taskName)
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

    private static bool HasClientIdentity()
    {
        try
        {
            if (File.Exists(ClientServiceConstants.SeedIdentityPath))
                return true;

            foreach (var path in EnumerateIdentityJsonPaths())
            {
                if (IdentityFileLooksValid(path))
                    return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<string> EnumerateIdentityJsonPaths()
    {
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ComunicadorInterno", "Client", "identity.json");

        string? usersRoot = null;
        try
        {
            usersRoot = Path.GetDirectoryName(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/'));
        }
        catch { /* ignore */ }

        if (string.IsNullOrWhiteSpace(usersRoot) || !Directory.Exists(usersRoot))
            yield break;

        foreach (var profile in Directory.EnumerateDirectories(usersRoot))
        {
            var leaf = Path.GetFileName(profile);
            if (leaf is "Public" or "Default" or "Default User" or "All Users")
                continue;
            yield return Path.Combine(profile, "AppData", "Roaming", "ComunicadorInterno", "Client", "identity.json");
        }
    }

    private static bool IdentityFileLooksValid(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var n = root.TryGetProperty("FullName", out var fn) ? fn.GetString() : null;
            var s = root.TryGetProperty("SectorName", out var sn) ? sn.GetString() : null;
            return !string.IsNullOrWhiteSpace(n) && !string.IsNullOrWhiteSpace(s)
                   && AppConstants.IsAllowedClientSector(s);
        }
        catch
        {
            return false;
        }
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

    private static void EnsureAgentRunning(string exePath)
    {
        if (!File.Exists(exePath)) return;
        if (SessionProcessLauncher.IsAgentRunning(exePath)) return;
        if (SessionProcessLauncher.FindActiveSessionId() is null) return;

        if (SessionProcessLauncher.TryLaunchAgent(exePath, out _, out _))
            return;

        // Fallback: Process.Start na sessão atual (install elevado às vezes já é a sessão do console)
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--agent",
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? ""
            });
        }
        catch { /* keep-alive da tarefa sobe depois */ }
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

    private static bool HasFlag(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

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
