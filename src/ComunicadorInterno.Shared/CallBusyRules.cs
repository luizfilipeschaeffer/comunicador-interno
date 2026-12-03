namespace ComunicadorInterno.Shared;

/// <summary>Pessoa busy ⇔ existe Call com SeenAt null.</summary>
public static class CallBusyRules
{
    public static bool IsOpen(DateTimeOffset? seenAt) => seenAt is null;

    /// <summary>ponytail: check IsOpen; falha se a lógica quebrar.</summary>
    public static void SelfCheck()
    {
        if (!IsOpen(null))
            throw new InvalidOperationException("CallBusyRules: null SeenAt deve ser open.");
        if (IsOpen(DateTimeOffset.UtcNow))
            throw new InvalidOperationException("CallBusyRules: SeenAt setado não deve ser open.");
    }
}
