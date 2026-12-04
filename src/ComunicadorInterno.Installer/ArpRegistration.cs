using System.Diagnostics;
using System.IO;
using System.Reflection;
using ComunicadorInterno.Shared;
using Microsoft.Win32;

namespace ComunicadorInterno.Installer;

/// <summary>
/// Registra cada componente em Programas e Recursos / Apps instalados (appwiz.cpl),
/// com InstallLocation = pasta real da instalação.
/// </summary>
internal static class ArpRegistration
{
    public const string LegacyUninstallKeyName = "ComunicadorInterno";

    public static string InstallerDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno", "Installer");

    public static string UninstallExePath => Path.Combine(InstallerDir, "Uninstall.exe");

    public enum Component { Client, Admin, AdminSimple }

    /// <summary>
    /// Sincroniza ARP com o que está instalado: cria/atualiza entradas com path correto
    /// e remove entradas órfãs (inclui chave legada única).
    /// </summary>
    public static void Sync()
    {
        EnsureUninstallBinaries();
        RemoveLegacyKey();

        if (InstallEngine.IsClientInstalled())
            RegisterComponent(
                Component.Client,
                "Comunicador Interno — Client",
                InstallEngine.InstallDir,
                Path.Combine(InstallEngine.InstallDir, InstallEngine.ClientExeName),
                "--app client");
        else
            UnregisterComponent(Component.Client);

        if (InstallEngine.IsAdminInstalled())
        {
            var dir = AppSelfInstall.ResolveUserInstallDir("Admin");
            RegisterComponent(
                Component.Admin,
                "Comunicador Interno — Admin",
                dir,
                Path.Combine(dir, InstallEngine.AdminExeName),
                "--app admin");
        }
        else
            UnregisterComponent(Component.Admin);

        if (InstallEngine.IsAdminSimpleInstalled())
        {
            var dir = AppSelfInstall.ResolveUserInstallDir("AdminSimple");
            RegisterComponent(
                Component.AdminSimple,
                "Comunicador Interno — Admin Simples",
                dir,
                Path.Combine(dir, InstallEngine.AdminSimpleExeName),
                "--app admin-simple");
        }
        else
            UnregisterComponent(Component.AdminSimple);

        if (!InstallEngine.AnyProductInstalled())
            return;

        // Confirma ao menos uma entrada legível
        if (!IsAnyRegistered())
            throw new InvalidOperationException(
                "Registro em Programas e Recursos não persistiu. Execute o Install.exe como Administrador.");
    }

    /// <summary>Alias histórico — preferir Sync.</summary>
    public static void Register() => Sync();

    /// <summary>
    /// Se já há componentes instalados, regrava ARP e atualiza Uninstall.exe.
    /// </summary>
    public static bool TryRepairIfNeeded()
    {
        try
        {
            if (!InstallEngine.AnyProductInstalled()) return false;
            Sync();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void Unregister()
    {
        UnregisterComponent(Component.Client);
        UnregisterComponent(Component.Admin);
        UnregisterComponent(Component.AdminSimple);
        RemoveLegacyKey();
    }

    public static void UnregisterComponent(Component component)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            baseKey.DeleteSubKeyTree(UninstallKeyPath(component), throwOnMissingSubKey: false);
        }
        catch { /* ignore */ }
    }

    public static bool IsRegistered() => IsAnyRegistered();

    public static bool IsAnyRegistered() =>
        IsComponentRegistered(Component.Client)
        || IsComponentRegistered(Component.Admin)
        || IsComponentRegistered(Component.AdminSimple)
        || IsLegacyRegistered();

    public static bool IsComponentRegistered(Component component)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(UninstallKeyPath(component));
            if (key is null) return false;
            var name = key.GetValue("DisplayName") as string;
            var uninstall = key.GetValue("UninstallString") as string;
            return !string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(uninstall);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Pasta de instalação gravada no ARP (Programas e Recursos), se houver.</summary>
    public static string? TryReadInstallLocation(Component component)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(UninstallKeyPath(component));
            var path = key?.GetValue("InstallLocation")?.ToString();
            if (string.IsNullOrWhiteSpace(path))
                return null;
            return Path.GetFullPath(path.Trim());
        }
        catch
        {
            return null;
        }
    }

    public static Component? TryComponentFromFolder(string folder) => folder switch
    {
        "Admin" => Component.Admin,
        "AdminSimple" => Component.AdminSimple,
        "Client" => Component.Client,
        _ => null
    };

    /// <summary>Apaga Uninstall.exe depois que o processo sair (evita arquivo em uso).</summary>
    public static void ScheduleSelfRemoval()
    {
        try
        {
            var exe = UninstallExePath;
            var dir = InstallerDir;
            if (!File.Exists(exe)) return;

            var script = Path.Combine(Path.GetTempPath(), $"ci-unreg-{Guid.NewGuid():N}.cmd");
            File.WriteAllText(script,
                $"""
                @echo off
                timeout /t 2 /nobreak >nul
                del /f /q "{exe}" 2>nul
                del /f /q "{Path.Combine(dir, "Install.exe")}" 2>nul
                rmdir /s /q "{dir}" 2>nul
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
        catch { /* ignore */ }
    }

    private static void EnsureUninstallBinaries()
    {
        var self = Environment.ProcessPath
            ?? throw new InvalidOperationException("Não foi possível localizar o instalador atual.");

        Directory.CreateDirectory(InstallerDir);
        File.Copy(self, UninstallExePath, overwrite: true);
#if !INSTALLER_ADMIN_SIMPLE
        // Instalador full: cache Install.exe para quiet update. AdminSimple não sobrescreve.
        try
        {
            File.Copy(self, Path.Combine(InstallerDir, "Install.exe"), overwrite: true);
        }
        catch { /* ignore */ }
#endif
    }

    private static void RegisterComponent(
        Component component,
        string displayName,
        string installLocation,
        string displayIconExe,
        string uninstallAppArg)
    {
        var ver = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
        var version = ver.ToString(3);
        var uninstallQuoted = $"\"{UninstallExePath}\" {uninstallAppArg}";
        var quietQuoted = $"\"{UninstallExePath}\" --quiet --uninstall {uninstallAppArg}";
        var iconSource = File.Exists(displayIconExe) ? displayIconExe : UninstallExePath;
        var iconQuoted = $"\"{iconSource}\",0";

        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(UninstallKeyPath(component), writable: true)
            ?? throw new InvalidOperationException(
                "Não foi possível gravar em Programas e Recursos (precisa de Admin).");

        key.SetValue("DisplayName", displayName, RegistryValueKind.String);
        key.SetValue("DisplayVersion", version, RegistryValueKind.String);
        key.SetValue("Publisher", "Comunicador Interno", RegistryValueKind.String);
        key.SetValue("InstallLocation", installLocation, RegistryValueKind.String);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
        key.SetValue("UninstallString", uninstallQuoted, RegistryValueKind.String);
        key.SetValue("QuietUninstallString", quietQuoted, RegistryValueKind.String);
        key.SetValue("DisplayIcon", iconQuoted, RegistryValueKind.String);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("VersionMajor", ver.Major, RegistryValueKind.DWord);
        key.SetValue("VersionMinor", ver.Minor, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", EstimateSizeKb(installLocation), RegistryValueKind.DWord);
    }

    private static string UninstallKeyPath(Component component) =>
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + KeyName(component);

    private static string KeyName(Component component) => component switch
    {
        Component.Client => "ComunicadorInterno.Client",
        Component.Admin => "ComunicadorInterno.Admin",
        Component.AdminSimple => "ComunicadorInterno.AdminSimple",
        _ => throw new ArgumentOutOfRangeException(nameof(component))
    };

    private static void RemoveLegacyKey()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            baseKey.DeleteSubKeyTree(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + LegacyUninstallKeyName,
                throwOnMissingSubKey: false);
        }
        catch { /* ignore */ }
    }

    private static bool IsLegacyRegistered()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + LegacyUninstallKeyName);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    private static int EstimateSizeKb(string installRoot)
    {
        long bytes = 0;
        try
        {
            if (Directory.Exists(installRoot))
            {
                foreach (var f in Directory.EnumerateFiles(installRoot, "*", SearchOption.AllDirectories))
                {
                    try { bytes += new FileInfo(f).Length; } catch { /* ignore */ }
                }
            }
        }
        catch { /* ignore */ }

        if (bytes <= 0) return 20 * 1024;
        return (int)Math.Min(int.MaxValue, bytes / 1024);
    }
}
