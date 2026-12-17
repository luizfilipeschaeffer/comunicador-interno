using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using ComunicadorInterno.Shared;
using Microsoft.Win32;

namespace ComunicadorInterno.Installer;

/// <summary>
/// Update silencioso via CLI: Install.exe --quiet --update --app client|admin|admin-simple|all
/// Roda como SYSTEM (tarefa ComunicadorInternoQuietUpdate-all ou serviço do Client):
/// 1) self-refresh do Install.exe; 2) aplica payload nos apps instalados. Sem janela.
/// </summary>
internal static class QuietUpdateRunner
{
    private const string MutexName = @"Global\ComunicadorInterno.QuietUpdate";
    private static readonly TimeSpan MaxAlertDeferral = TimeSpan.FromMinutes(5);

    public static bool IsQuietUpdate(string[] args) =>
        HasFlag(args, "--quiet") && (HasFlag(args, "--update") || HasFlag(args, "update"));

    public static int Run(string[] args)
    {
        AppFileLog.EnsureReady();

        // Tarefa + gatilhos do serviço/agente podem disparar juntos: um por vez.
        using var mutex = new Mutex(false, MutexName);
        bool owned;
        try { owned = mutex.WaitOne(TimeSpan.FromMinutes(3)); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            AppFileLog.Info("Installer", "quiet update: outra execução em andamento — saindo");
            return 0;
        }

        try
        {
            return RunLocked(args);
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { /* ignore */ }
        }
    }

    private static int RunLocked(string[] args)
    {
        try
        {
            var apps = ParseApps(args);
            AppFileLog.Info("Installer",
                $"quiet update start apps={string.Join(',', apps)} ver={AppVersion.Current} user={CurrentUserName()}");

            if (InstallerSelfRefresh.TryRefreshAndRelaunch(args))
                return 0; // a versão nova assume (aguarda este mutex)

            var did = false;

            if (!DotNetRuntime.IsInstalled())
            {
                try
                {
                    DotNetRuntime.InstallAsync(progress: null).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    AppFileLog.Warn("Installer", "dotnet runtime install: " + ex.Message);
                }
            }

            if (Wants(apps, "client") && InstallEngine.IsClientInstalled())
            {
                if (UpdateClientIfNeeded())
                    did = true;
            }

            if (Wants(apps, "admin"))
            {
                if (UpdateDesktopInstalls("Admin", InstallEngine.AdminExeName,
                        "Comunicador Interno — Admin", InstallEngine.ExtractAdmin))
                    did = true;
                if (!IsSystem())
                {
                    // Remove keep-alive 1 min (reabria a janela via SingleInstanceGuard)
                    EnsureLogonOnlyAutostart("ComunicadorInternoAdmin",
                        Path.Combine(AppSelfInstall.ResolveUserInstallDir("Admin"), InstallEngine.AdminExeName));
                }
            }

            if (Wants(apps, "admin-simple"))
            {
                if (UpdateDesktopInstalls("AdminSimple", InstallEngine.AdminSimpleExeName,
                        "Comunicador Interno — Admin Simples", InstallEngine.ExtractAdminSimple))
                    did = true;
                if (!IsSystem())
                {
                    // AdminSimple não inicia com o Windows
                    try
                    {
                        AutostartHelper.SetEnabled("ComunicadorInternoAdminSimple",
                            Path.Combine(AppSelfInstall.ResolveUserInstallDir("AdminSimple"), InstallEngine.AdminSimpleExeName),
                            enabled: false);
                    }
                    catch { /* best-effort */ }
                }
            }

            if (did)
            {
                try { ArpRegistration.Sync(); } catch { /* ignore */ }
            }

            // Privilégio já concedido (SYSTEM / Install elevated) — garante a tarefa única.
            try { QuietUpdateTask.EnsureAll(); } catch { /* best-effort */ }

            AppFileLog.Info("Installer", $"quiet update done did={did}");
            return 0;
        }
        catch (Exception ex)
        {
            AppFileLog.Error("Installer", "quiet update fail: " + ex);
            return 1;
        }
    }

    private static bool UpdateClientIfNeeded()
    {
        var extracted = InstallEngine.ExtractClient();
        var dest = InstallEngine.InstalledClientExePath;
        if (!PayloadDiffers(dest, extracted))
            return false;

        WaitWhileAlertOpen();

        Directory.CreateDirectory(InstallEngine.InstallDir);
        AppFileLog.Info("Installer", $"update client → {dest}");
        // Rename+copy funciona com .exe em uso; File.Copy overwrite falha com serviço/agente vivos.
        ReplaceExe(extracted, dest);

        // Mata agente(s) e serviço: o SCM reinicia o serviço (recovery restart/5s) com o .exe novo,
        // e o watchdog dele relança o agente NA SESSÃO DO USUÁRIO.
        // Sem entireProcessTree: se o update veio do serviço (RunInstallDirect), este Install.exe
        // é filho dele e morreria junto no meio da troca.
        foreach (var p in Process.GetProcessesByName("ComunicadorInterno.Client"))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                p.Kill(entireProcessTree: false);
                p.WaitForExit(5000);
            }
            catch { /* ignore */ }
        }
        Thread.Sleep(400);

        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\ComunicadorInterno\Client");
            key?.SetValue("InstallPath", Path.GetFullPath(dest));
        }
        catch { /* best-effort */ }

        AutostartHelper.SetEnabled("ComunicadorInternoClient",
            dest, enabled: false);
        AutostartHelper.SetEnabled("ComunicadorInternoClient",
            dest, arguments: "--agent", enabled: true,
            keepAliveEveryMinute: true);

        try { InstallEngine.EnsureClientOnMachinePath(InstallEngine.InstallDir); } catch { /* ignore */ }

        // Pós-update: serviço de presença (instala/sobe) + tarefas + identidade.
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dest,
                Arguments = "--apply-pending",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = InstallEngine.InstallDir
            })?.WaitForExit(60_000);
        }
        catch { /* apply task SYSTEM completa em ≤1 min */ }

        if (IsSystem())
        {
            // NÃO iniciar --agent daqui: como SYSTEM ele nasceria na Session 0 (invisível, recebia
            // mensagens sem mostrar). O serviço relança na sessão certa.
            RunSc($"start \"{ClientServiceName}\"");
        }
        else
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dest,
                Arguments = "--agent",
                UseShellExecute = true,
                WorkingDirectory = InstallEngine.InstallDir
            });
        }

        return true;
    }

    private const string ClientServiceName = "ComunicadorInternoClient";

    /// <summary>
    /// O agente grava incoming\alert-open.flag enquanto há alerta na tela: adia a troca
    /// (máx. 5 min) para não fechar uma mensagem que a pessoa ainda não respondeu.
    /// </summary>
    private static void WaitWhileAlertOpen()
    {
        var flag = Path.Combine(InstallEngine.InstallDir, "incoming", "alert-open.flag");
        var sw = Stopwatch.StartNew();
        var logged = false;
        while (File.Exists(flag) && sw.Elapsed < MaxAlertDeferral)
        {
            if (!logged)
            {
                AppFileLog.Info("Installer", "update client adiado: alerta aberto na tela");
                logged = true;
            }
            Thread.Sleep(5000);
        }
    }

    /// <summary>
    /// Admin/AdminSimple ficam no LocalAppData de cada usuário (HKCU). Como SYSTEM, procura
    /// em todos os perfis — antes só olhava o perfil do SYSTEM e nunca achava nada.
    /// </summary>
    private static bool UpdateDesktopInstalls(
        string folder, string exeName, string shortcutName, Func<string> extract)
    {
        var installs = FindDesktopInstalls(folder, exeName);
        if (installs.Count == 0)
            return false;

        var extracted = extract();
        var did = false;
        foreach (var dest in installs)
        {
            try
            {
                if (UpdateDesktopExe(folder, dest, shortcutName, extracted))
                    did = true;
            }
            catch (Exception ex)
            {
                AppFileLog.Warn("Installer", $"update {folder} falhou em {dest}: {ex.Message}");
            }
        }

        return did;
    }

    private static bool UpdateDesktopExe(string folder, string dest, string shortcutName, string extracted)
    {
        if (!PayloadDiffers(dest, extracted))
            return false;

        var destDir = Path.GetDirectoryName(dest)!;
        AppFileLog.Info("Installer", $"update {folder} → {dest}");
        ReplaceExe(extracted, dest);
        var relaunchInActiveSession = KillProcessesFromPath(dest);
        Thread.Sleep(400);

        try
        {
            var staleOld = dest + ".old";
            if (File.Exists(staleOld))
                File.Delete(staleOld);
        }
        catch { /* em uso — próximo update */ }

        if (IsSystem())
        {
            // Relança só na bandeja, na sessão do usuário que estava com o app aberto.
            if (relaunchInActiveSession
                && !SessionProcessLauncher.TryLaunchInActiveSession(dest, "--background", out _, out var error))
                AppFileLog.Warn("Installer", $"relaunch {folder} falhou: {error}");
            return true;
        }

        // Elevated na sessão do próprio usuário: mantém limpeza + atalho + HKCU.
        foreach (var old in InstallEngine.CollectDesktopInstallDirs(folder))
        {
            if (!string.Equals(old, destDir, StringComparison.OrdinalIgnoreCase))
                InstallEngine.DeleteTreeBestEffort(old);
        }

        AppSelfInstall.MarkUserInstalled(folder, dest);
        DesktopShortcut.Ensure(shortcutName, dest);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dest,
                Arguments = "--background",
                UseShellExecute = true,
                WorkingDirectory = destDir
            });
        }
        catch { /* best-effort */ }
        return true;
    }

    /// <summary>Exes instalados de um app desktop: perfil atual + todos os perfis (HKU e LocalAppData).</summary>
    private static List<string> FindDesktopInstalls(string folder, string exeName)
    {
        var found = new List<string>();

        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                var exe = Path.GetFullPath(Path.Combine(dir, exeName));
                if (File.Exists(exe) && !found.Contains(exe, StringComparer.OrdinalIgnoreCase))
                    found.Add(exe);
            }
            catch { /* path inválido */ }
        }

        Add(AppSelfInstall.ResolveUserInstallDir(folder));

        try
        {
            using var profiles = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            foreach (var sid in profiles?.GetSubKeyNames() ?? [])
            {
                if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal))
                    continue; // só contas de usuário

                // InstallPath registrado (hive carregado = usuário logado)
                try
                {
                    using var reg = Registry.Users.OpenSubKey(sid + @"\" + AppSelfInstall.RegistryPath(folder));
                    var path = reg?.GetValue(AppSelfInstall.InstallPathValue)?.ToString();
                    if (!string.IsNullOrWhiteSpace(path))
                        Add(Path.GetDirectoryName(path.Trim()));
                }
                catch { /* ignore */ }

                // Pasta padrão no perfil
                using var p = profiles!.OpenSubKey(sid);
                var home = p?.GetValue("ProfileImagePath")?.ToString();
                if (!string.IsNullOrWhiteSpace(home))
                    Add(Path.Combine(Environment.ExpandEnvironmentVariables(home),
                        "AppData", "Local", "ComunicadorInterno", folder));
            }
        }
        catch (Exception ex)
        {
            AppFileLog.Warn("Installer", $"perfis: {ex.Message}");
        }

        return found;
    }

    /// <summary>Mata processos rodando a partir de exePath. True se algum estava na sessão ativa.</summary>
    private static bool KillProcessesFromPath(string exePath)
    {
        var name = Path.GetFileNameWithoutExtension(exePath);
        var full = Path.GetFullPath(exePath);
        var active = SessionProcessLauncher.FindActiveSessionId();
        var inActive = false;
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* ignore */ }
                // Após o rename o processo aponta para .old; aceita os dois
                if (path is not null
                    && !string.Equals(path, full, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(path, full + ".old", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (active is int s && p.SessionId == s)
                    inActive = true;
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
            }
            catch { /* ignore */ }
        }
        return inActive;
    }

    /// <summary>
    /// Troca .exe mesmo com processos mapeando o arquivo (Windows permite rename em uso).
    /// </summary>
    private static void ReplaceExe(string source, string dest)
    {
        var backup = dest + ".old";
        try { if (File.Exists(backup)) File.Delete(backup); }
        catch { /* processo ainda mapeia .old */ }

        if (File.Exists(dest))
            File.Move(dest, backup, overwrite: true);

        try
        {
            File.Copy(source, dest, overwrite: true);
        }
        catch
        {
            try
            {
                if (!File.Exists(dest) && File.Exists(backup))
                    File.Move(backup, dest, overwrite: true);
            }
            catch { /* ignore */ }
            throw;
        }

        try { File.Delete(backup); }
        catch { /* em uso — limpa no próximo update */ }
    }

    private static void EnsureLogonOnlyAutostart(string taskName, string exePath)
    {
        if (!File.Exists(exePath)) return;
        try
        {
            AutostartHelper.SetEnabled(taskName, exePath, arguments: null, enabled: true,
                keepAliveEveryMinute: false);
        }
        catch { /* best-effort */ }
    }

    private static bool PayloadDiffers(string installed, string payload)
    {
        if (!File.Exists(installed)) return true;
        try
        {
            return !string.Equals(
                FileSha256.ComputeFile(installed),
                FileSha256.ComputeFile(payload),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private static bool IsSystem()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return id.IsSystem;
        }
        catch
        {
            return false;
        }
    }

    private static string CurrentUserName()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return id.Name;
        }
        catch
        {
            return "?";
        }
    }

    private static void RunSc(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(15000);
        }
        catch { /* ignore */ }
    }

    private static HashSet<string> ParseApps(string[] args)
    {
        var raw = GetArg(args, "--app") ?? GetArg(args, "-a") ?? "all";
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = part.ToLowerInvariant();
            if (p is "all" or "*")
            {
                set.Add("client");
                set.Add("admin");
                set.Add("admin-simple");
                return set;
            }
            if (p is "client" or "admin" or "admin-simple" or "adminsimple")
                set.Add(p == "adminsimple" ? "admin-simple" : p);
        }
        if (set.Count == 0)
        {
            set.Add("client");
            set.Add("admin");
            set.Add("admin-simple");
        }
        return set;
    }

    private static bool Wants(HashSet<string> apps, string name) => apps.Contains(name);

    private static bool HasFlag(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

    private static string? GetArg(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
