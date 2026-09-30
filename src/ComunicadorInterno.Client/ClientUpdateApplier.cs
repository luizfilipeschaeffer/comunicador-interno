using System.IO;
using System.Text.Json;

namespace ComunicadorInterno.Client;

internal static class ClientUpdateApplier
{
    public static bool TryApplyPending()
    {
        if (!File.Exists(ClientServiceConstants.PendingUpdatePath))
            return false;
        if (!File.Exists(ClientServiceConstants.IncomingExePath))
        {
            TryClearPending();
            return false;
        }

        SessionProcessLauncher.KillAgents(ClientServiceConstants.InstalledExePath);
        Thread.Sleep(400);
        SessionProcessLauncher.KillAgents(ClientServiceConstants.InstalledExePath);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                File.Copy(ClientServiceConstants.IncomingExePath, ClientServiceConstants.InstalledExePath, overwrite: true);
                ClientServiceConstants.EnsureInstallDirAcl();
                TryClearPending();
                try { File.Delete(ClientServiceConstants.IncomingExePath); } catch { /* ignore */ }
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                SessionProcessLauncher.KillAgents(ClientServiceConstants.InstalledExePath);
                Thread.Sleep(400);
            }
        }

        try
        {
            EventLogSafe("Falha ao aplicar update: " + (last?.Message ?? "desconhecido"));
        }
        catch { /* ignore */ }

        return false;
    }

    public static void WritePending(string version)
    {
        ClientServiceConstants.EnsureIncomingDirAcl();
        var json = System.Text.Json.JsonSerializer.Serialize(new { version });
        File.WriteAllText(ClientServiceConstants.PendingUpdatePath, json);
    }

    private static void TryClearPending()
    {
        try { File.Delete(ClientServiceConstants.PendingUpdatePath); } catch { /* ignore */ }
    }

    private static void EventLogSafe(string message)
    {
        try
        {
            System.Diagnostics.EventLog.WriteEntry(
                ClientServiceConstants.ServiceName, message,
                System.Diagnostics.EventLogEntryType.Warning);
        }
        catch { /* ignore */ }
    }
}
