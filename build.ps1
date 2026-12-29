# Builds the mod, installs it and makes a release zip in .\dist
param([string]$SptRoot = (Resolve-Path "$PSScriptRoot\..\..").Path)
$ErrorActionPreference = "Stop"
$name = "sirhroflstomp-GrenadeAlert"
$version = ([xml](Get-Content "$PSScriptRoot\GrenadeAlert.csproj")).Project.PropertyGroup.Version
if (-not (Test-Path "$SptRoot\BepInEx\interop")) { throw "SPT not found at $SptRoot, or it has not been run yet" }
if (Get-Process EscapeFromTarkov -ErrorAction SilentlyContinue) { throw "Close the game first" }

dotnet build "$PSScriptRoot\GrenadeAlert.csproj" -c Release "-p:GameDir=$SptRoot"
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
$dll = "$PSScriptRoot\bin\Release\$name.dll"

# Not Compress-Archive, because it stores paths with backslashes
New-Item -ItemType Directory -Force "$PSScriptRoot\dist" | Out-Null
$zipPath = "$PSScriptRoot\dist\$name-$version.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open($zipPath, "Create")
[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $dll, "BepInEx/plugins/$name/$name.dll") | Out-Null
$zip.Dispose()

$installed = "$SptRoot\BepInEx\plugins\$name"
New-Item -ItemType Directory -Force $installed | Out-Null
Copy-Item $dll $installed -Force
Write-Host "Installed. Release zip: dist\$name-$version.zip"
