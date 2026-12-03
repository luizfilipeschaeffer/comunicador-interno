namespace ComunicadorInterno.Installer;

/// <summary>
/// Desinstalação silenciosa via ARP QuietUninstallString:
/// Uninstall.exe --quiet --uninstall --app client|admin|admin-simple
/// </summary>
internal static class QuietUninstallRunner
{
    public static bool IsQuietUninstall(string[] args) =>
        HasFlag(args, "--quiet")
        && (HasFlag(args, "--uninstall") || HasFlag(args, "uninstall")
            || InstallEngine.IsUninstallMode(args));

    public static int Run(string[] args)
    {
        try
        {
            var apps = ParseApps(args);
            if (apps.Count == 0)
            {
                // Sem --app: remove tudo que estiver instalado
                apps.Add("client");
                apps.Add("admin");
                apps.Add("admin-simple");
            }

            if (Wants(apps, "client") && InstallEngine.IsClientInstalled())
            {
                var result = InstallEngine.RunClientUninstallAsync().GetAwaiter().GetResult();
                if (result.ExitCode != 0)
                    return result.ExitCode;
            }

            if (Wants(apps, "admin") && InstallEngine.IsAdminInstalled())
                InstallEngine.UninstallAdmin();

            if (Wants(apps, "admin-simple") && InstallEngine.IsAdminSimpleInstalled())
                InstallEngine.UninstallAdminSimple();

            if (!InstallEngine.AnyProductInstalled())
            {
                ArpRegistration.Unregister();
                ArpRegistration.ScheduleSelfRemoval();
            }
            else
            {
                try { ArpRegistration.Sync(); } catch { /* ignore */ }
            }

            return 0;
        }
        catch
        {
            return 1;
        }
    }

    private static HashSet<string> ParseApps(string[] args)
    {
        var raw = GetArg(args, "--app") ?? GetArg(args, "-a");
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return set;

        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = part.ToLowerInvariant();
            if (p is "all" or "*")
            {
                set.Add("client");
                set.Add("admin");
                set.Add("admin-simple");
                return set;
            }
            if (p is "client" or "admin" or "admin-simple" or "adminsimple")
                set.Add(p == "adminsimple" ? "admin-simple" : p);
        }
        return set;
    }

    private static bool Wants(HashSet<string> apps, string name) => apps.Contains(name);

    private static bool HasFlag(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

    private static string? GetArg(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
