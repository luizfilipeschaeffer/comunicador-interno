# Empurra o Client.exe para as maquinas do servidor via admin share (C$).
# Nesta rede o acesso convidado e bloqueado — precisa de usuario/senha admin LOCAL de cada PC.
#
# Exemplos:
#   .\deploy-client-fleet.ps1
#   .\deploy-client-fleet.ps1 -User Administrator
#   .\deploy-client-fleet.ps1 -User Administrator -Password "senha"
#   $env:COMUNICADOR_FLEET_USER="Administrator"; $env:COMUNICADOR_FLEET_PASS="senha"; .\deploy-client-fleet.ps1

param(
    [string]$SrcExe = "",
    [string]$ServerUrl = "",
    [string]$User = "",
    [string]$Password = "",
    [switch]$PromptCredential
)

$ErrorActionPreference = "Continue"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

if (-not $ServerUrl) {
    $ServerUrl = if ($env:COMUNICADOR_ADVERTISE_URL) { $env:COMUNICADOR_ADVERTISE_URL.TrimEnd('/') } else { "http://192.168.60.162:5050" }
}

if (-not $SrcExe) {
    $candidates = @(
        (Join-Path $root "src\ComunicadorInterno.Installer\payload\ComunicadorInterno.Client.exe"),
        (Join-Path $root "ComunicadorInterno\Client\ComunicadorInterno.Client.exe")
    )
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c) { $SrcExe = $c; break }
    }
}

if (-not $SrcExe -or -not (Test-Path -LiteralPath $SrcExe)) {
    throw "Exe do Client nao encontrado. Rode .\publish.ps1 -Apps Installer (gera payload) ou passe -SrcExe."
}

if (-not $User) { $User = $env:COMUNICADOR_FLEET_USER }
if (-not $Password) { $Password = $env:COMUNICADOR_FLEET_PASS }

$cred = $null
if ($PromptCredential -or (-not $User)) {
    Write-Host ""
    Write-Host "As maquinas estao em workgroup / bloqueiam convidado no C`$."
    Write-Host "Informe um admin LOCAL que exista em TODOS os PCs (ex.: Administrator)."
    Write-Host ""
    $cred = Get-Credential -Message "Admin local das estações (mesmo usuario/senha em todos, se possível)"
    if (-not $cred) { throw "Credencial cancelada." }
    $User = $cred.UserName
    $Password = $cred.GetNetworkCredential().Password
}
elseif ($User -and -not $Password) {
    $secure = Read-Host "Senha de $User" -AsSecureString
    $cred = New-Object System.Management.Automation.PSCredential($User, $secure)
    $Password = $cred.GetNetworkCredential().Password
}
else {
    $secure = ConvertTo-SecureString $Password -AsPlainText -Force
    $cred = New-Object System.Management.Automation.PSCredential($User, $secure)
}

$serviceName = "ComunicadorInternoClient"
$relInstall = "ProgramData\ComunicadorInterno\Client"
$exeName = "ComunicadorInterno.Client.exe"

Write-Host "Fleet deploy Client"
Write-Host "  Src:    $SrcExe"
Write-Host "  Server: $ServerUrl"
Write-Host "  User:   $User"

# Evita que clients ANTIGOS brickem via SignalR enquanto o fleet roda
# (update silencioso antigo trava em pending.json).
$savedRelease = $null
try {
    $savedRelease = Invoke-RestMethod -Uri "$ServerUrl/api/releases/client" -TimeoutSec 10
    $holdBody = @{
        app = "client"
        version = "hold-fleet"
        packagePath = "https://invalid.local/comunicador-hold.exe"
        packageSha256 = "0"
    } | ConvertTo-Json
    Invoke-RestMethod -Method Put -Uri "$ServerUrl/api/releases" `
        -ContentType "application/json; charset=utf-8" -Body $holdBody -TimeoutSec 10 | Out-Null
    Write-Host "  SignalR client update: pausado (hold) durante o fleet"
}
catch {
    Write-Warning "Nao foi possivel pausar release client no servidor: $($_.Exception.Message)"
}

function Get-ClientTargets {
    try {
        $people = Invoke-RestMethod -Uri "$ServerUrl/api/people" -TimeoutSec 20
    }
    catch {
        Write-Warning "Nao foi possivel listar pessoas em $ServerUrl : $($_.Exception.Message)"
        return @()
    }

    $list = @()
    foreach ($p in $people) {
        $isAdmin = $false
        if ($null -ne $p.isAdmin) { $isAdmin = [bool]$p.isAdmin }
        elseif ($null -ne $p.IsAdmin) { $isAdmin = [bool]$p.IsAdmin }
        if ($isAdmin) { continue }

        $hostName = $p.hostName; if (-not $hostName) { $hostName = $p.HostName }
        $ip = $p.lastIpAddress; if (-not $ip) { $ip = $p.LastIpAddress }
        $name = $p.fullName; if (-not $name) { $name = $p.FullName }

        # Prefere IP (DNS de hostname frequentemente falha em workgroup)
        $endpoints = @()
        if ($ip -and "$ip".Trim()) { $endpoints += "$ip".Trim() }
        if ($hostName -and "$hostName".Trim()) {
            $h = "$hostName".Trim()
            if ($endpoints -notcontains $h) { $endpoints += $h }
        }
        if ($endpoints.Count -eq 0) { continue }

        $list += [pscustomobject]@{
            Endpoints = $endpoints
            Name = "$name"
            Key = ($endpoints -join "|")
        }
    }
    return $list | Sort-Object Key -Unique
}

function Disconnect-Share([string]$computer) {
    cmd.exe /c "net use \\$computer\C`$ /delete /y" 2>$null | Out-Null
    cmd.exe /c "net use \\$computer\IPC`$ /delete /y" 2>$null | Out-Null
}

function Connect-Share([string]$computer) {
    Disconnect-Share $computer

    # Workgroup: tenta COMPUTER\user e depois user puro
    $userLeaf = $User
    if ($User -like "*\*") { $userLeaf = $User.Split('\')[-1] }
    $usersToTry = @(
        "$computer\$userLeaf",
        $User
    ) | Select-Object -Unique

    $lastErr = ""
    foreach ($u in $usersToTry) {
        $out = cmd.exe /c "net use \\$computer\C`$ /user:$u `"$Password`" 2>&1" | Out-String
        if ($LASTEXITCODE -eq 0) { return $true }
        $lastErr = $out.Trim()
    }
    throw ("Auth C`$ falhou: " + $lastErr)
}

function Deploy-One($endpoints, $displayName) {
    $lastError = $null
    foreach ($computer in $endpoints) {
        Write-Host ("  -> {0} ({1})" -f $computer, $displayName)
        try {
            Connect-Share $computer

            $remoteDir = "\\$computer\C$\$relInstall"
            $remoteExe = Join-Path $remoteDir $exeName
            $incoming = Join-Path $remoteDir "incoming"

            & sc.exe "\\$computer" stop $serviceName 2>$null | Out-Null
            Start-Sleep -Seconds 2

            New-Item -ItemType Directory -Force -Path $remoteDir | Out-Null
            New-Item -ItemType Directory -Force -Path $incoming | Out-Null

            Remove-Item -LiteralPath (Join-Path $incoming "pending.json") -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath (Join-Path $incoming $exeName) -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath ($remoteExe + ".old") -Force -ErrorAction SilentlyContinue

            Copy-Item -LiteralPath $SrcExe -Destination $remoteExe -Force

            & sc.exe "\\$computer" start $serviceName 2>$null | Out-Null
            Disconnect-Share $computer
            Write-Host ("     OK " + $computer) -ForegroundColor Green
            return $true
        }
        catch {
            $lastError = $_.Exception.Message
            Write-Host ("     falhou $computer : $lastError") -ForegroundColor Yellow
            try { Disconnect-Share $computer } catch { }
        }
    }
    throw $lastError
}

$targets = @(Get-ClientTargets)
if ($targets.Count -eq 0) {
    Write-Warning "Nenhum client com hostName/IP no servidor. Fleet nao empurrado."
    return
}

Write-Host ("Alvos: {0}" -f $targets.Count)
$ok = 0
$fail = 0
$failedNames = @()
foreach ($t in $targets) {
    try {
        if (Deploy-One $t.Endpoints $t.Name) { $ok++ }
    }
    catch {
        $fail++
        $failedNames += "$($t.Name) [$($t.Endpoints -join ', ')]"
        Write-Warning ("  FALHA $($t.Name): $($_.Exception.Message)")
    }
}

Write-Host ""
Write-Host ("Fleet: {0} ok, {1} falha(s)" -f $ok, $fail)

# Restaura release no servidor (clients novos/já atualizados podem silent-update)
if ($savedRelease -and $savedRelease.packagePath -and ($savedRelease.packagePath -notlike "*comunicador-hold*")) {
    try {
        $restore = @{
            app = "client"
            version = $savedRelease.version
            packagePath = $savedRelease.packagePath
            packageSha256 = $savedRelease.packageSha256
        } | ConvertTo-Json
        Invoke-RestMethod -Method Put -Uri "$ServerUrl/api/releases" `
            -ContentType "application/json; charset=utf-8" -Body $restore -TimeoutSec 10 | Out-Null
        Write-Host "  SignalR client update: restaurado ($($savedRelease.version))"
    }
    catch {
        Write-Warning "Falha ao restaurar release client: $($_.Exception.Message)"
    }
}
elseif ($SrcExe -and (Test-Path $SrcExe)) {
    # Se nao havia release salvo, registra URL latest do GitHub
    try {
        $sha = (Get-FileHash -LiteralPath $SrcExe -Algorithm SHA256).Hash.ToUpperInvariant()
        $repo = if ($env:COMUNICADOR_RELEASE_REPO) { $env:COMUNICADOR_RELEASE_REPO.Trim().Trim('/') } else { "luizfilipeschaeffer/comunicador-interno" }
        $pkg = "https://github.com/$repo/releases/latest/download/Install.exe"
        $ver = Get-Date -Format "yyyy.MM.dd.HHmm"
        $body = @{ app = "client"; version = $ver; packagePath = $pkg; packageSha256 = $sha } | ConvertTo-Json
        Invoke-RestMethod -Method Put -Uri "$ServerUrl/api/releases" `
            -ContentType "application/json; charset=utf-8" -Body $body -TimeoutSec 10 | Out-Null
    }
    catch { }
}

if ($fail -gt 0) {
    Write-Host "Falhas:" -ForegroundColor Yellow
    $failedNames | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
    Write-Host ""
    Write-Host "Checklist se continuar falhando:"
    Write-Host "  1) Usuario/senha admin LOCAL corretos em cada PC (workgroup: PC\Administrator)"
    Write-Host "  2) Firewall liberando SMB (porta 445) / File and Printer Sharing"
    Write-Host "  3) PC ligado e na mesma rede"
    Write-Host "  4) Reexecute: .\deploy-client-fleet.ps1 -User Administrator"
}
