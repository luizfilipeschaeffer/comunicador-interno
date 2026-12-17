using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ComunicadorInterno.Shared;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ComunicadorInterno.AdminSimple;

public partial class MainWindow : Window
{
    private const string AppName = "AdminSimple";
    private const string TaskName = "ComunicadorInternoAdminSimple";

    private readonly LocalIdentity _identity;
    private readonly HubClient _hub = new() { LogApp = AppName };
    private readonly LanDiscoveryListener _discovery = new();
    private readonly ObservableCollection<SectorGroupVm> _sectors = [];
    private readonly Dictionary<int, PersonCardVm> _people = new();
    private Forms.NotifyIcon? _tray;
    private bool _reallyExit;
    private readonly bool _startInBackground;
    private DispatcherTimer? _responseOverlayTimer;
    private int _responseOverlaySeconds;
    private PersonCardVm? _responseOverlayCard;

    public MainWindow(bool startInBackground = false)
    {
        _startInBackground = startInBackground;
        InitializeComponent();
        _identity = LocalStore.Load(AppName);
        SectorList.ItemsSource = _sectors;

        InitTray();
        SourceInitialized += (_, _) =>
        {
            NativeWindowChrome.TryEnableRoundedCorners(
                new System.Windows.Interop.WindowInteropHelper(this).Handle);
            FitToWorkArea();
        };
        _discovery.ServersChanged += OnServersChanged;
        OnServersChanged(_discovery.CurrentServers);

        _hub.IncomingCall += OnIncomingCall;
        _hub.CallDismissed += OnCallDismissed;
        _hub.CallStatusChanged += OnCallStatus;
        // Release novo anunciado pelo server: dispara a tarefa SYSTEM (ela baixa e aplica).
        _hub.UpdateAvailable += u =>
        {
            if (AppVersion.IsNewer(u.Version, AppVersion.Current))
                _ = AdminSilentUpdater.TryUpdateAsync(_hub);
        };
        _hub.PersonUpserted += OnPersonUpserted;
        _hub.PresenceChanged += OnPresence;
        _hub.PersonRemoved += OnPersonRemoved;
        _hub.PeopleSnapshot += OnSnapshot;

        Loaded += async (_, _) => await BootstrapAsync();
    }

    private async Task BootstrapAsync()
    {
        _identity.StartWithWindows = false;
        ApplyAutostart(false);
        LocalStore.EnsureHardwareIdentity(_identity);
        LocalStore.Save(AppName, _identity);
        AppFileLog.Info(AppName,
            $"start version={AppVersion.Current} personId={_identity.PersonId} name={_identity.FullName} machine={_identity.MachineId}");

        var url = await ResolveServerUrlAsync();
        if (url is null)
        {
            AppFileLog.Warn(AppName, "server not found");
            SetupStatus.Text = "Servidor não encontrado na LAN.";
            SetupPanel.Visibility = Visibility.Visible;
            return;
        }

        if (string.IsNullOrWhiteSpace(_identity.FullName))
        {
            try
            {
                await _hub.ConnectAsync(url);
                var known = await _hub.FindByMachineAsync(
                    AppConstants.MachineIdForRole(_identity.MachineId, asAdmin: true),
                    _identity.MachineGuid);
                if (known is not null && known.IsAdmin)
                {
                    _identity.FullName = known.FullName;
                    _identity.SectorName = known.SectorName;
                    _identity.PersonId = known.Id;
                    LocalStore.Save(AppName, _identity);
                }
                else
                {
                    SetupPanel.Visibility = Visibility.Visible;
                    return;
                }
            }
            catch
            {
                SetupPanel.Visibility = Visibility.Visible;
                return;
            }
        }

        SetupPanel.Visibility = Visibility.Collapsed;
        HelloText.Text = $"OLÁ, {_identity.FullName}".ToUpperInvariant();
        if (_startInBackground)
            StayInTray();
        else
        {
            WindowState = WindowState.Normal;
            Show();
        }

        try
        {
            if (!_hub.IsConnected)
                await _hub.ConnectAsync(url);

            var me = await _hub.RegisterAsync(
                RegisterRequestFactory.FromIdentity(
                    _identity, _identity.FullName!, AppConstants.AdminSectorName, asAdmin: true, reassociate: true),
                AppVersion.Current);
            _identity.PersonId = me.Id;
            _identity.FullName = me.FullName;
            _identity.LastIpAddress = me.LastIpAddress ?? _identity.LastIpAddress;
            _identity.HostName = me.HostName ?? _identity.HostName;
            LocalStore.Save(AppName, _identity);
            AppFileLog.Info(AppName,
                $"online personId={me.Id} name={me.FullName} machine={me.MachineId} url={url}");
            _ = AdminSilentUpdater.TryUpdateAsync(_hub);
            if (_startInBackground)
                StayInTray();
        }
        catch (Exception ex)
        {
            AppFileLog.Error(AppName, "bootstrap fail: " + HubError.Describe(ex));
            SetupStatus.Text = "Falha ao conectar: " + HubError.Describe(ex);
            SetupPanel.Visibility = Visibility.Visible;
            Show();
            WindowState = WindowState.Normal;
        }
    }

    private void StayInTray()
    {
        ShowInTaskbar = false;
        WindowState = WindowState.Minimized;
        Hide();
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
        if (string.IsNullOrWhiteSpace(name))
        {
            SetupStatus.Text = "Informe o nome completo.";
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
            var me = await _hub.RegisterAsync(
                RegisterRequestFactory.FromIdentity(
                    _identity, name, AppConstants.AdminSectorName, asAdmin: true, reassociate: true),
                AppVersion.Current);

            _identity.FullName = me.FullName;
            _identity.SectorName = me.SectorName;
            _identity.PersonId = me.Id;
            _identity.LastIpAddress = me.LastIpAddress ?? _identity.LastIpAddress;
            _identity.HostName = me.HostName ?? _identity.HostName;
            _identity.StartWithWindows = false;
            LocalStore.Save(AppName, _identity);
            ApplyAutostart(false);

            HelloText.Text = $"OLÁ, {me.FullName}".ToUpperInvariant();
            SetupPanel.Visibility = Visibility.Collapsed;
            WindowState = WindowState.Normal;
            Show();
            _ = AdminSilentUpdater.TryUpdateAsync(_hub);
        }
        catch (Exception ex)
        {
            SetupStatus.Text = HubError.Describe(ex);
        }
    }

    private void OnSnapshot(IReadOnlyList<PersonDto> people) =>
        Dispatcher.Invoke(() => Rebuild(people));

    private void OnPersonUpserted(PersonDto person) =>
        Dispatcher.Invoke(() => UpsertPerson(person));

    private void OnPersonRemoved(int personId) =>
        Dispatcher.Invoke(() => RemovePersonFromUi(personId));

    private void OnPresence(int personId, bool online) =>
        Dispatcher.Invoke(() =>
        {
            if (_people.TryGetValue(personId, out var card))
            {
                card.IsOnline = online;
                if (!online)
                    card.IsAvailable = false;
            }
        });

    private void OnCallStatus(CallStatusDto status) =>
        Dispatcher.Invoke(() =>
        {
            if (!_people.TryGetValue(status.ToPersonId, out var card))
                return;

            card.ApplyStatus(status);
            if (CallAbortRules.ClearsWaiting(status.Status) &&
                ReferenceEquals(_responseOverlayCard, card))
            {
                HideResponseOverlay();
                return;
            }

            if (status.Status != "seen")
                return;

            ShowResponseOverlay(card);
        });

    private async void AbortPerson_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: PersonCardVm card })
            return;
        if (_identity.PersonId is null)
            return;

        await AbortPeopleAsync([card.Id]);
    }

    private async void AbortGroup_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: SectorGroupVm group })
            return;
        if (_identity.PersonId is null)
            return;

        var ids = group.People.Select(p => p.Id).ToArray();
        if (ids.Length == 0)
            return;

        await AbortPeopleAsync(ids);
    }

    private async Task AbortPeopleAsync(IReadOnlyList<int> toPersonIds)
    {
        if (_identity.PersonId is null || toPersonIds.Count == 0)
            return;

        try
        {
            await _hub.AbortOpenCallsAsync(_identity.PersonId.Value, toPersonIds);
            foreach (var id in toPersonIds)
            {
                if (!_people.TryGetValue(id, out var card))
                    continue;
                if (ReferenceEquals(_responseOverlayCard, card))
                    HideResponseOverlay();
                else
                    card.ClearAnswer();
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message, "Falha ao abortar");
        }
    }

    private void ShowResponseOverlay(PersonCardVm card)
    {
        // Nova resposta: limpa o azul do card anterior se ainda estiver ativo.
        if (_responseOverlayCard is not null && !ReferenceEquals(_responseOverlayCard, card))
            _responseOverlayCard.ClearAnswer();

        _responseOverlayCard = card;
        ResponseHeaderText.Text = card.ResponseHeader;
        ResponseBodyText.Text = card.ResponseBody;
        _responseOverlaySeconds = 5;
        ResponseCountdownText.Text = _responseOverlaySeconds.ToString();
        ResponseOverlay.Visibility = Visibility.Visible;

        _responseOverlayTimer?.Stop();
        _responseOverlayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _responseOverlayTimer.Tick += ResponseOverlayTimer_Tick;
        _responseOverlayTimer.Start();
    }

    private void ResponseOverlayTimer_Tick(object? sender, EventArgs e)
    {
        _responseOverlaySeconds--;
        if (_responseOverlaySeconds <= 0)
        {
            HideResponseOverlay();
            return;
        }

        ResponseCountdownText.Text = _responseOverlaySeconds.ToString();
    }

    private void HideResponseOverlay()
    {
        _responseOverlayTimer?.Stop();
        _responseOverlayTimer = null;
        ResponseOverlay.Visibility = Visibility.Collapsed;
        _responseOverlayCard?.ClearAnswer();
        _responseOverlayCard = null;
    }

    private void ResponseOverlayClose_Click(object sender, RoutedEventArgs e) =>
        HideResponseOverlay();

    private void OnIncomingCall(CallEventDto call) =>
        Dispatcher.Invoke(() =>
        {
            _ = _hub.AckCallAsync(call.CallId, seen: false);
            CallAlertPresenter.Show(call, response =>
            {
                _ = _hub.AckCallAsync(call.CallId, seen: true, response);
            });
        });

    private void OnCallDismissed(int callId) =>
        Dispatcher.Invoke(() => CallAlertPresenter.Dismiss(callId));

    private void Rebuild(IReadOnlyList<PersonDto> people)
    {
        _people.Clear();
        _sectors.Clear();
        var meId = _identity.PersonId;
        var list = people.Where(p => meId is null || p.Id != meId).ToList();

        var favIds = _identity.PersonId is int adminId
            ? AdminFavoritesStore.Load(adminId)
            : [];

        foreach (var p in list)
        {
            var card = new PersonCardVm(p);
            card.SetFavorite(favIds.Contains(p.Id));
            _people[p.Id] = card;
        }

        var favorites = list
            .Where(p => favIds.Contains(p.Id))
            .OrderBy(p => p.FullName)
            .ToList();
        if (favorites.Count > 0)
        {
            var favGroup = new SectorGroupVm("★ Favoritos", isFavorites: true);
            foreach (var p in favorites)
                favGroup.People.Add(_people[p.Id]);
            _sectors.Add(favGroup);
        }

        foreach (var group in list
                     .OrderBy(p => p.IsAdmin ? 0 : 1)
                     .ThenBy(p => p.SectorName)
                     .GroupBy(p => new { p.SectorId, p.SectorName }))
        {
            var sectorVm = new SectorGroupVm(group.Key.SectorName);
            foreach (var p in group.OrderBy(x => x.FullName, StringComparer.OrdinalIgnoreCase))
                sectorVm.People.Add(_people[p.Id]);
            _sectors.Add(sectorVm);
        }
    }

    private void RefreshFavoritesSection()
    {
        var existing = _sectors.FirstOrDefault(s => s.IsFavorites);
        if (existing is not null)
            _sectors.Remove(existing);

        if (_identity.PersonId is not int adminId)
            return;

        var favIds = AdminFavoritesStore.Load(adminId);
        foreach (var card in _people.Values)
            card.SetFavorite(favIds.Contains(card.Id));

        var favorites = _people.Values
            .Where(p => favIds.Contains(p.Id))
            .OrderBy(p => p.FullName)
            .ToList();
        if (favorites.Count == 0)
            return;

        var favGroup = new SectorGroupVm("★ Favoritos", isFavorites: true);
        foreach (var card in favorites)
            favGroup.People.Add(card);
        _sectors.Insert(0, favGroup);
    }

    private void UpsertPerson(PersonDto person)
    {
        if (_identity.PersonId is int meId && person.Id == meId)
            return;

        var fav = _identity.PersonId is int adminId && AdminFavoritesStore.IsFavorite(adminId, person.Id);

        if (_people.TryGetValue(person.Id, out var existing))
        {
            existing.Update(person);
            existing.SetFavorite(fav);
            if (!string.Equals(existing.SectorName, person.SectorName, StringComparison.Ordinal))
                Rebuild(_people.Values.Select(v => v.ToDto()).Append(person).GroupBy(p => p.Id).Select(g => g.Last()).ToList());
            else
                RefreshFavoritesSection();
            return;
        }

        var sector = _sectors.FirstOrDefault(s => !s.IsFavorites && s.Name == person.SectorName);
        if (sector is null)
        {
            sector = new SectorGroupVm(person.SectorName);
            var insertAt = person.IsAdmin ? (_sectors.Any(s => s.IsFavorites) ? 1 : 0) : _sectors.Count;
            _sectors.Insert(Math.Min(insertAt, _sectors.Count), sector);
        }

        var card = new PersonCardVm(person);
        card.SetFavorite(fav);
        _people[person.Id] = card;
        var idx = sector.People.ToList().FindIndex(p =>
            string.Compare(p.FullName, person.FullName, StringComparison.OrdinalIgnoreCase) > 0);
        if (idx < 0) sector.People.Add(card);
        else sector.People.Insert(idx, card);
        RefreshFavoritesSection();
    }

    private void RemovePersonFromUi(int personId)
    {
        if (!_people.Remove(personId, out var card))
            return;

        foreach (var sector in _sectors.ToList())
        {
            if (sector.People.Remove(card) && sector.People.Count == 0)
                _sectors.Remove(sector);
        }

        if (_identity.PersonId is int adminId)
        {
            var favs = AdminFavoritesStore.Load(adminId);
            if (favs.Remove(personId))
                AdminFavoritesStore.Save(adminId, favs);
        }
        RefreshFavoritesSection();
    }

    private static PersonCardVm? CardFromMenuItem(object sender)
    {
        if (sender is not MenuItem item)
            return null;
        if (item.DataContext is PersonCardVm fromItem)
            return fromItem;
        if (item.Parent is ContextMenu { DataContext: PersonCardVm fromMenu })
            return fromMenu;
        if (item.Parent is ContextMenu { PlacementTarget: FrameworkElement { DataContext: PersonCardVm fromTarget } })
            return fromTarget;
        return null;
    }

    private async void ForceClientUpdate_Click(object sender, RoutedEventArgs e)
    {
        var card = CardFromMenuItem(sender);
        if (card is null || _identity.PersonId is not int adminId)
            return;
        if (card.IsAdmin || !card.IsOnline)
            return;

        try
        {
            await _hub.PushClientUpdateToPersonAsync(card.Id, adminId);
            card.Update(card.ToDto() with { UpdateState = "updating", IsOnline = true });
        }
        catch { /* silencioso */ }
    }

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        var card = CardFromMenuItem(sender);
        if (card is null || _identity.PersonId is not int adminId)
            return;

        var nowFav = AdminFavoritesStore.Toggle(adminId, card.Id);
        card.SetFavorite(nowFav);
        RefreshFavoritesSection();
    }

    private async void PersonCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: PersonCardVm card })
            return;
        if (_identity.PersonId is null)
            return;
        if (card.Id == _identity.PersonId)
            return;

        IReadOnlyList<MessageTemplateDto> templates;
        try { templates = await _hub.GetTemplatesAsync(); }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message);
            return;
        }

        var urgente = templates.FirstOrDefault(t =>
            string.Equals(t.Code, "urgente", StringComparison.OrdinalIgnoreCase));
        if (urgente is null)
        {
            System.Windows.MessageBox.Show(
                "Modelo \"Urgente\" não encontrado no servidor.",
                "Comunicador Interno â€” Admin Simples");
            return;
        }

        try
        {
            await _hub.SendCallAsync(new SendCallRequest(
                _identity.PersonId.Value, card.Id, urgente.Id, null));
            card.MarkWaiting();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message, "Falha ao enviar");
        }
    }

    private void InitTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Text = "Comunicador Interno â€” Admin Simples",
            Visible = true,
            Icon = LoadAppIcon()
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                RestoreFromTray();
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Buscar atualização", null, (_, _) =>
            Dispatcher.Invoke(() => _ = CheckUpdateFromTrayAsync()));
        menu.Items.Add("Sair", null, (_, _) =>
        {
            _reallyExit = true;
            Close();
        });
        _tray.ContextMenuStrip = menu;
    }

    private async Task CheckUpdateFromTrayAsync()
    {
        try { await AdminSilentUpdater.TryUpdateAsync(_hub); }
        catch { /* silencioso */ }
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
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void RestoreFromTray() => BringToFront();

    private void FitToWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        // ~96% da área útil — cabe a grade de cards sem maximizar “duro”
        Width = Math.Max(MinWidth, wa.Width * 0.96);
        Height = Math.Max(MinHeight, wa.Height * 0.96);
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Top + (wa.Height - Height) / 2;
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
            Hide();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_reallyExit)
            return;
        e.Cancel = true;
        Hide();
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

public sealed class SectorGroupVm(string name, bool isFavorites = false) : INotifyPropertyChanged
{
    private bool _isExpanded = true;

    public string Name { get; } = name;
    public string DisplayName => Name.ToUpperInvariant();
    public bool IsFavorites { get; } = isFavorites;
    public ObservableCollection<PersonCardVm> People { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class PersonCardVm : INotifyPropertyChanged
{
    // Cores de estado bem saturadas (offline branco × online teal × espera laranja × respondido azul).
    private static readonly SolidColorBrush OfflineCard = BrushFromHex("#FFFFFF");
    private static readonly SolidColorBrush OnlineCard = BrushFromHex("#2DD4BF");
    private static readonly SolidColorBrush WaitingCard = BrushFromHex("#FF9500");
    private static readonly SolidColorBrush AnsweredCard = BrushFromHex("#0066FF");
    private static readonly SolidColorBrush LightText = BrushFromHex("#F2F5F9");
    private static readonly SolidColorBrush DarkText = BrushFromHex("#1A2332");
    private static readonly SolidColorBrush UninstalledText = BrushFromHex("#E65100");
    private static readonly SolidColorBrush OfflineText = BrushFromHex("#5B6B7C");

    private bool _isOnline;
    private bool _isAvailable;
    private string _fullName;
    private string? _nickname;
    private string? _extension;
    private string _sectorName;
    private bool _isAdmin;
    private bool _isManager;
    private string _machineId;
    private string? _appVersion;
    private string? _updateState;
    private string? _lastIp;
    private string? _hostName;
    private bool _waiting;
    private bool _answered;
    private string _responseHeader = "";
    private string _responseBody = "";
    private bool _isFavorite;
    private string _presenceLabel = "";

    public PersonCardVm(PersonDto dto)
    {
        Id = dto.Id;
        _fullName = dto.FullName;
        _nickname = string.IsNullOrWhiteSpace(dto.Nickname) ? null : dto.Nickname.Trim();
        _extension = string.IsNullOrWhiteSpace(dto.Extension) ? null : dto.Extension.Trim();
        _sectorName = dto.SectorName;
        _isAdmin = dto.IsAdmin;
        _isManager = dto.IsManager;
        _machineId = dto.MachineId;
        SectorId = dto.SectorId;
        _isOnline = dto.IsOnline;
        _isAvailable = dto.IsAvailable;
        _appVersion = dto.AppVersion;
        _updateState = NormalizeUpdateState(dto.UpdateState);
        _lastIp = dto.LastIpAddress;
        _hostName = dto.HostName;
        _presenceLabel = PresenceText(_isOnline, _isAvailable, _updateState);
    }

    public int Id { get; }
    public int SectorId { get; private set; }
    public string SectorName => _sectorName;
    public string FullName => _fullName;
    public string DisplayName =>
        (!string.IsNullOrWhiteSpace(_nickname) ? _nickname! : _fullName).ToUpperInvariant();
    public string MachineId => _machineId;
    public bool IsAdmin => _isAdmin;
    public bool IsManager => _isManager;
    public bool IsFavorite => _isFavorite;
    public string FavoriteMenuHeader => _isFavorite ? "Remover dos favoritos" : "Favoritar";
    public string FavoriteGlyph => "★";
    public Visibility FavoriteGlyphVisibility => _isFavorite ? Visibility.Visible : Visibility.Collapsed;

    public void SetFavorite(bool value)
    {
        if (_isFavorite == value) return;
        _isFavorite = value;
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteMenuHeader));
        OnPropertyChanged(nameof(FavoriteGlyphVisibility));
    }

    public string ResponseHeader => _responseHeader;
    public string ResponseBody => _responseBody;
    public Visibility ResponseVisible =>
        _answered ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AbortButtonVisibility =>
        _waiting ? Visibility.Visible : Visibility.Collapsed;

    public System.Windows.Media.Brush CardBackground
    {
        get
        {
            if (_answered) return AnsweredCard;
            if (_waiting) return WaitingCard;
            return _isOnline ? OnlineCard : OfflineCard;
        }
    }

    public System.Windows.Media.Brush PrimaryTextBrush
    {
        get
        {
            if (CardBackground is not SolidColorBrush solid) return DarkText;
            var c = solid.Color;
            var light = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0 > 0.55;
            return light ? DarkText : LightText;
        }
    }

    public bool IsOnline
    {
        get => _isOnline;
        set
        {
            if (_isOnline == value) return;
            _isOnline = value;
            if (!value) _isAvailable = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAvailable));
            RefreshPresenceLabel();
            NotifyChrome();
        }
    }

    public bool IsAvailable
    {
        get => _isAvailable;
        set
        {
            if (_isAvailable == value) return;
            _isAvailable = value;
            OnPropertyChanged();
            RefreshPresenceLabel();
        }
    }

    public string PresenceLabel
    {
        get => _presenceLabel;
        private set
        {
            if (_presenceLabel == value) return;
            _presenceLabel = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PresenceLabelVisibility));
            OnPropertyChanged(nameof(PresenceTextBrush));
        }
    }

    public Visibility PresenceLabelVisibility =>
        string.Equals(_updateState, "uninstalled", StringComparison.Ordinal)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public System.Windows.Media.Brush PresenceTextBrush =>
        string.Equals(_updateState, "uninstalled", StringComparison.Ordinal)
            ? UninstalledText
            : OfflineText;

    public void MarkWaiting()
    {
        _answered = false;
        _waiting = true;
        _responseHeader = "";
        _responseBody = "";
        OnPropertyChanged(nameof(ResponseHeader));
        OnPropertyChanged(nameof(ResponseBody));
        OnPropertyChanged(nameof(ResponseVisible));
        NotifyChrome();
    }

    public void ApplyStatus(CallStatusDto status)
    {
        if (CallAbortRules.ClearsWaiting(status.Status))
        {
            ClearAnswer();
            return;
        }

        if (status.Status != "seen") return;

        _waiting = false;
        _answered = true;
        var who = !string.IsNullOrWhiteSpace(status.ResponderName) ? status.ResponderName! : _fullName;
        _responseHeader = $"{who} respondeu:".ToUpperInvariant();
        _responseBody = (!string.IsNullOrWhiteSpace(status.Response) ? status.Response! : "Respondido")
            .ToUpperInvariant();
        OnPropertyChanged(nameof(ResponseHeader));
        OnPropertyChanged(nameof(ResponseBody));
        OnPropertyChanged(nameof(ResponseVisible));
        NotifyChrome();
    }

    public void ClearAnswer()
    {
        _answered = false;
        _waiting = false;
        _responseHeader = "";
        _responseBody = "";
        OnPropertyChanged(nameof(ResponseHeader));
        OnPropertyChanged(nameof(ResponseBody));
        OnPropertyChanged(nameof(ResponseVisible));
        NotifyChrome();
    }

    private void NotifyChrome()
    {
        OnPropertyChanged(nameof(CardBackground));
        OnPropertyChanged(nameof(PrimaryTextBrush));
        OnPropertyChanged(nameof(AbortButtonVisibility));
    }

    public void Update(PersonDto dto)
    {
        _fullName = dto.FullName;
        _nickname = string.IsNullOrWhiteSpace(dto.Nickname) ? null : dto.Nickname.Trim();
        _extension = string.IsNullOrWhiteSpace(dto.Extension) ? null : dto.Extension.Trim();
        _sectorName = dto.SectorName;
        _isAdmin = dto.IsAdmin;
        _isManager = dto.IsManager;
        _machineId = dto.MachineId;
        SectorId = dto.SectorId;
        _appVersion = dto.AppVersion;
        _updateState = NormalizeUpdateState(dto.UpdateState);
        _lastIp = dto.LastIpAddress;
        _hostName = dto.HostName;
        _isOnline = dto.IsOnline;
        _isAvailable = dto.IsAvailable;
        OnPropertyChanged(nameof(IsOnline));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(FullName));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(SectorName));
        RefreshPresenceLabel();
        NotifyChrome();
    }

    public PersonDto ToDto() =>
        new(Id, FullName, MachineId, SectorId, SectorName, IsAdmin, IsOnline, _appVersion, _updateState,
            _lastIp, _hostName, IsManager, IsAvailable, _nickname, _extension);

    private void RefreshPresenceLabel() =>
        PresenceLabel = PresenceText(_isOnline, _isAvailable, _updateState);

    private static string? NormalizeUpdateState(string? state)
    {
        if (string.IsNullOrWhiteSpace(state)) return "ok";
        return state.Trim().ToLowerInvariant();
    }

    private static string PresenceText(bool online, bool available, string? updateState) =>
        updateState switch
        {
            "uninstalled" => "DESINSTALADO",
            _ when online => "ONLINE",
            _ => "OFFLINE"
        };

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static SolidColorBrush BrushFromHex(string hex)
    {
        try
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            if (brush.CanFreeze) brush.Freeze();
            return brush;
        }
        catch { return OfflineCard; }
    }
}
