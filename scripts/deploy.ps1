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
