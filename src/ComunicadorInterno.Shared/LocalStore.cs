using System.Text.Json;

namespace ComunicadorInterno.Shared;

public sealed class LocalIdentity
{
    public string MachineId { get; set; } = Guid.NewGuid().ToString("N");
    public int? PersonId { get; set; }
    public string? FullName { get; set; }
    public string? SectorName { get; set; }
    public string? PreferredInstanceId { get; set; }
    public string? ManualServerUrl { get; set; }
    public bool StartWithWindows { get; set; } = true;
}

public static class LocalStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string GetFolder(string appName)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ComunicadorInterno",
            appName);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static LocalIdentity Load(string appName)
    {
        var path = Path.Combine(GetFolder(appName), "identity.json");
        if (!File.Exists(path))
            return new LocalIdentity();

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<LocalIdentity>(json, JsonOptions) ?? new LocalIdentity();
        }
        catch
        {
            return new LocalIdentity();
        }
    }

    public static void Save(string appName, LocalIdentity identity)
    {
        var path = Path.Combine(GetFolder(appName), "identity.json");
        File.WriteAllText(path, JsonSerializer.Serialize(identity, JsonOptions));
    }
}
