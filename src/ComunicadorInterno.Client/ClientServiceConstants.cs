using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace ComunicadorInterno.Client;

internal static class ClientServiceConstants
{
    public const string ServiceName = "ComunicadorInternoClient";
    public const string ServiceDisplayName = "Comunicador Interno Cliente";
    public const string ServiceDescription = "Agente de recebimento do Comunicador Interno";
    public const string LegacyTaskName = "ComunicadorInternoClient";
    public const string StopEventName = @"Global\ComunicadorInterno.Client.Stop";
    public const string RegistryPath = @"SOFTWARE\ComunicadorInterno\Client";
    public const string InstallPathValue = "InstallPath";

    public static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno", "Client");

    public static string InstalledExePath =>
        Path.Combine(InstallDir, "ComunicadorInterno.Client.exe");

    public static string SeedIdentityPath =>
        Path.Combine(InstallDir, "identity.seed.json");

    public static string IncomingDir =>
        Path.Combine(InstallDir, "incoming");

    public static string IncomingExePath =>
        Path.Combine(IncomingDir, "ComunicadorInterno.Client.exe");

    public static string PendingUpdatePath =>
        Path.Combine(IncomingDir, "pending.json");

    /// <summary>Segredo do dia: dia × mês × ano (data local).</summary>
    public static int TodaySecret
    {
        get
        {
            var now = DateTime.Now;
            return now.Day * now.Month * now.Year;
        }
    }

    public static bool ValidateKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;
        var trimmed = key.Trim();
        if (!int.TryParse(trimmed, out var value))
            return false;
        return value == TodaySecret;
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
    }
}
