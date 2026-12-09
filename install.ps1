# MonitorDeck installer for Windows.
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -Command "irm https://raw.githubusercontent.com/abirhassanBD/MonitorDeck/main/install.ps1 | iex"

$ErrorActionPreference = "Stop"
$repo = "abirhassanBD/MonitorDeck"
$assetName = "MonitorDeck-win-x64.zip"
$installDir = Join-Path $env:LOCALAPPDATA "Programs\MonitorDeck"
$startMenu = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$shortcutPath = Join-Path $startMenu "MonitorDeck.lnk"

Write-Host ""
Write-Host "  MonitorDeck installer" -ForegroundColor Magenta
Write-Host "  --------------------" -ForegroundColor DarkGray

# --- .NET 9 Desktop Runtime check -----------------------------------------
$runtimeRoot = Join-Path $env:ProgramFiles "dotnet\shared\Microsoft.WindowsDesktop.App"
$hasRuntime = (Test-Path (Join-Path $runtimeRoot "9.*"))

if (-not $hasRuntime) {
    Write-Host ""
    Write-Host "  .NET 9 Desktop Runtime is required." -ForegroundColor Yellow

    if (Get-Command winget -ErrorAction SilentlyContinue) {
        Write-Host "  Installing it with winget..." -ForegroundColor Yellow
        winget install --id Microsoft.DotNet.DesktopRuntime.9 -e --silent `
            --accept-package-agreements --accept-source-agreements
    }
    else {
        Write-Host "  Opening the download page. Install it, then run this command again." -ForegroundColor Yellow
        Start-Process "https://dotnet.microsoft.com/download/dotnet/9.0"
        return
    }
}

# --- Download the latest release ------------------------------------------
$tmp = Join-Path $env:TEMP ("MonitorDeck-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tmp -Force | Out-Null

$downloadUrl = "https://github.com/$repo/releases/latest/download/$assetName"
$expectedHash = $null

try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" `
        -Headers @{ "User-Agent" = "MonitorDeck-Installer" }
    $asset = $release.assets | Where-Object { $_.name -eq $assetName } | Select-Object -First 1

    if ($asset) {
        $downloadUrl = $asset.browser_download_url
        if ($asset.digest -and $asset.digest.StartsWith("sha256:")) {
            $expectedHash = $asset.digest.Substring(7)
        }
    }
}
catch {
    # The GitHub API can be rate-limited. The latest download link still works.
}

$zip = Join-Path $tmp $assetName
Write-Host ""
Write-Host "  Downloading MonitorDeck..." -ForegroundColor Cyan
Invoke-WebRequest -Uri $downloadUrl -OutFile $zip -UseBasicParsing

if ($expectedHash) {
    $actualHash = (Get-FileHash $zip -Algorithm SHA256).Hash
    if ($actualHash -ne $expectedHash.ToUpperInvariant()) {
        Remove-Item $tmp -Recurse -Force
        throw "Download checksum failed. Please try again."
    }
    Write-Host "  Checksum verified." -ForegroundColor Green
}

# --- Install ---------------------------------------------------------------
Write-Host "  Installing to $installDir" -ForegroundColor Cyan
Expand-Archive -Path $zip -DestinationPath $tmp -Force

Get-Process MonitorDeck -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

if (Test-Path $installDir) {
    Remove-Item $installDir -Recurse -Force
}
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Copy-Item (Join-Path $tmp "*") $installDir -Recurse -Force
Remove-Item $tmp -Recurse -Force

# --- Start Menu shortcut ---------------------------------------------------
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = Join-Path $installDir "MonitorDeck.exe"
$shortcut.WorkingDirectory = $installDir
$shortcut.IconLocation = Join-Path $installDir "MonitorDeck.exe"
$shortcut.Description = "MonitorDeck"
$shortcut.Save()

Write-Host ""
Write-Host "  MonitorDeck installed." -ForegroundColor Green
Write-Host "  Start it from the Start Menu or run:" -ForegroundColor DarkGray
Write-Host "  $installDir\MonitorDeck.exe" -ForegroundColor DarkGray

$launch = Read-Host "  Launch MonitorDeck now? [Y/n]"
if ($launch -notmatch "^(n|no)$") {
    Start-Process (Join-Path $installDir "MonitorDeck.exe")
}
