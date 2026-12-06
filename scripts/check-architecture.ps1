param([switch]$SkipPureBuild)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$src = Join-Path $root 'src'
$failures = New-Object System.Collections.Generic.List[string]

function Add-Failure([string]$rule, [string]$detail) { $failures.Add("[$rule] $detail") }

function Get-Rel([string]$path) { $path.Substring($root.Length + 1).Replace('\', '/') }

$csFiles = Get-ChildItem -Path $src -Recurse -Filter *.cs | ForEach-Object {
    [pscustomobject]@{ Path = $_.FullName; Rel = (Get-Rel $_.FullName); Text = [IO.File]::ReadAllText($_.FullName) }
}

function Remove-Strings([string]$text) {
    $t = [regex]::Replace($text, '@"(?:""|[^"])*"', '""')
    $t = [regex]::Replace($t, '"(?:\\.|[^"\\\r\n])*"', '""')
    [regex]::Replace($t, "'(?:\\.|[^'\\\r\n])'", "' '")
}

$layerRules = @(
    @{ Name = 'net-is-a-foundation'; From = '^src/(Net|Core)/'; Forbidden = 'ClimbTogether\.(Game|UI|Dev|Integration)\b' },
    @{ Name = 'game-does-not-use-dev'; From = '^src/(?!Dev/)'; Forbidden = '(ClimbTogether\.|(?<![\w.]))Dev\.[A-Z]\w*' },
    @{ Name = 'ui-does-not-use-integration'; From = '^src/(UI|Game)/'; Forbidden = 'ClimbTogether\.Integration\b' }
)

$pureFolders = '^src/(Net/(Api|Wire|Pure|Session)/|Net/Transport/(?!Steam/)|Core/CtLog\.cs$)'
$unityTokens = '\b(UnityEngine|BepInEx|HarmonyLib|Steamworks)\b'

foreach ($f in $csFiles) {
    $code = Remove-Strings $f.Text

    if ($code -match '//|/\*') { Add-Failure 'no-comments' "$($f.Rel) contains a comment" }

    foreach ($r in $layerRules) {
        if ($f.Rel -match $r.From -and $code -cmatch $r.Forbidden) { Add-Failure $r.Name "$($f.Rel) references $($Matches[0])" }
    }

    if ($f.Rel -match $pureFolders -and $code -cmatch $unityTokens) { Add-Failure 'pure-net' "$($f.Rel) references $($Matches[0])" }

    if ($f.Text -match '"\d+\.\d+\.\d+"' -and $f.Rel -match '^src/Core/') { Add-Failure 'single-version' "$($f.Rel) hard-codes a version string" }

    if ([IO.Path]::GetFileNameWithoutExtension($f.Path) -match '\D\d+$') { Add-Failure 'file-naming' "$($f.Rel) has a numbered file name" }
}

foreach ($s in Get-ChildItem -Path (Join-Path $root 'scripts') -Recurse -Filter *.ps1) {
    foreach ($line in [IO.File]::ReadAllLines($s.FullName)) {
        if ($line -match '^\s*<?#') { Add-Failure 'no-comments' "$(Get-Rel $s.FullName) contains a comment"; break }
    }
}
foreach ($p in Get-ChildItem -Path $root -Recurse -Filter *.csproj | Where-Object { $_.FullName -notmatch '\\(bin|obj|\.claude)\\' }) {
    if ([IO.File]::ReadAllText($p.FullName) -match '<!--') { Add-Failure 'no-comments' "$(Get-Rel $p.FullName) contains an XML comment" }
}

$csproj = [IO.File]::ReadAllText((Join-Path $root 'ClimbTogether.csproj'))
$manifest = Get-Content (Join-Path $root 'package\manifest.json') -Raw | ConvertFrom-Json
if ($csproj -notmatch '<Version>([^<]+)</Version>') { Add-Failure 'single-version' 'ClimbTogether.csproj has no <Version>' }
elseif ($Matches[1] -ne $manifest.version_number) { Add-Failure 'single-version' "csproj Version $($Matches[1]) != package/manifest.json $($manifest.version_number)" }

if (-not $SkipPureBuild) {
    $out = & dotnet build (Join-Path $PSScriptRoot 'arch\PureNet.csproj') -c Release -nologo -v q 2>&1
    if ($LASTEXITCODE -ne 0) {
        $errors = $out | Where-Object { $_ -match 'error' } | Select-Object -Unique -First 10
        Add-Failure 'pure-net' ("the Unity-free layer does not compile on its own:`n  " + ($errors -join "`n  "))
    }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host $_ -ForegroundColor Red }
    Write-Host "Architecture check failed: $($failures.Count) violation(s). Rules: docs/ARCHITECTURE.md" -ForegroundColor Red
    exit 1
}
Write-Host 'Architecture check passed.'
