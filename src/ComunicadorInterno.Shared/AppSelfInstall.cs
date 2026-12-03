using System.Diagnostics;
using Microsoft.Win32;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Copia o .exe para pasta estável do usuário e cria atalho na área de trabalho.
/// Se rodando de outro lugar (ex.: share), relauncha a cópia instalada e o caller deve sair.
/// </summary>
public static class AppSelfInstall
{
    public const string InstallPathValue = "InstallPath";

    public static string UserInstallDir(string appFolder) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ComunicadorInterno",
            appFolder);

    public static string RegistryPath(string appFolder) =>
        @"SOFTWARE\ComunicadorInterno\" + appFolder;

    /// <summary>HKCU InstallPath → default LocalAppData.</summary>
    public static string ResolveUserInstallDir(string appFolder)
    {
        if (OperatingSystem.IsWindows())
        {
            var registered = TryReadRegisteredInstallDir(appFolder);
            if (!string.IsNullOrWhiteSpace(registered))
                return registered;
        }

        return UserInstallDir(appFolder);
    }

    /// <summary>ponytail: check Mark/Resolve round-trip; falha se a lógica quebrar.</summary>
    public static void SelfCheck()
    {
        if (!OperatingSystem.IsWindows())
            return;

        const string folder = "_SelfCheck";
        var expected = Path.Combine(Path.GetTempPath(), "ComunicadorInternoSelfCheck", folder);
        var exe = Path.Combine(expected, "dummy.exe");
        try
        {
            MarkUserInstalled(folder, exe);
            var resolved = ResolveUserInstallDir(folder);
            if (!string.Equals(resolved, Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"ResolveUserInstallDir falhou: got '{resolved}', expected '{expected}'.");
        }
        finally
        {
            ClearUserInstalled(folder);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static string? TryReadRegisteredInstallDir(string appFolder)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath(appFolder), writable: false);
            var path = key?.GetValue(InstallPathValue)?.ToString();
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

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void MarkUserInstalled(string appFolder, string exePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath(appFolder))
            ?? throw new InvalidOperationException("Não foi possível gravar InstallPath em HKCU.");
        key.SetValue(InstallPathValue, Path.GetFullPath(exePath));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void ClearUserInstalled(string appFolder)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(RegistryPath(appFolder), throwOnMissingSubKey: false);
        }
        catch { /* ignore */ }
    }

    /// <returns>true = caller deve encerrar (já relaunchou a cópia instalada).</returns>
    public static bool Ensure(
        string installDir,
        string exeFileName,
        string shortcutName,
        string? arguments = null,
        string? appFolder = null)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var source = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            return false;

        Directory.CreateDirectory(installDir);
        var dest = Path.Combine(installDir, exeFileName);
        RemoveStaleDefaultInstall(appFolder, installDir);
        var same = string.Equals(
            Path.GetFullPath(source),
            Path.GetFullPath(dest),
            StringComparison.OrdinalIgnoreCase);

        if (!same)
        {
            try
            {
                File.Copy(source, dest, overwrite: true);
            }
            catch
            {
                // destino em uso ou sem permissão — usa o que já existir
            }

            if (File.Exists(dest))
            {
                TryMark(appFolder, dest);
                DesktopShortcut.Ensure(shortcutName, dest, arguments);
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = dest,
                        Arguments = arguments ?? "",
                        UseShellExecute = true,
                        WorkingDirectory = installDir
                    });
                }
                catch
                {
                    return false;
                }

                return true;
            }

            // não conseguiu instalar — roda daqui e ainda assim cria atalho
            DesktopShortcut.Ensure(shortcutName, source, arguments);
            return false;
        }

        TryMark(appFolder, dest);
        DesktopShortcut.Ensure(shortcutName, dest, arguments);
        return false;
    }

    /// <summary>Se o destino atual não é o LocalAppData padrão, remove a pasta padrão antiga.</summary>
    private static void RemoveStaleDefaultInstall(string? appFolder, string installDir)
    {
        if (string.IsNullOrWhiteSpace(appFolder))
            return;
        try
        {
            var def = Path.GetFullPath(UserInstallDir(appFolder));
            var cur = Path.GetFullPath(installDir);
            if (string.Equals(def, cur, StringComparison.OrdinalIgnoreCase))
                return;
            if (!Directory.Exists(def))
                return;
            Directory.Delete(def, recursive: true);
        }
        catch { /* best-effort */ }
    }

    private static void TryMark(string? appFolder, string exePath)
    {
        if (string.IsNullOrWhiteSpace(appFolder))
            return;
        try { MarkUserInstalled(appFolder, exePath); }
        catch { /* best-effort */ }
    }
}
