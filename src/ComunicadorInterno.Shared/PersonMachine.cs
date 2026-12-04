namespace ComunicadorInterno.Shared;

/// <summary>MAC da conexão vs MachineId/MacAddress da pessoa no servidor.</summary>
public static class PersonMachine
{
    public static bool Matches(string? offeredMachineId, string? personMachineId, string? personMacAddress)
    {
        var offered = AppConstants.RawMacFromMachineId(offeredMachineId);
        if (string.IsNullOrWhiteSpace(offered))
            return false;

        var stored = !string.IsNullOrWhiteSpace(personMacAddress)
            ? personMacAddress.Trim().ToUpperInvariant()
            : AppConstants.RawMacFromMachineId(personMachineId);

        return !string.IsNullOrWhiteSpace(stored)
            && string.Equals(offered, stored, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>ponytail: check Match; falha se a lógica quebrar.</summary>
    public static void SelfCheck()
    {
        if (!Matches("AABBCCDDEEFF", "AABBCCDDEEFF|ADM", "AABBCCDDEEFF"))
            throw new InvalidOperationException("PersonMachine: MAC deve bater com |ADM.");
        if (!Matches("aabbccddeeff", "AABBCCDDEEFF", null))
            throw new InvalidOperationException("PersonMachine: fallback MachineId falhou.");
        if (Matches("112233445566", "AABBCCDDEEFF", "AABBCCDDEEFF"))
            throw new InvalidOperationException("PersonMachine: MAC diferente não deve bater.");
        if (Matches("", "AABBCCDDEEFF", "AABBCCDDEEFF"))
            throw new InvalidOperationException("PersonMachine: offered vazio não deve bater.");
        // Join sem MAC / MAC errado não pode entrar no mesmo person — dois PCs independentes
        if (Matches(null, "AABBCCDDEEFF", "AABBCCDDEEFF"))
            throw new InvalidOperationException("PersonMachine: null não deve bater.");
    }
}
