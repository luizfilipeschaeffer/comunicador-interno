# Dev local no Docker Desktop (Windows) — sobe API + DiscoveryRelay no host.
# Em produção (Portainer/Linux) use só: docker compose up -d
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

if (-not $env:COMUNICADOR_ADVERTISE_URL) {
    $ip = Get-NetIPAddress -AddressFamily IPv4 |
        Where-Object { $_.IPAddress -notlike '127.*' -and $_.PrefixOrigin -ne 'WellKnown' } |
        Select-Object -First 1 -ExpandProperty IPAddress
    $env:COMUNICADOR_ADVERTISE_URL = if ($ip) { "http://${ip}:5050" } else { "http://127.0.0.1:5050" }
}
if (-not $env:COMUNICADOR_DISPLAY_NAME) { $env:COMUNICADOR_DISPLAY_NAME = "Comunicador Interno" }
if (-not $env:COMUNICADOR_INSTANCE_ID) { $env:COMUNICADOR_INSTANCE_ID = "comunicador-1" }

Write-Host "COMUNICADOR_ADVERTISE_URL=$($env:COMUNICADOR_ADVERTISE_URL)"
Write-Host "(modo Windows Dev — em Linux/Portainer o relay nao e necessario)"

dotnet publish tools/DiscoveryRelay/DiscoveryRelay.csproj -c Release -o "$root\ComunicadorInterno\DiscoveryRelay" | Out-Null

# Postgres healthy + Server (migrate/import/seed rodam no startup do .NET).
docker compose -f docker-compose.windows-dev.yml up -d --build

Get-Process ComunicadorInterno.DiscoveryRelay -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Process -FilePath "$root\ComunicadorInterno\DiscoveryRelay\ComunicadorInterno.DiscoveryRelay.exe" `
    -WorkingDirectory "$root\ComunicadorInterno\DiscoveryRelay"

Write-Host "Pronto. API + DiscoveryRelay no host."
Write-Host "Studio (opcional): .\db-studio.ps1"
