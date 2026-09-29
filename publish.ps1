# Publica os apps Windows na pasta final ComunicadorInterno\
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

New-Item -ItemType Directory -Force -Path `
    "ComunicadorInterno\Admin", `
    "ComunicadorInterno\Client", `
    "ComunicadorInterno\DiscoveryRelay" | Out-Null

function Publish-SingleExe($project, $outDir) {
    Remove-Item "$outDir\*" -Force -Recurse -ErrorAction SilentlyContinue
    dotnet publish $project `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $outDir
    Get-ChildItem $outDir -File |
        Where-Object { $_.Extension -ne '.exe' } |
        Remove-Item -Force
}

Publish-SingleExe "src/ComunicadorInterno.Admin/ComunicadorInterno.Admin.csproj" "$root\ComunicadorInterno\Admin"
Publish-SingleExe "src/ComunicadorInterno.Client/ComunicadorInterno.Client.csproj" "$root\ComunicadorInterno\Client"

dotnet publish tools/DiscoveryRelay/DiscoveryRelay.csproj -c Release -o "$root\ComunicadorInterno\DiscoveryRelay"

Write-Host ""
Write-Host "Prontos (arquivo unico cada):"
Write-Host "  ComunicadorInterno\Admin\ComunicadorInterno.Admin.exe"
Write-Host "  ComunicadorInterno\Client\ComunicadorInterno.Client.exe"
Write-Host "  ComunicadorInterno\DiscoveryRelay\ComunicadorInterno.DiscoveryRelay.exe"
Write-Host ""
Write-Host "Producao (Portainer/Linux): docker compose up -d"
Write-Host "Dev Windows Desktop:       .\start-server.ps1"
