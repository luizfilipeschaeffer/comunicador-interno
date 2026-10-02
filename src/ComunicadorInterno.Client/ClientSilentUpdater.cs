using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Update do Client: automático 1×/dia às 12:30; manual via Admin.
/// Se não conseguir aplicar, aborta, reporta "outdated" e permanece online.
/// </summary>
internal sealed class ClientSilentUpdater
{
    private static readonly TimeSpan DailyAt = new(12, 30, 0);
    private static readonly TimeSpan ApplyWait = TimeSpan.FromSeconds(25);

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
                    MarkRanToday();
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
                await ReportOutdatedSafeAsync();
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
                await ReportStateSafeAsync("ok");
                return;
            }

            // Já sabemos que está desatualizado — se a aplicação falhar, admin vê isso.
            var waitUntil = DateTime.UtcNow.AddMinutes(10);
            while (CallAlertPresenter.HasOpenAlerts && DateTime.UtcNow < waitUntil)
                await Task.Delay(1000);

            ClientServiceConstants.EnsureIncomingDirAcl();
            var source = update.PackagePath.Trim();
            if (!File.Exists(source))
                throw new FileNotFoundException("Pacote de update não encontrado no share.", source);

            // 1) Baixa com o app ainda online
            await CopyFileAsync(source, ClientServiceConstants.IncomingExePath);

            // 2) Pede apply ao serviço/tarefa — sem encerrar o agente ainda
            ClientUpdateApplier.WritePending(update.Version);
            if (isDaily) MarkRanToday();
            ClientApplyTask.RunNow();

            // 3) Espera apply (rename) ou aborta mantendo o agente no ar
            var deadline = DateTime.UtcNow + ApplyWait;
            while (File.Exists(ClientServiceConstants.PendingUpdatePath) && DateTime.UtcNow < deadline)
                await Task.Delay(500);

            if (!File.Exists(ClientServiceConstants.PendingUpdatePath))
            {
                // Apply ok — reinicia no binário novo (serviço também relauncha)
                await ReportStateSafeAsync("updating");
                System.Windows.Application.Current?.Dispatcher.Invoke(() =>
                {
                    try { System.Windows.Application.Current.Shutdown(); }
                    catch { Environment.Exit(0); }
                });
                return;
            }

            // Não deu: limpa pending e segue online como desatualizado
            ClientUpdateApplier.AbandonPending("timeout/falha no apply — abortado sem derrubar o agente");
            await ReportOutdatedSafeAsync();
        }
        catch
        {
            ClientUpdateApplier.AbandonPending("exceção no update — abortado");
            if (isDaily)
                MarkRanToday();
            else
                _nextRetryUtc = DateTime.UtcNow.AddMinutes(15);

            await ReportOutdatedSafeAsync();
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private async Task ReportOutdatedSafeAsync()
    {
        await ReportStateSafeAsync("outdated");
    }

    private async Task ReportStateSafeAsync(string state)
    {
        var personId = _personId();
        if (personId is not int id) return;
        try { await _hub.ReportUpdateStateAsync(id, state); }
        catch { /* ignore */ }
    }

    private static TimeSpan DelayUntilNextDailyWindow()
    {
        var now = DateTime.Now;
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
