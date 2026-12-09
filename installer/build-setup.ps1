# Build MonitorDeckSetup.exe
# Requires the .NET 9 SDK and Windows .NET Framework 4.x.
# The setup embeds the portable zip, so build the zip first.

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$publishDir = Join-Path $root "artifacts\publish"
$zipPath = Join-Path $root "artifacts\MonitorDeck-win-x64.zip"
$setupPath = Join-Path $root "artifacts\MonitorDeckSetup.exe"
$framework = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"

Write-Host "Publishing portable build..."
dotnet publish (Join-Path $root "MonitorDeck.csproj") -c Release -r win-x64 `
    --self-contained false -o $publishDir --nologo

foreach ($doc in @("README.md", "INSTALL.md", "LICENSE")) {
    Copy-Item (Join-Path $root $doc) (Join-Path $publishDir $doc) -Force
}

if (Test-Path $zipPath) {
    Remove-Item $zipPath -Force
}
Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -CompressionLevel Optimal

Write-Host "Building setup..."
$iconPath = Join-Path $root "Assets\app.ico"
$setupSource = Join-Path $PSScriptRoot "MonitorDeckSetup.cs"
$resourceArg = "/resource:$zipPath,MonitorDeck.zip"
$refSystem = "/r:" + (Join-Path $framework "System.dll")
$refCore = "/r:" + (Join-Path $framework "System.Core.dll")
$refForms = "/r:" + (Join-Path $framework "System.Windows.Forms.dll")
$refCompression = "/r:" + (Join-Path $framework "System.IO.Compression.dll")
$refCompressionFileSystem = "/r:" + (Join-Path $framework "System.IO.Compression.FileSystem.dll")

& (Join-Path $framework "csc.exe") /nologo /target:winexe /platform:x64 /optimize+ `
    "/out:$setupPath" `
    "/win32icon:$iconPath" `
    $resourceArg `
    $refSystem `
    $refCore `
    $refForms `
    $refCompression `
    $refCompressionFileSystem `
    $setupSource

if ($LASTEXITCODE -ne 0) {
    throw "Setup build failed."
}

Get-Item $setupPath | Select-Object FullName, Length
Get-FileHash $setupPath -Algorithm SHA256 | Select-Object Hash
