# Publica o Install.exe (tudo-em-um) no share UNC.
# Client/Admin entram so como payload embutido — o share fica so com Install.exe.
param(
    [switch]$All,
    [ValidateSet('Admin', 'AdminSimple', 'Client', 'Installer', 'DiscoveryRelay')]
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
Write-Host "Share:  $shareRoot (somente Install.exe)"
Write-Host "Stage:  $stageRoot"

function Assert-LastExitCode($step) {
    if ($LASTEXITCODE -ne 0) {
        throw "$step falhou (exit $LASTEXITCODE)."
    }
}

function Register-AppReleases {
    param(
        [string]$ServerUrl,
        [string]$Version,
        [string]$InstallPath,
        [string]$PayloadDir,
        [string]$ShareRootPath
    )
    if (-not $ServerUrl -or -not (Test-Path -LiteralPath $InstallPath)) { return }

    # PackagePath = exe do app no share (frota legado copia esse arquivo no force).
    # Install.exe continua no share para mid/new (SilentInstallUpdate).
    $map = @{
        client         = @{ File = "ComunicadorInterno.Client.exe"; Sub = "Client" }
        admin          = @{ File = "ComunicadorInterno.Admin.exe"; Sub = "Admin" }
        "admin-simple" = @{ File = "ComunicadorInterno.AdminSimple.exe"; Sub = "AdminSimple" }
    }
    foreach ($app in $map.Keys) {
        $file = $map[$app].File
        $sub = $map[$app].Sub
        $payload = Join-Path $PayloadDir $file
        $shareExe = Join-Path $ShareRootPath (Join-Path $sub $file)
        $sha = ""
        if (Test-Path -LiteralPath $payload) {
            $sha = (Get-FileHash -LiteralPath $payload -Algorithm SHA256).Hash
        }
        $packagePath = if (Test-Path -LiteralPath $shareExe) { $shareExe } else { $InstallPath }
        $body = @{
            app           = $app
            version       = $Version
            packagePath   = $packagePath
            packageSha256 = $sha
        } | ConvertTo-Json
        try {
            Invoke-RestMethod -Method Put -Uri "$ServerUrl/api/releases" `
                -ContentType "application/json; charset=utf-8" -Body $body -TimeoutSec 15 | Out-Null
            Write-Host "  release/$app → $Version ($packagePath)"
        }
        catch {
            Write-Warning "Nao registrou release/$app em $ServerUrl : $($_.Exception.Message)"
        }
    }

    # Hospeda Install.exe no server (HTTP) — tarefa SYSTEM nao depende do UNC.
    # Sempre preferir cópia local (share costuma estar locked logo após o Copy-Item).
    $localFallback = Join-Path $root "ComunicadorInterno\Install.exe"
    $uploadSrc = if (Test-Path -LiteralPath $localFallback) { $localFallback } else { $InstallPath }
    try {
        $mb = [math]::Round((Get-Item -LiteralPath $uploadSrc).Length / 1MB, 1)
        Invoke-WebRequest -Method Put -Uri "$ServerUrl/api/releases/install-package" `
            -InFile $uploadSrc -ContentType "application/octet-stream" -TimeoutSec 300 | Out-Null
        Write-Host "  install-package → ${mb}MB no server (from $uploadSrc)"
    }
    catch {
        Write-Warning "Nao enviou Install.exe para $ServerUrl/api/releases/install-package : $($_.Exception.Message)"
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
        $dirty = git status --porcelain -- $p 2>$null
        if ($LASTEXITCODE -eq 0 -and $dirty) { return $true }
        if ($sinceCommit) {
            $diff = git diff --name-only "$sinceCommit" HEAD -- $p 2>$null
            if ($LASTEXITCODE -eq 0 -and $diff) { return $true }
        }
        else {
            return $true
        }
    }
    return $false
}

function Publish-SingleExe($project, $outDir, $version, [bool]$SelfContained = $false) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $sc = if ($SelfContained) { "true" } else { "false" }
    $extra = @()
    if ($SelfContained) {
        $extra += "-p:IncludeNativeLibrariesForSelfExtract=true"
        $extra += "-p:EnableCompressionInSingleFile=true"
    }

    dotnet publish $project `
        -c Release -r win-x64 --self-contained $sc `
        -p:PublishSingleFile=true `
        @extra `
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

function Clear-ShareKeepCanonical {
    # Mantém Install.exe (mid/new) + pastas Client/Admin/AdminSimple (legado force via PackagePath).
    if (-not (Test-Path -LiteralPath $shareRoot)) {
        New-Item -ItemType Directory -Force -Path $shareRoot | Out-Null
        return
    }
    $keep = @{
        'Install.exe' = $true
        'Client' = $true
        'Admin' = $true
        'AdminSimple' = $true
    }
    Get-ChildItem -LiteralPath $shareRoot -Force | ForEach-Object {
        if ($keep.ContainsKey($_.Name)) { return }
        try {
            Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction Stop
            Write-Host "Share removido: $($_.Name)"
        }
        catch {
            Write-Warning "Nao removeu $($_.FullName): $($_.Exception.Message)"
        }
    }
}

function Publish-SharePayloads {
    param([string]$PayloadDir)
    $pairs = @(
        @{ Sub = 'Client'; File = 'ComunicadorInterno.Client.exe' },
        @{ Sub = 'Admin'; File = 'ComunicadorInterno.Admin.exe' },
        @{ Sub = 'AdminSimple'; File = 'ComunicadorInterno.AdminSimple.exe' }
    )
    foreach ($p in $pairs) {
        $src = Join-Path $PayloadDir $p.File
        if (-not (Test-Path -LiteralPath $src)) { continue }
        $destDir = Join-Path $shareRoot $p.Sub
        New-Item -ItemType Directory -Force -Path $destDir | Out-Null
        $dest = Join-Path $destDir $p.File
        Copy-Item -Path $src -Destination $dest -Force
        Write-Host "Share payload: $dest"
    }
}

function Clear-LocalPublishExtras {
    $localRoot = Join-Path $root "ComunicadorInterno"
    if (-not (Test-Path $localRoot)) { return }
    foreach ($name in @('Admin', 'AdminSimple', 'Client', 'Admin-build', 'Client-build', 'DiscoveryRelay')) {
        $p = Join-Path $localRoot $name
        if (Test-Path $p) {
            try {
                Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction Stop
                Write-Host "Local removido: $name"
            }
            catch {
                Write-Warning "Nao removeu $p (em uso?): $($_.Exception.Message)"
            }
        }
    }
}

$catalog = @(
    @{
        Key = 'Installer'
        Exe = 'Install.exe'
        Project = 'src/ComunicadorInterno.Installer/ComunicadorInterno.Installer.csproj'
        Watch = @(
            'src/ComunicadorInterno.Installer',
            'src/ComunicadorInterno.Client',
            'src/ComunicadorInterno.Admin',
            'src/ComunicadorInterno.AdminSimple',
            'src/ComunicadorInterno.Shared'
        )
        IsInstaller = $true
    },
    @{
        Key = 'DiscoveryRelay'
        Project = 'tools/DiscoveryRelay/DiscoveryRelay.csproj'
        LocalDir = 'ComunicadorInterno\DiscoveryRelay'
        Watch = @('tools/DiscoveryRelay', 'src/ComunicadorInterno.Shared')
        IsFramework = $true
    }
)

# Aliases antigos → sempre viram Installer
$aliasToInstaller = @('Admin', 'AdminSimple', 'Client', 'Installer')

$state = Read-PublishState
$head = Get-HeadCommit
$selected = New-Object System.Collections.Generic.List[object]

if ($Apps -and $Apps.Count -gt 0) {
    $wantInstaller = $false
    $wantRelay = $false
    foreach ($name in $Apps) {
        if ($aliasToInstaller -contains $name) { $wantInstaller = $true }
        elseif ($name -eq 'DiscoveryRelay') { $wantRelay = $true }
        else { throw "App desconhecido: $name" }
    }
    if ($wantInstaller) {
        $selected.Add(($catalog | Where-Object { $_.Key -eq 'Installer' } | Select-Object -First 1))
    }
    if ($wantRelay) {
        $selected.Add(($catalog | Where-Object { $_.Key -eq 'DiscoveryRelay' } | Select-Object -First 1))
    }
}
elseif ($All) {
    $selected.Add(($catalog | Where-Object { $_.Key -eq 'Installer' } | Select-Object -First 1))
}
else {
    $installer = $catalog | Where-Object { $_.Key -eq 'Installer' } | Select-Object -First 1
    $since = $state['Installer']
    if (Test-PathsChanged $installer.Watch $since) {
        $selected.Add($installer)
        Write-Host "Mudancas detectadas: Installer (ou Client/Admin/Shared)"
    }
    else {
        Write-Host "Sem mudancas: Installer (skip)"
    }
}

if ($selected.Count -eq 0) {
    Write-Host ""
    Write-Host "Nada a publicar. Use -All ou -Apps Installer."
    exit 0
}

Write-Host ""
Write-Host ("Publicando: " + (($selected | ForEach-Object { $_.Key }) -join ', '))

$publishedPaths = @()
$clientProj = 'src/ComunicadorInterno.Client/ComunicadorInterno.Client.csproj'
$adminProj = 'src/ComunicadorInterno.Admin/ComunicadorInterno.Admin.csproj'
$adminSimpleProj = 'src/ComunicadorInterno.AdminSimple/ComunicadorInterno.AdminSimple.csproj'

foreach ($item in $selected) {
    if ($item.IsFramework) {
        Write-Host ""
        Write-Host ">>> $($item.Key) (somente local/dev)"
        $outDir = Join-Path $root $item.LocalDir
        New-Item -ItemType Directory -Force -Path $outDir | Out-Null
        dotnet publish $item.Project -c Release -o $outDir
        Assert-LastExitCode "dotnet publish $($item.Key)"
        $publishedPaths += $outDir
        if ($head) { $state[$item.Key] = $head }
        continue
    }

    if ($item.IsInstaller) {
        Write-Host ""
        Write-Host ">>> Installer"

        $payloadDir = Join-Path $root "src\ComunicadorInterno.Installer\payload"
        New-Item -ItemType Directory -Force -Path $payloadDir | Out-Null
        $clientStage = Join-Path $stageRoot "Client"
        $adminStage = Join-Path $stageRoot "Admin"
        $adminSimpleStage = Join-Path $stageRoot "AdminSimple"

        Write-Host "  (payload FDD) Client + Admin + AdminSimple..."
        Publish-SingleExe $clientProj $clientStage $ver $false
        Publish-SingleExe $adminProj $adminStage $ver $false
        Publish-SingleExe $adminSimpleProj $adminSimpleStage $ver $false

        Copy-Item (Join-Path $clientStage "ComunicadorInterno.Client.exe") (Join-Path $payloadDir "ComunicadorInterno.Client.exe") -Force
        Copy-Item (Join-Path $adminStage "ComunicadorInterno.Admin.exe") (Join-Path $payloadDir "ComunicadorInterno.Admin.exe") -Force
        Copy-Item (Join-Path $adminSimpleStage "ComunicadorInterno.AdminSimple.exe") (Join-Path $payloadDir "ComunicadorInterno.AdminSimple.exe") -Force
        $cSize = [math]::Round((Get-Item (Join-Path $payloadDir "ComunicadorInterno.Client.exe")).Length / 1MB, 1)
        $aSize = [math]::Round((Get-Item (Join-Path $payloadDir "ComunicadorInterno.Admin.exe")).Length / 1MB, 1)
        $sSize = [math]::Round((Get-Item (Join-Path $payloadDir "ComunicadorInterno.AdminSimple.exe")).Length / 1MB, 1)
        Write-Host "  payloads: Client=${cSize}MB Admin=${aSize}MB AdminSimple=${sSize}MB"

        $stageDir = Join-Path $stageRoot "Installer"
        Publish-SingleExe $item.Project $stageDir $ver $true
        $srcExe = Join-Path $stageDir $item.Exe

        New-Item -ItemType Directory -Force -Path (Join-Path $root "ComunicadorInterno") | Out-Null
        $localExe = Join-Path $root "ComunicadorInterno\Install.exe"
        try {
            Copy-Item -Path $srcExe -Destination $localExe -Force
            Write-Host "Local: $localExe"
        }
        catch {
            Write-Warning "Nao atualizou $localExe (em uso). Fonte: $srcExe"
        }

        New-Item -ItemType Directory -Force -Path $shareRoot | Out-Null
        Clear-ShareKeepCanonical
        $destExe = Join-Path $shareRoot $item.Exe
        Copy-Item -Path $srcExe -Destination $destExe -Force
        Write-Host "Share: $destExe"
        Publish-SharePayloads -PayloadDir $payloadDir
        $publishedPaths += $destExe
        Register-AppReleases -ServerUrl $serverUrl -Version $ver -InstallPath $destExe `
            -PayloadDir $payloadDir -ShareRootPath $shareRoot
        if ($head) { $state['Installer'] = $head }
        continue
    }
}

Clear-LocalPublishExtras

Save-PublishState $state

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
Write-Host "Share: Install.exe + Client/Admin/AdminSimple (compat legado + quiet update)"
Write-Host "Forcar: .\publish.ps1 -All"
