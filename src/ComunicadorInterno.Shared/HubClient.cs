using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace ComunicadorInterno.Shared;

public sealed class HubClient : IAsyncDisposable
{
    private HubConnection? _hub;

    public PersonDto? Me { get; private set; }
    public string? ServerUrl { get; private set; }
    public bool IsConnected => _hub?.State == HubConnectionState.Connected;

    public event Action<CallEventDto>? IncomingCall;
    public event Action<CallStatusDto>? CallStatusChanged;
    public event Action<PersonDto>? PersonUpserted;
    public event Action<int, bool>? PresenceChanged;
    public event Action<IReadOnlyList<PersonDto>>? PeopleSnapshot;
    public event Action<string>? ConnectionStateChanged;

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
        _hub.On<PersonDto>(HubEvents.PersonUpserted, e => PersonUpserted?.Invoke(e));
        _hub.On<int, bool>(HubEvents.PresenceChanged, (id, online) => PresenceChanged?.Invoke(id, online));
        _hub.On<List<PersonDto>>(HubEvents.PeopleSnapshot, list => PeopleSnapshot?.Invoke(list));

        _hub.Reconnecting += _ =>
        {
            ConnectionStateChanged?.Invoke("reconectando");
            return Task.CompletedTask;
        };
        _hub.Reconnected += async _ =>
        {
            ConnectionStateChanged?.Invoke("conectado");
            if (Me is not null)
                await _hub.InvokeAsync("Join", Me.Id);
        };
        _hub.Closed += _ =>
        {
            ConnectionStateChanged?.Invoke("desconectado");
            return Task.CompletedTask;
        };

        await _hub.StartAsync(ct);
        ConnectionStateChanged?.Invoke("conectado");
    }

    public async Task<PersonDto> RegisterAsync(RegisterPersonRequest request, CancellationToken ct = default)
    {
        EnsureHub();
        Me = await _hub!.InvokeAsync<PersonDto>("RegisterPerson", request, ct);
        await _hub!.InvokeAsync("Join", Me.Id, ct);
        return Me;
    }

    public async Task JoinAsync(int personId, CancellationToken ct = default)
    {
        EnsureHub();
        await _hub!.InvokeAsync("Join", personId, ct);
        if (Me is null || Me.Id != personId)
            Me = new PersonDto(personId, Me?.FullName ?? "", Me?.MachineId ?? "", Me?.SectorId ?? 0, Me?.SectorName ?? "", Me?.IsAdmin ?? false, true);
    }

    public Task<CallEventDto> SendCallAsync(SendCallRequest request, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync<CallEventDto>("SendCall", request, ct);
    }

    public Task AckCallAsync(int callId, bool seen, string? response = null, CancellationToken ct = default)
    {
        EnsureHub();
        return _hub!.InvokeAsync("AckCall", new AckCallRequest(callId, seen, response), ct);
    }

    public async Task<IReadOnlyList<MessageTemplateDto>> GetTemplatesAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ServerUrl))
            return [];
        using var http = new HttpClient { BaseAddress = new Uri(ServerUrl) };
        var list = await http.GetFromJsonAsync<List<MessageTemplateDto>>("/api/templates", ct);
        return list ?? [];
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
        if (_hub is not null)
        {
            await _hub.DisposeAsync();
            _hub = null;
        }
    }
}
