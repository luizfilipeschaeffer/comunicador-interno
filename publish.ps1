# Publica os apps Windows, versiona, copia para o share UNC e registra no servidor.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$ver = Get-Date -Format "yyyy.MM.dd.HHmm"
$shareRoot = if ($env:COMUNICADOR_SHARE_ROOT) { $env:COMUNICADOR_SHARE_ROOT.TrimEnd('\') } else { "\\192.168.60.160\Instalacao\ComunicadorInterno" }
$serverUrl = if ($env:COMUNICADOR_ADVERTISE_URL) { $env:COMUNICADOR_ADVERTISE_URL.TrimEnd('/') } else { "http://192.168.60.60:5050" }

Write-Host "Versao: $ver"
Write-Host "Share:  $shareRoot"
Write-Host "Server: $serverUrl"

New-Item -ItemType Directory -Force -Path `
    "ComunicadorInterno\Admin", `
    "ComunicadorInterno\Client", `
    "ComunicadorInterno\DiscoveryRelay" | Out-Null

function Publish-SingleExe($project, $outDir, $version) {
    Remove-Item "$outDir\*" -Force -Recurse -ErrorAction SilentlyContinue
    dotnet publish $project `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -p:Version=$version `
        -p:InformationalVersion=$version `
        -o $outDir
    Get-ChildItem $outDir -File |
        Where-Object { $_.Extension -ne '.exe' } |
        Remove-Item -Force
}

function Publish-ToShare($appName, $exeName, $localDir, $version) {
    $destDir = Join-Path $shareRoot $appName
    New-Item -ItemType Directory -Force -Path $destDir | Out-Null
    $src = Join-Path $localDir $exeName
    if (-not (Test-Path $src)) {
        throw "Exe nao encontrado: $src"
    }
    $destExe = Join-Path $destDir $exeName
    Copy-Item -Path $src -Destination $destExe -Force
    $manifest = @{ version = $version; file = $exeName; publishedAt = (Get-Date).ToString("o") } | ConvertTo-Json
    Set-Content -Path (Join-Path $destDir "manifest.json") -Value $manifest -Encoding UTF8
    return $destExe
}

function Register-Release($app, $version, $packagePath) {
    $body = @{ app = $app; version = $version; packagePath = $packagePath } | ConvertTo-Json
    try {
        Invoke-RestMethod -Method Put -Uri "$serverUrl/api/releases" `
            -ContentType "application/json; charset=utf-8" `
            -Body $body -TimeoutSec 15 | Out-Null
        Write-Host "Release registrada no servidor: $app $version"
    }
    catch {
        Write-Warning "Nao foi possivel registrar release no servidor ($serverUrl): $($_.Exception.Message)"
    }
}

Publish-SingleExe "src/ComunicadorInterno.Admin/ComunicadorInterno.Admin.csproj" "$root\ComunicadorInterno\Admin" $ver
Publish-SingleExe "src/ComunicadorInterno.Client/ComunicadorInterno.Client.csproj" "$root\ComunicadorInterno\Client" $ver

dotnet publish tools/DiscoveryRelay/DiscoveryRelay.csproj -c Release -o "$root\ComunicadorInterno\DiscoveryRelay"

$adminPath = Publish-ToShare "Admin" "ComunicadorInterno.Admin.exe" "$root\ComunicadorInterno\Admin" $ver
$clientPath = Publish-ToShare "Client" "ComunicadorInterno.Client.exe" "$root\ComunicadorInterno\Client" $ver

Register-Release "admin" $ver $adminPath
Register-Release "client" $ver $clientPath

Write-Host ""
Write-Host "Prontos (arquivo unico cada):"
Write-Host "  ComunicadorInterno\Admin\ComunicadorInterno.Admin.exe  ($ver)"
Write-Host "  ComunicadorInterno\Client\ComunicadorInterno.Client.exe  ($ver)"
Write-Host "  ComunicadorInterno\DiscoveryRelay\ComunicadorInterno.DiscoveryRelay.exe"
Write-Host "Share:"
Write-Host "  $adminPath"
Write-Host "  $clientPath"
Write-Host ""
Write-Host "Producao (Portainer/Linux): docker compose up -d"
Write-Host "Dev Windows Desktop:       .\start-server.ps1"
