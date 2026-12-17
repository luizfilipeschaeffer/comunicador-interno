using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Tray / hub: update silencioso via Install.exe (GitHub Releases / HTTP → quiet update).
/// Force Admin: compara versão; se já atualizado → ok; se falhar start → failed; senão updating.
/// </summary>
internal sealed class ClientSilentUpdater
{
    private readonly HubClient _hub;
    private readonly Func<int?> _personId;
    private int _finalizeGen;

    public ClientSilentUpdater(HubClient hub, Func<int?> personId)
    {
        _hub = hub;
        _personId = personId;
    }

    public void OnUpdateAvailable(UpdateAvailableDto update)
    {
        if (!string.Equals(update.App, "client", StringComparison.OrdinalIgnoreCase))
            return;

        // Já na versão pedida (ou mais nova) — limpa "Atualizando…" no Admin
        if (!AppVersion.IsNewer(update.Version, AppVersion.Current))
        {
            _ = ReportStateAsync("ok");
            return;
        }

        // Usuário só dispara a tarefa SYSTEM (ela baixa/verifica/aplica). Sem download aqui.
        var quiet = SilentInstallUpdate.TryStart("all", update.PackagePath, _hub.ServerUrl);

        if (!quiet)
        {
            if (TryLegacyLocalClientApply(update))
            {
                _ = ReportStateAsync("updating");
                _ = FinalizeAfterDelayAsync(update.Version);
                return;
            }

            _ = ReportStateAsync("failed");
            return;
        }

        _ = ReportStateAsync("updating");
        _ = FinalizeAfterDelayAsync(update.Version);
    }

    public async Task CheckNowAsync()
    {
        try
        {
            var started = await ReleaseUpdate.TryQuietUpdateIfNeededAsync(_hub, "client");
            if (started)
                _ = ReportStateAsync("updating");
        }
        catch { /* silencioso */ }
    }

    /// <summary>
    /// Se o Install no-op (mesmo payload) ou travar, o agente sobrevive: após delay
    /// reporta ok/failed conforme a versão local vs alvo.
    /// Se o processo foi morto pelo Install, esta task morre junto — o novo agente reporta no Join.
    /// </summary>
    private async Task FinalizeAfterDelayAsync(string? targetVersion)
    {
        var gen = Interlocked.Increment(ref _finalizeGen);
        try
        {
            // self-refresh (download) + jitter do serviço + adiamento por alerta aberto (≤5 min)
            await Task.Delay(TimeSpan.FromMinutes(8));
            if (gen != Volatile.Read(ref _finalizeGen))
                return;

            if (!AppVersion.IsNewer(targetVersion, AppVersion.Current))
                await ReportStateAsync("ok");
            else
                await ReportStateAsync("failed");
        }
        catch { /* ignore */ }
    }

    /// <summary>
    /// Compat legado: copia PackagePath local (Client.exe) → incoming + apply.
    /// No-op se PackagePath for URL HTTPS ou Install.exe.
    /// </summary>
    internal static bool TryLegacyLocalClientApply(UpdateAvailableDto update)
    {
        try
        {
            var source = update.PackagePath?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(source))
                return false;
            if (SilentInstallUpdate.IsHttpUrl(source))
                return false;
            if (source.EndsWith("Install.exe", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!source.EndsWith("ComunicadorInterno.Client.exe", StringComparison.OrdinalIgnoreCase)
                && !source.EndsWith("\\Client.exe", StringComparison.OrdinalIgnoreCase)
                && !source.EndsWith("/Client.exe", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!File.Exists(source))
                return false;

            ClientServiceConstants.EnsureIncomingDirAcl();
            File.Copy(source, ClientServiceConstants.IncomingExePath, overwrite: true);
            ClientUpdateApplier.WritePending(update.Version ?? AppVersion.Current);
            ClientApplyTask.RunNow();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ReportStateAsync(string state)
    {
        var personId = _personId();
        if (personId is not int id) return;
        try { await _hub.ReportUpdateStateAsync(id, state); }
        catch { /* ignore */ }
    }
}
