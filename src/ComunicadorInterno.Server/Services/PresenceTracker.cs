using System.Collections.Concurrent;

namespace ComunicadorInterno.Server.Services;

public sealed class PresenceTracker
{
    // personId -> connection ids
    private readonly ConcurrentDictionary<int, HashSet<string>> _online = new();
    private readonly ConcurrentDictionary<string, int> _connectionPerson = new();
    private readonly ConcurrentDictionary<string, bool> _connectionAvailable = new();
    private readonly ConcurrentDictionary<string, string> _connectionMac = new();
    private readonly ConcurrentDictionary<int, string> _appVersions = new();
    private readonly ConcurrentDictionary<int, (string State, DateTimeOffset Since)> _updateStates = new();

    // Se "updating" ficou órfão (agente morreu), some rápido do Admin — evita oscilar com Online
    private static readonly TimeSpan UpdatingExpire = TimeSpan.FromMinutes(2);

    public void SetOnline(int personId, string connectionId, bool available = true, string? rawMac = null)
    {
        _connectionPerson[connectionId] = personId;
        _connectionAvailable[connectionId] = available;
        if (!string.IsNullOrWhiteSpace(rawMac))
            _connectionMac[connectionId] = rawMac.Trim().ToUpperInvariant();
        else
            _connectionMac.TryRemove(connectionId, out _);

        _online.AddOrUpdate(
            personId,
            _ => [connectionId],
            (_, set) =>
            {
                lock (set) set.Add(connectionId);
                return set;
            });
        // Voltou online: limpa só "updating" órfão (mantém "outdated" para o Admin ver)
        if (_updateStates.TryGetValue(personId, out var entry) && entry.State == "updating")
            _updateStates.TryRemove(personId, out _);
    }

    public void SetAvailability(string connectionId, bool available)
    {
        if (!_connectionPerson.ContainsKey(connectionId))
            return;
        _connectionAvailable[connectionId] = available;
    }

    public int? SetOffline(string connectionId)
    {
        _connectionAvailable.TryRemove(connectionId, out _);
        _connectionMac.TryRemove(connectionId, out _);
        if (!_connectionPerson.TryRemove(connectionId, out var personId))
            return null;

        if (_online.TryGetValue(personId, out var set))
        {
            lock (set)
            {
                set.Remove(connectionId);
                if (set.Count == 0)
                    _online.TryRemove(personId, out _);
            }
        }

        return personId;
    }

    public bool IsOnline(int personId) =>
        _online.TryGetValue(personId, out var set) && set.Count > 0;

    public bool IsAvailable(int personId)
    {
        if (!_online.TryGetValue(personId, out var set))
            return false;
        lock (set)
        {
            foreach (var connectionId in set)
            {
                if (_connectionAvailable.TryGetValue(connectionId, out var available) && available)
                    return true;
            }
        }

        return false;
    }

    public void SetAppVersion(int personId, string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            _appVersions.TryRemove(personId, out _);
        else
            _appVersions[personId] = version.Trim();
    }

    public string? GetAppVersion(int personId) =>
        _appVersions.TryGetValue(personId, out var v) ? v : null;

    public void ForceOffline(int personId)
    {
        if (!_online.TryRemove(personId, out var set))
            return;
        lock (set)
        {
            foreach (var connectionId in set)
            {
                _connectionPerson.TryRemove(connectionId, out _);
                _connectionAvailable.TryRemove(connectionId, out _);
                _connectionMac.TryRemove(connectionId, out _);
            }
            set.Clear();
        }
    }

    public void SetUpdateState(int personId, string? state)
    {
        if (string.IsNullOrWhiteSpace(state) || state.Equals("ok", StringComparison.OrdinalIgnoreCase))
            _updateStates.TryRemove(personId, out _);
        else
            _updateStates[personId] = (state.Trim().ToLowerInvariant(), DateTimeOffset.UtcNow);
    }

    public string GetUpdateState(int personId)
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

    /// <summary>
    /// Expira "updating" órfãos e devolve personIds que viraram "failed"
    /// (para o Admin receber PersonUpserted e sair de "Atualizando…").
    /// </summary>
    public IReadOnlyList<int> SweepExpiredUpdating()
    {
        var now = DateTimeOffset.UtcNow;
        var flipped = new List<int>();
        foreach (var kv in _updateStates)
        {
            if (kv.Value.State != "updating")
                continue;
            if (now - kv.Value.Since <= UpdatingExpire)
                continue;
            _updateStates[kv.Key] = ("failed", now);
            flipped.Add(kv.Key);
        }
        return flipped;
    }

    public IReadOnlyCollection<string> GetConnections(int personId)
    {
        if (!_online.TryGetValue(personId, out var set))
            return [];
        lock (set)
            return set.ToList();
    }

    /// <summary>
    /// Conexões do personId cujo MAC ≠ rawMac (ou sem MAC). Exclui exceptConnectionId.
    /// </summary>
    public IReadOnlyList<string> GetConnectionsWithDifferentMac(
        int personId, string rawMac, string? exceptConnectionId = null)
    {
        var mac = (rawMac ?? "").Trim().ToUpperInvariant();
        if (!_online.TryGetValue(personId, out var set))
            return [];

        var result = new List<string>();
        lock (set)
        {
            foreach (var connectionId in set)
            {
                if (exceptConnectionId is not null
                    && string.Equals(connectionId, exceptConnectionId, StringComparison.Ordinal))
                    continue;

                if (!_connectionMac.TryGetValue(connectionId, out var other)
                    || !string.Equals(other, mac, StringComparison.OrdinalIgnoreCase))
                    result.Add(connectionId);
            }
        }

        return result;
    }

    public HashSet<int> OnlinePersonIds() => _online.Keys.ToHashSet();
}
