using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

public partial class App : System.Windows.Application
{
    private SingleInstanceGuard? _guard;
    private EventWaitHandle? _stopListener;
    private RegisteredWaitHandle? _stopWait;

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        // Preferência: ProgramData (install com serviço). Senão: LocalAppData + atalho.
        var installDir = File.Exists(ClientServiceConstants.InstalledExePath)
            ? ClientServiceConstants.InstallDir
            : AppSelfInstall.UserInstallDir("Client");
        if (AppSelfInstall.Ensure(
                installDir,
                "ComunicadorInterno.Client.exe",
                "Comunicador Interno"))
        {
            Shutdown();
            return;
        }

        if (!SingleInstanceGuard.TryAcquire("ComunicadorInterno.Client", out _guard))
        {
            Shutdown();
            return;
        }

        ApplySeedIdentityIfPresent();
        StartStopListener();

        base.OnStartup(e);
        // Agente em bandeja: sem botão na barra de tarefas.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow();
        MainWindow = window;
        _guard!.OnActivate = () => window.Dispatcher.Invoke(window.BringToFront);
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.WindowState = WindowState.Minimized;
        window.Show();
        window.Hide();
    }

    private void StartStopListener()
    {
        try
        {
            _stopListener = EventWaitHandle.OpenExisting(ClientServiceConstants.StopEventName);
        }
        catch
        {
            try
            {
                _stopListener = new EventWaitHandle(false, EventResetMode.ManualReset,
                    ClientServiceConstants.StopEventName);
            }
            catch
            {
                return;
            }
        }

        _stopWait = ThreadPool.RegisterWaitForSingleObject(
            _stopListener,
            (_, _) => Dispatcher.Invoke(() =>
            {
                if (MainWindow is MainWindow mw)
                    mw.RequestServiceStop();
                Shutdown();
            }),
            null,
            Timeout.Infinite,
            executeOnlyOnce: true);
    }

    private static void ApplySeedIdentityIfPresent()
    {
        try
        {
            var seedPath = ClientServiceConstants.SeedIdentityPath;
            if (!File.Exists(seedPath)) return;

            var json = File.ReadAllText(seedPath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var name = root.TryGetProperty("FullName", out var n) ? n.GetString() : null;
            var sector = root.TryGetProperty("SectorName", out var s) ? s.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(sector))
                return;
            if (!AppConstants.IsAllowedClientSector(sector))
                return;

            var identity = LocalStore.Load("Client");
            identity.FullName = name.Trim();
            identity.SectorName = sector.Trim();
            if (root.TryGetProperty("Reassociate", out var re) && re.ValueKind is JsonValueKind.True)
                identity.PendingReassociate = true;
            if (root.TryGetProperty("IsManager", out var mgr))
                identity.IsManager = mgr.ValueKind is JsonValueKind.True;
            LocalStore.Save("Client", identity);

            // Consome o seed: sem isso, todo boot reaplicava o nome do install e
            // com Reassociate=true sobrescrevia rename feito pelo Admin no servidor.
            try { File.Delete(seedPath); } catch { /* best-effort */ }
        }
        catch
        {
            // seed best-effort
        }
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        _stopWait?.Unregister(null);
        _stopListener?.Dispose();
        _guard?.Dispose();
        base.OnExit(e);
    }
}
