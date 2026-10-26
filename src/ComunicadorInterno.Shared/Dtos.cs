namespace ComunicadorInterno.Shared;

public sealed record MessageResponseOptionDto(string Label, string ColorHex);

public sealed record RegisterPersonRequest(
    string MachineId,
    string FullName,
    string SectorName,
    bool AsAdmin,
    bool Reassociate = false,
    string? IpAddress = null,
    string? HostName = null,
    bool IsManager = false);

public sealed record PersonDto(
    int Id,
    string FullName,
    string MachineId,
    int SectorId,
    string SectorName,
    bool IsAdmin,
    bool IsOnline,
    string? AppVersion = null,
    string? UpdateState = null,
    string? LastIpAddress = null,
    string? HostName = null,
    bool IsManager = false,
    bool IsAvailable = false,
    string? Nickname = null,
    string? Extension = null);

public sealed record AppReleaseDto(string App, string Version, string PackagePath, string? PackageSha256 = null);

public sealed record UpdateAvailableDto(string App, string Version, string PackagePath, string? PackageSha256 = null);

public sealed record SectorDto(int Id, string Name, bool IsAdmin, int Order);

public sealed record MessageTemplateDto(
    int Id,
    string Code,
    string Title,
    string Body,
    string BackgroundHex,
    IReadOnlyList<MessageResponseOptionDto> Responses);

public sealed record SendCallRequest(int FromPersonId, int ToPersonId, int? TemplateId, string? CustomBody);

public sealed record CallEventDto(
    int CallId,
    int FromPersonId,
    string FromName,
    int ToPersonId,
    string MessageTitle,
    string MessageBody,
    string BackgroundHex,
    IReadOnlyList<MessageResponseOptionDto> Responses,
    DateTimeOffset SentAt,
    bool IsEscalation = false,
    string? EscalationInfo = null);

public sealed record CallStatusDto(
    int CallId,
    int ToPersonId,
    string Status,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? SeenAt,
    string? Response,
    DateTimeOffset SentAt,
    string MessageTitle,
    string? ResponseColorHex = null,
    string? ResponderName = null);

public sealed record AckCallRequest(int CallId, bool Seen, string? Response);

public sealed record CallHistoryItemDto(
    int CallId,
    string MessageTitle,
    string MessageBody,
    DateTimeOffset SentAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? SeenAt,
    string? ResponseText,
    string? FromName = null,
    string? ToName = null,
    string? ToSectorName = null);
