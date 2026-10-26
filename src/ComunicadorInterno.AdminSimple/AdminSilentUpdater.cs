using ComunicadorInterno.Shared;

namespace ComunicadorInterno.AdminSimple;

/// <summary>
/// Update silencioso: se o servidor tiver versão mais nova, dispara Install.exe do UNC.
/// Sem UI / sem MessageBox.
/// </summary>
internal static class AdminSilentUpdater
{
    public static async Task TryUpdateAsync(HubClient hub)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(hub.ServerUrl))
                return;
            await ReleaseUpdate.TryQuietUpdateIfNeededAsync(hub, "admin-simple");
        }
        catch { /* silencioso */ }
    }
}
