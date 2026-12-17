using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ComunicadorInterno.Shared;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ComunicadorInterno.Admin;

public partial class MainWindow : Window
{
    private const string AppName = "Admin";
    private const string TaskName = "ComunicadorInternoAdmin";

    private readonly LocalIdentity _identity;
    private readonly HubClient _hub = new() { LogApp = AppName };
    private readonly LanDiscoveryListener _discovery = new();
    private readonly ObservableCollection<SectorGroupVm> _sectors = [];
    private readonly Dictionary<int, PersonCardVm> _people = new();
    private Forms.NotifyIcon? _tray;
    private bool _reallyExit;
    private readonly bool _startInBackground;
    private string _connectionStatus = "desconectado";
    private SettingsWindow? _settingsWindow;
    private string _sideHistoryRange = "day";
    private int _sideHistoryLoading;
    private IReadOnlyList<CallHistoryItemDto> _sideHistoryRaw = [];
    private string _sideHistoryTypeFilter = "";
    private string _sideHistorySectorFilter = "";
    private bool _sideHistoryTypeComboReady;
    private bool _sideHistorySectorComboReady;

    public MainWindow(bool startInBackground = false)
    {
        _startInBackground = startInBackground;
        InitializeComponent();
        _identity = LocalStore.Load(AppName);
        SectorList.ItemsSource = _sectors;
        StartWithWindowsCheck.IsChecked = _identity.StartWithWindows;
        ApplyGridDisplayPrefs();

        InitTray();
        SourceInitialized += (_, _) =>
            NativeWindowChrome.TryEnableRoundedCorners(new System.Windows.Interop.WindowInteropHelper(this).Handle);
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
        _hub.ConnectionStateChanged += s => Dispatcher.Invoke(() =>
        {
            _connectionStatus = s;
            _settingsWindow?.SetConnectionStatus(s);
        });

        Loaded += async (_, _) => await BootstrapAsync();
    }

    private async Task BootstrapAsync()
    {
        ApplyAutostart(_identity.StartWithWindows);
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

        // Sem nome local: tenta recuperar pelo MAC no servidor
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
        HelloText.Text = $"Olá, {_identity.FullName}";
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

            // Register por MAC (atualiza IP) — se PersonId fantasma, Register recria vínculo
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
            _ = RefreshVersionFooterAsync();
            _ = RefreshSideHistoryAsync();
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
            _identity.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
            LocalStore.Save(AppName, _identity);
            ApplyAutostart(_identity.StartWithWindows);

            HelloText.Text = $"Olá, {me.FullName}";
            SetupPanel.Visibility = Visibility.Collapsed;
            WindowState = WindowState.Normal;
            Show();
            _ = RefreshVersionFooterAsync();
            _ = RefreshSideHistoryAsync();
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
        Dispatcher.Invoke(() =>
        {
            if (_identity.PersonId == personId)
                HandleSelfRemoved();
            else
                RemovePersonFromUi(personId);
        });

    private void HandleSelfRemoved()
    {
        _identity.PersonId = null;
        _identity.FullName = null;
        _identity.SectorName = null;
        LocalStore.Save(AppName, _identity);

        _people.Clear();
        _sectors.Clear();
        NameBox.Text = "";
        HelloText.Text = "";
        SetupStatus.Text = "Informe o nome completo para entrar novamente.";
        SetupPanel.Visibility = Visibility.Visible;
        WindowState = WindowState.Normal;
        Show();
        Activate();
        _ = DisposeHubAsync();
    }

    private async Task DisposeHubAsync()
    {
        try { await _hub.DisposeAsync(); }
        catch { /* ignore */ }
    }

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
            if (_people.TryGetValue(status.ToPersonId, out var card))
                card.ApplyStatus(status);
            _ = RefreshSideHistoryAsync();
        });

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

        var favIds = _identity.PersonId is int adminId
            ? AdminFavoritesStore.Load(adminId)
            : [];

        foreach (var p in people)
        {
            var card = new PersonCardVm(p);
            card.SetFavorite(favIds.Contains(p.Id));
            _people[p.Id] = card;
        }

        // Favoritos deste perfil de ADM — no topo
        var favorites = people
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

        foreach (var group in people
                     .OrderBy(p => p.IsAdmin ? 0 : 1)
                     .ThenBy(p => p.SectorName)
                     .GroupBy(p => new { p.SectorId, p.SectorName }))
        {
            var sectorVm = new SectorGroupVm(group.Key.SectorName);
            foreach (var p in group
                         .OrderByDescending(x => x.IsAvailable)
                         .ThenByDescending(x => x.IsOnline)
                         .ThenBy(x => x.FullName))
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
        var fav = _identity.PersonId is int adminId && AdminFavoritesStore.IsFavorite(adminId, person.Id);

        if (_people.TryGetValue(person.Id, out var existing))
        {
            existing.Update(person);
            existing.SetFavorite(fav);
            if (!string.Equals(existing.SectorName, person.SectorName, StringComparison.Ordinal))
                Rebuild(_people.Values.Select(v => v.ToDto()).GroupBy(p => p.Id).Select(g => g.Last()).ToList());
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
        var idx = sector.People.ToList().FindIndex(p => string.Compare(p.FullName, person.FullName, StringComparison.OrdinalIgnoreCase) > 0);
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

    private async void EditPersonName_Click(object sender, RoutedEventArgs e)
    {
        var card = CardFromMenuItem(sender);
        if (card is null || _identity.PersonId is not int adminId)
            return;

        var dialog = new EditNameDialog(card.FullName, card.Nickname, card.Extension) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var updated = await _hub.RenamePersonAsync(card.Id, dialog.ResultName, adminId);
            updated = await _hub.SetPersonNicknameAsync(card.Id, dialog.ResultNickname, adminId);
            updated = await _hub.SetPersonExtensionAsync(card.Id, dialog.ResultExtension, adminId);
            UpsertPerson(updated);
            if (updated.Id == _identity.PersonId)
            {
                _identity.FullName = updated.FullName;
                LocalStore.Save(AppName, _identity);
                HelloText.Text = $"Olá, {updated.FullName}";
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(HubError.Describe(ex), "Comunicador Interno — Admin");
        }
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

    private async void RemovePerson_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: PersonCardVm card })
            return;
        if (_identity.PersonId is null)
            return;

        var removingSelf = card.Id == _identity.PersonId;
        var confirm = System.Windows.MessageBox.Show(
            removingSelf
                ? $"Tem certeza que deseja remover a si mesmo ({card.FullName})?\n\n" +
                  "Você será desconectado e precisará informar o nome novamente para entrar."
                : $"Tem certeza que deseja remover {card.FullName}?\n\n" +
                  "O colaborador some do painel e só volta após novo cadastro ou reinstalação do cliente.",
            "Confirmar exclusão",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            await _hub.RemovePersonAsync(card.Id, _identity.PersonId.Value);
            if (removingSelf)
                HandleSelfRemoved();
            else
                RemovePersonFromUi(card.Id);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message, "Comunicador Interno — Admin");
        }
    }

    private async void PersonCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && FindAncestorButton(src) is not null)
            return;
        if (sender is not FrameworkElement { Tag: PersonCardVm card })
            return;
        if (_identity.PersonId is null)
            return;
        if (card.Id == _identity.PersonId)
        {
            System.Windows.MessageBox.Show("Não é possível enviar mensagem para si mesmo.", "Comunicador Interno — Admin");
            return;
        }

        IReadOnlyList<MessageTemplateDto> templates;
        try { templates = await _hub.GetTemplatesAsync(); }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message);
            return;
        }

        var dialog = new SendMessageDialog(card.FullName, templates) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedTemplate is null)
            return;

        try
        {
            card.StatusLabel = "Enviando...";
            card.DetailLabel = "";
            var evt = await _hub.SendCallAsync(new SendCallRequest(
                _identity.PersonId.Value, card.Id, dialog.SelectedTemplate.Id, null));
            card.ApplyOutgoing(evt);
            _ = RefreshSideHistoryAsync();
        }
        catch (Exception ex)
        {
            card.StatusLabel = "Erro ao enviar";
            card.DetailLabel = ex.Message;
            System.Windows.MessageBox.Show(ex.Message, "Falha ao enviar");
        }
    }

    private async void SideHistoryFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string range })
            return;
        _sideHistoryRange = range;
        await RefreshSideHistoryAsync();
    }

    private void SideHistoryTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_sideHistoryTypeComboReady)
            return;
        _sideHistoryTypeFilter = SideHistoryTypeCombo.SelectedItem as string ?? "";
        if (_sideHistoryTypeFilter is "Tipo" or "")
            _sideHistoryTypeFilter = "";
        ApplySideHistoryFilter();
    }

    private void SideHistorySectorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_sideHistorySectorComboReady)
            return;
        _sideHistorySectorFilter = SideHistorySectorCombo.SelectedItem as string ?? "";
        if (_sideHistorySectorFilter is "Setor" or "")
            _sideHistorySectorFilter = "";
        PopulateSideHistoryTypeCombo(_sideHistoryRaw);
        ApplySideHistoryFilter();
    }

    private async Task RefreshSideHistoryAsync()
    {
        if (!_hub.IsConnected)
            return;
        if (Interlocked.Exchange(ref _sideHistoryLoading, 1) == 1)
            return;

        try
        {
            HighlightSideHistoryFilter();
            SideHistoryHint.Text = "...";
            _sideHistoryRaw = EnrichSideHistorySectors(await _hub.GetSolicitationsAsync(_sideHistoryRange));
            PopulateSideHistorySectorCombo(_sideHistoryRaw);
            PopulateSideHistoryTypeCombo(_sideHistoryRaw);
            ApplySideHistoryFilter();
        }
        catch
        {
            SideHistoryHint.Text = _sideHistoryRange == "week" ? "Semana" : "Hoje";
        }
        finally
        {
            Interlocked.Exchange(ref _sideHistoryLoading, 0);
        }
    }

    private IReadOnlyList<CallHistoryItemDto> EnrichSideHistorySectors(IReadOnlyList<CallHistoryItemDto> items)
    {
        if (items.Count == 0)
            return items;

        var sectorByName = _people.Values
            .GroupBy(p => p.FullName.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().SectorName, StringComparer.OrdinalIgnoreCase);

        return items.Select(item =>
        {
            if (!string.IsNullOrWhiteSpace(item.ToSectorName))
                return item;
            var toName = item.ToName?.Trim() ?? "";
            if (toName.Length > 0 && sectorByName.TryGetValue(toName, out var sector)
                && !string.IsNullOrWhiteSpace(sector))
                return item with { ToSectorName = sector };
            return item;
        }).ToList();
    }

    private void PopulateSideHistorySectorCombo(IReadOnlyList<CallHistoryItemDto> items)
    {
        _sideHistorySectorComboReady = false;
        var previous = _sideHistorySectorFilter;
        var sectors = items
            .Select(i => i.ToSectorName?.Trim() ?? "")
            .Concat(_people.Values.Select(p => p.SectorName?.Trim() ?? ""))
            .Concat(_sectors.Where(s => !s.IsFavorites).Select(s => s.Name?.Trim() ?? ""))
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var options = new List<string> { "Setor" };
        options.AddRange(sectors);
        SideHistorySectorCombo.ItemsSource = options;

        var select = string.IsNullOrWhiteSpace(previous)
            ? "Setor"
            : options.FirstOrDefault(o => string.Equals(o, previous, StringComparison.OrdinalIgnoreCase))
              ?? "Setor";
        SideHistorySectorCombo.SelectedItem = select;
        _sideHistorySectorFilter = select is "Setor" ? "" : select;
        _sideHistorySectorComboReady = true;
    }

    private void PopulateSideHistoryTypeCombo(IReadOnlyList<CallHistoryItemDto> items)
    {
        _sideHistoryTypeComboReady = false;
        var previous = _sideHistoryTypeFilter;
        IEnumerable<CallHistoryItemDto> scoped = items;
        if (!string.IsNullOrWhiteSpace(_sideHistorySectorFilter))
        {
            scoped = scoped.Where(i =>
                string.Equals(i.ToSectorName?.Trim(), _sideHistorySectorFilter, StringComparison.OrdinalIgnoreCase));
        }
        var types = scoped
            .Select(i => i.MessageTitle?.Trim() ?? "")
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var options = new List<string> { "Tipo" };
        options.AddRange(types);
        SideHistoryTypeCombo.ItemsSource = options;

        var select = string.IsNullOrWhiteSpace(previous)
            ? "Tipo"
            : options.FirstOrDefault(o => string.Equals(o, previous, StringComparison.OrdinalIgnoreCase))
              ?? "Tipo";
        SideHistoryTypeCombo.SelectedItem = select;
        _sideHistoryTypeFilter = select is "Tipo" ? "" : select;
        _sideHistoryTypeComboReady = true;
    }

    private void ApplySideHistoryFilter()
    {
        IEnumerable<CallHistoryItemDto> query = _sideHistoryRaw;
        if (!string.IsNullOrWhiteSpace(_sideHistorySectorFilter))
        {
            query = query.Where(i =>
                string.Equals(i.ToSectorName?.Trim(), _sideHistorySectorFilter, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(_sideHistoryTypeFilter))
        {
            query = query.Where(i =>
                string.Equals(i.MessageTitle?.Trim(), _sideHistoryTypeFilter, StringComparison.OrdinalIgnoreCase));
        }

        // Quem respondeu "Pode passar" mais recentemente fica no topo
        var filtered = query
            .OrderByDescending(IsPodePassarResponse)
            .ThenByDescending(i => i.SeenAt ?? i.SentAt)
            .Select(SolicitationRowVm.From)
            .ToList();

        SideHistoryList.ItemsSource = filtered;
        SideHistoryEmpty.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var period = _sideHistoryRange == "week" ? "Semana" : "Hoje";
        SideHistoryHint.Text = $"{period} · {filtered.Count}";
    }

    private static bool IsPodePassarResponse(CallHistoryItemDto item) =>
        !string.IsNullOrWhiteSpace(item.ResponseText)
        && item.ResponseText.Contains("pode passar", StringComparison.OrdinalIgnoreCase);

    private void HighlightSideHistoryFilter()
    {
        StyleSideFilter(SideBtnDay, _sideHistoryRange == "day");
        StyleSideFilter(SideBtnWeek, _sideHistoryRange == "week");
    }

    private static void StyleSideFilter(System.Windows.Controls.Button btn, bool active)
    {
        if (active)
        {
            btn.Background = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("AccentBrush");
            btn.Foreground = System.Windows.Media.Brushes.White;
            btn.BorderThickness = new Thickness(0);
        }
        else
        {
            btn.Background = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("BgBrush");
            btn.Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("TextBrush");
            btn.BorderThickness = new Thickness(0);
        }
    }

    private static System.Windows.Controls.Button? FindAncestorButton(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is System.Windows.Controls.Button button)
                return button;
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void InitTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Text = "Comunicador Interno — Admin",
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
        menu.Items.Add("Atualizar clients agora (manual)", null, (_, _) =>
            Dispatcher.Invoke(() => _ = PushClientUpdateFromTrayAsync()));
        menu.Items.Add("Sair", null, (_, _) =>
        {
            _reallyExit = true;
            Close();
        });
        _tray.ContextMenuStrip = menu;
    }

    private async Task PushClientUpdateFromTrayAsync()
    {
        try
        {
            if (_identity.PersonId is not int adminId) return;
            if (!_hub.IsConnected)
            {
                var url = await ResolveServerUrlAsync();
                if (url is null) return;
                await _hub.ConnectAsync(url);
            }
            await _hub.PushClientUpdateAsync(adminId);
        }
        catch { /* silencioso */ }
    }

    private async Task CheckUpdateFromTrayAsync()
    {
        try
        {
            await AdminSilentUpdater.TryUpdateAsync(_hub);
            await RefreshVersionFooterAsync();
        }
        catch { /* silencioso */ }
    }

    private async Task RefreshVersionFooterAsync()
    {
        var current = AppVersion.Current;
        var updateAvailable = false;
        string? tip = null;

        try
        {
            var newer = await ReleaseUpdate.TryGetNewerGitHubAsync(current);
            if (newer is not null)
            {
                updateAvailable = true;
                tip = $"Atualizar para {newer.Version}";
            }
        }
        catch
        {
            // footer best-effort
        }

        Dispatcher.Invoke(() =>
        {
            VersionFooterText.Text = "v" + current;
            VersionUpdateButton.Visibility = updateAvailable ? Visibility.Visible : Visibility.Collapsed;
            VersionUpdateButton.ToolTip = tip ?? "Nova versão disponível — clique para atualizar";
        });
    }

    private async void VersionUpdate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await AdminSilentUpdater.TryUpdateAsync(_hub);
            await RefreshVersionFooterAsync();
        }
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
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void RestoreFromTray() => BringToFront();

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_identity, AppName, _connectionStatus, ApplyAutostart, ApplyGridDisplayPrefs)
        {
            Owner = this
        };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.ShowDialog();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            TitleMaximize_Click(sender, e);
            return;
        }
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void TitleMinimize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void TitleMaximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void TitleClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
            Hide();

        var maximized = WindowState == WindowState.Maximized;
        TitleMaximizeGlyph.Text = maximized ? "❐" : "☐";
        TitleMaximizeButton.ToolTip = maximized ? "Restaurar" : "Maximizar";
        RootChromeBorder.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(12);
        RootChromeBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        TitleBarBorder.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(12, 12, 0, 0);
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

    private void ApplyGridDisplayPrefs()
    {
        PersonCardVm.SetGridDisplayPrefs(
            _identity.ShowEquipmentOnGrid, _identity.ShowClientVersionOnGrid, _identity.ShowExtensionOnGrid);
        foreach (var card in _people.Values)
            card.NotifyGridDisplayChanged();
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

public sealed class SectorGroupVm(string name, bool isFavorites = false)
{
    public string Name { get; } = name;
    public bool IsFavorites { get; } = isFavorites;
    public ObservableCollection<PersonCardVm> People { get; } = [];
}

public sealed class PersonCardVm : INotifyPropertyChanged
{
    private static readonly SolidColorBrush OfflineCard = BrushFromHex("#FFFFFF");
    private static readonly SolidColorBrush OnlineCard = BrushFromHex("#E6F7EF");
    private static readonly SolidColorBrush WaitingFooter = BrushFromHex("#F5C542");
    private static readonly SolidColorBrush AnsweredFooter = BrushFromHex("#2F6FED");
    private static readonly SolidColorBrush DefaultBorder = BrushFromHex("#D5DCE6");
    private static readonly SolidColorBrush DarkText = BrushFromHex("#1A2332");
    private static readonly SolidColorBrush LightText = BrushFromHex("#F2F5F9");
    private static readonly SolidColorBrush DarkMuted = BrushFromHex("#5B6B7C");
    private static readonly SolidColorBrush OnlineOnLight = BrushFromHex("#0A6B45");
    private static readonly SolidColorBrush OfflineOnLight = BrushFromHex("#5B6B7C");
    private static readonly SolidColorBrush UninstalledOnLight = BrushFromHex("#B45309");

    private bool _isOnline;
    private bool _isAvailable;
    private string _statusLabel;
    private string _detailLabel = "";
    private string _presenceLabel;
    private string _fullName;
    private string? _nickname;
    private string? _extension;
    private string _sectorName;
    private bool _isAdmin;
    private bool _isManager;
    private string _machineId;
    private bool _waiting;
    private bool _answered;
    private string? _updateState;
    private string? _appVersion;
    private string? _lastIp;
    private string? _hostName;
    private bool _isFavorite;
    private System.Windows.Threading.DispatcherTimer? _statusClearTimer;
    private static bool _showEquipmentOnGrid;
    private static bool _showClientVersionOnGrid;
    private static bool _showExtensionOnGrid;

    public static void SetGridDisplayPrefs(bool showEquipment, bool showClientVersion, bool showExtension)
    {
        _showEquipmentOnGrid = showEquipment;
        _showClientVersionOnGrid = showClientVersion;
        _showExtensionOnGrid = showExtension;
    }

    public void NotifyGridDisplayChanged()
    {
        OnPropertyChanged(nameof(EquipmentVisibility));
        OnPropertyChanged(nameof(VersionVisibility));
        OnPropertyChanged(nameof(ExtensionVisibility));
    }

    public PersonCardVm(PersonDto dto)
    {
        Id = dto.Id;
        _fullName = dto.FullName;
        _nickname = NullIfEmpty(dto.Nickname);
        _extension = NullIfEmpty(dto.Extension);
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
        _statusLabel = "";
        _detailLabel = "";
    }

    public int Id { get; }
    public int SectorId { get; private set; }
    public string SectorName => _sectorName;
    public string FullName => _fullName;
    public string? Nickname => _nickname;
    public string? Extension => _extension;
    public string DisplayName => _fullName.ToUpperInvariant();
    public string NicknameLabel => _nickname ?? "";
    public Visibility NicknameVisibility =>
        !string.IsNullOrWhiteSpace(_nickname) ? Visibility.Visible : Visibility.Collapsed;
    public string ExtensionLabel =>
        string.IsNullOrWhiteSpace(_extension) ? "" : $"Ramal {_extension}";
    public Visibility ExtensionVisibility =>
        _showExtensionOnGrid && !string.IsNullOrWhiteSpace(_extension)
            ? Visibility.Visible
            : Visibility.Collapsed;
    public string MachineId => _machineId;
    public bool IsAdmin => _isAdmin;
    public bool IsManager => _isManager;
    public bool IsFavorite => _isFavorite;
    public string FavoriteMenuHeader => _isFavorite ? "Remover dos favoritos" : "Favoritar";
    public string FavoriteGlyph => "★";
    public Visibility FavoriteGlyphVisibility => _isFavorite ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ManagerBadgeVisibility =>
        !_isAdmin && _isManager ? Visibility.Visible : Visibility.Collapsed;

    public void SetFavorite(bool value)
    {
        if (_isFavorite == value) return;
        _isFavorite = value;
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteMenuHeader));
        OnPropertyChanged(nameof(FavoriteGlyphVisibility));
    }

    public string EquipmentLabel
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(_lastIp))
                parts.Add(_lastIp!);
            if (!string.IsNullOrWhiteSpace(_hostName))
                parts.Add(_hostName!);
            return parts.Count == 0 ? "" : string.Join(" · ", parts);
        }
    }

    public Visibility EquipmentVisibility =>
        _showEquipmentOnGrid && EquipmentLabel.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public System.Windows.Media.Brush CardBodyBackground =>
        _isOnline ? OnlineCard : OfflineCard;

    /// <summary>Compat: bindings antigos / NotifyCardChrome.</summary>
    public System.Windows.Media.Brush CardBackground => CardBodyBackground;

    /// <summary>Preenche os cantos inferiores arredondados com a cor do rodapé.</summary>
    public System.Windows.Media.Brush CardShellBackground =>
        HasStatusFooter ? StatusFooterBrush : CardBodyBackground;

    public CornerRadius BodyCornerRadius =>
        HasStatusFooter ? new CornerRadius(14, 14, 0, 0) : new CornerRadius(14);

    private bool HasStatusFooter =>
        (_waiting || _answered) && !string.IsNullOrWhiteSpace(_statusLabel);

    public System.Windows.Media.Brush StatusFooterBrush
    {
        get
        {
            if (_answered) return AnsweredFooter;
            if (_waiting) return WaitingFooter;
            return WaitingFooter;
        }
    }

    public System.Windows.Media.Brush StatusFooterTextBrush =>
        _answered ? LightText : DarkText;

    public System.Windows.Media.Brush CardBorderBrush
    {
        get
        {
            if (_answered) return AnsweredFooter;
            if (_waiting) return WaitingFooter;
            return DefaultBorder;
        }
    }

    public System.Windows.Media.Brush PrimaryTextBrush => DarkText;

    public System.Windows.Media.Brush MutedTextBrush => DarkMuted;

    public System.Windows.Media.Brush PresenceTextBrush =>
        string.Equals(_updateState, "uninstalled", StringComparison.Ordinal)
            ? UninstalledOnLight
            : _isOnline ? OnlineOnLight : OfflineOnLight;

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
            NotifyCardChrome();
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
        private set { if (_presenceLabel == value) return; _presenceLabel = value; OnPropertyChanged(); }
    }

    public string VersionLabel
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_appVersion))
                return "";
            var v = _appVersion.Trim();
            return v.StartsWith('v') || v.StartsWith('V') ? v : "v" + v;
        }
    }

    public Visibility VersionVisibility =>
        _showClientVersionOnGrid && !string.IsNullOrWhiteSpace(_appVersion)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string StatusLabel
    {
        get => _statusLabel;
        set
        {
            if (_statusLabel == value) return;
            _statusLabel = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusVisibility));
            if (string.IsNullOrWhiteSpace(value))
                StopStatusClearTimer();
            else
                ArmStatusClearTimer();
        }
    }

    public Visibility StatusVisibility =>
        string.IsNullOrWhiteSpace(_statusLabel) ? Visibility.Collapsed : Visibility.Visible;

    public string DetailLabel
    {
        get => _detailLabel;
        set { if (_detailLabel == value) return; _detailLabel = value; OnPropertyChanged(); }
    }

    public void ApplyOutgoing(CallEventDto evt)
    {
        MarkWaiting();
        StatusLabel = $"Enviada: {evt.MessageTitle}";
        DetailLabel = "";
    }

    public void ApplyStatus(CallStatusDto status)
    {
        var title = string.IsNullOrWhiteSpace(status.MessageTitle) ? "Mensagem" : status.MessageTitle;
        DetailLabel = "";

        switch (status.Status)
        {
            case "sent":
            case "delivered":
            case "offline":
            case "unavailable":
                MarkWaiting();
                StatusLabel = status.Status switch
                {
                    "delivered" => $"Entregue: {title}",
                    "offline" => $"Offline: {title}",
                    "unavailable" => $"Indisponível: {title}",
                    _ => $"Enviada: {title}"
                };
                break;
            case "superseded":
                _answered = false;
                _waiting = false;
                StatusLabel = $"Substituída: {title}";
                break;
            case "seen":
                MarkAnswered();
                StatusLabel = !string.IsNullOrWhiteSpace(status.Response)
                    ? (!string.IsNullOrWhiteSpace(status.ResponderName)
                        ? $"{status.ResponderName}: {status.Response}"
                        : $"Resposta: {status.Response}")
                    : $"Vista: {title}";
                break;
            default:
                StatusLabel = status.Status;
                break;
        }

        NotifyCardChrome();
    }

    private void MarkWaiting()
    {
        _answered = false;
        _waiting = true;
        NotifyCardChrome();
    }

    private void MarkAnswered()
    {
        _waiting = false;
        _answered = true;
        NotifyCardChrome();
    }

    private void ClearCallHighlight()
    {
        if (!_waiting && !_answered) return;
        _waiting = false;
        _answered = false;
        NotifyCardChrome();
    }

    private void ArmStatusClearTimer()
    {
        if (_statusClearTimer is null)
        {
            _statusClearTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMinutes(5)
            };
            _statusClearTimer.Tick += (_, _) => ClearStatusMessage();
        }
        _statusClearTimer.Stop();
        _statusClearTimer.Start();
    }

    private void StopStatusClearTimer()
    {
        _statusClearTimer?.Stop();
    }

    private void ClearStatusMessage()
    {
        StopStatusClearTimer();
        ClearCallHighlight();
        if (_statusLabel.Length == 0 && _detailLabel.Length == 0)
            return;
        _statusLabel = "";
        _detailLabel = "";
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(DetailLabel));
        OnPropertyChanged(nameof(StatusVisibility));
    }

    public void Update(PersonDto dto)
    {
        _fullName = dto.FullName;
        _nickname = NullIfEmpty(dto.Nickname);
        _extension = NullIfEmpty(dto.Extension);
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
        OnPropertyChanged(nameof(Nickname));
        OnPropertyChanged(nameof(Extension));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(NicknameLabel));
        OnPropertyChanged(nameof(NicknameVisibility));
        OnPropertyChanged(nameof(ExtensionLabel));
        OnPropertyChanged(nameof(ExtensionVisibility));
        OnPropertyChanged(nameof(SectorName));
        OnPropertyChanged(nameof(IsManager));
        OnPropertyChanged(nameof(ManagerBadgeVisibility));
        OnPropertyChanged(nameof(EquipmentLabel));
        OnPropertyChanged(nameof(EquipmentVisibility));
        OnPropertyChanged(nameof(VersionLabel));
        OnPropertyChanged(nameof(VersionVisibility));
        NotifyCardChrome();
        RefreshPresenceLabel();
    }

    public PersonDto ToDto() =>
        new(Id, FullName, MachineId, SectorId, SectorName, IsAdmin, IsOnline, _appVersion, _updateState,
            _lastIp, _hostName, IsManager, IsAvailable, Nickname, Extension);

    private void RefreshPresenceLabel() =>
        PresenceLabel = PresenceText(_isOnline, _isAvailable, _updateState);

    private void NotifyCardChrome()
    {
        OnPropertyChanged(nameof(CardBackground));
        OnPropertyChanged(nameof(CardBodyBackground));
        OnPropertyChanged(nameof(CardShellBackground));
        OnPropertyChanged(nameof(BodyCornerRadius));
        OnPropertyChanged(nameof(StatusFooterBrush));
        OnPropertyChanged(nameof(StatusFooterTextBrush));
        OnPropertyChanged(nameof(CardBorderBrush));
        OnPropertyChanged(nameof(PrimaryTextBrush));
        OnPropertyChanged(nameof(MutedTextBrush));
        OnPropertyChanged(nameof(PresenceTextBrush));
        OnPropertyChanged(nameof(StatusVisibility));
    }

    private static string? NormalizeUpdateState(string? state)
    {
        if (string.IsNullOrWhiteSpace(state)) return "ok";
        return state.Trim().ToLowerInvariant();
    }

    private static string PresenceText(bool online, bool available, string? updateState) =>
        updateState switch
        {
            "uninstalled" => "Desinstalado",
            "updating" when online => "Atualizando…",
            "updating" => "Offline · update travado",
            "outdated" when online && available => "Online · desatualizado",
            "outdated" when online => "Online · indisponível · desatualizado",
            "outdated" => "Offline · desatualizado",
            "failed" when online && available => "Online · falha update",
            "failed" when online => "Online · indisponível · falha update",
            _ when online && available => "Online",
            _ when online => "Online · indisponível",
            _ => "Offline"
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
        catch
        {
            return OfflineCard;
        }
    }
}
