using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ComunicadorInterno.Shared;
using Microsoft.Win32;

namespace ComunicadorInterno.Installer;

internal static class InstallEngine
{
    public const string ServiceName = "ComunicadorInternoClient";
    public const string ClientExeName = "ComunicadorInterno.Client.exe";
    public const string AdminExeName = "ComunicadorInterno.Admin.exe";
    public const string AdminSimpleExeName = "ComunicadorInterno.AdminSimple.exe";

    public static readonly string[] Sectors = ["Suporte", "Desenvolvimento"];

    public static string DefaultClientInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno", "Client");

    /// <summary>
    /// Pasta real do Client: registry só se o exe existir lá; senão ProgramData se existir;
    /// senão registry/default (install novo).
    /// </summary>
    public static string InstallDir
    {
        get
        {
            var reg = TryReadClientInstallDirFromRegistry();
            if (!string.IsNullOrWhiteSpace(reg)
                && File.Exists(Path.Combine(reg, ClientExeName)))
                return reg;

            var def = DefaultClientInstallDir;
            if (File.Exists(Path.Combine(def, ClientExeName)))
                return def;

            return reg ?? def;
        }
    }

    public static string InstalledClientExePath => Path.Combine(InstallDir, ClientExeName);

    public static string? TryReadClientInstallDirFromRegistry()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ComunicadorInterno\Client");
            var path = key?.GetValue("InstallPath")?.ToString();
            if (string.IsNullOrWhiteSpace(path))
                return null;
            var dir = Path.GetDirectoryName(path.Trim());
            return string.IsNullOrWhiteSpace(dir) ? null : Path.GetFullPath(dir);
        }
        catch
        {
            return null;
        }
    }

    public static string PayloadWorkDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ComunicadorInterno", "Installer", "payload");

    public static bool HasEmbeddedClient => HasResource("payload.client.exe");
    public static bool HasEmbeddedAdmin => HasResource("payload.admin.exe");
    public static bool HasEmbeddedAdminSimple => HasResource("payload.admin-simple.exe");

    private static bool HasResource(string name)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream(name);
        return s is not null && s.Length > 0;
    }

    /// <summary>Extrai payload embutido (ou copia do share/ao lado) para pasta local de trabalho.</summary>
    public static string EnsureExtracted(string logicalName, string fileName)
    {
        Directory.CreateDirectory(PayloadWorkDir);
        var dest = Path.Combine(PayloadWorkDir, fileName);

        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(logicalName);
        if (stream is not null && stream.Length > 0)
        {
            using var fs = File.Create(dest);
            stream.CopyTo(fs);
            return dest;
        }

        // Fallback: ao lado do Install.exe / pastas Client|Admin / share
        var baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        string[] candidates =
        [
            Path.Combine(baseDir, fileName),
            Path.Combine(baseDir, "Client", fileName),
            Path.Combine(baseDir, "Admin", fileName),
            Path.Combine(baseDir, "AdminSimple", fileName),
            Path.Combine(@"\\192.168.60.160\Instalacao\ComunicadorInterno", "Client", fileName),
            Path.Combine(@"\\192.168.60.160\Instalacao\ComunicadorInterno", "Admin", fileName),
            Path.Combine(@"\\192.168.60.160\Instalacao\ComunicadorInterno", "AdminSimple", fileName),
        ];

        var found = candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException(
                $"Payload não encontrado: {fileName}. Republique o Install.exe com publish.ps1 -Apps Installer.");

        File.Copy(found, dest, overwrite: true);
        return dest;
    }

    public static string ExtractClient() => EnsureExtracted("payload.client.exe", ClientExeName);
    public static string ExtractAdmin() => EnsureExtracted("payload.admin.exe", AdminExeName);
    public static string ExtractAdminSimple() => EnsureExtracted("payload.admin-simple.exe", AdminSimpleExeName);

    public static bool IsClientInstalled()
    {
        if (File.Exists(InstalledClientExePath)) return true;
        if (Directory.Exists(InstallDir)) return true;
        try
        {
            using var svc = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + ServiceName);
            if (svc is not null) return true;
        }
        catch { /* ignore */ }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ComunicadorInterno\Client");
            if (!string.IsNullOrWhiteSpace(key?.GetValue("InstallPath")?.ToString()))
                return true;
        }
        catch { /* ignore */ }

        return false;
    }

    public static bool IsAdminInstalled() =>
        File.Exists(Path.Combine(AppSelfInstall.ResolveUserInstallDir("Admin"), AdminExeName));

    public static bool IsAdminSimpleInstalled() =>
        File.Exists(Path.Combine(AppSelfInstall.ResolveUserInstallDir("AdminSimple"), AdminSimpleExeName));

    public static bool AnyProductInstalled() =>
        IsClientInstalled() || IsAdminInstalled() || IsAdminSimpleInstalled();

    /// <summary>Adiciona a pasta do Client ao PATH da máquina (CLI global).</summary>
    public static void EnsureClientOnMachinePath(string? installDir = null)
    {
        const string envKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
        using var key = Registry.LocalMachine.OpenSubKey(envKey, writable: true)
            ?? throw new InvalidOperationException("Não foi possível gravar o PATH da máquina (Admin).");

        var kind = RegistryValueKind.ExpandString;
        try { kind = key.GetValueKind("Path"); } catch { /* Path pode não existir */ }

        var current = key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString()
                      ?? "";
        var parts = current.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        var dir = string.IsNullOrWhiteSpace(installDir)
            ? InstallDir
            : Path.GetFullPath(installDir.Trim());
        if (parts.Any(p => string.Equals(p, dir, StringComparison.OrdinalIgnoreCase)))
            return;

        parts.Add(dir);
        key.SetValue("Path", string.Join(";", parts),
            kind == RegistryValueKind.String ? RegistryValueKind.String : RegistryValueKind.ExpandString);

        try
        {
            _ = SendMessageTimeout(
                new IntPtr(0xffff),
                0x001A,
                IntPtr.Zero,
                "Environment",
                0x0002,
                5000,
                out _);
        }
        catch { /* novos terminais pegam no próximo logon */ }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint Msg, IntPtr wParam, string lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    public sealed record CapturedIdentity(string FullName, string SectorName, bool IsManager, DateTime Written);

    public static CapturedIdentity? TryCaptureIdentity()
    {
        CapturedIdentity? best = null;

        void Consider(string path)
        {
            var id = ReadIdentityFile(path);
            if (id is null) return;
            if (best is null || id.Written >= best.Written)
                best = id;
        }

        Consider(Path.Combine(InstallDir, "identity.seed.json"));
        Consider(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ComunicadorInterno", "Client", "identity.json"));

        try
        {
            var usersRoot = Path.GetDirectoryName(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/'));
            if (!string.IsNullOrWhiteSpace(usersRoot) && Directory.Exists(usersRoot))
            {
                foreach (var profile in Directory.EnumerateDirectories(usersRoot))
                {
                    var leaf = Path.GetFileName(profile);
                    if (leaf is "Public" or "Default" or "Default User" or "All Users")
                        continue;
                    Consider(Path.Combine(profile, "AppData", "Roaming",
                        "ComunicadorInterno", "Client", "identity.json"));
                }
            }
        }
        catch { /* ignore */ }

        return best;
    }

    private static CapturedIdentity? ReadIdentityFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var n = root.TryGetProperty("FullName", out var fn) ? fn.GetString() : null;
            var s = root.TryGetProperty("SectorName", out var sn) ? sn.GetString() : null;
            if (string.IsNullOrWhiteSpace(n) || string.IsNullOrWhiteSpace(s)) return null;
            if (s is not ("Suporte" or "Desenvolvimento")) return null;
            var mgr = root.TryGetProperty("IsManager", out var m) && m.ValueKind is JsonValueKind.True;
            return new CapturedIdentity(n.Trim(), s.Trim(), mgr, File.GetLastWriteTimeUtc(path));
        }
        catch
        {
            return null;
        }
    }

    public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

    public static async Task<ProcessResult> RunClientInstallAsync(
        string clientExe, string token, string name, string sector, bool isManager,
        string? installDir = null,
        Action<string>? onLine = null,
        CancellationToken ct = default)
    {
        var gestorArg = isManager ? "true" : "false";
        var args =
            $"--install --quiet --key \"{token.Trim()}\" --name \"{name.Trim()}\" --sector \"{sector}\" --gestor {gestorArg}";
        if (!string.IsNullOrWhiteSpace(installDir))
            args += $" --install-dir \"{installDir.Trim().TrimEnd('\\', '/')}\"";

        return await RunProcessAsync(clientExe, args, onLine, ct);
    }

    public static string InstallAdminFromPayload(string? destDir = null) =>
        InstallDesktopApp(ExtractAdmin, "Admin", AdminExeName, "Comunicador Interno — Admin", destDir);

    public static string InstallAdminSimpleFromPayload(string? destDir = null) =>
        InstallDesktopApp(ExtractAdminSimple, "AdminSimple", AdminSimpleExeName,
            "Comunicador Interno — Admin Simples", destDir);

    private static string InstallDesktopApp(
        Func<string> extract, string folder, string exeName, string shortcutName, string? destDir)
    {
        var extracted = extract();
        var targetDir = string.IsNullOrWhiteSpace(destDir)
            ? AppSelfInstall.ResolveUserInstallDir(folder)
            : Path.GetFullPath(destDir.Trim());

        // Fecha app e remove TODAS as pastas antigas (registry + default + ARP),
        // esvazia o destino e deixa só o exe novo.
        var processName = Path.GetFileNameWithoutExtension(exeName);
        KillByProcessName(processName);
        Thread.Sleep(400);

        PrepareCleanDesktopInstallDir(folder, targetDir);

        var dest = Path.Combine(targetDir, exeName);
        File.Copy(extracted, dest, overwrite: true);
        DesktopShortcut.Ensure(shortcutName, dest);
        AppSelfInstall.MarkUserInstalled(folder, dest);
        return dest;
    }

    /// <summary>
    /// Apaga pastas antigas ≠ destino e esvazia o destino — deixa só a pasta pronta para o exe novo.
    /// </summary>
    internal static void PrepareCleanDesktopInstallDir(string folder, string targetDir)
    {
        targetDir = Path.GetFullPath(targetDir.Trim());
        foreach (var old in CollectDesktopInstallDirs(folder))
        {
            if (!string.Equals(old, targetDir, StringComparison.OrdinalIgnoreCase))
                DeleteTreeBestEffort(old);
        }

        DeleteTreeBestEffort(targetDir);
        Directory.CreateDirectory(targetDir);
    }

    /// <summary>Locais conhecidos da instalação anterior (HKCU + default LocalAppData + ARP).</summary>
    internal static IEnumerable<string> CollectDesktopInstallDirs(string folder)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try { set.Add(Path.GetFullPath(dir.Trim())); }
            catch { /* ignore */ }
        }

        Add(AppSelfInstall.TryReadRegisteredInstallDir(folder));
        Add(AppSelfInstall.UserInstallDir(folder));
        var component = ArpRegistration.TryComponentFromFolder(folder);
        if (component is { } c)
            Add(ArpRegistration.TryReadInstallLocation(c));
        return set;
    }

    /// <summary>ponytail: assert limpeza A→B; falha se pastas antigas/lixo no destino sobrarem.</summary>
    public static void SelfCheckDesktopInstallCleanup()
    {
        var root = Path.Combine(Path.GetTempPath(), "ci-desk-clean-" + Guid.NewGuid().ToString("N"));
        var dirA = Path.Combine(root, "A");
        var dirB = Path.Combine(root, "B");
        const string folder = "_DeskCleanCheck";
        try
        {
            Directory.CreateDirectory(dirA);
            File.WriteAllText(Path.Combine(dirA, "junk.dll"), "old");
            File.WriteAllText(Path.Combine(dirA, "app.exe"), "old");
            Directory.CreateDirectory(dirB);
            File.WriteAllText(Path.Combine(dirB, "leftover.dll"), "trash");
            File.WriteAllText(Path.Combine(dirB, "app.exe.old"), "trash");

            AppSelfInstall.MarkUserInstalled(folder, Path.Combine(dirA, "app.exe"));
            PrepareCleanDesktopInstallDir(folder, dirB);
            File.WriteAllText(Path.Combine(dirB, "app.exe"), "new");

            if (Directory.Exists(dirA))
                throw new InvalidOperationException("SelfCheck: pasta antiga A deveria ter sido apagada.");
            if (!Directory.Exists(dirB))
                throw new InvalidOperationException("SelfCheck: destino B deveria existir.");
            var files = Directory.GetFiles(dirB);
            if (files.Length != 1
                || !string.Equals(Path.GetFileName(files[0]), "app.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "SelfCheck: destino B deveria conter só app.exe; got: "
                    + string.Join(", ", files.Select(Path.GetFileName)));
        }
        finally
        {
            AppSelfInstall.ClearUserInstalled(folder);
            DeleteTreeBestEffort(root);
            DeleteTreeBestEffort(AppSelfInstall.UserInstallDir(folder));
        }
    }

    public static void LaunchExe(string exePath)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? ""
        });
    }

    public static void LaunchAdmin(string exePath) => LaunchExe(exePath);

    public static async Task<ProcessResult> RunClientUninstallAsync(
        Action<string>? onLine = null, CancellationToken ct = default)
    {
        var exe = File.Exists(InstalledClientExePath)
            ? InstalledClientExePath
            : ExtractClient();
        return await RunProcessAsync(exe, "--uninstall --quiet --force", onLine, ct);
    }

    public static void UninstallAdmin() =>
        UninstallDesktopApp("Admin", "ComunicadorInterno.Admin", "Comunicador Interno — Admin",
            "ComunicadorInternoAdmin");

    public static void UninstallAdminSimple() =>
        UninstallDesktopApp("AdminSimple", "ComunicadorInterno.AdminSimple",
            "Comunicador Interno — Admin Simples", "ComunicadorInternoAdminSimple");

    private static void UninstallDesktopApp(
        string folder, string processName, string shortcutName, string autostartTaskName)
    {
        KillByProcessName(processName);
        DesktopShortcut.Remove(shortcutName);
        try
        {
            AutostartHelper.SetEnabled(autostartTaskName, processName + ".exe", enabled: false);
        }
        catch { /* best-effort */ }

        foreach (var dir in CollectDesktopInstallDirs(folder))
            DeleteTreeBestEffort(dir);

        DeleteTreeBestEffort(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ComunicadorInterno", folder));
        DeleteTreeBestEffort(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ComunicadorInterno", folder));
        AppSelfInstall.ClearUserInstalled(folder);
    }

    public static bool IsProcessRunning(string processName) =>
        Process.GetProcessesByName(processName).Any(p => p.Id != Environment.ProcessId);

    public static void KillByProcessName(string processName)
    {
        foreach (var p in Process.GetProcessesByName(processName))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
            }
            catch { /* ignore */ }
        }
    }

    public static void DeleteTreeBestEffort(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Delete(file);
                    }
                    catch { /* ignore */ }
                }
                Directory.Delete(path, recursive: true);
            }
            catch { /* ignore */ }
        }
    }

    public static bool IsUninstallMode(string[] args)
    {
        if (args.Any(a =>
                string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase)))
            return true;

        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
        return string.Equals(name, "Uninstall", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Autoriza instalação de Admin / Admin Simples. Fórmula interna — não expor na UI.</summary>
    public static bool ValidateAdminToken(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (!int.TryParse(key.Trim(), out var value)) return false;
        var now = DateTime.Now;
        return value == now.Day * now.Month * now.Year * 55;
    }

    private static async Task<ProcessResult> RunProcessAsync(
        string exe, string args, Action<string>? onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Não foi possível iniciar: " + exe);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        async Task Pump(StreamReader reader, StringBuilder sink)
        {
            while (true)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                sink.AppendLine(line);
                if (!string.IsNullOrWhiteSpace(line))
                    onLine?.Invoke(line);
            }
        }

        var outTask = Pump(proc.StandardOutput, stdout);
        var errTask = Pump(proc.StandardError, stderr);
        await proc.WaitForExitAsync(ct);
        await Task.WhenAll(outTask, errTask);
        return new ProcessResult(proc.ExitCode, stdout.ToString(), stderr.ToString());
    }

    /// <summary>
    /// Single-file WPF em share UNC costuma falhar — copia para LocalAppData e relauncha.
    /// </summary>
    public static bool TryRelaunchFromLocalIfNeeded(out string? error)
    {
        error = null;
        try
        {
            var self = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(self) || !File.Exists(self))
                return false;

            var full = Path.GetFullPath(self);
            var isUnc = full.StartsWith(@"\\", StringComparison.Ordinal);
            if (!isUnc)
                return false;

            var localDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ComunicadorInterno", "Installer");
            Directory.CreateDirectory(localDir);
            // Preserva o nome (Install.exe vs InstallAdminSimple.exe) após relaunch de UNC.
            var localExe = Path.Combine(localDir, Path.GetFileName(self));

            File.Copy(self, localExe, overwrite: true);

            var started = Process.Start(new ProcessStartInfo
            {
                FileName = localExe,
                Arguments = "--local",
                UseShellExecute = true,
                WorkingDirectory = localDir,
                Verb = "runas"
            });
            if (started is null)
            {
                error = "Process.Start retornou null (UAC cancelado?).";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>UNC + --quiet --update: copia local e relauncha sem UI / sem UAC se possível.</summary>
    public static bool TryRelaunchQuietUpdateFromLocalIfNeeded(string[] args, out string? error)
    {
        error = null;
        try
        {
            var self = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(self) || !File.Exists(self))
                return false;

            var full = Path.GetFullPath(self);
            if (!full.StartsWith(@"\\", StringComparison.Ordinal))
                return false;

            // Preferência: ProgramData (SYSTEM/Admin). Se ACL/copy falhar, caller segue no UNC.
            var programDataDir = ArpRegistration.InstallerDir;
            try { SilentInstallUpdate.EnsureInstallerDirAcl(); }
            catch { Directory.CreateDirectory(programDataDir); }

            var localExe = Path.Combine(programDataDir, "Install.exe");
            try
            {
                File.Copy(self, localExe, overwrite: true);
            }
            catch
            {
                // Cache local não gravável — QuietUpdateRunner pode rodar direto do UNC.
                error = "Não foi possível atualizar Install.exe em ProgramData.";
                return false;
            }

            var forwarded = string.Join(" ",
                args.Where(a => !string.Equals(a, "--local", StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
            if (!forwarded.Contains("--local", StringComparison.OrdinalIgnoreCase))
                forwarded = (forwarded + " --local").Trim();

            Process.Start(new ProcessStartInfo
            {
                FileName = localExe,
                Arguments = forwarded,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = programDataDir
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
