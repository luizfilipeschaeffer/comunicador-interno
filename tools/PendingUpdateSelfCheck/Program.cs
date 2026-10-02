// Self-check: falha se a política de abandonar pending estiver invertida.
// Rodar: dotnet run --project tools/PendingUpdateSelfCheck
using ComunicadorInterno.Client;

if (!ClientUpdateApplier.ShouldAbandon(ClientUpdateApplier.MaxConsecutiveApplyFailures))
    throw new Exception("ShouldAbandon(max) deve ser true");
if (ClientUpdateApplier.ShouldAbandon(ClientUpdateApplier.MaxConsecutiveApplyFailures - 1))
    throw new Exception("ShouldAbandon(max-1) deve ser false");
if (ClientUpdateApplier.ShouldAbandon(0))
    throw new Exception("ShouldAbandon(0) deve ser false");

Console.WriteLine("PendingUpdatePolicy OK");
