param(
    [string]$PrinterName = "Impressora IA",
    [int]$PortNumber = 9100,
    [switch]$Silent
)

$ErrorActionPreference = "Continue"
$PortName = "IAPrintPort_$PortNumber"

$existingPrinter = Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue
if ($existingPrinter) {
    Remove-Printer -Name $PrinterName -ErrorAction SilentlyContinue
}
Start-Sleep -Seconds 1
$existingPort = Get-PrinterPort -Name $PortName -ErrorAction SilentlyContinue
if ($existingPort) {
    Remove-PrinterPort -Name $PortName -ErrorAction SilentlyContinue
}

if (-not $Silent) {
    Write-Host "Impressora '$PrinterName' removida." -ForegroundColor Green
    Start-Sleep -Seconds 2
}
