# Publica Install.exe (full) e/ou InstallAdminSimple.exe em GitHub Releases.
# Client/Admin entram so como payload embutido. Sem share UNC.
param(
    [switch]$All,
    [ValidateSet('Admin', 'AdminSimple', 'Client', 'Installer', 'AdminSimpleInstaller', 'DiscoveryRelay')]
    [string[]]$Apps,
    [switch]$SkipGitHub,
    [switch]$SkipServerRegister
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$ver = Get-Date -Format "yyyy.MM.dd.HHmm"
$tag = "v$ver"
$githubRepo = if ($env:COMUNICADOR_RELEASE_REPO) { $env:COMUNICADOR_RELEASE_REPO.Trim().Trim('/') } else { "luizfilipeschaeffer/comunicador-interno" }
$serverUrl = if ($env:COMUNICADOR_ADVERTISE_URL) { $env:COMUNICADOR_ADVERTISE_URL.TrimEnd('/') } else { "http://192.168.60.162:5050" }
$stageRoot = Join-Path $root "ComunicadorInterno\.stage\$ver"
$statePath = Join-Path $root "ComunicadorInterno\.publish-state.json"
$releaseAssetUrl = "https://github.com/$githubRepo/releases/download/$tag/Install.exe"

Write-Host "Versao: $ver ($tag)"
Write-Host "GitHub: $githubRepo"
Write-Host "Asset:  $releaseAssetUrl"
Write-Host "Stage:  $stageRoot"

function Assert-LastExitCode($step) {
    if ($LASTEXITCODE -ne 0) {
        throw "$step falhou (exit $LASTEXITCODE)."
    }
}

function Publish-GitHubRelease {
    param(
        [string]$Tag,
        [string]$Version,
        [string[]]$AssetPaths
    )
    $gh = Get-Command gh -ErrorAction SilentlyContinue
    if (-not $gh) {
        Write-Warning "gh CLI nao encontrado - pulei GitHub Release. Instale: https://cli.github.com/"
        return $false
    }

    $files = @($AssetPaths | Where-Object { $_ -and (Test-Path -LiteralPath $_) })
    if ($files.Count -eq 0) {
        Write-Warning "Nenhum asset para upload no release $Tag"
        return $false
    }

    # PS 5.1 + Stop transforma stderr de exe nativo em erro fatal.
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & gh release view $Tag -R $githubRepo 2>$null | Out-Null
    $releaseExists = ($LASTEXITCODE -eq 0)
    $ErrorActionPreference = $prevEap
    if ($releaseExists) {
        Write-Host "Release $Tag ja existe - atualizando assets..."
        & gh release upload $Tag @files -R $githubRepo --clobber
        Assert-LastExitCode "gh release upload $Tag"
    }
    else {
        Write-Host "Criando release $Tag..."
        & gh release create $Tag @files -R $githubRepo `
            --title "Comunicador Interno $Version" `
            --notes "Install.exe embute Client/Admin/AdminSimple (quiet update via --app)."
        Assert-LastExitCode "gh release create $Tag"
    }
    Write-Host "  GitHub Release: https://github.com/$githubRepo/releases/tag/$Tag"
    return $true
}

function Register-AppReleases {
    param(
        [string]$ServerUrl,
        [string]$Version,
        [string]$PackageUrl,
        [string]$PayloadDir,
        [string]$InstallExePath
    )
    if (-not $ServerUrl) { return }

    # Server exige token nos PUTs (COMUNICADOR_RELEASE_TOKEN do container).
    $token = $env:COMUNICADOR_RELEASE_TOKEN
    if (-not $token) {
        Write-Warning "COMUNICADOR_RELEASE_TOKEN vazio - o server vai recusar o registro. Defina `$env:COMUNICADOR_RELEASE_TOKEN."
    }
    $headers = @{ 'X-Release-Token' = $token }

    # Todos os apps apontam para o mesmo Install.exe no GitHub; quiet filtra com --app.
    $map = @{
        client         = "ComunicadorInterno.Client.exe"
        admin          = "ComunicadorInterno.Admin.exe"
        "admin-simple" = "ComunicadorInterno.AdminSimple.exe"
    }
    foreach ($app in $map.Keys) {
        $file = $map[$app]
        $payload = Join-Path $PayloadDir $file
        $sha = ""
        if (Test-Path -LiteralPath $payload) {
            $sha = (Get-FileHash -LiteralPath $payload -Algorithm SHA256).Hash
        }
        $body = @{
            app           = $app
            version       = $Version
            packagePath   = $PackageUrl
            packageSha256 = $sha
        } | ConvertTo-Json
        try {
            Invoke-RestMethod -Method Put -Uri "$ServerUrl/api/releases" -Headers $headers `
                -ContentType "application/json; charset=utf-8" -Body $body -TimeoutSec 15 | Out-Null
            Write-Host "  release/$app -> $Version ($PackageUrl)"
        }
        catch {
            Write-Warning "Nao registrou release/$app em $ServerUrl : $($_.Exception.Message)"
        }
    }

    # Fallback opcional: hospeda Install.exe no server LAN.
    $uploadSrc = $null
    if ($InstallExePath -and (Test-Path -LiteralPath $InstallExePath)) {
        $uploadSrc = $InstallExePath
    }
    else {
        $localFallback = Join-Path $root "ComunicadorInterno\Install.exe"
        if (Test-Path -LiteralPath $localFallback) { $uploadSrc = $localFallback }
    }
    if ($uploadSrc) {
        try {
            $mb = [math]::Round((Get-Item -LiteralPath $uploadSrc).Length / 1MB, 1)
            # Upload com versao = gatilho do update automatico da frota (broadcast no server).
            $uploadHeaders = @{ 'X-Release-Token' = $token; 'X-Release-Version' = $Version }
            Invoke-WebRequest -Method Put -Uri "$ServerUrl/api/releases/install-package" -Headers $uploadHeaders `
                -InFile $uploadSrc -ContentType "application/octet-stream" -TimeoutSec 300 | Out-Null
            Write-Host "  install-package -> ${mb}MB no server (frota notificada)"
        }
        catch {
            Write-Warning "Nao enviou Install.exe para $ServerUrl/api/releases/install-package : $($_.Exception.Message)"
        }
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

function Publish-SingleExe($project, $outDir, $version, [bool]$SelfContained = $false, [string[]]$ExtraProps = @()) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $sc = if ($SelfContained) { "true" } else { "false" }
    $extra = @()
    if ($SelfContained) {
        $extra += "-p:IncludeNativeLibrariesForSelfExtract=true"
        $extra += "-p:EnableCompressionInSingleFile=true"
    }
    if ($ExtraProps) { $extra += $ExtraProps }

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

$installerProject = 'src/ComunicadorInterno.Installer/ComunicadorInterno.Installer.csproj'
$catalog = @(
    @{
        Key = 'Installer'
        Exe = 'Install.exe'
        Project = $installerProject
        Flavor = 'Full'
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
        Key = 'AdminSimpleInstaller'
        Exe = 'InstallAdminSimple.exe'
        Project = $installerProject
        Flavor = 'AdminSimple'
        Watch = @(
            'src/ComunicadorInterno.Installer',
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

$aliasToFullInstaller = @('Admin', 'Client', 'Installer')

$state = Read-PublishState
$head = Get-HeadCommit
$selected = New-Object System.Collections.Generic.List[object]

function Add-CatalogItem([string]$key) {
    $item = $catalog | Where-Object { $_.Key -eq $key } | Select-Object -First 1
    if (-not $item) { throw "Catalogo sem chave: $key" }
    if ($selected | Where-Object { $_.Key -eq $key }) { return }
    $selected.Add($item)
}

if ($Apps -and $Apps.Count -gt 0) {
    foreach ($name in $Apps) {
        if ($aliasToFullInstaller -contains $name) { Add-CatalogItem 'Installer' }
        elseif ($name -eq 'AdminSimple' -or $name -eq 'AdminSimpleInstaller') {
            Add-CatalogItem 'AdminSimpleInstaller'
        }
        elseif ($name -eq 'DiscoveryRelay') { Add-CatalogItem 'DiscoveryRelay' }
        else { throw "App desconhecido: $name" }
    }
}
elseif ($All) {
    Add-CatalogItem 'Installer'
    Add-CatalogItem 'AdminSimpleInstaller'
}
else {
    foreach ($key in @('Installer', 'AdminSimpleInstaller')) {
        $item = $catalog | Where-Object { $_.Key -eq $key } | Select-Object -First 1
        $since = $state[$key]
        if (Test-PathsChanged $item.Watch $since) {
            Add-CatalogItem $key
            Write-Host "Mudancas detectadas: $key"
        }
        else {
            Write-Host "Sem mudancas: $key (skip)"
        }
    }
}

if ($selected.Count -eq 0) {
    Write-Host ""
    Write-Host "Nada a publicar. Use -All, -Apps Installer ou -Apps AdminSimple."
    exit 0
}

Write-Host ""
Write-Host ("Publicando: " + (($selected | ForEach-Object { $_.Key }) -join ', '))

$publishedPaths = @()
$releaseAssets = New-Object System.Collections.Generic.List[string]
$fullPayloadDir = $null
$fullInstallLocal = $null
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
        Write-Host ">>> $($item.Key) (flavor $($item.Flavor))"

        $payloadDir = Join-Path $root "src\ComunicadorInterno.Installer\payload"
        New-Item -ItemType Directory -Force -Path $payloadDir | Out-Null
        $adminSimpleStage = Join-Path $stageRoot "AdminSimple"

        if ($item.Flavor -eq 'AdminSimple') {
            Write-Host "  (payload FDD) AdminSimple..."
            Publish-SingleExe $adminSimpleProj $adminSimpleStage $ver $false
            Copy-Item (Join-Path $adminSimpleStage "ComunicadorInterno.AdminSimple.exe") `
                (Join-Path $payloadDir "ComunicadorInterno.AdminSimple.exe") -Force
            $sSize = [math]::Round((Get-Item (Join-Path $payloadDir "ComunicadorInterno.AdminSimple.exe")).Length / 1MB, 1)
            Write-Host "  payload: AdminSimple=${sSize}MB"
        }
        else {
            $clientStage = Join-Path $stageRoot "Client"
            $adminStage = Join-Path $stageRoot "Admin"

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
            $fullPayloadDir = $payloadDir
        }

        $stageDir = Join-Path $stageRoot $item.Key
        $flavorProps = @("-p:InstallerFlavor=$($item.Flavor)")
        Publish-SingleExe $item.Project $stageDir $ver $true $flavorProps
        $srcExe = Join-Path $stageDir $item.Exe
        if (-not (Test-Path -LiteralPath $srcExe)) {
            throw "Exe nao gerado: $srcExe"
        }

        New-Item -ItemType Directory -Force -Path (Join-Path $root "ComunicadorInterno") | Out-Null
        $localExe = Join-Path $root "ComunicadorInterno\$($item.Exe)"
        try {
            Copy-Item -Path $srcExe -Destination $localExe -Force
            Write-Host "Local: $localExe"
        }
        catch {
            Write-Warning "Nao atualizou $localExe (em uso). Fonte: $srcExe"
        }

        $releaseAssets.Add($srcExe)
        $publishedPaths += $localExe
        if ($item.Flavor -eq 'Full') { $fullInstallLocal = $localExe }
        if ($head) { $state[$item.Key] = $head }
        continue
    }
}

if (-not $SkipGitHub -and $releaseAssets.Count -gt 0) {
    Write-Host ""
    Write-Host ">>> GitHub Release $tag"
    [void](Publish-GitHubRelease -Tag $tag -Version $ver -AssetPaths $releaseAssets.ToArray())
}

if (-not $SkipServerRegister -and $fullPayloadDir -and $fullInstallLocal) {
    Write-Host ""
    Write-Host ">>> Register releases no server"
    Register-AppReleases -ServerUrl $serverUrl -Version $ver -PackageUrl $releaseAssetUrl `
        -PayloadDir $fullPayloadDir -InstallExePath $fullInstallLocal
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
Write-Host "GitHub: https://github.com/$githubRepo/releases/tag/$tag"
Write-Host "Latest: https://github.com/$githubRepo/releases/latest/download/Install.exe"
Write-Host "Forcar: .\publish.ps1 -All"
