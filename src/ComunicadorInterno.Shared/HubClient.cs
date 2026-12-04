using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace ComunicadorInterno.Shared;

public sealed class HubClient : IAsyncDisposable
{
    private HubConnection? _hub;
    private string? _appVersion;
    private string? _machineId;
    private string? _machineGuid;
    private bool _available = true;

    /// <summary>Tag nas linhas de log (arquivo fica em {installDir}\logs\).</summary>
    public string LogApp { get; set; } = "App";

    public PersonDto? Me { get; private set; }
    public string? ServerUrl { get; private set; }
    public bool IsConnected => _hub?.State == HubConnectionState.Connected;

    /// <summary>Define URL HTTP para APIs (ex. GetRelease) sem abrir o hub SignalR.</summary>
    public void UseHttpBaseUrl(string httpBaseUrl) =>
        ServerUrl = string.IsNullOrWhiteSpace(httpBaseUrl) ? null : httpBaseUrl.TrimEnd('/');
    public bool LastAvailable => _available;

    public event Action<CallEventDto>? IncomingCall;
    public event Action<CallStatusDto>? CallStatusChanged;
    public event Action<int>? CallDismissed;
    public event Action<PersonDto>? PersonUpserted;
    public event Action<int, bool>? PresenceChanged;
    public event Action<IReadOnlyList<PersonDto>>? PeopleSnapshot;
    public event Action<string>? ConnectionStateChanged;
    public event Action<UpdateAvailableDto>? UpdateAvailable;
    public event Action<int>? PersonRemoved;

    public async Task ConnectAsync(string httpBaseUrl, CancellationToken ct = default)
    {
        await DisposeAsync();
        ServerUrl = httpBaseUrl.TrimEnd('/');
        var hubUrl = ServerUrl + AppConstants.HubPath;

        _hub = new HubConnectionBuilder()
            .WithUrl(hubUrl)
            .WithAutomaticReconnect()
            .Build();

        _hub.On<CallEventDto>(HubEvents.IncomingCall, e => IncomingCall?.Invoke(e));
        _hub.On<CallStatusDto>(HubEvents.CallStatusChanged, e => CallStatusChanged?.Invoke(e));
        _hub.On<int>(HubEvents.CallDismissed, id => CallDismissed?.Invoke(id));
        _hub.On<PersonDto>(HubEvents.PersonUpserted, e =>
        {
            if (Me is not null && Me.Id == e.Id)
                Me = e;
            PersonUpserted?.Invoke(e);
        });
        _hub.On<int, bool>(HubEvents.PresenceChanged, (id, online) => PresenceChanged?.Invoke(id, online));
        _hub.On<List<PersonDto>>(HubEvents.PeopleSnapshot, list => PeopleSnapshot?.Invoke(list));
        _hub.On<UpdateAvailableDto>(HubEvents.UpdateAvailable, u => UpdateAvailable?.Invoke(u));
        _hub.On<int>(HubEvents.PersonRemoved, id => PersonRemoved?.Invoke(id));

        _hub.Reconnecting += _ =>
        {
            ConnectionStateChanged?.Invoke("reconectando");
            return Task.CompletedTask;
        };
        _hub.Reconnected += async _ =>
        {
            ConnectionStateChanged?.Invoke("conectado");
            AppFileLog.Info(LogApp, $"hub reconnected me={Me?.Id} machine={_machineId}");
            if (Me is not null)
            {
                try
                {
                    await JoinAsync(Me.Id, _appVersion, _available, _machineId, _machineGuid);
                }
                catch (Exception ex)
                {
                    AppFileLog.Warn(LogApp, "hub re-join failed: " + ex.Message);
                }
            }
        };
        _hub.Closed += _ =>
        {
            ConnectionStateChanged?.Invoke("desconectado");
            AppFileLog.Warn(LogApp, "hub closed");
            return Task.CompletedTask;
        };

        await _hub.StartAsync(ct);
        ConnectionStateChanged?.Invoke("conectado");
        AppFileLog.Info(LogApp, $"hub connect ok url={ServerUrl}");
    }

    public Task<PersonDto> RegisterAsync(
        RegisterPersonRequest request,
        string? appVersion = null,
        CancellationToken ct = default) =>
        RegisterAsync(request, appVersion, available: true, ct);

    public async Task<PersonDto> RegisterAsync(
        RegisterPersonRequest request,
        string? appVersion,
        bool available,
        CancellationToken ct = default)
    {
        EnsureHub();
        _appVersion = appVersion ?? AppVersion.Current;
        _available = available;
        if (!string.IsNullOrWhiteSpace(request.MachineId))
            _machineId = request.MachineId;
        if (!string.IsNullOrWhiteSpace(request.MachineGuid))
            _machineGuid = request.MachineGuid;
        try
        {
            Me = await _hub!.InvokeAsync<PersonDto>("RegisterPerson", request, cancellationToken: ct);
        }
        catch (Exception ex)
        {
            AppFileLog.Error(LogApp,
                $"register fail name={request.FullName} machine={request.MachineId}: {ex.Message}");
            throw;
        }

        AppFileLog.Info(LogApp,
            $"register ok personId={Me.Id} name={Me.FullName} machine={Me.MachineId} available={available}");

        // RegisterPerson já deixa online + envia snapshot. Join só reforça versão (não pode falhar o login).
        try
        {
            await JoinAsync(Me.Id, _appVersion, available, _machineId, _machineGuid, ct);
        }
        catch (Exception ex)
        {
            // servidor antigo / Join falhou — cadastro já concluiu
            AppFileLog.Warn(LogApp, $"register join skip: {ex.Message}");
        }

        return Me;
    }

    public Task JoinAsync(int personId, string? appVersion = null, CancellationToken ct = default) =>
        JoinAsync(personId, appVersion, available: true, machineId: null, machineGuid: null, ct);

    public Task JoinAsync(
        int personId,
        string? appVersion,
        bool available,
        CancellationToken ct = default) =>
        JoinAsync(personId, appVersion, available, machineId: null, machineGuid: null, ct);

    public Task JoinAsync(
        int personId,
        string? appVersion,
        bool available,
        string? machineId,
        CancellationToken ct = default) =>
        JoinAsync(personId, appVersion, available, machineId, machineGuid: null, ct);

    public async Task JoinAsync(
        int personId,
        string? appVersion,
        bool available,
        string? machineId,
        string? machineGuid,
        CancellationToken ct = default)
    {
        EnsureHub();
        _appVersion = appVersion ?? _appVersion ?? AppVersion.Current;
        _available = available;
        if (!string.IsNullOrWhiteSpace(machineId))
            _machineId = machineId;
        if (!string.IsNullOrWhiteSpace(machineGuid))
            _machineGuid = machineGuid;
        if (string.IsNullOrWhiteSpace(_machineId))
            throw new InvalidOperationException("MachineId é obrigatório no Join.");

        // Sempre envia machineId (+ guid). NÃO fazer fallback sem MAC.
        try
        {
            try
            {
                await _hub!.InvokeAsync(
                    "Join", personId, _appVersion, available, _machineId, _machineGuid, cancellationToken: ct);
            }
            catch (Exception ex) when (!string.IsNullOrWhiteSpace(_machineGuid))
            {
                // servidor antigo sem machineGuid
                AppFileLog.Warn(LogApp, $"join retry without guid: {ex.Message}");
                await _hub!.InvokeAsync(
                    "Join", personId, _appVersion, available, _machineId, cancellationToken: ct);
            }
        }
        catch (Exception ex)
        {
            AppFileLog.Error(LogApp,
                $"join fail personId={personId} machine={_machineId} available={available}: {ex.Message}");
            throw;
        }

        AppFileLog.Info(LogApp,
            $"join ok personId={personId} machine={_machineId} available={available}");

        if (Me is null || Me.Id != personId)
        {
            Me = new PersonDto(personId, Me?.FullName ?? "", Me?.MachineId ?? "", Me?.SectorId ?? 0,
                Me?.SectorName ?? "", Me?.IsAdmin ?? false, true, _appVersion, Me?.UpdateState,
                Me?.LastIpAddress, Me?.HostName, Me?.IsManager ?? false, available,
                Me?.Nickname, Me?.Extension);
        }
        else
        {
            Me = Me with { AppVersion = _appVersion, IsOnline = true, IsAvailable = available };
        }
    }

    public async Task ReportAvailabilityAsync(int personId, bool available, CancellationToken ct = default)
    {
        EnsureHub();
        _available = available;
        if (Me is not null && Me.Id == personId)
            Me = Me with { IsAvailable = available };
        try
        {
            await _hub!.InvokeAsync("ReportAvailability", personId, available, cancellationToken: ct);
        }
        catch
        {
            // servidor antigo sem o método
        }
    }

    public Task<PersonDto?> FindByMachineAsync(string machineId, CancellationToken ct) =>
        FindByMachineAsync(machineId, machineGuid: null, ct);

    public async Task<PersonDto?> FindByMachineAsync(
        string machineId, string? machineGuid = null, CancellationToken ct = default)
    {
        EnsureHub();
        if (!string.IsNullOrWhiteSpace(machineGuid))
            _machineGuid = machineGuid;
        try
        {
            return await _hub!.InvokeAsync<PersonDto?>(
                "FindByMachine", machineId, _machineGuid, cancellationToken: ct);
        }
        catch
        {
            try
            {
                // servidor antigo: só machineId
                return await _hub!.InvokeAsync<PersonDto?>("FindByMachine", machineId, cancellationToken: ct);
            }
            catch
            {
                return null;
            }
        }
    }

    public Task ReportUpdateStateAsync(int personId, string state, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync("ReportUpdateState", personId, state, cancellationToken: ct);
    }

    public Task ReportClientUninstalledAsync(string machineId, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync("ReportClientUninstalled", machineId, cancellationToken: ct);
    }

    public Task PushClientUpdateAsync(int byAdminPersonId, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync("PushClientUpdate", byAdminPersonId, cancellationToken: ct);
    }

    public Task PushClientUpdateToPersonAsync(int targetPersonId, int byAdminPersonId, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync("PushClientUpdateToPerson", targetPersonId, byAdminPersonId, cancellationToken: ct);
    }

    public Task RemovePersonAsync(int personId, int byAdminPersonId, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync("RemovePerson", personId, byAdminPersonId, cancellationToken: ct);
    }

    public Task<PersonDto> RenamePersonAsync(int personId, string newFullName, int byAdminPersonId, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync<PersonDto>("RenamePerson", personId, newFullName, byAdminPersonId, cancellationToken: ct);
    }

    public Task<PersonDto> SetPersonNicknameAsync(int personId, string? nickname, int byAdminPersonId, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync<PersonDto>("SetPersonNickname", personId, nickname, byAdminPersonId, cancellationToken: ct);
    }

    public Task<PersonDto> SetPersonExtensionAsync(int personId, string? extension, int byAdminPersonId, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync<PersonDto>("SetPersonExtension", personId, extension, byAdminPersonId, cancellationToken: ct);
    }

    public Task<CallEventDto> SendCallAsync(SendCallRequest request, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync<CallEventDto>("SendCall", request, cancellationToken: ct);
    }

    public Task AckCallAsync(int callId, bool seen, string? response = null, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync("AckCall", new AckCallRequest(callId, seen, response), cancellationToken: ct);
    }

    public Task AbortOpenCallsAsync(int byAdminPersonId, IReadOnlyList<int> toPersonIds, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync("AbortOpenCalls", byAdminPersonId, toPersonIds.ToArray(), cancellationToken: ct);
    }

    public async Task<IReadOnlyList<MessageTemplateDto>> GetTemplatesAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ServerUrl))
            return [];
        using var http = new HttpClient { BaseAddress = new Uri(ServerUrl) };
        var list = await http.GetFromJsonAsync<List<MessageTemplateDto>>("/api/templates", ct);
        return list ?? [];
    }

    public async Task<AppReleaseDto?> GetReleaseAsync(string app, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ServerUrl))
            return null;
        using var http = new HttpClient { BaseAddress = new Uri(ServerUrl) };
        using var response = await http.GetAsync($"/api/releases/{Uri.EscapeDataString(app)}", ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AppReleaseDto>(cancellationToken: ct);
    }

    public async Task<IReadOnlyList<CallHistoryItemDto>> GetCallHistoryAsync(int personId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ServerUrl))
            return [];
        using var http = new HttpClient { BaseAddress = new Uri(ServerUrl) };
        using var response = await http.GetAsync($"/api/people/{personId}/calls", ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(
                $"Não foi possível carregar o histórico ({(int)response.StatusCode}). {body}");
        }

        var list = await response.Content.ReadFromJsonAsync<List<CallHistoryItemDto>>(cancellationToken: ct);
        return list ?? [];
    }

    public async Task<IReadOnlyList<CallHistoryItemDto>> GetSolicitationsAsync(string range, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ServerUrl))
            return [];
        using var http = new HttpClient { BaseAddress = new Uri(ServerUrl) };
        var q = Uri.EscapeDataString(range);
        using var response = await http.GetAsync($"/api/calls?range={q}", ct);
        if (response.IsSuccessStatusCode)
        {
            var list = await response.Content.ReadFromJsonAsync<List<CallHistoryItemDto>>(cancellationToken: ct);
            return list ?? [];
        }

        // Servidor antigo sem /api/calls — agrega o histórico por pessoa
        if ((int)response.StatusCode != 404)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(
                $"Não foi possível carregar as solicitações ({(int)response.StatusCode}). {body}");
        }

        var people = await http.GetFromJsonAsync<List<PersonDto>>("/api/people", ct) ?? [];
        var start = RangeStart(range);
        var byId = new Dictionary<int, CallHistoryItemDto>();
        foreach (var person in people)
        {
            using var hist = await http.GetAsync($"/api/people/{person.Id}/calls", ct);
            if (!hist.IsSuccessStatusCode)
                continue;
            var items = await hist.Content.ReadFromJsonAsync<List<CallHistoryItemDto>>(cancellationToken: ct) ?? [];
            foreach (var item in items.Where(i => i.SentAt >= start))
            {
                var filled = item with
                {
                    ToName = string.IsNullOrWhiteSpace(item.ToName) ? person.FullName : item.ToName,
                    ToSectorName = string.IsNullOrWhiteSpace(item.ToSectorName) ? person.SectorName : item.ToSectorName
                };
                byId[filled.CallId] = filled;
            }
        }

        return byId.Values.OrderByDescending(c => c.SentAt).Take(500).ToList();
    }

    private static DateTimeOffset RangeStart(string range)
    {
        var now = DateTimeOffset.Now;
        var key = range.Trim().ToLowerInvariant();
        if (key == "week")
        {
            var diff = ((int)now.DayOfWeek + 6) % 7;
            return new DateTimeOffset(now.Date.AddDays(-diff), now.Offset);
        }

        if (key == "month")
            return new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, now.Offset);

        return new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
    }

    public async Task<IReadOnlyList<SectorDto>> GetSectorsAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ServerUrl))
            return [];
        using var http = new HttpClient { BaseAddress = new Uri(ServerUrl) };
        var list = await http.GetFromJsonAsync<List<SectorDto>>("/api/sectors", ct);
        return list ?? [];
    }

    private void EnsureHub()
    {
        if (_hub is null || _hub.State != HubConnectionState.Connected)
            throw new InvalidOperationException("Não conectado ao servidor Comunicador Interno.");
    }

    public async ValueTask DisposeAsync()
    {
        Me = null;
        if (_hub is not null)
        {
            await _hub.DisposeAsync();
            _hub = null;
        }
    }
}
