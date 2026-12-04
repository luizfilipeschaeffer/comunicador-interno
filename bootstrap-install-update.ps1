# Ponte 1x para frota mid (SilentInstall com Install.exe local defasado/ACL):
# baixa o Install.exe do GitHub Releases (ou usa -InstallExe) e aplica --quiet --update.
#
# Exemplos:
#   .\bootstrap-install-update.ps1
#   .\bootstrap-install-update.ps1 -App client
#   .\bootstrap-install-update.ps1 -InstallExe "C:\temp\Install.exe"

param(
    [ValidateSet('all', 'client', 'admin', 'admin-simple')]
    [string]$App = 'all',
    [string]$InstallExe = ""
)

$ErrorActionPreference = "Stop"

$githubRepo = if ($env:COMUNICADOR_RELEASE_REPO) { $env:COMUNICADOR_RELEASE_REPO.Trim().Trim('/') } else { "luizfilipeschaeffer/comunicador-interno" }
$latestUrl = "https://github.com/$githubRepo/releases/latest/download/Install.exe"

if (-not $InstallExe) {
    $cacheDir = Join-Path $env:ProgramData "ComunicadorInterno\Installer"
    New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null
    $InstallExe = Join-Path $cacheDir "Install.exe"
    Write-Host "Baixando $latestUrl ..."
    Invoke-WebRequest -Uri $latestUrl -OutFile $InstallExe -UseBasicParsing
}

if (-not (Test-Path -LiteralPath $InstallExe)) {
    throw "Install.exe nao encontrado: $InstallExe"
}

Write-Host "Bootstrap update silencioso"
Write-Host "  Install: $InstallExe"
Write-Host "  App:     $App"

$p = Start-Process -FilePath $InstallExe `
    -ArgumentList @('--quiet', '--update', '--app', $App, '--local') `
    -Wait -PassThru -WindowStyle Hidden

Write-Host "Exit: $($p.ExitCode)"
exit $p.ExitCode
