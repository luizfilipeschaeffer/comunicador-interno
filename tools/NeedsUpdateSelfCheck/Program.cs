// Self-check: NeedsUpdate + URL canônica do Install no GitHub Releases.
// Rodar: dotnet run --project tools/NeedsUpdateSelfCheck
using ComunicadorInterno.Shared;

if (SilentInstallUpdate.ShouldRefresh(null, "ABC"))
{ /* ok */ }
else
    throw new Exception("ShouldRefresh(null, hash) deve ser true");

if (SilentInstallUpdate.ShouldRefresh("ABC", "ABC"))
    throw new Exception("ShouldRefresh iguais deve ser false");

if (!SilentInstallUpdate.ShouldRefresh("AAA", "BBB"))
    throw new Exception("ShouldRefresh diferentes deve ser true");

if (!string.Equals(SilentInstallUpdate.InstallPackageApiPath, "/api/releases/install-package",
        StringComparison.Ordinal))
    throw new Exception("InstallPackageApiPath canônico mudou");

if (string.IsNullOrWhiteSpace(SilentInstallUpdate.ResolveServerUrl("http://example:5050/")))
    throw new Exception("ResolveServerUrl deve aceitar hint");
if (!string.Equals(SilentInstallUpdate.ResolveServerUrl("http://example:5050/"), "http://example:5050",
        StringComparison.OrdinalIgnoreCase))
    throw new Exception("ResolveServerUrl deve trimmar barra final");

_ = SilentInstallUpdate.ResolveFreshInstallExe();

if (!SilentInstallUpdate.IsHttpUrl(SilentInstallUpdate.LatestReleaseDownloadUrl))
    throw new Exception("LatestReleaseDownloadUrl deve ser http(s)");

var expectedLatest =
    $"https://github.com/{SilentInstallUpdate.DefaultGitHubRepo}/releases/latest/download/{SilentInstallUpdate.DefaultReleaseAsset}";
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("COMUNICADOR_RELEASE_REPO"))
    && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("COMUNICADOR_RELEASE_ASSET"))
    && !string.Equals(SilentInstallUpdate.LatestReleaseDownloadUrl, expectedLatest, StringComparison.OrdinalIgnoreCase))
    throw new Exception($"LatestReleaseDownloadUrl esperado {expectedLatest}, veio {SilentInstallUpdate.LatestReleaseDownloadUrl}");

if (!string.Equals(ReleaseUpdate.CanonicalInstallPackagePath, SilentInstallUpdate.LatestReleaseDownloadUrl,
        StringComparison.OrdinalIgnoreCase))
    throw new Exception("CanonicalInstallPackagePath deve ser LatestReleaseDownloadUrl");

var tagged = SilentInstallUpdate.ReleaseDownloadUrl("2026.03.04.1200");
if (!tagged.Contains("/releases/download/v2026.03.04.1200/", StringComparison.OrdinalIgnoreCase))
    throw new Exception($"ReleaseDownloadUrl deve prefixar v: {tagged}");

if (!SilentInstallUpdate.IsHttpUrl("https://github.com/x/y/releases/latest/download/Install.exe"))
    throw new Exception("IsHttpUrl https deve ser true");
if (SilentInstallUpdate.IsHttpUrl(@"\\server\share\Install.exe"))
    throw new Exception("IsHttpUrl UNC deve ser false");

// NeedsUpdate: mesma versão → false (sem precisar de arquivo real — path inexistente = false)
if (FileSha256.NeedsUpdate("DEAD", "1.0.0", @"C:\nao\existe.exe", "1.0.0"))
    throw new Exception("NeedsUpdate com exe inexistente deve ser false");

var tmp = Path.Combine(Path.GetTempPath(), $"ci-needs-{Guid.NewGuid():N}.bin");
try
{
    File.WriteAllBytes(tmp, [1, 2, 3, 4]);
    if (FileSha256.NeedsUpdate(null, "1.0.0", tmp, "1.0.0"))
        throw new Exception("NeedsUpdate versões iguais deve ser false");
    if (!FileSha256.NeedsUpdate(null, "2.0.0", tmp, "1.0.0"))
        throw new Exception("NeedsUpdate server mais novo (sem sha) deve ser true");
    if (FileSha256.NeedsUpdate(null, "1.0.0", tmp, "2.0.0"))
        throw new Exception("NeedsUpdate local mais novo deve ser false");

    var releaseSame = new AppReleaseDto("client", "1.0.0", SilentInstallUpdate.LatestReleaseDownloadUrl, null);
    if (ReleaseUpdate.LocalNeedsUpdate(releaseSame, tmp, "1.0.0"))
        throw new Exception("LocalNeedsUpdate mesma versão deve ser false");

    var releaseNewer = new AppReleaseDto("client", "9.9.9", SilentInstallUpdate.LatestReleaseDownloadUrl, null);
    if (!ReleaseUpdate.LocalNeedsUpdate(releaseNewer, tmp, "1.0.0"))
        throw new Exception("LocalNeedsUpdate server mais novo deve ser true");
}
finally
{
    try { File.Delete(tmp); } catch { /* ignore */ }
}

if (!GitHubRelease.LocalNeedsUpdate(new GitHubRelease.LatestInfo("9.9.9", "v9.9.9", SilentInstallUpdate.LatestReleaseDownloadUrl), "1.0.0"))
    throw new Exception("GitHub LocalNeedsUpdate deve ser true quando latest é mais novo");
if (GitHubRelease.LocalNeedsUpdate(new GitHubRelease.LatestInfo("1.0.0", "v1.0.0", SilentInstallUpdate.LatestReleaseDownloadUrl), "1.0.0"))
    throw new Exception("GitHub LocalNeedsUpdate deve ser false quando versões iguais");

QuietUpdateTask.SelfCheck();

Console.WriteLine("NeedsUpdateSelfCheck OK");
