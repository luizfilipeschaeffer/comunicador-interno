# Publica os apps Windows, versiona, copia para o share UNC e registra no servidor.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$ver = Get-Date -Format "yyyy.MM.dd.HHmm"
$shareRoot = if ($env:COMUNICADOR_SHARE_ROOT) { $env:COMUNICADOR_SHARE_ROOT.TrimEnd('\') } else { "\\192.168.60.160\Instalacao\ComunicadorInterno" }
$serverUrl = if ($env:COMUNICADOR_ADVERTISE_URL) { $env:COMUNICADOR_ADVERTISE_URL.TrimEnd('/') } else { "http://192.168.60.162:5050" }
# Pasta unica por versao — evita Access Denied se Admin/Client estiverem abertos no .stage antigo
$stageRoot = Join-Path $root "ComunicadorInterno\.stage\$ver"
$stageAdmin = Join-Path $stageRoot "Admin"
$stageAdminSimple = Join-Path $stageRoot "AdminSimple"
$stageClient = Join-Path $stageRoot "Client"

Write-Host "Versao: $ver"
Write-Host "Share:  $shareRoot"
Write-Host "Server: $serverUrl"
Write-Host "Stage:  $stageRoot"

New-Item -ItemType Directory -Force -Path `
    "ComunicadorInterno\Admin", `
    "ComunicadorInterno\AdminSimple", `
    "ComunicadorInterno\Client", `
    "ComunicadorInterno\DiscoveryRelay", `
    $stageAdmin, `
    $stageAdminSimple, `
    $stageClient | Out-Null

function Assert-LastExitCode($step) {
    if ($LASTEXITCODE -ne 0) {
        throw "$step falhou (exit $LASTEXITCODE)."
    }
}

function Publish-SingleExe($project, $outDir, $version) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null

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
    Assert-LastExitCode "dotnet publish $project"

    Get-ChildItem $outDir -File |
        Where-Object { $_.Extension -ne '.exe' } |
        Remove-Item -Force -ErrorAction SilentlyContinue
}

function Copy-LocalBestEffort($srcExe, $destDir) {
    New-Item -ItemType Directory -Force -Path $destDir | Out-Null
    $destExe = Join-Path $destDir (Split-Path $srcExe -Leaf)
    try {
        Copy-Item -Path $srcExe -Destination $destExe -Force
        Write-Host "Local: $destExe"
    }
    catch {
        Write-Warning "Nao foi possivel atualizar $destExe (provavelmente em uso). Feche o app e copie de: $srcExe"
    }
}

function Publish-ToShare($appName, $exeName, $srcDir, $version) {
    $destDir = Join-Path $shareRoot $appName
    New-Item -ItemType Directory -Force -Path $destDir | Out-Null
    $src = Join-Path $srcDir $exeName
    if (-not (Test-Path $src)) {
        throw "Exe nao encontrado: $src"
    }
    $destExe = Join-Path $destDir $exeName
    Copy-Item -Path $src -Destination $destExe -Force
    $sha = (Get-FileHash -LiteralPath $destExe -Algorithm SHA256).Hash.ToUpperInvariant()
    $manifest = @{
        version = $version
        file = $exeName
        sha256 = $sha
        publishedAt = (Get-Date).ToString("o")
    } | ConvertTo-Json
    Set-Content -Path (Join-Path $destDir "manifest.json") -Value $manifest -Encoding UTF8
    return @{ Path = $destExe; Sha256 = $sha }
}

function Register-Release($app, $version, $packagePath, $sha256) {
    $body = @{
        app = $app
        version = $version
        packagePath = $packagePath
        packageSha256 = $sha256
    } | ConvertTo-Json
    try {
        Invoke-RestMethod -Method Put -Uri "$serverUrl/api/releases" `
            -ContentType "application/json; charset=utf-8" `
            -Body $body -TimeoutSec 15 | Out-Null
        Write-Host "Release registrada no servidor: $app $version sha=$($sha256.Substring(0,12))..."
    }
    catch {
        Write-Warning "Nao foi possivel registrar release no servidor ($serverUrl): $($_.Exception.Message)"
        Write-Warning "Suba/redeploy o Server no Portainer e rode de novo: .\publish.ps1  (ou so o PUT manual)."
    }
}

Publish-SingleExe "src/ComunicadorInterno.Admin/ComunicadorInterno.Admin.csproj" $stageAdmin $ver
Publish-SingleExe "src/ComunicadorInterno.AdminSimple/ComunicadorInterno.AdminSimple.csproj" $stageAdminSimple $ver
Publish-SingleExe "src/ComunicadorInterno.Client/ComunicadorInterno.Client.csproj" $stageClient $ver

dotnet publish tools/DiscoveryRelay/DiscoveryRelay.csproj -c Release -o "$root\ComunicadorInterno\DiscoveryRelay"
Assert-LastExitCode "dotnet publish DiscoveryRelay"

Copy-LocalBestEffort (Join-Path $stageAdmin "ComunicadorInterno.Admin.exe") "$root\ComunicadorInterno\Admin"
Copy-LocalBestEffort (Join-Path $stageAdminSimple "ComunicadorInterno.AdminSimple.exe") "$root\ComunicadorInterno\AdminSimple"
Copy-LocalBestEffort (Join-Path $stageClient "ComunicadorInterno.Client.exe") "$root\ComunicadorInterno\Client"

$adminPub = Publish-ToShare "Admin" "ComunicadorInterno.Admin.exe" $stageAdmin $ver
$adminSimplePub = Publish-ToShare "AdminSimple" "ComunicadorInterno.AdminSimple.exe" $stageAdminSimple $ver
$clientPub = Publish-ToShare "Client" "ComunicadorInterno.Client.exe" $stageClient $ver
$adminPath = $adminPub.Path
$adminSimplePath = $adminSimplePub.Path
$clientPath = $clientPub.Path

$installSrc = Join-Path $root "install.ps1"
$installCmdSrc = Join-Path $root "install.cmd"
$installDest = Join-Path $shareRoot "install.ps1"
$installCmdDest = Join-Path $shareRoot "install.cmd"
if (-not (Test-Path $installSrc)) {
    throw "install.ps1 nao encontrado: $installSrc"
}
if (-not (Test-Path $installCmdSrc)) {
    throw "install.cmd nao encontrado: $installCmdSrc"
}
Copy-Item -Path $installSrc -Destination $installDest -Force
Copy-Item -Path $installCmdSrc -Destination $installCmdDest -Force

# Copia script de fleet para o share (reexecutavel nas falhas)
$fleetSrc = Join-Path $root "deploy-client-fleet.ps1"
$fleetDest = Join-Path $shareRoot "deploy-client-fleet.ps1"
if (Test-Path $fleetSrc) {
    Copy-Item -Path $fleetSrc -Destination $fleetDest -Force
}

$howToSrc = Join-Path $root "COMO-INSTALAR.txt"
$howToDest = Join-Path $shareRoot "COMO-INSTALAR.txt"
if (Test-Path $howToSrc) {
    Copy-Item -Path $howToSrc -Destination $howToDest -Force
    Write-Host "Install: $howToDest"
}
Write-Host "Install: $installDest"
Write-Host "Install: $installCmdDest"

# 1) Empurra o Client novo + limpa pending em todas as maquinas (admin share)
#    ANTES de registrar o release — assim a atualizacao/reparo é automatica, sem ir em cada mesa.
Write-Host ""
Write-Host "=== Fleet deploy Client (reparo + update automatico) ==="
Write-Host "Obs: C`$ exige admin local (workgroup bloqueia convidado)."
try {
    & $fleetSrc -SrcExe (Join-Path $stageClient "ComunicadorInterno.Client.exe") -ServerUrl $serverUrl -PromptCredential
}
catch {
    Write-Warning "Fleet deploy falhou: $($_.Exception.Message)"
    Write-Warning "Reexecute: .\deploy-client-fleet.ps1 -User Administrator"
}

# 2) Registra releases (Admin/AdminSimple via SignalR; Client ja foi empurrado na frota)
Register-Release "admin" $ver $adminPath $adminPub.Sha256
Register-Release "admin-simple" $ver $adminSimplePath $adminSimplePub.Sha256
Register-Release "client" $ver $clientPath $clientPub.Sha256

# Limpa stages antigos (best-effort; pastas em uso ficam)
Get-ChildItem (Join-Path $root "ComunicadorInterno\.stage") -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -ne $ver } |
    ForEach-Object {
        try { Remove-Item $_.FullName -Recurse -Force -ErrorAction Stop }
        catch { }
    }

Write-Host ""
Write-Host "Prontos (versao $ver):"
Write-Host "  stage:  $stageAdmin\ComunicadorInterno.Admin.exe"
Write-Host "  stage:  $stageAdminSimple\ComunicadorInterno.AdminSimple.exe"
Write-Host "  stage:  $stageClient\ComunicadorInterno.Client.exe"
Write-Host "  Share:  $adminPath"
Write-Host "  Share:  $adminSimplePath"
Write-Host "  Share:  $clientPath"
Write-Host "  Share:  $installDest"
Write-Host "  Share:  $installCmdDest"
Write-Host "  Fleet:  $fleetDest"
Write-Host ""
Write-Host "Client: atualizado via fleet (admin share). Falhas: .\deploy-client-fleet.ps1"
Write-Host "Producao (Portainer/Linux): docker compose up -d / GitOps"
Write-Host "Dev Windows Desktop:       .\start-server.ps1"
