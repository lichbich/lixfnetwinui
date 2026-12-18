$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path

# Close existing LixfnetWinUI instance if running so build outputs are never locked
Get-Process -Name "LixfnetWinUI" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

Write-Host "[1/3] Compiling Rust Core DLL (lixfnet_core.dll)..." -ForegroundColor Cyan
$env:PATH = [Environment]::GetEnvironmentVariable("Path", "Machine") + ";" + [Environment]::GetEnvironmentVariable("Path", "User")
Push-Location "$Root\rust-core"
try {
    cargo +stable-x86_64-pc-windows-gnullvm build --release
    if ($LASTEXITCODE -ne 0) { throw "Rust build failed!" }
} finally {
    Pop-Location
}

Write-Host "[2/3] Building WinUI 3 Native Windows 11 App (x64)..." -ForegroundColor Cyan
Push-Location "$Root\winui-app"
try {
    dotnet build -c Release -p:Platform=x64
    if ($LASTEXITCODE -ne 0) { throw "WinUI 3 build failed!" }
} finally {
    Pop-Location
}

$ExePath = "$Root\winui-app\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\LixfnetWinUI.exe"
if (-not (Test-Path $ExePath)) {
    $ExePath = (Get-ChildItem "$Root\winui-app\bin" -Recurse -Filter "LixfnetWinUI.exe" | Select-Object -First 1).FullName
}

Write-Host "[3/3] Launching LixfnetWinUI: $ExePath" -ForegroundColor Green
Start-Process $ExePath
