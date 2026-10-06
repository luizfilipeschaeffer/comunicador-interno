using ComunicadorInterno.Shared;

namespace ComunicadorInterno.AdminSimple;

/// <summary>
/// Dispara Install.exe --quiet --update --app admin-simple (sem UI / sem MessageBox).
/// Se estiver aberto, encerra e relança; se fechado, só atualiza o binário.
/// </summary>
internal static class AdminSilentUpdater
{
    public static Task TryUpdateAsync(
        HubClient hub,
        bool askConfirm = true,
        bool reportUpToDate = false)
    {
        _ = hub;
        _ = askConfirm;
        _ = reportUpToDate;
        SilentInstallUpdate.TryStart("admin-simple");
        return Task.CompletedTask;
    }
}
