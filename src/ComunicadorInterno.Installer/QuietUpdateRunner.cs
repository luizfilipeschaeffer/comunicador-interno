using System.Diagnostics;
using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Installer;

/// <summary>
/// Update silencioso via CLI: Install.exe --quiet --update --app client|admin|admin-simple|all
/// Sem janela WPF — só substitui binários dos componentes já instalados.
/// </summary>
internal static class QuietUpdateRunner
{
    public static bool IsQuietUpdate(string[] args) =>
        HasFlag(args, "--quiet") && (HasFlag(args, "--update") || HasFlag(args, "update"));

    public static int Run(string[] args)
    {
        try
        {
            AppFileLog.EnsureReady();
            var apps = ParseApps(args);
            AppFileLog.Info("Installer",
                $"quiet update start apps={string.Join(',', apps)} ver={AppVersion.Current}");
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

            if (Wants(apps, "admin") && InstallEngine.IsAdminInstalled())
            {
                if (UpdateDesktopIfNeeded("Admin", InstallEngine.AdminExeName,
                        "Comunicador Interno — Admin", InstallEngine.ExtractAdmin))
                    did = true;
                // Remove keep-alive 1 min (reabria a janela via SingleInstanceGuard)
                EnsureLogonOnlyAutostart("ComunicadorInternoAdmin",
                    Path.Combine(AppSelfInstall.ResolveUserInstallDir("Admin"), InstallEngine.AdminExeName));
            }

            if (Wants(apps, "admin-simple") && InstallEngine.IsAdminSimpleInstalled())
            {
                if (UpdateDesktopIfNeeded("AdminSimple", InstallEngine.AdminSimpleExeName,
                        "Comunicador Interno — Admin Simples", InstallEngine.ExtractAdminSimple))
                    did = true;
                // AdminSimple não inicia com o Windows
                try
                {
                    AutostartHelper.SetEnabled("ComunicadorInternoAdminSimple",
                        Path.Combine(AppSelfInstall.ResolveUserInstallDir("AdminSimple"), InstallEngine.AdminSimpleExeName),
                        enabled: false);
                }
                catch { /* best-effort */ }
            }

            if (did)
            {
                try { ArpRegistration.Sync(); } catch { /* ignore */ }
            }

            // UAC já concedido (SYSTEM / Install elevated) — registra tasks para updates futuros sem prompt.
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

        Directory.CreateDirectory(InstallEngine.InstallDir);
        AppFileLog.Info("Installer", $"update client → {dest}");
        // Rename+copy funciona com .exe em uso; File.Copy overwrite falha com serviço/agente vivos.
        ReplaceExe(extracted, dest);

        InstallEngine.KillByProcessName("ComunicadorInterno.Client");
        Thread.Sleep(400);

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                @"SOFTWARE\ComunicadorInterno\Client");
            key?.SetValue("InstallPath", Path.GetFullPath(dest));
        }
        catch { /* best-effort */ }

        AutostartHelper.SetEnabled("ComunicadorInternoClient",
            dest, enabled: false);
        AutostartHelper.SetEnabled("ComunicadorInternoClient",
            dest, arguments: "--agent", enabled: true,
            keepAliveEveryMinute: true);

        try { InstallEngine.EnsureClientOnMachinePath(InstallEngine.InstallDir); } catch { /* ignore */ }

        // Pós-update: instala serviço de presença (SYSTEM se possível) + espelha identidade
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

        Process.Start(new ProcessStartInfo
        {
            FileName = dest,
            Arguments = "--agent",
            UseShellExecute = true,
            WorkingDirectory = InstallEngine.InstallDir
        });
        return true;
    }

    private static bool UpdateDesktopIfNeeded(
        string folder, string exeName, string shortcutName, Func<string> extract)
    {
        var extracted = extract();
        var destDir = ResolveDesktopInstallDir(folder, exeName);
        var dest = Path.Combine(destDir, exeName);
        if (!PayloadDiffers(dest, extracted))
            return false;

        var processName = Path.GetFileNameWithoutExtension(exeName);

        Directory.CreateDirectory(destDir);
        AppFileLog.Info("Installer", $"update {folder} → {dest}");
        ReplaceExe(extracted, dest);
        InstallEngine.KillByProcessName(processName);
        Thread.Sleep(400);

        // Remove pastas órfãs de versões anteriores (mantém só o destino atual).
        foreach (var old in InstallEngine.CollectDesktopInstallDirs(folder))
        {
            if (!string.Equals(old, destDir, StringComparison.OrdinalIgnoreCase))
                InstallEngine.DeleteTreeBestEffort(old);
        }

        try
        {
            var staleOld = dest + ".old";
            if (File.Exists(staleOld))
                File.Delete(staleOld);
        }
        catch { /* em uso — próximo update */ }

        AppSelfInstall.MarkUserInstalled(folder, dest);
        DesktopShortcut.Ensure(shortcutName, dest);
        // Relança só na bandeja (--background) — update imperceptível, sem janela na frente.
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

    /// <summary>Registry se o exe existir; senão pasta padrão LocalAppData.</summary>
    private static string ResolveDesktopInstallDir(string folder, string exeName)
    {
        var registered = AppSelfInstall.TryReadRegisteredInstallDir(folder);
        if (!string.IsNullOrWhiteSpace(registered)
            && File.Exists(Path.Combine(registered, exeName)))
            return registered;

        var def = AppSelfInstall.UserInstallDir(folder);
        if (File.Exists(Path.Combine(def, exeName)))
            return def;

        return registered ?? def;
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
