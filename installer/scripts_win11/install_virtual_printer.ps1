param(
    [string]$PrinterName = "Impressora IA",
    [int]$PortNumber = 9100,
    [switch]$Silent
)

$ErrorActionPreference = "Stop"
$PortName = "IAPrintPort_$PortNumber"
$DriverName = "Microsoft Print To PDF"

$driver = Get-PrinterDriver -Name $DriverName -ErrorAction SilentlyContinue
if (-not $driver) {
    if (-not $Silent) {
        Write-Host "[ERRO] Driver '$DriverName' nao encontrado neste Windows." -ForegroundColor Red
        Read-Host "Pressione Enter para sair"
    }
    exit 1
}

$existingPort = Get-PrinterPort -Name $PortName -ErrorAction SilentlyContinue
if (-not $existingPort) {
    Add-PrinterPort -Name $PortName -PrinterHostAddress "127.0.0.1" -PortNumber $PortNumber
}

$existingPrinter = Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue
if ($existingPrinter) {
    Set-Printer -Name $PrinterName -PortName $PortName
} else {
    Add-Printer -Name $PrinterName -DriverName $DriverName -PortName $PortName
}

if (-not $Silent) {
    Write-Host "[SUCESSO] Impressora '$PrinterName' instalada e pronta!" -ForegroundColor Green
    Start-Sleep -Seconds 2
}
