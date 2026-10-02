using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Update do Client: automático só 1×/dia às 12:30 (hora local).
/// Fora disso, só via push manual do Admin (SignalR UpdateAvailable).
/// </summary>
internal sealed class ClientSilentUpdater
{
    private static readonly TimeSpan DailyAt = new(12, 30, 0);

    private readonly HubClient _hub;
    private readonly Func<int?> _personId;
    private int _busy;
    private DateTime _nextRetryUtc = DateTime.MinValue;

    public ClientSilentUpdater(HubClient hub, Func<int?> personId)
    {
        _hub = hub;
        _personId = personId;
    }

    /// <summary>Push manual do Admin (ou legado).</summary>
    public void OnUpdateAvailable(UpdateAvailableDto update)
    {
        if (!string.Equals(update.App, "client", StringComparison.OrdinalIgnoreCase))
            return;
        _ = Task.Run(() => RunAsync(update, isDaily: false));
    }

    public void StartDailySchedule(CancellationToken ct) =>
        _ = Task.Run(() => DailyLoopAsync(ct), ct);

    private async Task DailyLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(DelayUntilNextDailyWindow(), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (AlreadyRanToday())
                continue;

            try
            {
                var release = await _hub.GetReleaseAsync("client", ct);
                if (release is null || string.IsNullOrWhiteSpace(release.PackagePath))
                {
                    MarkRanToday(); // não martelar o share o dia inteiro
                    continue;
                }

                await RunAsync(
                    new UpdateAvailableDto(
                        "client", release.Version, release.PackagePath, release.PackageSha256),
                    isDaily: true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                MarkRanToday();
            }
        }
    }

    private async Task RunAsync(UpdateAvailableDto update, bool isDaily)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
            return;

        try
        {
            if (!isDaily && DateTime.UtcNow < _nextRetryUtc)
                return;

            if (isDaily && AlreadyRanToday())
                return;

            var current = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(current) || !File.Exists(current))
                return;

            if (!FileSha256.NeedsUpdate(
                    update.PackageSha256, update.Version, current, AppVersion.Current))
            {
                if (isDaily) MarkRanToday();
                return;
            }

            // Aguarda overlay de chamada fechar (até ~10 min)
            var waitUntil = DateTime.UtcNow.AddMinutes(10);
            while (CallAlertPresenter.HasOpenAlerts && DateTime.UtcNow < waitUntil)
                await Task.Delay(1000);

            ClientServiceConstants.EnsureIncomingDirAcl();
            var source = update.PackagePath.Trim();
            if (!File.Exists(source))
                throw new FileNotFoundException("Pacote de update não encontrado no share.", source);

            await CopyFileAsync(source, ClientServiceConstants.IncomingExePath);
            ClientUpdateApplier.WritePending(update.Version);
            if (isDaily) MarkRanToday();

            var personId = _personId();
            if (personId is int id)
            {
                try { await _hub.ReportUpdateStateAsync(id, "updating"); }
                catch { /* ignore */ }
            }

            ClientApplyTask.RunNow();

            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                try { System.Windows.Application.Current.Shutdown(); }
                catch { Environment.Exit(0); }
            });
        }
        catch
        {
            if (isDaily)
                MarkRanToday(); // próxima tentativa só amanhã 12:30
            else
                _nextRetryUtc = DateTime.UtcNow.AddMinutes(15);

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

    private static TimeSpan DelayUntilNextDailyWindow()
    {
        var now = DateTime.Now;
        // Já estamos no minuto 12:30 → dispara em seguida (uma vez)
        if (now.TimeOfDay.Hours == DailyAt.Hours && now.TimeOfDay.Minutes == DailyAt.Minutes)
            return TimeSpan.FromSeconds(2);

        var next = now.Date + DailyAt;
        if (now.TimeOfDay >= DailyAt)
            next = next.AddDays(1);
        return next - now;
    }

    private static string DailyStampPath =>
        Path.Combine(ClientServiceConstants.IncomingDir, "last-daily-update.txt");

    private static bool AlreadyRanToday()
    {
        try
        {
            if (!File.Exists(DailyStampPath)) return false;
            return File.ReadAllText(DailyStampPath).Trim() == DateTime.Now.ToString("yyyy-MM-dd");
        }
        catch
        {
            return false;
        }
    }

    private static void MarkRanToday()
    {
        try
        {
            ClientServiceConstants.EnsureIncomingDirAcl();
            File.WriteAllText(DailyStampPath, DateTime.Now.ToString("yyyy-MM-dd"));
        }
        catch
        {
            // best-effort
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
