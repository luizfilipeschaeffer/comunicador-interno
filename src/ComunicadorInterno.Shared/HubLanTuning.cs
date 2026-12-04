using Microsoft.AspNetCore.SignalR.Client;

namespace ComunicadorInterno.Shared;

/// <summary>Timeouts / reconnect do hub na LAN — uma fonte para client + self-check.</summary>
public static class HubLanTuning
{
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(20);
    /// <summary>Alinhado ao ServerTimeout no cliente; server usa ClientTimeoutInterval.</summary>
    public static readonly TimeSpan ClientTimeoutInterval = TimeSpan.FromSeconds(20);

    /// <summary>Replay de roots abertos só quando a conexão está available (agente, não só serviço).</summary>
    public static bool ShouldReplayOpenCalls(bool available) => available;

    /// <summary>Backoff infinito: 0, 1, 2, 5, 10, depois cap 15s.</summary>
    public static TimeSpan NextRetryDelay(long previousRetryCount) =>
        TimeSpan.FromSeconds(previousRetryCount switch
        {
            0 => 0,
            1 => 1,
            2 => 2,
            3 => 5,
            4 => 10,
            _ => 15
        });

    public sealed class InfiniteRetryPolicy : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext retryContext) =>
            HubLanTuning.NextRetryDelay(retryContext.PreviousRetryCount);
    }

    public static void SelfCheck()
    {
        if (KeepAliveInterval >= ServerTimeout)
            throw new InvalidOperationException("HubLanTuning: KeepAlive deve ser &lt; ServerTimeout.");
        if (NextRetryDelay(0) != TimeSpan.Zero)
            throw new InvalidOperationException("HubLanTuning: primeira retry deve ser imediata.");
        if (NextRetryDelay(1) != TimeSpan.FromSeconds(1)
            || NextRetryDelay(5) != TimeSpan.FromSeconds(15)
            || NextRetryDelay(99) != TimeSpan.FromSeconds(15))
            throw new InvalidOperationException("HubLanTuning: backoff incorreto.");
        if (!ShouldReplayOpenCalls(true))
            throw new InvalidOperationException("HubLanTuning: available=true deve replay.");
        if (ShouldReplayOpenCalls(false))
            throw new InvalidOperationException("HubLanTuning: available=false não deve replay.");
    }
}
