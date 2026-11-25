# Builds Release and copies ClimbTogether.dll/.pdb into the r2modman profile
# (%APPDATA%\r2modmanPlus-local\WhiteKnuckle\profiles\game\BepInEx\plugins\ClimbTogether).
# Usage: powershell -ExecutionPolicy Bypass -File scripts/deploy.ps1 [-Configuration Debug] [-ProfileDir <path>]
param(
    [string]$Configuration = 'Release',
    [string]$ProfileDir = ''
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$buildArgs = @((Join-Path $root 'ClimbTogether.csproj'), '-c', $Configuration, '-p:Deploy=true')
if ($ProfileDir) { $buildArgs += "-p:ProfileDir=$ProfileDir" }

$running = Get-Process -Name 'White Knuckle' -ErrorAction SilentlyContinue
if ($running) { Write-Warning "White Knuckle is running ($($running.Count) instance(s)); the DLL copy may fail while it is loaded." }

& dotnet build @buildArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
