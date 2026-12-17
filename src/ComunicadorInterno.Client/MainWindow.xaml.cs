using System.ComponentModel;
using System.IO;
using System.Windows;
using ComunicadorInterno.Shared;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ComunicadorInterno.Client;

public partial class MainWindow : Window
{
    private const string AppName = "Client";

    private readonly LocalIdentity _identity;
    private readonly HubClient _hub = new() { LogApp = AppName };
    private readonly LanDiscoveryListener _discovery = new();
    private ClientSilentUpdater? _updater;
    private Forms.NotifyIcon? _tray;
    private bool _serviceStopRequested;
    private CancellationTokenSource? _connectCts;
    private Task? _connectLoopTask;
    private bool _sessionWatchStarted;
    private System.Windows.Threading.DispatcherTimer? _healthTimer;

    public MainWindow()
    {
        InitializeComponent();
        _identity = LocalStore.Load(AppName);
        AppFileLog.Info(AppName,
            $"agent start version={AppVersion.Current} personId={_identity.PersonId} name={_identity.FullName} machine={_identity.MachineId}");
        // Preferência: dados de ProgramData (serviço) se Roaming ainda não tem PersonId
        try
        {
            var machine = MachineIdentityStore.Load();
            if (_identity.PersonId is null && machine.PersonId is not null)
            {
                _identity.PersonId = machine.PersonId;
                if (string.IsNullOrWhiteSpace(_identity.FullName))
                    _identity.FullName = machine.FullName;
                if (string.IsNullOrWhiteSpace(_identity.SectorName))
                    _identity.SectorName = machine.SectorName;
                _identity.IsManager = machine.IsManager;
            }
        }
        catch { /* ignore */ }
        SectorCombo.ItemsSource = AppConstants.ClientSectors;
        SectorCombo.SelectedIndex = 0;
        if (!string.IsNullOrWhiteSpace(_identity.SectorName))
        {
            var idx = Array.FindIndex(AppConstants.ClientSectors,
                s => string.Equals(s, _identity.SectorName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) SectorCombo.SelectedIndex = idx;
        }
        if (!string.IsNullOrWhiteSpace(_identity.FullName))
            NameBox.Text = _identity.FullName;

        ShowInTaskbar = false;
        ShowActivated = false;
        WindowState = WindowState.Minimized;
        Visibility = Visibility.Hidden;

        InitTray();

        _discovery.ServersChanged += OnServersChanged;
        OnServersChanged(_discovery.CurrentServers);

        // Re-Join após reconexão usa o estado real da sessão, não o último reportado.
        _hub.AvailabilityProvider = SessionAvailability.IsDesktopUnlocked;
        _hub.IncomingCall += OnIncomingCall;
        _hub.CallDismissed += OnCallDismissed;
        _hub.ConnectionStateChanged += OnConnectionStateChanged;
        _hub.PersonRemoved += OnPersonRemoved;
        _hub.PersonUpserted += OnPersonUpserted;
        _updater = new ClientSilentUpdater(_hub, () => _identity.PersonId);
        _hub.UpdateAvailable += _updater.OnUpdateAvailable;
        // Update periódico = processo separado (--check-update via tarefa). Aqui só força via hub.

        Loaded += async (_, _) => await BootstrapAsync();
    }

    public void RequestServiceStop()
    {
        _serviceStopRequested = true;
        _connectCts?.Cancel();
    }

    private async Task BootstrapAsync()
    {
        LocalStore.EnsureHardwareIdentity(_identity);
        LocalStore.Save(AppName, _identity);

        var hasIdentity = !string.IsNullOrWhiteSpace(_identity.FullName)
            && AppConstants.IsAllowedClientSector(_identity.SectorName);

        if (!hasIdentity)
        {
            // Tenta recuperar cadastro pelo MAC antes de mostrar setup
            GoBackground();
            await StartConnectLoopAsync();
            return;
        }

        GoBackground();
        await StartConnectLoopAsync();
    }

    private bool IsConnectLoopRunning => _connectLoopTask is { IsCompleted: false };

    /// <summary>
    /// (Re)inicia o loop de conexão. Espera o loop anterior terminar antes de subir o novo —
    /// antes, cancelar o loop em andamento + flag "já rodando" deixava o agente sem loop nenhum.
    /// Sempre chamado no thread de UI.
    /// </summary>
    private async Task StartConnectLoopAsync()
    {
        _connectCts?.Cancel();
        var previous = _connectLoopTask;
        if (previous is not null)
        {
            try { await previous; }
            catch { /* ignore */ }
        }

        if (_serviceStopRequested || IsConnectLoopRunning)
            return;

        _connectCts = new CancellationTokenSource();
        _connectLoopTask = ConnectLoopAsync(_connectCts.Token);
        await _connectLoopTask;
    }

    private async Task ConnectLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_serviceStopRequested)
        {
            try
            {
                _discovery.SendProbe();
                var url = await ServerLocator.ResolveAsync(_discovery, _identity, attempts: 20, ct);
                if (url is null)
                {
                    await Task.Delay(2000, ct);
                    continue;
                }

                LocalStore.Save(AppName, _identity);
                MachineIdentityStore.MirrorFrom(_identity);
                await _hub.ConnectAsync(url, ct);

                if (string.IsNullOrWhiteSpace(_identity.FullName)
                    || !AppConstants.IsAllowedClientSector(_identity.SectorName))
                {
                    var known = await _hub.FindByMachineAsync(
                        AppConstants.MachineIdForRole(_identity.MachineId, asAdmin: false),
                        _identity.MachineGuid, ct);
                    if (known is null || known.IsAdmin)
                    {
                        Dispatcher.Invoke(ShowSetup);
                        return;
                    }

                    _identity.FullName = known.FullName;
                    _identity.SectorName = known.SectorName;
                    _identity.IsManager = known.IsManager;
                    _identity.PersonId = known.Id;
                    LocalStore.Save(AppName, _identity);
                    MachineIdentityStore.MirrorFrom(_identity);
                }

                var available = SessionAvailability.IsDesktopUnlocked();
                var me = await _hub.RegisterAsync(
                    RegisterRequestFactory.FromIdentity(
                        _identity,
                        _identity.FullName!,
                        _identity.SectorName!,
                        asAdmin: false,
                        reassociate: _identity.PendingReassociate),
                    AppVersion.Current,
                    available,
                    ct);
                _identity.PersonId = me.Id;
                _identity.SectorName = me.SectorName;
                _identity.FullName = me.FullName;
                _identity.IsManager = me.IsManager;
                _identity.LastIpAddress = me.LastIpAddress ?? _identity.LastIpAddress;
                _identity.HostName = me.HostName ?? _identity.HostName;
                _identity.PendingReassociate = false;
                LocalStore.Save(AppName, _identity);
                MachineIdentityStore.MirrorFrom(_identity);
                ClearSeedIdentity();
                AppFileLog.Info(AppName,
                    $"agent online personId={me.Id} name={me.FullName} machine={me.MachineId} available={available} url={url}");
                await ReportPresenceUpdateStateAsync(ct);
                StartSessionWatch();
                GoBackground();
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (IsRemovedByAdmin(ex))
            {
                AppFileLog.Warn(AppName, "agent removed by admin: " + ex.Message);
                Dispatcher.Invoke(HandleRemovedByAdmin);
                return;
            }
            catch (Exception ex)
            {
                AppFileLog.Warn(AppName, "agent connect loop: " + ex.Message);
                try { await Task.Delay(3000, ct); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task ReportPresenceUpdateStateAsync(CancellationToken ct)
    {
        if (_identity.PersonId is not int id) return;
        try
        {
            // Preferir GitHub latest; fallback metadados do server LAN
            var ghNewer = await ReleaseUpdate.TryGetNewerGitHubAsync(AppVersion.Current, ct);
            if (ghNewer is not null)
            {
                await _hub.ReportUpdateStateAsync(id, "outdated", ct);
                if (_updater is not null)
                    _ = _updater.CheckNowAsync();
                return;
            }

            var current = Environment.ProcessPath;
            var release = await _hub.GetReleaseAsync("client", ct);
            var outdated = release is not null
                && !string.IsNullOrWhiteSpace(current)
                && File.Exists(current)
                && FileSha256.NeedsUpdate(
                    release.PackageSha256, release.Version, current, AppVersion.Current);

            await _hub.ReportUpdateStateAsync(id, outdated ? "outdated" : "ok", ct);
            if (outdated && _updater is not null)
                _ = _updater.CheckNowAsync();
        }
        catch
        {
            try { await _hub.ReportUpdateStateAsync(id, "ok", ct); } catch { /* ignore */ }
        }
    }

    private void StartSessionWatch()
    {
        if (_sessionWatchStarted) return;
        _sessionWatchStarted = true;
        // Se o evento chegar com o hub reconectando, o re-Join (AvailabilityProvider) e o
        // health check abaixo corrigem o estado.
        SessionAvailability.Subscribe(available =>
        {
            if (_identity.PersonId is not int id) return;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    if (_hub.IsConnected)
                        await _hub.ReportAvailabilityAsync(id, available);
                }
                catch { /* ignore */ }
            });
        });

        _healthTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _healthTimer.Tick += async (_, _) => await HealthCheckAsync();
        _healthTimer.Start();
    }

    /// <summary>
    /// A cada 30s: sem conexão e sem loop → reconecta; conectado com disponibilidade
    /// divergente da sessão → reporta de novo.
    /// </summary>
    private async Task HealthCheckAsync()
    {
        if (_serviceStopRequested || SetupPanel.Visibility == Visibility.Visible)
            return;

        if (!_hub.IsConnected)
        {
            // "reconectando" é tratado pelo SignalR; só age quando ninguém está cuidando.
            if (!IsConnectLoopRunning && _lastConnectionState is "desconectado")
            {
                AppFileLog.Warn(AppName, "health: hub desconectado sem loop — reconectando");
                _ = StartConnectLoopAsync();
            }
            return;
        }

        if (_identity.PersonId is not int id)
            return;
        var available = SessionAvailability.IsDesktopUnlocked();
        if (available == _hub.LastReportedAvailable)
            return;
        try
        {
            AppFileLog.Info(AppName, $"health: availability fix {_hub.LastReportedAvailable} -> {available}");
            await _hub.ReportAvailabilityAsync(id, available);
        }
        catch { /* próximo tick */ }
    }

    private string _lastConnectionState = "desconectado";

    private void OnConnectionStateChanged(string state) =>
        Dispatcher.Invoke(() =>
        {
            _lastConnectionState = state;
            if (_serviceStopRequested) return;
            // Loop já rodando cuida da reconexão — não cancelar (deixava o agente sem loop).
            if (state is "desconectado" && !IsConnectLoopRunning)
                _ = StartConnectLoopAsync();
        });

    private void OnPersonUpserted(PersonDto person) =>
        Dispatcher.Invoke(() =>
        {
            if (_identity.PersonId is not int meId || person.Id != meId)
                return;
            if (string.Equals(_identity.FullName, person.FullName, StringComparison.Ordinal)
                && string.Equals(_identity.SectorName, person.SectorName, StringComparison.Ordinal)
                && _identity.IsManager == person.IsManager)
                return;

            _identity.FullName = person.FullName;
            _identity.SectorName = person.SectorName;
            _identity.IsManager = person.IsManager;
            LocalStore.Save(AppName, _identity);
            if (NameBox is not null && SetupPanel.Visibility == Visibility.Visible)
                NameBox.Text = person.FullName;
            ClearSeedIdentity();
        });

    private static void ClearSeedIdentity()
    {
        try
        {
            if (File.Exists(ClientServiceConstants.SeedIdentityPath))
                File.Delete(ClientServiceConstants.SeedIdentityPath);
        }
        catch { /* best-effort */ }
    }

    public void BringToFront()
    {
        // Sem toast: atalho/2ª instância e clique no tray ficam silenciosos.
        if (SetupPanel.Visibility == Visibility.Visible)
            ShowSetup();
    }

    private void InitTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Text = "Comunicador Interno",
            Visible = true,
            Icon = LoadAppIcon()
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                BringToFront();
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Buscar atualização", null, (_, _) =>
            Dispatcher.Invoke(() => _ = CheckUpdateFromTrayAsync()));
        _tray.ContextMenuStrip = menu;
    }

    private async Task CheckUpdateFromTrayAsync()
    {
        if (_updater is null) return;
        await _updater.CheckNowAsync();
    }

    private static Drawing.Icon LoadAppIcon()
    {
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe))
        {
            try { return Drawing.Icon.ExtractAssociatedIcon(exe) ?? Drawing.SystemIcons.Application; }
            catch { /* fall through */ }
        }
        return Drawing.SystemIcons.Application;
    }

    private void ShowSetup()
    {
        SetupPanel.Visibility = Visibility.Visible;
        ShowInTaskbar = false;
        ShowActivated = true;
        Visibility = Visibility.Visible;
        WindowState = WindowState.Normal;
        Show();
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void GoBackground()
    {
        SetupPanel.Visibility = Visibility.Collapsed;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowState = WindowState.Minimized;
        Visibility = Visibility.Hidden;
        Hide();
    }

    private void OnServersChanged(IReadOnlyList<DiscoveryPacket> servers)
    {
        Dispatcher.Invoke(() =>
        {
            ServerCombo.ItemsSource = servers.Select(s => $"{s.DisplayName} ({s.HttpBaseUrl})").ToList();
            if (servers.Count > 0 && ServerCombo.SelectedIndex < 0)
                ServerCombo.SelectedIndex = 0;
            SetupStatus.Text = servers.Count == 0
                ? "Procurando servidor na rede..."
                : $"{servers.Count} servidor(es) encontrado(s).";
        });
    }

    private async void Register_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var sector = SectorCombo.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(sector))
        {
            SetupStatus.Text = "Informe o nome e selecione o setor.";
            return;
        }

        if (!AppConstants.IsAllowedClientSector(sector))
        {
            SetupStatus.Text = "Setor inválido. Escolha Suporte ou Desenvolvimento.";
            return;
        }

        _identity.FullName = name;
        _identity.SectorName = sector;
        _identity.PendingReassociate = true;
        LocalStore.Save(AppName, _identity);

        GoBackground();
        await StartConnectLoopAsync();
    }

    private void OnPersonRemoved(int personId) =>
        Dispatcher.Invoke(() =>
        {
            if (_identity.PersonId != personId)
                return;
            HandleRemovedByAdmin();
        });

    private void HandleRemovedByAdmin()
    {
        _connectCts?.Cancel();
        _identity.PersonId = null;
        _identity.FullName = null;
        _identity.SectorName = null;
        _identity.PendingReassociate = false;
        LocalStore.Save(AppName, _identity);
        _ = _hub.DisposeAsync().AsTask();
        ShowSetup();
        SetupStatus.Text = "Removido pelo administrador. Cadastre-se novamente ou reinstale o cliente.";
    }

    private static bool IsRemovedByAdmin(Exception ex)
    {
        var msg = ex.Message ?? "";
        return msg.Contains("removida pelo administrador", StringComparison.OrdinalIgnoreCase)
               || (ex.InnerException?.Message?.Contains("removida pelo administrador",
                       StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void OnIncomingCall(CallEventDto call) =>
        Dispatcher.Invoke(() =>
        {
            AppFileLog.Info(AppName,
                $"agent incoming callId={call.CallId} toPersonId={call.ToPersonId} from={call.FromName} me={_identity.PersonId}");
            bool shown;
            try
            {
                shown = CallAlertPresenter.Show(call, response =>
                {
                    AppFileLog.Info(AppName, $"agent respond callId={call.CallId} response={response}");
                    _ = AckSafeAsync(call.CallId, seen: true, response);
                });
            }
            catch (Exception ex)
            {
                // Não confirma "entregue": o servidor reentrega no próximo Join.
                AppFileLog.Error(AppName, $"agent show alert fail callId={call.CallId}: {ex}");
                return;
            }

            if (!shown)
            {
                AppFileLog.Info(AppName, $"agent incoming duplicate callId={call.CallId} — já na tela");
                return;
            }

            // "Entregue" só depois do alerta realmente aberto.
            _ = AckSafeAsync(call.CallId, seen: false, null);
        });

    private async Task AckSafeAsync(int callId, bool seen, string? response)
    {
        try { await _hub.AckCallAsync(callId, seen, response); }
        catch (Exception ex)
        {
            AppFileLog.Warn(AppName, $"agent ack fail callId={callId} seen={seen}: {ex.Message}");
        }
    }

    private void OnCallDismissed(int callId) =>
        Dispatcher.Invoke(() =>
        {
            AppFileLog.Info(AppName, $"agent call dismissed callId={callId}");
            CallAlertPresenter.Dismiss(callId);
        });

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && SetupPanel.Visibility != Visibility.Visible)
            Hide();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_serviceStopRequested)
            return;
        // Nunca destrói a janela: agente fica só na bandeja, sem ícone na barra.
        e.Cancel = true;
        GoBackground();
    }

    protected override async void OnClosed(EventArgs e)
    {
        _healthTimer?.Stop();
        _connectCts?.Cancel();
        _discovery.Dispose();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        await _hub.DisposeAsync();
        base.OnClosed(e);
    }
}
