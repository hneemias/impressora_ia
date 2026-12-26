param(
    [string]$PrinterName = "Impressora IA",
    [int]$PortNumber = 9100,
    [switch]$Silent
)

$ErrorActionPreference = "Continue"
$PortName = "IAPrintPort_$PortNumber"

$existingPrinter = Get-WmiObject -Class Win32_Printer -Filter "Name='$PrinterName'" -ErrorAction SilentlyContinue
if ($existingPrinter) {
    Start-Process -FilePath "rundll32.exe" -ArgumentList "printui.dll,PrintUIEntry /dl /n `"$PrinterName`" /q" -Wait -WindowStyle Hidden
    Start-Sleep -Seconds 1
}

$existingPort = Get-WmiObject -Class Win32_TCPIPPrinterPort -Filter "Name='$PortName'" -ErrorAction SilentlyContinue
if ($existingPort) {
    $existingPort.Delete()
}

if (-not $Silent) {
    Write-Host "Impressora '$PrinterName' removida." -ForegroundColor Green
    Start-Sleep -Seconds 2
}
