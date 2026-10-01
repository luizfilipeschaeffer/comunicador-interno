namespace ComunicadorInterno.Shared;

public static class HubEvents
{
    public const string IncomingCall = "IncomingCall";
    public const string CallStatusChanged = "CallStatusChanged";
    public const string CallDismissed = "CallDismissed";
    public const string PersonUpserted = "PersonUpserted";
    public const string PresenceChanged = "PresenceChanged";
    public const string PeopleSnapshot = "PeopleSnapshot";
    public const string UpdateAvailable = "UpdateAvailable";
    public const string PersonRemoved = "PersonRemoved";
}
