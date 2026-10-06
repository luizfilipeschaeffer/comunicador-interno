# Instalador do Comunicador Interno (Client).
# Executar como Administrador.
# Se ja estiver instalado: captura nome/setor, remove tudo e reinstala limpo.

$ErrorActionPreference = "Stop"

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($id)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-IsAdmin)) {
    Write-Host "Elevando para Administrador..."
    $argList = @(
        "-NoProfile",
        "-ExecutionPolicy", "Bypass",
        "-File", $PSCommandPath
    )
    Start-Process -FilePath "powershell.exe" -Verb RunAs -ArgumentList $argList | Out-Null
    exit
}

$shareRoot = "\\192.168.60.160\Instalacao\ComunicadorInterno"
$clientExe = Join-Path $shareRoot "Client\ComunicadorInterno.Client.exe"
$installDir = Join-Path $env:ProgramData "ComunicadorInterno\Client"
$installedExe = Join-Path $installDir "ComunicadorInterno.Client.exe"

$sectors = @(
    @{ N = 1; Name = "Suporte" },
    @{ N = 2; Name = "Desenvolvimento" }
)

function Test-AlreadyInstalled {
    if (Test-Path -LiteralPath $installedExe) { return $true }
    if (Test-Path -LiteralPath $installDir) { return $true }
    try {
        $svc = Get-Service -Name "ComunicadorInternoClient" -ErrorAction Stop
        if ($svc) { return $true }
    } catch { }
    $reg = Get-ItemProperty -Path "HKLM:\SOFTWARE\ComunicadorInterno\Client" -ErrorAction SilentlyContinue
    if ($reg -and $reg.InstallPath) { return $true }
    return $false
}

function Read-IdentityFile([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try {
        $json = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
        $name = [string]$json.FullName
        $sector = [string]$json.SectorName
        if ([string]::IsNullOrWhiteSpace($name) -or [string]::IsNullOrWhiteSpace($sector)) { return $null }
        if ($sector -notin @("Suporte", "Desenvolvimento")) { return $null }
        $mgr = $false
        if ($null -ne $json.IsManager) { $mgr = [bool]$json.IsManager }
        $write = (Get-Item -LiteralPath $path).LastWriteTimeUtc
        return [pscustomobject]@{
            FullName  = $name.Trim()
            SectorName = $sector.Trim()
            IsManager = $mgr
            Written   = $write
            Source    = $path
        }
    } catch {
        return $null
    }
}

function Get-CapturedIdentity {
    $candidates = @()
    $seed = Join-Path $installDir "identity.seed.json"
    $hit = Read-IdentityFile $seed
    if ($hit) { $candidates += $hit }

    $roaming = Join-Path $env:APPDATA "ComunicadorInterno\Client\identity.json"
    $hit = Read-IdentityFile $roaming
    if ($hit) { $candidates += $hit }

    $usersRoot = Split-Path $env:USERPROFILE -Parent
    if (Test-Path -LiteralPath $usersRoot) {
        Get-ChildItem -LiteralPath $usersRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object {
            if ($_.Name -in @("Public", "Default", "Default User", "All Users")) { return }
            $p = Join-Path $_.FullName "AppData\Roaming\ComunicadorInterno\Client\identity.json"
            $hit = Read-IdentityFile $p
            if ($hit) { $candidates += $hit }
        }
    }

    if ($candidates.Count -eq 0) { return $null }
    return $candidates | Sort-Object Written -Descending | Select-Object -First 1
}

Clear-Host
Write-Host "========================================"
Write-Host " Comunicador Interno - Instalacao Client"
Write-Host "========================================"
Write-Host ""

if (-not (Test-Path -LiteralPath $clientExe)) {
    Write-Host "ERRO: executavel nao encontrado no share." -ForegroundColor Red
    Write-Host "  $clientExe"
    Write-Host ""
    Read-Host "Enter para sair"
    exit 1
}

Write-Host "Exe: $clientExe"
Write-Host ""

$already = Test-AlreadyInstalled
$captured = Get-CapturedIdentity
$sectorName = $null
$isManager = $false
$name = ""
$reuse = $false

if ($already) {
    Write-Host "Instalacao existente detectada." -ForegroundColor Yellow
    if ($captured) {
        Write-Host ("  Nome  : " + $captured.FullName)
        Write-Host ("  Setor : " + $captured.SectorName)
        Write-Host ("  Gestor: " + ($(if ($captured.IsManager) { "Sim" } else { "Nao" })))
        Write-Host ""
        while ($true) {
            $ans = Read-Host "Reutilizar esses dados e reinstalar limpo? (S/N)"
            $a = "$ans".Trim().ToUpperInvariant()
            if ($a -in @("S", "SIM", "Y", "YES", "")) { $reuse = $true; break }
            if ($a -in @("N", "NAO", "NÃO", "NO")) { $reuse = $false; break }
            Write-Host "Responda S ou N." -ForegroundColor Yellow
        }
    }
    else {
        Write-Host "  (identidade nao encontrada — sera pedida novamente)"
        Write-Host "  A instalacao antiga sera removida antes de reinstalar."
        Write-Host ""
    }
}

if ($reuse -and $captured) {
    $name = $captured.FullName
    $sectorName = $captured.SectorName
    $isManager = [bool]$captured.IsManager
    Write-Host ""
    Write-Host "Reinstalando com identidade preservada." -ForegroundColor Cyan
}
else {
    Write-Host "Setores:"
    foreach ($s in $sectors) {
        Write-Host ("  " + $s.N.ToString() + " = " + $s.Name)
    }
    Write-Host ""

    while (-not $sectorName) {
        $choice = Read-Host "Numero do setor"
        $match = $sectors | Where-Object { $_.N.ToString() -eq $choice.Trim() } | Select-Object -First 1
        if ($match) {
            $sectorName = $match.Name
        }
        else {
            Write-Host "Opcao invalida. Digite 1 ou 2." -ForegroundColor Yellow
        }
    }

    while ($true) {
        $gestor = Read-Host "E gestor do time? (S/N)"
        $g = "$gestor".Trim().ToUpperInvariant()
        if ($g -in @("S", "SIM", "Y", "YES")) { $isManager = $true; break }
        if ($g -in @("N", "NAO", "NÃO", "NO")) { $isManager = $false; break }
        Write-Host "Responda S ou N." -ForegroundColor Yellow
    }

    while ([string]::IsNullOrWhiteSpace($name)) {
        $name = Read-Host "Nome do colaborador"
        if ([string]::IsNullOrWhiteSpace($name)) {
            Write-Host "Informe o nome." -ForegroundColor Yellow
        }
    }
}

$token = ""
while ([string]::IsNullOrWhiteSpace($token)) {
    $token = Read-Host "TOKEN"
    if ([string]::IsNullOrWhiteSpace($token)) {
        Write-Host "Informe o token." -ForegroundColor Yellow
    }
}

Write-Host ""
if ($already) {
    Write-Host "Removendo instalacao anterior e instalando novamente..."
}
else {
    Write-Host "Instalando..."
}
Write-Host ("  Setor : " + $sectorName)
Write-Host ("  Nome  : " + $name.Trim())
Write-Host ("  Gestor: " + ($(if ($isManager) { "Sim" } else { "Nao" })))
Write-Host ""

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $clientExe
$gestorArg = if ($isManager) { "true" } else { "false" }
$psi.Arguments = "--install --key `"$($token.Trim())`" --name `"$($name.Trim())`" --sector `"$sectorName`" --gestor $gestorArg"
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
$psi.WorkingDirectory = Split-Path $clientExe -Parent

$proc = [System.Diagnostics.Process]::Start($psi)
$stdout = $proc.StandardOutput.ReadToEnd()
$stderr = $proc.StandardError.ReadToEnd()
$proc.WaitForExit()

Write-Host "----------------------------------------"
Write-Host " Resultado da instalacao"
Write-Host "----------------------------------------"
if ($stdout) { Write-Host $stdout }
if ($stderr) { Write-Host $stderr -ForegroundColor Yellow }

if ($proc.ExitCode -eq 0) {
    Write-Host ""
    Write-Host "OK - instalacao concluida (codigo 0)." -ForegroundColor Green
    Write-Host "O agente sobe sozinho e deve aparecer online no Admin."
}
else {
    Write-Host ""
    Write-Host ("FALHA - codigo de saida " + $proc.ExitCode + ".") -ForegroundColor Red
    Write-Host "Verifique o token e tente novamente."
}

Write-Host ""
Read-Host "Enter para sair"
exit $proc.ExitCode
