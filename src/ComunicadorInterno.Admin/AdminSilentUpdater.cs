using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Admin;

/// <summary>
/// Dispara Install.exe --quiet --update --app admin (sem UI / sem MessageBox).
/// Se o Admin estiver aberto, o Install.exe encerra e relança; se estiver fechado, só atualiza o binário.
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
        SilentInstallUpdate.TryStart("admin");
        return Task.CompletedTask;
    }
}
