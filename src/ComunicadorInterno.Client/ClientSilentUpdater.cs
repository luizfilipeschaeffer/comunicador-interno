using System.Globalization;
using System.IO;
using ComunicadorInterno.Shared;
using WpfMessageBox = System.Windows.MessageBox;
using WpfMessageBoxButton = System.Windows.MessageBoxButton;
using WpfMessageBoxImage = System.Windows.MessageBoxImage;

namespace ComunicadorInterno.Client;

/// <summary>
/// Update do Client: automático 1×/dia às 12:30; manual via Admin ou tray.
/// O stamp last-daily-update.txt guarda data/hora da última atualização; se o
/// pacote disponível for mais recente, atualiza no horário ou quando o Admin mandar.
/// Se não conseguir aplicar, aborta, reporta "outdated" e permanece online.
/// </summary>
internal sealed class ClientSilentUpdater
{
    private static readonly TimeSpan DailyAt = new(12, 30, 0);
    private static readonly TimeSpan ApplyWait = TimeSpan.FromSeconds(25);
    private const string StampFormat = "yyyy-MM-dd HH:mm:ss";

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

    /// <summary>Checagem manual (menu do tray / atalho).</summary>
    public async Task CheckNowAsync()
    {
        try
        {
            if (!_hub.IsConnected)
            {
                ShowInfo(
                    "Servidor não encontrado. Aguarde o cliente conectar antes de buscar atualização.");
                return;
            }

            var current = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(current) || !File.Exists(current))
                return;

            var release = await _hub.GetReleaseAsync("client");
            if (release is null || string.IsNullOrWhiteSpace(release.PackagePath)
                || !FileSha256.NeedsUpdate(
                    release.PackageSha256, release.Version, current, AppVersion.Current))
            {
                ShowInfo($"O Client já está na versão mais recente ({AppVersion.Current}).");
                MarkLastUpdate();
                await ReportStateSafeAsync("ok");
                return;
            }

            var applied = await RunAsync(
                new UpdateAvailableDto(
                    "client", release.Version, release.PackagePath, release.PackageSha256),
                isDaily: false,
                force: true);

            if (!applied)
            {
                ShowInfo(
                    "Não foi possível aplicar a atualização agora. O cliente segue online e tentará de novo automaticamente.");
            }
        }
        catch (Exception ex)
        {
            ShowInfo("Falha ao buscar atualização: " + HubError.Describe(ex));
        }
    }

    public void StartDailySchedule(CancellationToken ct) =>
        _ = Task.Run(() => DailyLoopAsync(ct), ct);

    private static void ShowInfo(string message)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;
        dispatcher.Invoke(() => WpfMessageBox.Show(
            message,
            "Comunicador Interno",
            WpfMessageBoxButton.OK,
            WpfMessageBoxImage.Information));
    }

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

            try
            {
                var release = await _hub.GetReleaseAsync("client", ct);
                if (release is null || string.IsNullOrWhiteSpace(release.PackagePath))
                    continue;

                var current = Environment.ProcessPath;
                var needsHash = !string.IsNullOrWhiteSpace(current) && File.Exists(current)
                    && FileSha256.NeedsUpdate(
                        release.PackageSha256, release.Version, current, AppVersion.Current);
                var packageNewer = PackageIsNewerThanLastUpdate(release.PackagePath);

                // Já aplicado (ou confirmado) para este pacote — nada a fazer.
                if (!needsHash && !packageNewer)
                    continue;

                if (!needsHash)
                {
                    // Pacote mais novo no share, mas binário local já na versão → só alinha o stamp.
                    MarkLastUpdate();
                    continue;
                }

                _ = await RunAsync(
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
                await ReportOutdatedSafeAsync();
            }
        }
    }

    /// <returns>true se o apply iniciou o shutdown; false se falhou/pulou.</returns>
    private async Task<bool> RunAsync(UpdateAvailableDto update, bool isDaily, bool force = false)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
            return false;

        try
        {
            if (!force && !isDaily && DateTime.UtcNow < _nextRetryUtc)
                return false;

            var current = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(current) || !File.Exists(current))
                return false;

            if (!FileSha256.NeedsUpdate(
                    update.PackageSha256, update.Version, current, AppVersion.Current))
            {
                MarkLastUpdate();
                await ReportStateSafeAsync("ok");
                return false;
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
            ClientApplyTask.RunNow();

            // 3) Espera apply (rename) ou aborta mantendo o agente no ar
            var deadline = DateTime.UtcNow + ApplyWait;
            while (File.Exists(ClientServiceConstants.PendingUpdatePath) && DateTime.UtcNow < deadline)
                await Task.Delay(500);

            if (!File.Exists(ClientServiceConstants.PendingUpdatePath))
            {
                // Apply ok — reinicia no binário novo (serviço também relauncha)
                MarkLastUpdate();
                await ReportStateSafeAsync("updating");
                System.Windows.Application.Current?.Dispatcher.Invoke(() =>
                {
                    try { System.Windows.Application.Current.Shutdown(); }
                    catch { Environment.Exit(0); }
                });
                return true;
            }

            // Não deu: limpa pending e segue online como desatualizado (não marca stamp)
            ClientUpdateApplier.AbandonPending("timeout/falha no apply — abortado sem derrubar o agente");
            await ReportOutdatedSafeAsync();
            return false;
        }
        catch
        {
            ClientUpdateApplier.AbandonPending("exceção no update — abortado");
            if (!isDaily)
                _nextRetryUtc = DateTime.UtcNow.AddMinutes(15);

            await ReportOutdatedSafeAsync();
            return false;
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

    /// <summary>True se o pacote no share é mais recente que a última atualização local.</summary>
    private static bool PackageIsNewerThanLastUpdate(string packagePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
                return false;
            if (!TryReadLastUpdate(out var last))
                return true;
            return File.GetLastWriteTime(packagePath) > last;
        }
        catch
        {
            return true;
        }
    }

    private static bool TryReadLastUpdate(out DateTime last)
    {
        last = default;
        try
        {
            if (!File.Exists(DailyStampPath))
                return false;
            var text = File.ReadAllText(DailyStampPath).Trim();
            if (string.IsNullOrWhiteSpace(text))
                return false;
            if (DateTime.TryParseExact(
                    text, StampFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out last))
                return true;
            // Compat: stamp antigo só com data
            if (DateTime.TryParseExact(
                    text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out last))
                return true;
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out last);
        }
        catch
        {
            return false;
        }
    }

    private static void MarkLastUpdate()
    {
        try
        {
            ClientServiceConstants.EnsureIncomingDirAcl();
            File.WriteAllText(DailyStampPath, DateTime.Now.ToString(StampFormat, CultureInfo.InvariantCulture));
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
