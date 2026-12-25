# Packs what build.cmd has made into dist\Glide-windows-x64.zip, with its SHA-256 next to it.
param([string]$Version, [string]$To = (Join-Path (Split-Path $PSScriptRoot) 'dist'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$files = 'Glide.Core.dll', 'Glide.exe', 'GlideSandbox.exe', 'Glide.exe.config', 'GlideSandbox.exe.config' | ForEach-Object { Join-Path $root "bin\$_" }
$built = (Get-Item (Join-Path $root 'bin\Glide.exe')).VersionInfo.FileVersion -replace '\.0$'
if ($Version -and $Version -ne "v$built") { throw "The tag says $Version, but Glide.exe is $built. Change AssemblyVersion in src\App\Program.cs." }
New-Item -ItemType Directory -Force $To | Out-Null
$zip = Join-Path $To 'Glide-windows-x64.zip'
Compress-Archive -Path ($files + (Join-Path $root 'LICENSE')) -DestinationPath $zip -Force
Set-Content (Join-Path $To 'SHA256SUMS') ((Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant() + '  Glide-windows-x64.zip') -Encoding ascii
"Packed Glide $built"
