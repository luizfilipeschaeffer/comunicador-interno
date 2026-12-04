namespace ComunicadorInterno.Shared;

/// <summary>Status que encerram a espera do admin sem resposta do destinatário.</summary>
public static class CallAbortRules
{
    public static bool ClearsWaiting(string status) =>
        status is "aborted" or "superseded";

    /// <summary>ponytail: check ClearsWaiting; falha se a lógica quebrar.</summary>
    public static void SelfCheck()
    {
        if (!ClearsWaiting("aborted"))
            throw new InvalidOperationException("CallAbortRules: aborted deve limpar waiting.");
        if (!ClearsWaiting("superseded"))
            throw new InvalidOperationException("CallAbortRules: superseded deve limpar waiting.");
        if (ClearsWaiting("seen"))
            throw new InvalidOperationException("CallAbortRules: seen não deve limpar waiting.");
        if (ClearsWaiting("sent"))
            throw new InvalidOperationException("CallAbortRules: sent não deve limpar waiting.");
    }
}
