param(
    [string]$Configuration = 'Release',
    [string]$ProfileDir = (Join-Path $env:APPDATA 'r2modmanPlus-local\WhiteKnuckle\profiles\game')
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not (Test-Path $ProfileDir)) { throw "Profile not found: $ProfileDir" }

$running = Get-Process -Name 'White Knuckle' -ErrorAction SilentlyContinue
if ($running) { Write-Warning "White Knuckle is running ($($running.Count) instance(s)); the DLL copy may fail while it is loaded." }

& dotnet build (Join-Path $root 'ClimbTogether.csproj') -c $Configuration -p:IncludeDev=true
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$out = Join-Path $root "bin\$Configuration"
$dest = Join-Path $ProfileDir 'BepInEx\plugins\ClimbTogether'
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $out 'ClimbTogether.dll'), (Join-Path $out 'ClimbTogether.pdb') $dest -Force
Write-Host "ClimbTogether deployed to $dest"
