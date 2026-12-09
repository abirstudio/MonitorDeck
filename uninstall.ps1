# MonitorDeck uninstaller for Windows.
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -Command "irm https://raw.githubusercontent.com/abirhassanBD/MonitorDeck/main/uninstall.ps1 | iex"

$ErrorActionPreference = "Stop"
$installDir = Join-Path $env:LOCALAPPDATA "Programs\MonitorDeck"
$shortcutPath = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\MonitorDeck.lnk"
$settingsDir = Join-Path $env:LOCALAPPDATA "MonitorDeck"

Write-Host ""
Write-Host "  MonitorDeck uninstaller" -ForegroundColor Magenta
Write-Host "  ----------------------" -ForegroundColor DarkGray

Get-Process MonitorDeck -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

if (Test-Path $shortcutPath) {
    Remove-Item $shortcutPath -Force
    Write-Host "  Removed Start Menu shortcut." -ForegroundColor Green
}

if (Test-Path $installDir) {
    Remove-Item $installDir -Recurse -Force
    Write-Host "  Removed $installDir" -ForegroundColor Green
}
else {
    Write-Host "  MonitorDeck is not installed in $installDir." -ForegroundColor Yellow
}

$removeSettings = Read-Host "  Also remove saved settings? [y/N]"
if ($removeSettings -match "^(y|yes)$" -and (Test-Path $settingsDir)) {
    Remove-Item $settingsDir -Recurse -Force
    Write-Host "  Removed saved settings." -ForegroundColor Green
}

Write-Host ""
Write-Host "  Done." -ForegroundColor Green
