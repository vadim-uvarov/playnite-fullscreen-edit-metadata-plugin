# Installs the Fullscreen Edit Metadata extension into Playnite's user extensions folder.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'bin'
$target = Join-Path $env:APPDATA 'Playnite\Extensions\FullscreenEditMetadata_4f3c2a7e'
if (-not (Test-Path (Join-Path $source 'FullscreenEditMetadata.dll'))) { throw "Built plugin not found in $source" }
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item (Join-Path $source '*') $target -Force
Get-ChildItem $target | Format-Table Name, Length, LastWriteTime -AutoSize
Write-Host "Installed to $target. Restart Playnite to load it."
