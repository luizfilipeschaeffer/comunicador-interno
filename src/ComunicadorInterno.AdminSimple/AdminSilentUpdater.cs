using ComunicadorInterno.Shared;

namespace ComunicadorInterno.AdminSimple;

/// <summary>
/// Update silencioso: compara com GitHub Releases; se inferior, baixa e instala.
/// Sem UI / sem MessageBox.
/// </summary>
internal static class AdminSilentUpdater
{
    public static async Task TryUpdateAsync(HubClient? hub = null)
    {
        try
        {
            await ReleaseUpdate.TryQuietUpdateIfNeededAsync(hub, "admin-simple");
        }
        catch { /* silencioso */ }
    }
}
