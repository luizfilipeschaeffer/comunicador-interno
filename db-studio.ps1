# Abre Prisma Studio no Postgres local (editar/consultar dados).
#   .\db-studio.ps1
# Requer: npm install, Postgres no ar, DATABASE_URL no .env (ou default abaixo).

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

if (-not $env:DATABASE_URL) {
    $env:DATABASE_URL = "postgresql://comunicador:comunicador@127.0.0.1:5433/comunicador"
}

if (-not (Test-Path (Join-Path $root "node_modules\prisma"))) {
    Write-Host "Instalando deps npm..."
    npm install
}

Write-Host "Prisma Studio → DATABASE_URL=$($env:DATABASE_URL -replace ':[^:@/]+@', ':***@')"
Write-Host "Nao apague linhas de People — no Admin use Remover pessoa (IsActive=false)."
npm run db:studio
