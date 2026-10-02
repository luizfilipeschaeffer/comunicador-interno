using System.IO;
using System.Text.Json;

namespace ComunicadorInterno.Client;

internal static class ClientUpdateApplier
{
    /// <summary>
    /// Após N falhas consecutivas o watchdog abandona o pending para o agente voltar online.
    /// Sem isso o serviço mata o agente em loop eterno e o Admin fica em "Atualizando…".
    /// </summary>
    public const int MaxConsecutiveApplyFailures = 5;

    public static bool ShouldAbandon(int consecutiveFailures) =>
        consecutiveFailures >= MaxConsecutiveApplyFailures;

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
                ReplaceInstalledExe(ClientServiceConstants.IncomingExePath);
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

        EventLogSafe("Falha ao aplicar update: " + (last?.Message ?? "desconhecido"));
        return false;
    }

    /// <summary>
    /// Troca o .exe instalado mesmo com o serviço rodando a partir dele.
    /// No Windows, rename de .exe em uso funciona; File.Copy overwrite no arquivo
    /// travado falha — e isso deixava o watchdog em loop matando o agente.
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
            // rollback best-effort se a cópia falhar após o rename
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

    /// <summary>
    /// Descarta pending/incoming para o watchdog poder relançar o agente.
    /// O servidor reoferece o update no próximo Register.
    /// </summary>
    public static void AbandonPending(string reason)
    {
        TryClearPending();
        try { File.Delete(ClientServiceConstants.IncomingExePath); } catch { /* ignore */ }
        EventLogSafe("Update abandonado — agente será relançado. " + reason);
    }

    /// <summary>
    /// Chamado no start do agente: se há pending preso (serviço antigo em loop),
    /// remove para o watchdog parar de matar o processo e o client voltar online.
    /// O update será reoferecido pelo servidor depois.
    /// </summary>
    public static void ClearStuckPendingFromAgent()
    {
        try
        {
            if (!File.Exists(ClientServiceConstants.PendingUpdatePath))
                return;
            // Pending recente = update em andamento; só limpa se travado (>3 min)
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(ClientServiceConstants.PendingUpdatePath);
            if (age < TimeSpan.FromMinutes(3))
                return;

            TryClearPending();
            try { File.Delete(ClientServiceConstants.IncomingExePath); } catch { /* ignore */ }
        }
        catch
        {
            // best-effort — pasta incoming é gravável por Users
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
