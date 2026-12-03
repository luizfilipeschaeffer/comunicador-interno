using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace ComunicadorInterno.Client;

internal static class ClientServiceConstants
{
    public const string ServiceName = "ComunicadorInternoClient";
    public const string ServiceDisplayName = "Comunicador Interno Cliente";
    public const string ServiceDescription = "Agente de recebimento do Comunicador Interno";
    /// <summary>Controle custom (128–255) — único jeito de parar via CLI; services.msc fica sem STOP.</summary>
    public const int CliStopControlCode = 200;
    /// <summary>
    /// SYSTEM: controle total (inclui STOP).
    /// Administrators: query/start/custom/delete — sem SERVICE_STOP (WP) → services.msc = Acesso negado.
    /// Interactive: só consulta.
    /// </summary>
    public const string ServiceSddl =
        "D:(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;SY)(A;;CCLCSWRPLORCCRSD;;;BA)(A;;LCRPLORC;;;IU)";
    public const string LegacyTaskName = "ComunicadorInternoClient";
    public const string StopEventName = @"Global\ComunicadorInterno.Client.Stop";
    public const string RegistryPath = @"SOFTWARE\ComunicadorInterno\Client";
    public const string InstallPathValue = "InstallPath";

    private static string? _installDirOverride;

    public static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno", "Client");

    /// <summary>Override de processo (ex.: --install-dir) → registry → default ProgramData.</summary>
    public static string InstallDir =>
        _installDirOverride
        ?? TryReadRegisteredInstallDir()
        ?? DefaultInstallDir;

    public static string InstalledExePath =>
        Path.Combine(InstallDir, "ComunicadorInterno.Client.exe");

    public static void SetInstallDirOverride(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            _installDirOverride = null;
            return;
        }

        _installDirOverride = Path.GetFullPath(dir.Trim());
    }

    /// <summary>Diretório do exe gravado em HKLM, ou null se ainda não instalado.</summary>
    public static string? TryReadRegisteredInstallDir()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: false);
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

    public static string SeedIdentityPath =>
        Path.Combine(InstallDir, "identity.seed.json");

    public static string IncomingDir =>
        Path.Combine(InstallDir, "incoming");

    public static string IncomingExePath =>
        Path.Combine(IncomingDir, "ComunicadorInterno.Client.exe");

    public static string PendingUpdatePath =>
        Path.Combine(IncomingDir, "pending.json");

    /// <summary>Arquivo one-shot armado pela CLI com --key/--token antes do controle custom de stop.</summary>
    public static string CliStopAuthPath =>
        Path.Combine(InstallDir, "cli-stop.auth");

    /// <summary>Segredo do dia (install/start/status/repair): dia × mês × ano.</summary>
    public static int TodaySecret
    {
        get
        {
            var now = DateTime.Now;
            return now.Day * now.Month * now.Year;
        }
    }

    /// <summary>Token de stop/uninstall: dia × mês × ano × 22.</summary>
    public static int TodayServiceControlSecret => TodaySecret * 22;

    public static bool ValidateKey(string? key) => MatchesSecret(key, TodaySecret);

    public static bool ValidateServiceControlKey(string? key) =>
        MatchesSecret(key, TodayServiceControlSecret);

    private static bool MatchesSecret(string? key, int expected)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;
        if (!int.TryParse(key.Trim(), out var value))
            return false;
        return value == expected;
    }

    /// <summary>Arma o stop autorizado (só a CLI chama depois de validar o token de controle).</summary>
    public static void ArmCliStop()
    {
        EnsureInstallDirAcl();
        var payload = $"{TodayServiceControlSecret}|{DateTime.UtcNow.Ticks}|{Guid.NewGuid():N}";
        File.WriteAllText(CliStopAuthPath, payload);
    }

    /// <summary>Consome o auth one-shot. false = ignore o controle de stop.</summary>
    public static bool ConsumeCliStopAuth()
    {
        try
        {
            if (!File.Exists(CliStopAuthPath))
                return false;
            var text = File.ReadAllText(CliStopAuthPath).Trim();
            try { File.Delete(CliStopAuthPath); } catch { /* best-effort */ }

            var parts = text.Split('|');
            if (parts.Length < 1
                || !int.TryParse(parts[0], out var secret)
                || secret != TodayServiceControlSecret)
                return false;
            if (parts.Length >= 2 && long.TryParse(parts[1], out var ticks))
            {
                var age = DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc);
                if (age < TimeSpan.Zero || age > TimeSpan.FromMinutes(2))
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void EnsureInstallDirAcl()
    {
        Directory.CreateDirectory(InstallDir);
        try
        {
            var dirInfo = new DirectoryInfo(InstallDir);
            var security = dirInfo.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            // Usuários da sessão precisam LER/EXECUTAR o agente (CreateProcessAsUser) e o seed
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

            security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(users,
                FileSystemRights.ReadAndExecute | FileSystemRights.Read | FileSystemRights.ListDirectory,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));

            dirInfo.SetAccessControl(security);

            // Garante ACL também no .exe se já existir
            if (File.Exists(InstalledExePath))
            {
                var fileInfo = new FileInfo(InstalledExePath);
                var fileSecurity = fileInfo.GetAccessControl();
                fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                fileSecurity.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl,
                    AccessControlType.Allow));
                fileSecurity.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
                    AccessControlType.Allow));
                fileSecurity.AddAccessRule(new FileSystemAccessRule(users,
                    FileSystemRights.ReadAndExecute | FileSystemRights.Read,
                    AccessControlType.Allow));
                fileInfo.SetAccessControl(fileSecurity);
            }
        }
        catch
        {
            // ACL best-effort
        }

        EnsureIncomingDirAcl();
    }

    /// <summary>Pasta onde o agente (Users) deixa o .exe baixado para o serviço aplicar.</summary>
    public static void EnsureIncomingDirAcl()
    {
        Directory.CreateDirectory(IncomingDir);
        try
        {
            var dirInfo = new DirectoryInfo(IncomingDir);
            var security = dirInfo.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

            security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));

            dirInfo.SetAccessControl(security);
        }
        catch
        {
            // ACL best-effort
        }
    }

    public static void MarkInstalled()
    {
        using var keyHk = Registry.LocalMachine.CreateSubKey(RegistryPath)
            ?? throw new InvalidOperationException("Não foi possível gravar em HKLM (precisa ser Administrador).");
        keyHk.SetValue(InstallPathValue, InstalledExePath);
    }

    public static void ClearRegistry()
    {
        try { Registry.LocalMachine.DeleteSubKeyTree(RegistryPath, throwOnMissingSubKey: false); }
        catch { /* ignore */ }
        try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\ComunicadorInterno", throwOnMissingSubKey: false); }
        catch { /* ignore */ }
    }

    /// <summary>Raiz ProgramData do produto (pai de Client).</summary>
    public static string ProgramDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno");

    private const string MachineEnvironmentKey =
        @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    public static bool IsMachinePathConfigured()
    {
        if (!TryReadMachinePath(out var current, out _))
            return false;
        var dir = InstallDir;
        return SplitPath(current).Any(p => string.Equals(p, dir, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsMarkedInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: false);
            var path = key?.GetValue(InstallPathValue)?.ToString();
            return !string.IsNullOrWhiteSpace(path);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Coloca InstallDir no PATH da máquina para CLI de qualquer pasta.</summary>
    public static void EnsureMachinePath()
    {
        if (!TryReadMachinePath(out var current, out var kind))
            return;

        var dir = InstallDir;
        var parts = SplitPath(current);
        if (parts.Any(p => string.Equals(p, dir, StringComparison.OrdinalIgnoreCase)))
            return;

        parts.Add(dir);
        WriteMachinePath(string.Join(";", parts), kind);
        BroadcastEnvironmentChange();
    }

    /// <summary>Remove InstallDir do PATH da máquina (uninstall).</summary>
    public static void RemoveMachinePath()
    {
        if (!TryReadMachinePath(out var current, out var kind))
            return;

        var dir = InstallDir;
        var parts = SplitPath(current)
            .Where(p => !string.Equals(p, dir, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (parts.Count == SplitPath(current).Count)
            return;

        WriteMachinePath(string.Join(";", parts), kind);
        BroadcastEnvironmentChange();
    }

    private static List<string> SplitPath(string path) =>
        path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

    private static bool TryReadMachinePath(out string value, out RegistryValueKind kind)
    {
        value = "";
        kind = RegistryValueKind.ExpandString;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(MachineEnvironmentKey, writable: false);
            if (key is null) return false;
            kind = key.GetValueKind("Path");
            value = key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString()
                    ?? "";
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteMachinePath(string value, RegistryValueKind kind)
    {
        using var key = Registry.LocalMachine.OpenSubKey(MachineEnvironmentKey, writable: true)
            ?? throw new InvalidOperationException("Não foi possível gravar o PATH da máquina (Admin).");
        // Preserva REG_EXPAND_SZ quando já era expandível
        key.SetValue("Path", value, kind == RegistryValueKind.String ? RegistryValueKind.String : RegistryValueKind.ExpandString);
    }

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            _ = SendMessageTimeout(
                new IntPtr(0xffff), // HWND_BROADCAST
                0x001A,             // WM_SETTINGCHANGE
                IntPtr.Zero,
                "Environment",
                0x0002,             // SMTO_ABORTIFHUNG
                5000,
                out _);
        }
        catch
        {
            // novos processos/consoles pegam no próximo logon se o broadcast falhar
        }
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint Msg, IntPtr wParam, string lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
}
