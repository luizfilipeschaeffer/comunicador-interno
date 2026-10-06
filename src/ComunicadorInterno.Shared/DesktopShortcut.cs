using System.Reflection;

namespace ComunicadorInterno.Shared;

/// <summary>Cria/atualiza atalho .lnk na área de trabalho do usuário.</summary>
public static class DesktopShortcut
{
    public static void Ensure(string shortcutName, string targetExe, string? arguments = null)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(targetExe) || !File.Exists(targetExe))
            return;

        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrWhiteSpace(desktop))
                return;

            var lnkPath = Path.Combine(desktop, shortcutName.Trim() + ".lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;

            var shell = Activator.CreateInstance(shellType);
            if (shell is null) return;

            var shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                [lnkPath]);
            if (shortcut is null) return;

            var t = shortcut.GetType();
            Set(t, shortcut, "TargetPath", targetExe);
            Set(t, shortcut, "WorkingDirectory", Path.GetDirectoryName(targetExe) ?? "");
            Set(t, shortcut, "Arguments", arguments ?? "");
            Set(t, shortcut, "Description", shortcutName);
            Set(t, shortcut, "IconLocation", targetExe + ",0");
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        }
        catch
        {
            // atalho best-effort
        }
    }

    public static void Remove(string shortcutName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(shortcutName))
            return;

        var fileName = shortcutName.Trim() + ".lnk";
        TryDeleteFile(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), fileName));
        TryDeleteFile(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), fileName));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // best-effort
        }
    }

    private static void Set(Type t, object target, string name, object value) =>
        t.InvokeMember(name, BindingFlags.SetProperty, null, target, [value]);
}
