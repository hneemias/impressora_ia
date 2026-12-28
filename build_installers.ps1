$ErrorActionPreference = "Stop"

Write-Host "=== 1. Compilando ImpressoraIA.exe (.NET 4.8 AnyCPU - Win7/Win11) ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path "build_output", "dist" | Out-Null

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "Compilador csc.exe (.NET Framework 4.x) nao encontrado em $csc"
}

$zxingDll = "build_assets\lib\zxing.dll"
if (-not (Test-Path $zxingDll)) {
    throw "Biblioteca ZXing.Net nao encontrada em $zxingDll"
}

$sources = (Get-ChildItem "native_src\*.cs" | ForEach-Object { $_.FullName })
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /utf8output /win32icon:build_assets\app.ico /out:build_output\ImpressoraIA.exe /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:$zxingDll $sources
if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar ImpressoraIA.exe" }
Copy-Item $zxingDll "build_output\zxing.dll" -Force

$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Antigravity IDE\resources\app\node_modules\innosetup\bin\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) nao encontrado."
}

Write-Host "=== 2. Gerando Instalador Windows 11 (ImpressoraIA_Win11_Setup.exe) ===" -ForegroundColor Cyan
& $iscc "installer\setup_win11.iss"
if ($LASTEXITCODE -ne 0) { throw "Falha ao gerar setup_win11.iss" }

Write-Host "=== 3. Gerando Instalador Windows 7 32/64-bit (ImpressoraIA_Win7_32_64_Setup.exe) ===" -ForegroundColor Cyan
& $iscc "installer\setup_win7.iss"
if ($LASTEXITCODE -ne 0) { throw "Falha ao gerar setup_win7.iss" }

Write-Host ""
Write-Host "=== CONCLUIDO! Instaladores prontos em dist\ ===" -ForegroundColor Green
Get-ChildItem "dist\*.exe" | Select-Object Name, @{Name="MB";Expression={[math]::Round($_.Length/1MB, 2)}}, LastWriteTime | Format-Table -AutoSize
