using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Log na pasta de instalação do processo: {dir do .exe}\logs\yyyy-MM-dd.log
/// (Client / Admin / AdminSimple / Server — cada um na própria pasta instalada).
/// Nunca lança — falha de disco/ACL é ignorada.
/// </summary>
public static class AppFileLog
{
    private static readonly object Gate = new();
    private static DateOnly _lastPruneDay = DateOnly.MinValue;
    private static string? _baseDirOverride;
    private const int KeepDays = 14;

    /// <summary>Override para testes; null = pasta do executável em execução.</summary>
    public static void SetBaseDir(string? directory) =>
        _baseDirOverride = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory.Trim());

    public static string BaseDir
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_baseDirOverride))
                return _baseDirOverride!;
            try
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    var dir = Path.GetDirectoryName(exe);
                    if (!string.IsNullOrWhiteSpace(dir))
                        return Path.GetFullPath(dir);
                }
            }
            catch { /* ignore */ }

            return Path.GetFullPath(AppContext.BaseDirectory.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
    }

    public static string LogDir => Path.Combine(BaseDir, "logs");

    public static void Info(string app, string message) => Write(app, "INFO", message);
    public static void Warn(string app, string message) => Write(app, "WARN", message);
    public static void Error(string app, string message) => Write(app, "ERROR", message);

    /// <summary>Cria logs\ com ACL de Users Modify (serviço SYSTEM chama no boot).</summary>
    public static void EnsureReady()
    {
        try { EnsureLogsAcl(LogDir); }
        catch { /* ignore */ }
    }

    public static void Write(string app, string level, string message)
    {
        try
        {
            var dir = LogDir;
            EnsureLogsAcl(dir);
            var path = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
            var tag = string.IsNullOrWhiteSpace(app) ? "App" : app.Trim();
            var line =
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{Environment.MachineName}] [{tag}] {message}{Environment.NewLine}";
            lock (Gate)
            {
                File.AppendAllText(path, line);
                PruneOldFiles(dir);
            }
        }
        catch
        {
            // logging never breaks the app
        }
    }

    /// <summary>ponytail: grava e lê uma linha; falha se o log não persistir.</summary>
    public static void SelfCheck()
    {
        var prev = _baseDirOverride;
        var temp = Path.Combine(Path.GetTempPath(), "ComunicadorInternoLogSelfCheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            SetBaseDir(temp);
            var marker = "selfcheck-" + Guid.NewGuid().ToString("N");
            Info("SelfCheck", marker);
            var path = Path.Combine(LogDir, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
            if (!File.Exists(path) || !File.ReadAllText(path).Contains(marker, StringComparison.Ordinal))
                throw new InvalidOperationException("AppFileLog: escrita/leitura falhou.");
        }
        finally
        {
            SetBaseDir(prev);
            try { Directory.Delete(temp, recursive: true); } catch { /* ignore */ }
        }
    }

    private static void PruneOldFiles(string dir)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (_lastPruneDay == today)
            return;
        _lastPruneDay = today;

        var cutoff = DateTime.Now.Date.AddDays(-KeepDays);
        foreach (var file in Directory.EnumerateFiles(dir, "*.log"))
        {
            try
            {
                if (File.GetLastWriteTime(file) < cutoff)
                    File.Delete(file);
            }
            catch { /* ignore */ }
        }
    }

    private static void EnsureLogsAcl(string dir)
    {
        Directory.CreateDirectory(dir);
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            EnsureLogsAclWindows(dir);
        }
        catch { /* best-effort — SYSTEM/dono da pasta ainda grava */ }
    }

    [SupportedOSPlatform("windows")]
    private static void EnsureLogsAclWindows(string dir)
    {
        var di = new DirectoryInfo(dir);
        var ds = di.GetAccessControl();
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        ds.AddAccessRule(new FileSystemAccessRule(
            users,
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        di.SetAccessControl(ds);
    }
}
