# Publica os apps Windows na pasta final ComunicadorInterno\
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

New-Item -ItemType Directory -Force -Path `
    "ComunicadorInterno\Admin", `
    "ComunicadorInterno\Client", `
    "ComunicadorInterno\DiscoveryRelay" | Out-Null

dotnet publish src/ComunicadorInterno.Admin/ComunicadorInterno.Admin.csproj -c Release -r win-x64 --self-contained false -o "$root\ComunicadorInterno\Admin"
dotnet publish src/ComunicadorInterno.Client/ComunicadorInterno.Client.csproj -c Release -r win-x64 --self-contained false -o "$root\ComunicadorInterno\Client"
dotnet publish tools/DiscoveryRelay/DiscoveryRelay.csproj -c Release -o "$root\ComunicadorInterno\DiscoveryRelay"

Write-Host ""
Write-Host "Prontos:"
Write-Host "  ComunicadorInterno\Admin\ComunicadorInterno.Admin.exe"
Write-Host "  ComunicadorInterno\Client\ComunicadorInterno.Client.exe"
Write-Host "  ComunicadorInterno\DiscoveryRelay\ComunicadorInterno.DiscoveryRelay.exe"
Write-Host ""
Write-Host "Producao (Portainer/Linux): docker compose up -d"
Write-Host "Dev Windows Desktop:       .\start-server.ps1"
