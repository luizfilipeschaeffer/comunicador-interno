# Abre UI web do SQLite.
#   .\start-sqlite-web.ps1              → data\comunicador.db local (dev)
#   .\start-sqlite-web.ps1 -ProdHint    → URL do sqlite-web / API no Server de produção
#   .\start-sqlite-web.ps1 -DbPath X    → arquivo .db específico (cópia read-only do volume)
#
# Produção: após redeploy Portainer, o sidecar monta comunicador-data → http://IP:5052
# NÃO use 127.0.0.1 desta máquina de dev para investigar Guinther/Bernardinho.

param(
    [switch]$ProdHint,
    [string]$DbPath
)

$ErrorActionPreference = "Stop"
$port = if ($env:SQLITE_WEB_PORT) { $env:SQLITE_WEB_PORT } else { "5052" }
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$advertise = if ($env:COMUNICADOR_ADVERTISE_URL) { $env:COMUNICADOR_ADVERTISE_URL } else { "http://192.168.60.162:5050" }

if ($ProdHint) {
    $ui = $advertise -replace ':5050(\b|$)', ":$port"
    Write-Host "Producao (volume comunicador-data no Portainer):"
    Write-Host "  sqlite-web: $ui"
    Write-Host "  API (leitura): $($advertise.TrimEnd('/'))/api/people"
    Write-Host "Nao apague linhas — no Admin use Remover pessoa (IsActive=false)."
    return
}

$db = if ($DbPath) { $DbPath } else { Join-Path $root "data\comunicador.db" }
if (-not (Test-Path $db)) {
    Write-Error "Banco nao encontrado: $db"
}

try {
    $py = Join-Path $root ".tools\sqlite-web\Scripts\python.exe"
    if (Test-Path $py) {
        $script = "import sqlite3; c=sqlite3.connect(r'''$db'''); print(','.join(r[1] for r in c.execute('PRAGMA table_info(People)')))"
        $cols = & $py -c $script
        if ($cols -notmatch "MacAddress") {
            Write-Warning "DB local sem coluna MacAddress (stub/dev). Banco real: .\start-sqlite-web.ps1 -ProdHint"
        }
    }
} catch { }

docker info 2>$null | Out-Null
if ($LASTEXITCODE -eq 0 -and -not $DbPath) {
    Push-Location $root
    try {
        docker compose -f docker-compose.windows-dev.yml up -d sqlite-web
        Write-Host "sqlite-web (Docker/local): http://127.0.0.1:$port"
        Write-Host "Producao: .\start-sqlite-web.ps1 -ProdHint"
        return
    } finally {
        Pop-Location
    }
}

$sqliteWeb = Join-Path $root ".tools\sqlite-web\Scripts\sqlite_web.exe"
if (-not (Test-Path $sqliteWeb)) {
    Write-Error "Docker indisponivel e .tools\sqlite-web nao instalado."
}

Write-Host "sqlite-web: http://127.0.0.1:$port  db=$db  (Ctrl+C para parar)"
Write-Host "Producao: .\start-sqlite-web.ps1 -ProdHint"
& $sqliteWeb $db -H 127.0.0.1 -p $port
