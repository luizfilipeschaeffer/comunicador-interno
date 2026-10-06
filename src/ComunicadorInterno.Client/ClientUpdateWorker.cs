using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Processo/agendamento de update: só dispara Install.exe --quiet --update (sem UI).
/// </summary>
internal static class ClientUpdateWorker
{
    public static int Run(bool force)
    {
        _ = force;
        return SilentInstallUpdate.TryStart("client") ? 0 : 1;
    }
}
