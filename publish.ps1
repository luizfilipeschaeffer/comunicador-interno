# Publica os apps Windows, versiona, copia para o share UNC e registra no servidor.
# Por padrao so publica o que mudou desde a ultima publicacao (e working tree).
# Use -All para forcar tudo, ou -Apps Admin,Client para escolher.
param(
    [switch]$All,
    [ValidateSet('Admin', 'AdminSimple', 'Client', 'DiscoveryRelay')]
    [string[]]$Apps
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$ver = Get-Date -Format "yyyy.MM.dd.HHmm"
$shareRoot = if ($env:COMUNICADOR_SHARE_ROOT) { $env:COMUNICADOR_SHARE_ROOT.TrimEnd('\') } else { "\\192.168.60.160\Instalacao\ComunicadorInterno" }
$serverUrl = if ($env:COMUNICADOR_ADVERTISE_URL) { $env:COMUNICADOR_ADVERTISE_URL.TrimEnd('/') } else { "http://192.168.60.162:5050" }
$stageRoot = Join-Path $root "ComunicadorInterno\.stage\$ver"
$statePath = Join-Path $root "ComunicadorInterno\.publish-state.json"

Write-Host "Versao: $ver"
Write-Host "Share:  $shareRoot"
Write-Host "Server: $serverUrl"
Write-Host "Stage:  $stageRoot"

function Assert-LastExitCode($step) {
    if ($LASTEXITCODE -ne 0) {
        throw "$step falhou (exit $LASTEXITCODE)."
    }
}

function Read-PublishState {
    if (-not (Test-Path $statePath)) { return @{} }
    try {
        $raw = Get-Content $statePath -Raw -Encoding UTF8 | ConvertFrom-Json
        $map = @{}
        foreach ($p in $raw.PSObject.Properties) {
            $map[$p.Name] = [string]$p.Value.commit
        }
        return $map
    }
    catch {
        return @{}
    }
}

function Save-PublishState($state) {
    $dir = Split-Path $statePath -Parent
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $obj = [ordered]@{}
    foreach ($key in ($state.Keys | Sort-Object)) {
        $obj[$key] = @{
            commit = $state[$key]
            publishedAt = (Get-Date).ToString("o")
        }
    }
    ($obj | ConvertTo-Json -Depth 4) | Set-Content -Path $statePath -Encoding UTF8
}

function Get-HeadCommit {
    $c = git rev-parse HEAD 2>$null
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($c)) { return $null }
    return $c.Trim()
}

function Test-PathsChanged($watchPaths, $sinceCommit) {
    foreach ($p in $watchPaths) {
        if (-not (Test-Path $p)) { continue }

        # Working tree (staged + unstaged) e untracked
        $dirty = git status --porcelain -- $p 2>$null
        if ($LASTEXITCODE -eq 0 -and $dirty) { return $true }

        if ($sinceCommit) {
            $diff = git diff --name-only "$sinceCommit" HEAD -- $p 2>$null
            if ($LASTEXITCODE -eq 0 -and $diff) { return $true }
        }
        else {
            # Sem stamp: trata como mudado (primeira publicacao / estado perdido)
            return $true
        }
    }
    return $false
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
        Write-Warning "Suba/redeploy o Server no Portainer e rode de novo: .\publish.ps1"
    }
}

$catalog = @(
    @{
        Key = 'Admin'
        ReleaseApp = 'admin'
        Exe = 'ComunicadorInterno.Admin.exe'
        Project = 'src/ComunicadorInterno.Admin/ComunicadorInterno.Admin.csproj'
        LocalDir = 'ComunicadorInterno\Admin'
        ShareName = 'Admin'
        Watch = @('src/ComunicadorInterno.Admin', 'src/ComunicadorInterno.Shared')
    },
    @{
        Key = 'AdminSimple'
        ReleaseApp = 'admin-simple'
        Exe = 'ComunicadorInterno.AdminSimple.exe'
        Project = 'src/ComunicadorInterno.AdminSimple/ComunicadorInterno.AdminSimple.csproj'
        LocalDir = 'ComunicadorInterno\AdminSimple'
        ShareName = 'AdminSimple'
        Watch = @('src/ComunicadorInterno.AdminSimple', 'src/ComunicadorInterno.Shared')
    },
    @{
        Key = 'Client'
        ReleaseApp = 'client'
        Exe = 'ComunicadorInterno.Client.exe'
        Project = 'src/ComunicadorInterno.Client/ComunicadorInterno.Client.csproj'
        LocalDir = 'ComunicadorInterno\Client'
        ShareName = 'Client'
        Watch = @('src/ComunicadorInterno.Client', 'src/ComunicadorInterno.Shared')
    },
    @{
        Key = 'DiscoveryRelay'
        ReleaseApp = $null
        Exe = $null
        Project = 'tools/DiscoveryRelay/DiscoveryRelay.csproj'
        LocalDir = 'ComunicadorInterno\DiscoveryRelay'
        ShareName = $null
        Watch = @('tools/DiscoveryRelay', 'src/ComunicadorInterno.Shared')
        IsFramework = $true
    }
)

$state = Read-PublishState
$head = Get-HeadCommit
$selected = New-Object System.Collections.Generic.List[object]

if ($Apps -and $Apps.Count -gt 0) {
    foreach ($name in $Apps) {
        $item = $catalog | Where-Object { $_.Key -eq $name } | Select-Object -First 1
        if (-not $item) { throw "App desconhecido: $name" }
        $selected.Add($item)
    }
}
elseif ($All) {
    foreach ($item in $catalog) { $selected.Add($item) }
}
else {
    foreach ($item in $catalog) {
        $since = $state[$item.Key]
        if (Test-PathsChanged $item.Watch $since) {
            $selected.Add($item)
            Write-Host "Mudancas detectadas: $($item.Key)"
        }
        else {
            Write-Host "Sem mudancas: $($item.Key) (skip)"
        }
    }
}

if ($selected.Count -eq 0) {
    Write-Host ""
    Write-Host "Nada a publicar. Use -All para forcar, ou -Apps Admin,Client."
    exit 0
}

Write-Host ""
Write-Host ("Publicando: " + (($selected | ForEach-Object { $_.Key }) -join ', '))

New-Item -ItemType Directory -Force -Path "ComunicadorInterno\Admin", "ComunicadorInterno\AdminSimple", "ComunicadorInterno\Client", "ComunicadorInterno\DiscoveryRelay" | Out-Null

$publishedPaths = @()

foreach ($item in $selected) {
    if ($item.IsFramework) {
        Write-Host ""
        Write-Host ">>> $($item.Key)"
        $outDir = Join-Path $root $item.LocalDir
        New-Item -ItemType Directory -Force -Path $outDir | Out-Null
        dotnet publish $item.Project -c Release -o $outDir
        Assert-LastExitCode "dotnet publish $($item.Key)"
        $publishedPaths += $outDir
        if ($head) { $state[$item.Key] = $head }
        continue
    }

    Write-Host ""
    Write-Host ">>> $($item.Key)"
    $stageDir = Join-Path $stageRoot $item.Key
    Publish-SingleExe $item.Project $stageDir $ver

    $srcExe = Join-Path $stageDir $item.Exe
    Copy-LocalBestEffort $srcExe (Join-Path $root $item.LocalDir)

    $pub = Publish-ToShare $item.ShareName $item.Exe $stageDir $ver
    Register-Release $item.ReleaseApp $ver $pub.Path $pub.Sha256
    $publishedPaths += $pub.Path
    if ($head) { $state[$item.Key] = $head }
}

# install.* sempre atualiza (barato) se algum app Windows foi publicado
$anyWindowsApp = ($selected | Where-Object { -not $_.IsFramework }).Count -gt 0
if ($anyWindowsApp) {
    $installSrc = Join-Path $root "install.ps1"
    $installCmdSrc = Join-Path $root "install.cmd"
    if (-not (Test-Path $installSrc)) { throw "install.ps1 nao encontrado: $installSrc" }
    if (-not (Test-Path $installCmdSrc)) { throw "install.cmd nao encontrado: $installCmdSrc" }
    Copy-Item -Path $installSrc -Destination (Join-Path $shareRoot "install.ps1") -Force
    Copy-Item -Path $installCmdSrc -Destination (Join-Path $shareRoot "install.cmd") -Force
    Write-Host "Install: $(Join-Path $shareRoot 'install.ps1')"
    Write-Host "Install: $(Join-Path $shareRoot 'install.cmd')"

    $howToSrc = Join-Path $root "COMO-INSTALAR.txt"
    if (Test-Path $howToSrc) {
        $howToDest = Join-Path $shareRoot "COMO-INSTALAR.txt"
        Copy-Item -Path $howToSrc -Destination $howToDest -Force
        Write-Host "Install: $howToDest"
    }
}

Save-PublishState $state

# Limpa stages antigos (best-effort)
Get-ChildItem (Join-Path $root "ComunicadorInterno\.stage") -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -ne $ver } |
    ForEach-Object {
        try { Remove-Item $_.FullName -Recurse -Force -ErrorAction Stop }
        catch { }
    }

Write-Host ""
Write-Host "Prontos (versao $ver):"
foreach ($p in $publishedPaths) {
    Write-Host "  $p"
}
Write-Host ""
Write-Host "Producao (Portainer/Linux): docker compose up -d / GitOps"
Write-Host "Dev Windows Desktop:       .\start-server.ps1"
Write-Host "Forcar tudo:               .\publish.ps1 -All"
