namespace ComunicadorInterno.Server.Data;

public class Sector
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public bool IsAdmin { get; set; }
    public int Order { get; set; }
    public List<Person> People { get; set; } = [];
}

public class Person
{
    public int Id { get; set; }
    public string FullName { get; set; } = "";
    /// <summary>Apelido opcional — AdminSimple usa no card quando preenchido.</summary>
    public string? Nickname { get; set; }
    /// <summary>Ramal telefônico opcional — exibido no Admin conforme preferência local.</summary>
    public string? Extension { get; set; }
    public string MachineId { get; set; } = "";
    public string MacAddress { get; set; } = "";
    /// <summary>Windows MachineGuid — desambigua PCs quando MAC era virtual/compartilhado.</summary>
    public string? MachineGuid { get; set; }
    public string? LastIpAddress { get; set; }
    public string? HostName { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
    public int SectorId { get; set; }
    public Sector Sector { get; set; } = null!;
    /// <summary>Gestor do time (Suporte/Desenvolvimento) — recebe escalação se o colaborador não responder.</summary>
    public bool IsManager { get; set; }
    /// <summary>App reportou desinstalação (legado / soft-delete concomitante). Reinstall via RegisterPerson limpa.</summary>
    public bool ClientUninstalled { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class MessageTemplate
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string BackgroundHex { get; set; } = "#1A2332";
    /// <summary>JSON: [{"label":"...","color":"#RRGGBB"},...]</summary>
    public string ResponsesJson { get; set; } = "[]";
    public bool IsActive { get; set; } = true;
}

public class Call
{
    public int Id { get; set; }
    public int FromPersonId { get; set; }
    public Person FromPerson { get; set; } = null!;
    public int ToPersonId { get; set; }
    public Person ToPerson { get; set; } = null!;
    public string MessageTitle { get; set; } = "";
    public string MessageBody { get; set; } = "";
    public string BackgroundHex { get; set; } = "#1A2332";
    public string ResponsesJson { get; set; } = "[]";
    public string? ResponseText { get; set; }
    /// <summary>Chamada original quando esta é escalação para gestor.</summary>
    public int? ParentCallId { get; set; }
    public Call? ParentCall { get; set; }
    public int? ResponderPersonId { get; set; }
    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? SeenAt { get; set; }
}

public class AppRelease
{
    public int Id { get; set; }
    /// <summary>client | admin | admin-simple</summary>
    public string App { get; set; } = "";
    public string Version { get; set; } = "";
    public string PackagePath { get; set; } = "";
    public string PackageSha256 { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
