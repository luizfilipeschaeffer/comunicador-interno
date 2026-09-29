namespace ComunicadorInterno.Shared;

public sealed record RegisterPersonRequest(
    string MachineId,
    string FullName,
    string SectorName,
    bool AsAdmin);

public sealed record PersonDto(
    int Id,
    string FullName,
    string MachineId,
    int SectorId,
    string SectorName,
    bool IsAdmin,
    bool IsOnline);

public sealed record SectorDto(int Id, string Name, bool IsAdmin, int Order);

public sealed record MessageTemplateDto(int Id, string Title, string Body);

public sealed record SendCallRequest(int FromPersonId, int ToPersonId, int? TemplateId, string? CustomBody);

public sealed record CallEventDto(
    int CallId,
    int FromPersonId,
    string FromName,
    int ToPersonId,
    string MessageTitle,
    string MessageBody,
    DateTimeOffset SentAt);

public sealed record CallStatusDto(
    int CallId,
    int ToPersonId,
    string Status,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? SeenAt);

public sealed record AckCallRequest(int CallId, bool Seen);
