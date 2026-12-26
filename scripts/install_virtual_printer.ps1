param(
    [string]$PrinterName = "Impressora IA",
    [int]$PortNumber = 9100
)

$ErrorActionPreference = "Stop"

Write-Host "==========================================" -ForegroundColor Cyan
Write-Host "  Instalador da Impressora Virtual IA" -ForegroundColor Cyan
Write-Host "==========================================" -ForegroundColor Cyan
Write-Host "Impressora : $PrinterName"
Write-Host "Porta TCP  : 127.0.0.1:$PortNumber"
Write-Host ""

$PortName = "IAPrintPort_$PortNumber"
$DriverName = "Microsoft Print To PDF"

# 1. Verifica se o driver nativo Microsoft Print To PDF esta disponivel
$driver = Get-PrinterDriver -Name $DriverName -ErrorAction SilentlyContinue
if (-not $driver) {
    Write-Host "[ERRO] Driver '$DriverName' nao encontrado neste Windows." -ForegroundColor Red
    Write-Host "Ative o recurso 'Imprimir para PDF da Microsoft' em Recursos do Windows e tente novamente." -ForegroundColor Yellow
    Read-Host "Pressione Enter para sair"
    exit 1
}

# 2. Cria (ou verifica) a porta Standard TCP/IP apontando para localhost
$existingPort = Get-PrinterPort -Name $PortName -ErrorAction SilentlyContinue
if (-not $existingPort) {
    Write-Host "[1/2] Criando porta TCP/IP '$PortName' (127.0.0.1:$PortNumber)..." -ForegroundColor Green
    Add-PrinterPort -Name $PortName -PrinterHostAddress "127.0.0.1" -PortNumber $PortNumber
} else {
    Write-Host "[1/2] Porta '$PortName' ja existe." -ForegroundColor Yellow
}

# 3. Cria ou atualiza a impressora virtual
$existingPrinter = Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue
if ($existingPrinter) {
    Write-Host "[2/2] Atualizando impressora '$PrinterName' para usar a porta '$PortName'..." -ForegroundColor Green
    Set-Printer -Name $PrinterName -PortName $PortName
} else {
    Write-Host "[2/2] Criando impressora '$PrinterName' com driver '$DriverName'..." -ForegroundColor Green
    Add-Printer -Name $PrinterName -DriverName $DriverName -PortName $PortName
}

Write-Host ""
Write-Host "[SUCESSO] Impressora '$PrinterName' instalada e pronta!" -ForegroundColor Green
Write-Host "Agora basta selecionar '$PrinterName' ao imprimir no seu ERP." -ForegroundColor Cyan
Start-Sleep -Seconds 3
