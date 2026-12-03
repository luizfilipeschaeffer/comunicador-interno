# Ponte 1x para frota mid (SilentInstall com Install.exe local defasado/ACL):
# roda o Install.exe DO UNC (nao o ProgramData velho) e aplica --quiet --update.
# Frota legado (pré-Install quiet) atualiza via Admin "Forçar" se o share tiver
# Client\ComunicadorInterno.Client.exe no PackagePath do release.
#
# Exemplos:
#   .\bootstrap-install-update.ps1
#   .\bootstrap-install-update.ps1 -App client
#   .\bootstrap-install-update.ps1 -InstallExe "\\192.168.60.160\Instalacao\ComunicadorInterno\Install.exe"

param(
    [ValidateSet('all', 'client', 'admin', 'admin-simple')]
    [string]$App = 'all',
    [string]$InstallExe = ""
)

$ErrorActionPreference = "Stop"

if (-not $InstallExe) {
    $shareRoot = if ($env:COMUNICADOR_SHARE_ROOT) {
        $env:COMUNICADOR_SHARE_ROOT.TrimEnd('\')
    } else {
        "\\192.168.60.160\Instalacao\ComunicadorInterno"
    }
    $InstallExe = Join-Path $shareRoot "Install.exe"
}

if (-not (Test-Path -LiteralPath $InstallExe)) {
    throw "Install.exe nao encontrado: $InstallExe"
}

Write-Host "Bootstrap update silencioso"
Write-Host "  Install: $InstallExe"
Write-Host "  App:     $App"
Write-Host "  (sem --local: o instalador copia UNC → ProgramData e relauncha)"

$p = Start-Process -FilePath $InstallExe `
    -ArgumentList @('--quiet', '--update', '--app', $App) `
    -Wait -PassThru -WindowStyle Hidden

if ($p.ExitCode -ne 0) {
    throw "Install quiet update falhou (exit $($p.ExitCode))."
}

Write-Host "OK — ProgramData atualizado; proximos 'Buscar atualizacao' / 'Forcar atualizacao' usam o Install novo."
