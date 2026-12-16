# Builds the extension from src into bin with the .NET Framework compiler (C# 5).
# Run: powershell -ExecutionPolicy Bypass -File .\build.ps1
# -Dev builds the test version, which accepts simulated controller input on a local named pipe.
param([switch]$Dev)
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src'
$bin = Join-Path $PSScriptRoot 'bin'
$fw = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319"
$pn = "$env:LOCALAPPDATA\Playnite"
New-Item -ItemType Directory -Force $bin | Out-Null

# The host may use Playnite's internal assemblies; Playnite refuses to load a plugin module that does,
# so the plugin loads the host by reflection.
$hostRefs = @("$fw\WPF\PresentationFramework.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\WindowsBase.dll", "$fw\System.Xaml.dll",
    "$fw\System.Xml.dll", "$fw\System.Xml.Linq.dll", "$fw\System.Core.dll", "$fw\System.Runtime.Serialization.dll",
    "$fw\WPF\UIAutomationProvider.dll", "$fw\WPF\UIAutomationTypes.dll",
    "$pn\Playnite.dll", "$pn\Playnite.DesktopApp.exe", "$pn\Playnite.FullscreenApp.exe", "$pn\Playnite.SDK.dll") | ForEach-Object { "/r:$_" }
$defines = @(); if ($Dev) { $defines = @("/define:DEV") }
$hostSources = Get-ChildItem $src -Filter *.cs | Where-Object { $_.Name -ne 'FullscreenEditMetadataPlugin.cs' } | ForEach-Object { $_.FullName }
& "$fw\csc.exe" /nologo /optimize+ /target:library /out:"$bin\FullscreenEditMetadata.Host.dll" @defines @hostRefs @hostSources
if ($LASTEXITCODE) { throw "host build failed" }

# The plugin module itself may reference only Playnite.SDK.
$sdkRefs = @("$fw\System.Core.dll", "$fw\WPF\PresentationFramework.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\WindowsBase.dll",
    "$fw\System.Xaml.dll", "$pn\Playnite.SDK.dll") | ForEach-Object { "/r:$_" }
& "$fw\csc.exe" /nologo /optimize+ /target:library /out:"$bin\FullscreenEditMetadata.dll" @sdkRefs "$src\FullscreenEditMetadataPlugin.cs"
if ($LASTEXITCODE) { throw "plugin build failed" }

Copy-Item "$src\extension.yaml" "$bin\extension.yaml" -Force
Get-ChildItem $bin | Format-Table Name, Length, LastWriteTime -AutoSize


