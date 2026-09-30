namespace ComunicadorInterno.Shared;

public static class CallFormat
{
    public static string LocalDateTime(DateTimeOffset value) =>
        value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");

    public static string LocalShort(DateTimeOffset value) =>
        value.ToLocalTime().ToString("dd/MM HH:mm");

    public static string? ResponseDuration(DateTimeOffset sentAt, DateTimeOffset? seenAt)
    {
        if (seenAt is null) return null;
        var span = seenAt.Value - sentAt;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours}h {span.Minutes}min {span.Seconds}s";
        if (span.TotalMinutes >= 1)
            return $"{(int)span.TotalMinutes}min {span.Seconds}s";
        return $"{(int)span.TotalSeconds}s";
    }
}
