# Builds Release and zips a Thunderstore package into dist/ClimbTogether-<version>.zip.
# Usage: powershell -ExecutionPolicy Bypass -File scripts/pack.ps1 [-SkipBuild]
param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$pkg = Join-Path $root 'package'
$manifestPath = Join-Path $pkg 'manifest.json'
$manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
$version = $manifest.version_number
$name = $manifest.name

# Keep the three version numbers in step: manifest, csproj <Version>, Plugin.Version.
$csproj = Get-Content (Join-Path $root 'ClimbTogether.csproj') -Raw
if ($csproj -match '<Version>([^<]+)</Version>' -and $Matches[1] -ne $version) {
    Write-Warning "csproj Version $($Matches[1]) != manifest version $version"
}
$pluginSrc = Get-Content (Join-Path $root 'src\Core\Plugin.cs') -Raw
if ($pluginSrc -match 'Version\s*=\s*"([^"]+)"' -and $Matches[1] -ne $version) {
    Write-Warning "Plugin.Version $($Matches[1]) != manifest version $version"
}
if ($manifest.description.Length -gt 250) { throw "manifest description is $($manifest.description.Length) chars (max 250)" }

if (-not $SkipBuild) {
    Write-Host "Building Release..."
    & dotnet build (Join-Path $root 'ClimbTogether.csproj') -c Release -p:Deploy=false
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
}

$dll = Join-Path $root 'bin\Release\ClimbTogether.dll'
if (-not (Test-Path $dll)) { throw "Missing $dll" }

$icon = Join-Path $pkg 'icon.png'
if (-not (Test-Path $icon)) {
    Write-Host "icon.png missing, generating..."
    & (Join-Path $PSScriptRoot 'make-icon.ps1') -Out $icon
}

$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

Copy-Item $dll $stage
foreach ($f in @('manifest.json', 'README.md', 'CHANGELOG.md', 'icon.png')) {
    $src = Join-Path $pkg $f
    if (-not (Test-Path $src)) { throw "Missing package file $src" }
    Copy-Item $src $stage
}

$zip = Join-Path $dist "$name-$version.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Remove-Item -Recurse -Force $stage
Write-Host "Packed $zip"
