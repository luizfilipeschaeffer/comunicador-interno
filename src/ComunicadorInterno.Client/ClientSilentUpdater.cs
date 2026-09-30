using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>Baixa o .exe do share UNC e pede ao serviço para aplicar (silencioso).</summary>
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

            if (!AppVersion.IsNewer(update.Version, AppVersion.Current))
                return;

            var personId = _personId();
            if (personId is int id)
            {
                try { await _hub.ReportUpdateStateAsync(id, "updating"); }
                catch { /* ignore */ }
            }

            // Aguarda overlay de chamada fechar (até ~10 min)
            var waitUntil = DateTime.UtcNow.AddMinutes(10);
            while (CallAlertPresenter.HasOpenAlerts && DateTime.UtcNow < waitUntil)
                await Task.Delay(1000);

            ClientServiceConstants.EnsureIncomingDirAcl();
            var source = update.PackagePath.Trim();
            if (!File.Exists(source))
                throw new FileNotFoundException("Pacote de update não encontrado no share.", source);

            File.Copy(source, ClientServiceConstants.IncomingExePath, overwrite: true);
            ClientUpdateApplier.WritePending(update.Version);

            // Encerra o agente para o serviço trocar o .exe e relançar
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
}
