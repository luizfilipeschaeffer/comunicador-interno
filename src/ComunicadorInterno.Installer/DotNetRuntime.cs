using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Microsoft.Win32;

namespace ComunicadorInterno.Installer;

/// <summary>Um único .NET 8 Desktop Runtime no PC para Client + Admin.</summary>
internal static class DotNetRuntime
{
    private const string DownloadUrl =
        "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe";

    public static bool IsInstalled()
    {
        try
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            if (Directory.Exists(root))
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith("8.", StringComparison.Ordinal))
                        return true;
                }
            }
        }
        catch { /* ignore */ }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App");
            if (key is not null)
            {
                foreach (var v in key.GetValueNames())
                {
                    if (v.StartsWith("8.", StringComparison.Ordinal))
                        return true;
                }
            }
        }
        catch { /* ignore */ }

        return false;
    }

    public static async Task InstallAsync(IProgress<string>? progress, CancellationToken ct = default)
    {
        var temp = Path.Combine(Path.GetTempPath(), "windowsdesktop-runtime-8-win-x64.exe");
        progress?.Report("Baixando .NET 8 Desktop Runtime…");

        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
        using (var resp = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var fs = File.Create(temp);
            await resp.Content.CopyToAsync(fs, ct);
        }

        progress?.Report("Instalando .NET 8 Desktop Runtime (silencioso)…");
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = temp,
            Arguments = "/install /quiet /norestart",
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Não foi possível iniciar o instalador do .NET.");

        await proc.WaitForExitAsync(ct);
        try { File.Delete(temp); } catch { /* ignore */ }

        if (!IsInstalled())
            throw new InvalidOperationException(
                "Runtime ainda não detectado após a instalação. Reinicie o PC e tente de novo.");
    }
}
