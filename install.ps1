# Instalacao rapida do Comunicador Interno (Client).
# Executar como Administrador.
# Fluxo: numero do setor -> gestor (S/N) -> nome -> token -> resultado.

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

$sectors = @(
    @{ N = 1; Name = "Suporte" },
    @{ N = 2; Name = "Desenvolvimento" }
)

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
Write-Host "Setores:"
foreach ($s in $sectors) {
    Write-Host ("  " + $s.N.ToString() + " = " + $s.Name)
}
Write-Host ""

$sectorName = $null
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

$isManager = $false
while ($true) {
    $gestor = Read-Host "E gestor do time? (S/N)"
    $g = ($gestor ?? "").Trim().ToUpperInvariant()
    if ($g -in @("S", "SIM", "Y", "YES")) { $isManager = $true; break }
    if ($g -in @("N", "NAO", "NÃO", "NO")) { $isManager = $false; break }
    Write-Host "Responda S ou N." -ForegroundColor Yellow
}

$name = ""
while ([string]::IsNullOrWhiteSpace($name)) {
    $name = Read-Host "Nome do colaborador"
    if ([string]::IsNullOrWhiteSpace($name)) {
        Write-Host "Informe o nome." -ForegroundColor Yellow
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
Write-Host "Instalando..."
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
    Write-Host "Token invalido. Tente novamente."
}

Write-Host ""
Read-Host "Enter para sair"
exit $proc.ExitCode
