using System.Diagnostics;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace ComunicadorInterno.Installer;

/// <summary>Registra o produto em Programas e Recursos / Apps instalados (appwiz.cpl).</summary>
internal static class ArpRegistration
{
    public const string UninstallKeyName = "ComunicadorInterno";
    private const string UninstallKeyPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + UninstallKeyName;

    public static string InstallerDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno", "Installer");

    public static string UninstallExePath => Path.Combine(InstallerDir, "Uninstall.exe");

    public static void Register()
    {
        var self = Environment.ProcessPath
            ?? throw new InvalidOperationException("Não foi possível localizar o instalador atual.");

        Directory.CreateDirectory(InstallerDir);
        File.Copy(self, UninstallExePath, overwrite: true);
        // Mesmo binário como Install.exe — updates silenciosos (--quiet --update)
        try
        {
            File.Copy(self, Path.Combine(InstallerDir, "Install.exe"), overwrite: true);
        }
        catch { /* ignore */ }

        var ver = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
        var version = ver.ToString(3);
        var installRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno");
        var uninstallQuoted = $"\"{UninstallExePath}\"";

        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(UninstallKeyPath, writable: true)
            ?? throw new InvalidOperationException(
                "Não foi possível gravar em Programas e Recursos (precisa de Admin).");

        key.SetValue("DisplayName", "Comunicador Interno", RegistryValueKind.String);
        key.SetValue("DisplayVersion", version, RegistryValueKind.String);
        key.SetValue("Publisher", "Comunicador Interno", RegistryValueKind.String);
        key.SetValue("InstallLocation", installRoot, RegistryValueKind.String);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
        key.SetValue("UninstallString", uninstallQuoted, RegistryValueKind.String);
        key.SetValue("QuietUninstallString", uninstallQuoted, RegistryValueKind.String);
        // Ícone: caminho,índice — aspas só no path (formato que o Windows espera)
        key.SetValue("DisplayIcon", uninstallQuoted + ",0", RegistryValueKind.String);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("VersionMajor", ver.Major, RegistryValueKind.DWord);
        key.SetValue("VersionMinor", ver.Minor, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", EstimateSizeKb(installRoot), RegistryValueKind.DWord);

        // Confirma que a chave ficou legível (falha cedo se virtualização/ACL bloquear)
        if (!IsRegistered())
            throw new InvalidOperationException(
                "Registro em Programas e Recursos não persistiu. Execute o Install.exe como Administrador.");
    }

    /// <summary>
    /// Se já há componentes instalados, regrava ARP e atualiza Uninstall.exe (reparo / upgrade do desinstalador).
    /// </summary>
    public static bool TryRepairIfNeeded()
    {
        try
        {
            if (!InstallEngine.AnyProductInstalled()) return false;
            Register();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void Unregister()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            baseKey.DeleteSubKeyTree(UninstallKeyPath, throwOnMissingSubKey: false);
        }
        catch { /* ignore */ }
    }

    public static bool IsRegistered()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(UninstallKeyPath);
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

    private static int EstimateSizeKb(string installRoot)
    {
        long bytes = 0;
        try
        {
            if (File.Exists(UninstallExePath))
                bytes += new FileInfo(UninstallExePath).Length;
            if (Directory.Exists(installRoot))
            {
                foreach (var f in Directory.EnumerateFiles(installRoot, "*", SearchOption.AllDirectories))
                {
                    try { bytes += new FileInfo(f).Length; } catch { /* ignore */ }
                }
            }
        }
        catch { /* ignore */ }

        if (bytes <= 0) return 70 * 1024;
        return (int)Math.Min(int.MaxValue, bytes / 1024);
    }
}
