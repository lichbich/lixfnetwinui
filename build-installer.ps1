$ErrorActionPreference = "Stop"

Write-Host "=== 1. Stopping any running LixfnetWinUI ===" -ForegroundColor Cyan
Get-Process -Name "LixfnetWinUI" -ErrorAction SilentlyContinue | Stop-Process -Force

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$env:PATH = [Environment]::GetEnvironmentVariable("Path", "Machine") + ";" + [Environment]::GetEnvironmentVariable("Path", "User")

Write-Host "=== 2. Building Rust Core (Release x64) ===" -ForegroundColor Cyan
Set-Location (Join-Path $root "rust-core")
cargo +stable-x86_64-pc-windows-gnullvm build --release
if ($LASTEXITCODE -ne 0) { throw "Cargo build failed" }
Copy-Item -Force "target\release\lixfnet_core.dll" (Join-Path $root "winui-app\lixfnet_core.dll")

Write-Host "=== 3. Publishing WinUI 3 ReadyToRun x64 (Self-Contained) ===" -ForegroundColor Cyan
$publishDir = Join-Path $root "publish"
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
Set-Location (Join-Path $root "winui-app")
dotnet publish -c Release -r win-x64 -p:Platform=x64 -p:PublishReadyToRun=true --self-contained true -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# Clean up debug symbol files (.pdb) to keep installer lean and fast
Get-ChildItem -Path $publishDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

# Ensure .env is copied to LocalAppData for current user too
$envFile = Join-Path $root ".env"
if (Test-Path $envFile) {
    $localDir = Join-Path $env:LOCALAPPDATA "LixfnetWinUI"
    New-Item -ItemType Directory -Force -Path $localDir | Out-Null
    Copy-Item -Force $envFile (Join-Path $localDir ".env")
}

Write-Host "=== 4. Compiling Windows Installer (LixfnetSetup.exe) with Inno Setup 6 ===" -ForegroundColor Cyan
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) { throw "ISCC.exe (Inno Setup 6) not found!" }
& $iscc (Join-Path $root "installer\LixfnetSetup.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC compile failed" }

$setupExe = Join-Path $root "installer-output\LixfnetSetup.exe"
$sizeMb = [Math]::Round((Get-Item $setupExe).Length / 1MB, 2)
Write-Host ("=== DONE! Installer ready: " + $setupExe + " (" + $sizeMb + " MB) ===") -ForegroundColor Green
