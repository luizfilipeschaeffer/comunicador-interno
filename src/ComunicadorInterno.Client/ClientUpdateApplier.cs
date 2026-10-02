using System.IO;
using System.Text.Json;

namespace ComunicadorInterno.Client;

internal static class ClientUpdateApplier
{
    /// <summary>Poucas tentativas: se não aplicar, abandona e o agente segue online.</summary>
    public const int MaxConsecutiveApplyFailures = 2;

    public static bool ShouldAbandon(int consecutiveFailures) =>
        consecutiveFailures >= MaxConsecutiveApplyFailures;

    /// <summary>
    /// Aplica pending via rename+copy SEM matar o agente antes.
    /// Se falhar, o agente continua rodando (caller abandona o pending).
    /// </summary>
    public static bool TryApplyPending()
    {
        if (!File.Exists(ClientServiceConstants.PendingUpdatePath))
            return false;
        if (!File.Exists(ClientServiceConstants.IncomingExePath))
        {
            TryClearPending();
            return false;
        }

        try
        {
            // Rename funciona com o .exe em uso; não precisa matar o agente para tentar.
            ReplaceInstalledExe(ClientServiceConstants.IncomingExePath);
            ClientServiceConstants.EnsureInstallDirAcl();
            TryClearPending();
            try { File.Delete(ClientServiceConstants.IncomingExePath); } catch { /* ignore */ }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EventLogSafe("Falha ao aplicar update (agente permanece online): " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Troca o .exe instalado mesmo com processos rodando a partir dele.
    /// No Windows, rename de .exe em uso funciona; File.Copy overwrite no arquivo
    /// travado falha.
    /// </summary>
    public static void ReplaceInstalledExe(string sourceExe)
    {
        var installed = ClientServiceConstants.InstalledExePath;
        var backup = installed + ".old";

        try { if (File.Exists(backup)) File.Delete(backup); }
        catch { /* serviço antigo ainda mapeia .old — tenta overwrite via Move */ }

        if (File.Exists(installed))
            File.Move(installed, backup, overwrite: true);

        try
        {
            File.Copy(sourceExe, installed, overwrite: true);
        }
        catch
        {
            try
            {
                if (!File.Exists(installed) && File.Exists(backup))
                    File.Move(backup, installed, overwrite: true);
            }
            catch { /* ignore */ }
            throw;
        }

        try { File.Delete(backup); }
        catch { /* em uso pelo processo do serviço — limpa no próximo apply/start */ }
    }

    public static void AbandonPending(string reason)
    {
        TryClearPending();
        try { File.Delete(ClientServiceConstants.IncomingExePath); } catch { /* ignore */ }
        EventLogSafe("Update abortado (client segue online). " + reason);
    }

    /// <summary>
    /// No start do agente: limpa pending preso para nunca ficar offline por update.
    /// </summary>
    public static void ClearStuckPendingFromAgent()
    {
        try
        {
            if (!File.Exists(ClientServiceConstants.PendingUpdatePath))
                return;
            // Pending com menos de 20s pode ser apply em andamento — espera
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(ClientServiceConstants.PendingUpdatePath);
            if (age < TimeSpan.FromSeconds(20))
                return;

            TryClearPending();
            try { File.Delete(ClientServiceConstants.IncomingExePath); } catch { /* ignore */ }
        }
        catch
        {
            // best-effort
        }
    }

    public static void WritePending(string version)
    {
        ClientServiceConstants.EnsureIncomingDirAcl();
        var json = JsonSerializer.Serialize(new { version });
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
