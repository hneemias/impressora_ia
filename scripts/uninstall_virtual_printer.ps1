param(
    [string]$PrinterName = "Impressora IA",
    [int]$PortNumber = 9100
)

$ErrorActionPreference = "Continue"
$PortName = "IAPrintPort_$PortNumber"

Write-Host "Removendo impressora virtual '$PrinterName'..." -ForegroundColor Yellow

$existingPrinter = Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue
if ($existingPrinter) {
    Remove-Printer -Name $PrinterName -ErrorAction SilentlyContinue
    Write-Host "Impressora '$PrinterName' removida." -ForegroundColor Green
} else {
    Write-Host "Impressora '$PrinterName' nao encontrada." -ForegroundColor DarkGray
}

Start-Sleep -Seconds 1

$existingPort = Get-PrinterPort -Name $PortName -ErrorAction SilentlyContinue
if ($existingPort) {
    Remove-PrinterPort -Name $PortName -ErrorAction SilentlyContinue
    Write-Host "Porta '$PortName' removida." -ForegroundColor Green
}

Write-Host "Concluido." -ForegroundColor Cyan
Start-Sleep -Seconds 2
