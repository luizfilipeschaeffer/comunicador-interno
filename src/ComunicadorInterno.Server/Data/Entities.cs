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
    public string MachineId { get; set; } = "";
    public int SectorId { get; set; }
    public Sector Sector { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class MessageTemplate
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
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
    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? SeenAt { get; set; }
}
