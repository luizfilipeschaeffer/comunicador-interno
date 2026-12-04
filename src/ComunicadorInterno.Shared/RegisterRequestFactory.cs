namespace ComunicadorInterno.Shared;

public static class RegisterRequestFactory
{
    public static RegisterPersonRequest FromIdentity(
        LocalIdentity identity,
        string fullName,
        string sectorName,
        bool asAdmin,
        bool reassociate = false)
    {
        LocalStore.EnsureHardwareIdentity(identity);
        return new RegisterPersonRequest(
            AppConstants.MachineIdForRole(identity.MachineId, asAdmin),
            fullName.Trim(),
            sectorName,
            asAdmin,
            reassociate,
            identity.LastIpAddress,
            identity.HostName,
            asAdmin ? false : identity.IsManager,
            identity.MachineGuid);
    }
}

public static class HubError
{
    public static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(e.Message) && !parts.Contains(e.Message))
                parts.Add(e.Message.Trim());
        }

        return parts.Count == 0 ? ex.GetType().Name : string.Join(" — ", parts);
    }
}
