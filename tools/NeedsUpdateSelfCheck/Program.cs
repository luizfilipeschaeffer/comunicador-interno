// Self-check: NeedsUpdate + path canônico do Install no share.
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

// ResolveFreshInstallExe: não deve lançar; com share/default pode retornar path
_ = SilentInstallUpdate.ResolveFreshInstallExe();

var expected = Path.Combine(
    SilentInstallUpdate.DefaultShareRoot.TrimEnd('\\', '/'),
    "Install.exe");
if (!string.Equals(SilentInstallUpdate.ShareInstallExePath, expected, StringComparison.OrdinalIgnoreCase)
    && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("COMUNICADOR_SHARE_ROOT")))
    throw new Exception($"ShareInstallExePath esperado {expected}, veio {SilentInstallUpdate.ShareInstallExePath}");

if (!string.Equals(ReleaseUpdate.CanonicalInstallPackagePath, SilentInstallUpdate.ShareInstallExePath,
        StringComparison.OrdinalIgnoreCase))
    throw new Exception("CanonicalInstallPackagePath deve ser ShareInstallExePath");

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

    var releaseSame = new AppReleaseDto("client", "1.0.0", SilentInstallUpdate.ShareInstallExePath, null);
    if (ReleaseUpdate.LocalNeedsUpdate(releaseSame, tmp, "1.0.0"))
        throw new Exception("LocalNeedsUpdate mesma versão deve ser false");

    var releaseNewer = new AppReleaseDto("client", "9.9.9", SilentInstallUpdate.ShareInstallExePath, null);
    if (!ReleaseUpdate.LocalNeedsUpdate(releaseNewer, tmp, "1.0.0"))
        throw new Exception("LocalNeedsUpdate server mais novo deve ser true");
}
finally
{
    try { File.Delete(tmp); } catch { /* ignore */ }
}

Console.WriteLine("NeedsUpdateSelfCheck OK");
