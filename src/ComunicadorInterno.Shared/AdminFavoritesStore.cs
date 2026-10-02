using System.Text.Json;

namespace ComunicadorInterno.Shared;

/// <summary>Favoritos do Admin — um arquivo por PersonId do ADM (perfil).</summary>
public static class AdminFavoritesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static HashSet<int> Load(int adminPersonId)
    {
        try
        {
            var path = PathFor(adminPersonId);
            if (!File.Exists(path))
                return [];
            var ids = JsonSerializer.Deserialize<List<int>>(File.ReadAllText(path), JsonOptions);
            return ids?.ToHashSet() ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static void Save(int adminPersonId, IEnumerable<int> personIds)
    {
        var path = PathFor(adminPersonId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(personIds.Distinct().OrderBy(x => x).ToList(), JsonOptions));
    }

    /// <returns>true se passou a ser favorito.</returns>
    public static bool Toggle(int adminPersonId, int personId)
    {
        var set = Load(adminPersonId);
        if (!set.Add(personId))
            set.Remove(personId);
        Save(adminPersonId, set);
        return set.Contains(personId);
    }

    public static bool IsFavorite(int adminPersonId, int personId) =>
        Load(adminPersonId).Contains(personId);

    private static string PathFor(int adminPersonId) =>
        Path.Combine(LocalStore.GetFolder("Admin"), $"favorites-{adminPersonId}.json");
}
