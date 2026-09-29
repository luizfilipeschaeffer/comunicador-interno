using System.ComponentModel;
using System.Windows;
using ComunicadorInterno.Shared;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ComunicadorInterno.Client;

public partial class MainWindow : Window
{
    private const string AppName = "Client";
    private const string TaskName = "ComunicadorInternoClient";

    private readonly LocalIdentity _identity;
    private readonly HubClient _hub = new();
    private readonly LanDiscoveryListener _discovery = new();
    private Forms.NotifyIcon? _tray;
    private bool _reallyExit;

    public MainWindow()
    {
        InitializeComponent();
        _identity = LocalStore.Load(AppName);
        AutostartCheck.IsChecked = _identity.StartWithWindows;
        StartWithWindowsCheck.IsChecked = _identity.StartWithWindows;
        SectorCombo.ItemsSource = AppConstants.ClientSectors;
        SectorCombo.SelectedIndex = 0;

        InitTray();
        _discovery.ServersChanged += OnServersChanged;
        OnServersChanged(_discovery.CurrentServers);

        _hub.IncomingCall += OnIncomingCall;
        _hub.ConnectionStateChanged += s => Dispatcher.Invoke(() => StatusText.Text = s);

        Loaded += async (_, _) => await BootstrapAsync();
    }

    private async Task BootstrapAsync()
    {
        ApplyAutostart(_identity.StartWithWindows);

        if (_identity.PersonId is null || string.IsNullOrWhiteSpace(_identity.FullName))
        {
            SetupPanel.Visibility = Visibility.Visible;
            ReadyPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var url = await ResolveServerUrlAsync();
        if (url is null)
        {
            SetupStatus.Text = "Servidor não encontrado na LAN.";
            SetupPanel.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            await _hub.ConnectAsync(url);
            var me = await _hub.RegisterAsync(new RegisterPersonRequest(
                _identity.MachineId,
                _identity.FullName!,
                AppConstants.IsAllowedClientSector(_identity.SectorName)
                    ? _identity.SectorName!
                    : AppConstants.ClientSectors[0],
                AsAdmin: false));
            _identity.PersonId = me.Id;
            _identity.SectorName = me.SectorName;
            LocalStore.Save(AppName, _identity);
            ShowReady(me.FullName, me.SectorName);
            WindowState = WindowState.Minimized;
            Hide();
        }
        catch (Exception ex)
        {
            SetupStatus.Text = "Falha ao conectar: " + ex.Message;
            SetupPanel.Visibility = Visibility.Visible;
        }
    }

    private void ShowReady(string name, string sector)
    {
        SetupPanel.Visibility = Visibility.Collapsed;
        ReadyPanel.Visibility = Visibility.Visible;
        HelloText.Text = name;
        SectorText.Text = sector;
        StatusText.Text = "conectado";
    }

    private async Task<string?> ResolveServerUrlAsync()
    {
        var url = await ServerLocator.ResolveAsync(_discovery, _identity);
        if (url is not null)
            LocalStore.Save(AppName, _identity);
        return url;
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

        var url = await ResolveServerUrlAsync();
        if (url is null && ServerCombo.SelectedItem is string selected)
        {
            var start = selected.LastIndexOf('(');
            var end = selected.LastIndexOf(')');
            if (start >= 0 && end > start)
                url = selected[(start + 1)..end];
        }

        if (url is null)
        {
            SetupStatus.Text = "Nenhum servidor disponível.";
            return;
        }

        try
        {
            SetupStatus.Text = "Conectando...";
            await _hub.ConnectAsync(url);
            var me = await _hub.RegisterAsync(new RegisterPersonRequest(
                _identity.MachineId, name, sector, AsAdmin: false));

            _identity.FullName = me.FullName;
            _identity.SectorName = me.SectorName;
            _identity.PersonId = me.Id;
            _identity.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
            LocalStore.Save(AppName, _identity);
            ApplyAutostart(_identity.StartWithWindows);
            AutostartCheck.IsChecked = _identity.StartWithWindows;

            ShowReady(me.FullName, me.SectorName);
            WindowState = WindowState.Minimized;
            Hide();
        }
        catch (Exception ex)
        {
            SetupStatus.Text = ex.Message;
        }
    }

    private void OnIncomingCall(CallEventDto call) =>
        Dispatcher.Invoke(() =>
        {
            var overlay = new CallOverlayWindow(call);
            overlay.Show();
            overlay.Activate();
            _ = _hub.AckCallAsync(call.CallId, seen: false);
            overlay.Closed += async (_, _) =>
            {
                try { await _hub.AckCallAsync(call.CallId, seen: true); }
                catch { /* ignore */ }
            };
        });

    private void ResetIdentity_Click(object sender, RoutedEventArgs e)
    {
        _identity.PersonId = null;
        _identity.FullName = null;
        _identity.SectorName = null;
        LocalStore.Save(AppName, _identity);
        ReadyPanel.Visibility = Visibility.Collapsed;
        SetupPanel.Visibility = Visibility.Visible;
        NameBox.Text = "";
        SectorCombo.SelectedIndex = 0;
    }

    private void InitTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Text = "Comunicador Interno — Cliente",
            Visible = true,
            Icon = LoadAppIcon()
        };
        _tray.DoubleClick += (_, _) => RestoreFromTray();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Sair", null, (_, _) =>
        {
            _reallyExit = true;
            Close();
        });
        _tray.ContextMenuStrip = menu;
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

    public void BringToFront()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void RestoreFromTray() => BringToFront();

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
        Hide();
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
            Hide();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_reallyExit) return;
        e.Cancel = true;
        Hide();
    }

    private void Autostart_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _identity.StartWithWindows = AutostartCheck.IsChecked == true;
        LocalStore.Save(AppName, _identity);
        ApplyAutostart(_identity.StartWithWindows);
    }

    private static void ApplyAutostart(bool enabled)
    {
        var exe = Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
        if (exe is not null)
            AutostartHelper.SetEnabled(TaskName, exe, enabled);
    }

    protected override async void OnClosed(EventArgs e)
    {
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
