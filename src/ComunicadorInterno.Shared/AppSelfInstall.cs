using System.Diagnostics;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Copia o .exe para pasta estável do usuário e cria atalho na área de trabalho.
/// Se rodando de outro lugar (ex.: share), relauncha a cópia instalada e o caller deve sair.
/// </summary>
public static class AppSelfInstall
{
    public static string UserInstallDir(string appFolder) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ComunicadorInterno",
            appFolder);

    /// <returns>true = caller deve encerrar (já relaunchou a cópia instalada).</returns>
    public static bool Ensure(
        string installDir,
        string exeFileName,
        string shortcutName,
        string? arguments = null)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var source = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            return false;

        Directory.CreateDirectory(installDir);
        var dest = Path.Combine(installDir, exeFileName);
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

        DesktopShortcut.Ensure(shortcutName, dest, arguments);
        return false;
    }
}
