namespace ComunicadorInterno.Server.Services;

/// <summary>
/// Presença em memória. Um lock único protege todos os mapas: antes, SetOnline/SetOffline
/// concorrentes (reconexão) podiam adicionar a conexão a um set já removido do dicionário,
/// deixando a pessoa "offline" estando conectada.
/// </summary>
public sealed class PresenceTracker
{
    private readonly object _gate = new();

    // personId -> connection ids
    private readonly Dictionary<int, HashSet<string>> _online = new();
    private readonly Dictionary<string, int> _connectionPerson = new();
    private readonly Dictionary<string, bool> _connectionAvailable = new();
    private readonly Dictionary<string, string> _connectionMac = new();
    private readonly Dictionary<int, string> _appVersions = new();
    private readonly Dictionary<int, (string State, DateTimeOffset Since)> _updateStates = new();

    // Se "updating" ficou órfão (agente morreu), some rápido do Admin — evita oscilar com Online
    private static readonly TimeSpan UpdatingExpire = TimeSpan.FromMinutes(2);

    public void SetOnline(int personId, string connectionId, bool available = true, string? rawMac = null)
    {
        lock (_gate)
        {
            // Conexão reaproveitada para outra pessoa: tira do set antigo
            if (_connectionPerson.TryGetValue(connectionId, out var previous) && previous != personId)
                RemoveFromSet(previous, connectionId);

            _connectionPerson[connectionId] = personId;
            _connectionAvailable[connectionId] = available;
            if (!string.IsNullOrWhiteSpace(rawMac))
                _connectionMac[connectionId] = rawMac.Trim().ToUpperInvariant();
            else
                _connectionMac.Remove(connectionId);

            if (!_online.TryGetValue(personId, out var set))
                _online[personId] = set = [];
            set.Add(connectionId);

            // Voltou online: limpa só "updating" órfão (mantém "outdated" para o Admin ver)
            if (_updateStates.TryGetValue(personId, out var entry) && entry.State == "updating")
                _updateStates.Remove(personId);
        }
    }

    public void SetAvailability(string connectionId, bool available)
    {
        lock (_gate)
        {
            if (_connectionPerson.ContainsKey(connectionId))
                _connectionAvailable[connectionId] = available;
        }
    }

    public int? SetOffline(string connectionId)
    {
        lock (_gate)
        {
            _connectionAvailable.Remove(connectionId);
            _connectionMac.Remove(connectionId);
            if (!_connectionPerson.Remove(connectionId, out var personId))
                return null;
            RemoveFromSet(personId, connectionId);
            return personId;
        }
    }

    private void RemoveFromSet(int personId, string connectionId)
    {
        if (!_online.TryGetValue(personId, out var set))
            return;
        set.Remove(connectionId);
        if (set.Count == 0)
            _online.Remove(personId);
    }

    public bool IsOnline(int personId)
    {
        lock (_gate)
            return _online.TryGetValue(personId, out var set) && set.Count > 0;
    }

    public bool IsAvailable(int personId)
    {
        lock (_gate)
        {
            if (!_online.TryGetValue(personId, out var set))
                return false;
            foreach (var connectionId in set)
            {
                if (_connectionAvailable.TryGetValue(connectionId, out var available) && available)
                    return true;
            }
            return false;
        }
    }

    public void SetAppVersion(int personId, string? version)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(version))
                _appVersions.Remove(personId);
            else
                _appVersions[personId] = version.Trim();
        }
    }

    public string? GetAppVersion(int personId)
    {
        lock (_gate)
            return _appVersions.TryGetValue(personId, out var v) ? v : null;
    }

    public void ForceOffline(int personId)
    {
        lock (_gate)
        {
            if (!_online.Remove(personId, out var set))
                return;
            foreach (var connectionId in set)
            {
                _connectionPerson.Remove(connectionId);
                _connectionAvailable.Remove(connectionId);
                _connectionMac.Remove(connectionId);
            }
        }
    }

    public void SetUpdateState(int personId, string? state)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(state) || state.Equals("ok", StringComparison.OrdinalIgnoreCase))
                _updateStates.Remove(personId);
            else
                _updateStates[personId] = (state.Trim().ToLowerInvariant(), DateTimeOffset.UtcNow);
        }
    }

    public string GetUpdateState(int personId)
    {
        lock (_gate)
        {
            if (!_updateStates.TryGetValue(personId, out var entry))
                return "ok";

            if (entry.State == "updating" &&
                DateTimeOffset.UtcNow - entry.Since > UpdatingExpire)
            {
                // Expira: update travou (pending loop, serviço parado, etc.)
                _updateStates[personId] = ("failed", DateTimeOffset.UtcNow);
                return "failed";
            }

            return entry.State;
        }
    }

    /// <summary>
    /// Expira "updating" órfãos e devolve personIds que viraram "failed"
    /// (para o Admin receber PersonUpserted e sair de "Atualizando…").
    /// </summary>
    public IReadOnlyList<int> SweepExpiredUpdating()
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var flipped = _updateStates
                .Where(kv => kv.Value.State == "updating" && now - kv.Value.Since > UpdatingExpire)
                .Select(kv => kv.Key)
                .ToList();
            foreach (var id in flipped)
                _updateStates[id] = ("failed", now);
            return flipped;
        }
    }

    public IReadOnlyCollection<string> GetConnections(int personId)
    {
        lock (_gate)
            return _online.TryGetValue(personId, out var set) ? set.ToList() : [];
    }

    /// <summary>
    /// Conexões do personId cujo MAC ≠ rawMac (ou sem MAC). Exclui exceptConnectionId.
    /// </summary>
    public IReadOnlyList<string> GetConnectionsWithDifferentMac(
        int personId, string rawMac, string? exceptConnectionId = null)
    {
        var mac = (rawMac ?? "").Trim().ToUpperInvariant();
        lock (_gate)
        {
            if (!_online.TryGetValue(personId, out var set))
                return [];

            var result = new List<string>();
            foreach (var connectionId in set)
            {
                if (exceptConnectionId is not null
                    && string.Equals(connectionId, exceptConnectionId, StringComparison.Ordinal))
                    continue;

                if (!_connectionMac.TryGetValue(connectionId, out var other)
                    || !string.Equals(other, mac, StringComparison.OrdinalIgnoreCase))
                    result.Add(connectionId);
            }
            return result;
        }
    }

    public HashSet<int> OnlinePersonIds()
    {
        lock (_gate)
            return _online.Keys.ToHashSet();
    }
}
