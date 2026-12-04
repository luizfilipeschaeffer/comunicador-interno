# Abre o instalador oficial do Comunicador Interno (baixa Install.exe do GitHub Releases).
# Executar como Administrador.

$ErrorActionPreference = "Stop"

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($id)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-IsAdmin)) {
    Write-Host "Elevando para Administrador..."
    $argList = @(
        "-NoProfile",
        "-ExecutionPolicy", "Bypass",
        "-File", $PSCommandPath
    )
    Start-Process -FilePath "powershell.exe" -Verb RunAs -ArgumentList $argList | Out-Null
    exit
}

$githubRepo = if ($env:COMUNICADOR_RELEASE_REPO) { $env:COMUNICADOR_RELEASE_REPO.Trim().Trim('/') } else { "luizfilipeschaeffer/comunicador-interno" }
$latestUrl = "https://github.com/$githubRepo/releases/latest/download/Install.exe"
$cacheDir = Join-Path $env:ProgramData "ComunicadorInterno\Installer"
New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null
$installExe = Join-Path $cacheDir "Install.exe"

Clear-Host
Write-Host "========================================"
Write-Host " Comunicador Interno - Instalacao"
Write-Host "========================================"
Write-Host ""
Write-Host "Baixando $latestUrl ..."
Invoke-WebRequest -Uri $latestUrl -OutFile $installExe -UseBasicParsing

if (-not (Test-Path -LiteralPath $installExe)) {
    Write-Host "ERRO: nao foi possivel baixar Install.exe." -ForegroundColor Red
    Read-Host "Enter para sair"
    exit 1
}

Write-Host "Abrindo instalador: $installExe"
Write-Host ""
Start-Process -FilePath $installExe -Wait
exit 0
