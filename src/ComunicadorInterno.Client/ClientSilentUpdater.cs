using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>Baixa o .exe do share UNC (app continua rodando) e pede ao serviço para aplicar.</summary>
internal sealed class ClientSilentUpdater
{
    private readonly HubClient _hub;
    private readonly Func<int?> _personId;
    private int _busy;
    private DateTime _nextRetryUtc = DateTime.MinValue;

    public ClientSilentUpdater(HubClient hub, Func<int?> personId)
    {
        _hub = hub;
        _personId = personId;
    }

    public void OnUpdateAvailable(UpdateAvailableDto update)
    {
        if (!string.Equals(update.App, "client", StringComparison.OrdinalIgnoreCase))
            return;
        _ = Task.Run(() => RunAsync(update));
    }

    private async Task RunAsync(UpdateAvailableDto update)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
            return;

        try
        {
            if (DateTime.UtcNow < _nextRetryUtc)
                return;

            var current = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(current) || !File.Exists(current))
                return;

            if (!FileSha256.NeedsUpdate(
                    update.PackageSha256, update.Version, current, AppVersion.Current))
                return;

            var personId = _personId();
            if (personId is int id)
            {
                try { await _hub.ReportUpdateStateAsync(id, "updating"); }
                catch { /* ignore */ }
            }

            // Aguarda overlay de chamada fechar (até ~10 min) — app segue em execução
            var waitUntil = DateTime.UtcNow.AddMinutes(10);
            while (CallAlertPresenter.HasOpenAlerts && DateTime.UtcNow < waitUntil)
                await Task.Delay(1000);

            ClientServiceConstants.EnsureIncomingDirAcl();
            var source = update.PackagePath.Trim();
            if (!File.Exists(source))
                throw new FileNotFoundException("Pacote de update não encontrado no share.", source);

            // Copia para pasta incoming com o agente ainda aberto (não sobrescreve o .exe em uso)
            await CopyFileAsync(source, ClientServiceConstants.IncomingExePath);
            ClientUpdateApplier.WritePending(update.Version);

            // Só então encerra para o serviço trocar o .exe e relançar
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                try { System.Windows.Application.Current.Shutdown(); }
                catch { Environment.Exit(0); }
            });
        }
        catch
        {
            _nextRetryUtc = DateTime.UtcNow.AddMinutes(5);
            var personId = _personId();
            if (personId is int id)
            {
                try { await _hub.ReportUpdateStateAsync(id, "failed"); }
                catch { /* ignore */ }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private static async Task CopyFileAsync(string source, string destination)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await input.CopyToAsync(output);
        await output.FlushAsync();
    }
}
