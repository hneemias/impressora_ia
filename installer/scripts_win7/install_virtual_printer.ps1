param(
    [string]$PrinterName = "Impressora IA",
    [int]$PortNumber = 9100,
    [switch]$Silent
)

$ErrorActionPreference = "Continue"
$PortName = "IAPrintPort_$PortNumber"

function Write-Info($msg) {
    if (-not $Silent) { Write-Host $msg -ForegroundColor Cyan }
}

# 1. Garante servico Spooler ativo
$spooler = Get-Service -Name Spooler -ErrorAction SilentlyContinue
if ($spooler -and $spooler.Status -ne "Running") {
    Start-Service -Name Spooler -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}

# 2. Cria porta TCP/IP RAW 127.0.0.1:$PortNumber via WMI (funciona no Win7 32/64, Win8, Win10, Win11)
$existingPort = Get-WmiObject -Class Win32_TCPIPPrinterPort -Filter "Name='$PortName'" -ErrorAction SilentlyContinue
if (-not $existingPort) {
    Write-Info "[1/2] Criando porta TCP/IP $PortName (127.0.0.1:$PortNumber)..."
    $portClass = [WMIClass]"Win32_TCPIPPrinterPort"
    $newPort = $portClass.CreateInstance()
    $newPort.Name = $PortName
    $newPort.Protocol = 1
    $newPort.HostAddress = "127.0.0.1"
    $newPort.PortNumber = $PortNumber
    $newPort.SNMPEnabled = $false
    $newPort.Put() | Out-Null
}

# 3. Se impressora ja existe, remove para recriar limpa na porta correta
$existingPrinter = Get-WmiObject -Class Win32_Printer -Filter "Name='$PrinterName'" -ErrorAction SilentlyContinue
if ($existingPrinter) {
    Start-Process -FilePath "rundll32.exe" -ArgumentList "printui.dll,PrintUIEntry /dl /n `"$PrinterName`" /q" -Wait -WindowStyle Hidden
    Start-Sleep -Seconds 1
}

# 4. Tenta instalar com drivers PostScript nativos do Windows 7 (ntprint.inf)
$infPath = Join-Path $env:windir "inf\ntprint.inf"
$candidateDrivers = @(
    "MS Publisher Imagesetter",
    "MS Publisher Color Printer",
    "HP Color LaserJet 2800 Series PS"
)

$installed = $false
foreach ($drv in $candidateDrivers) {
    Write-Info "[2/2] Instalando '$PrinterName' com driver '$drv'..."
    $args = "printui.dll,PrintUIEntry /if /b `"$PrinterName`" /f `"$infPath`" /r `"$PortName`" /m `"$drv`" /q"
    Start-Process -FilePath "rundll32.exe" -ArgumentList $args -Wait -WindowStyle Hidden
    Start-Sleep -Seconds 1

    $check = Get-WmiObject -Class Win32_Printer -Filter "Name='$PrinterName'" -ErrorAction SilentlyContinue
    if ($check) {
        $installed = $true
        break
    }
}

# Fallback caso esteja rodando em Windows 10/11 onde Microsoft Print To PDF esta disponivel
if (-not $installed) {
    $args = "printui.dll,PrintUIEntry /if /b `"$PrinterName`" /r `"$PortName`" /m `"Microsoft Print To PDF`" /q"
    Start-Process -FilePath "rundll32.exe" -ArgumentList $args -Wait -WindowStyle Hidden
    Start-Sleep -Seconds 1
    $check = Get-WmiObject -Class Win32_Printer -Filter "Name='$PrinterName'" -ErrorAction SilentlyContinue
    if ($check) { $installed = $true }
}

if (-not $installed) {
    if (-not $Silent) {
        Write-Host "[ERRO] Nao foi possivel instalar a impressora virtual '$PrinterName'." -ForegroundColor Red
        Read-Host "Pressione Enter para sair"
    }
    exit 1
}

if (-not $Silent) {
    Write-Host "[SUCESSO] Impressora '$PrinterName' instalada (modo Windows 7 PostScript -> PDF)!" -ForegroundColor Green
    Start-Sleep -Seconds 2
}
