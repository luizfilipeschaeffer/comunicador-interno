using System.Diagnostics;
using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// No serviço (SYSTEM): dispara o quiet update quando o server anuncia release (UpdateAvailable)
/// ou quando a checagem periódica encontra versão mais nova. Jitter evita a frota inteira
/// baixando ao mesmo tempo; throttle evita disparos repetidos.
/// </summary>
internal static class ServiceUpdateTrigger
{
    private const string LogApp = "Client";
    private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaxJitter = TimeSpan.FromSeconds(90);

    private static int _pending;
    private static DateTime _lastRunUtc = DateTime.MinValue;

    public static void OnUpdateAvailable(UpdateAvailableDto update)
    {
        if (!AppVersion.IsNewer(update.Version, AppVersion.Current))
            return;
        Request($"server anunciou {update.App} {update.Version}");
    }

    /// <summary>Compara a versão local com o server LAN (fallback GitHub).</summary>
    public static async Task CheckAsync(string? serverUrl, CancellationToken ct)
    {
        try
        {
            var info = await SilentInstallUpdate.TryGetServerInstallInfoAsync(serverUrl, ct);
            var remote = info?.Version;
            if (string.IsNullOrWhiteSpace(remote))
                remote = (await GitHubRelease.TryGetLatestAsync(ct))?.Version;
            if (AppVersion.IsNewer(remote, AppVersion.Current))
                Request($"checagem periódica: {AppVersion.Current} → {remote}");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppFileLog.Warn(LogApp, "service update check: " + ex.Message);
        }
    }

    private static void Request(string reason)
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (DateTime.UtcNow - _lastRunUtc < MinInterval)
                    return;

                var delay = TimeSpan.FromMilliseconds(Random.Shared.Next(0, (int)MaxJitter.TotalMilliseconds));
                AppFileLog.Info(LogApp, $"service update trigger em {delay.TotalSeconds:0}s: {reason}");
                await Task.Delay(delay);
                _lastRunUtc = DateTime.UtcNow;

                if (QuietUpdateTask.TryRun("all"))
                    return;
                RunInstallDirect();
            }
            catch (Exception ex)
            {
                AppFileLog.Warn(LogApp, "service update trigger fail: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _pending, 0);
            }
        });
    }

    /// <summary>Sem tarefa agendada: o serviço já é SYSTEM, roda o Install.exe em cache direto.</summary>
    private static void RunInstallDirect()
    {
        var exe = SilentInstallUpdate.LocalInstallExePath;
        if (!File.Exists(exe))
        {
            AppFileLog.Warn(LogApp, "service update: Install.exe ausente em cache");
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = exe,
            Arguments = "--quiet --update --app all --local",
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
        });
        AppFileLog.Info(LogApp, "service update: Install.exe quiet iniciado direto");
    }
}
