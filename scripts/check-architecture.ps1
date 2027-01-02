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
    @{ Name = 'game-does-not-use-ui'; From = '^src/Game/'; Forbidden = '(ClimbTogether\.UI\b|(?<![\w.])UI\.[A-Z]\w*)' },
    @{ Name = 'ui-does-not-use-integration'; From = '^src/(UI|Game)/'; Forbidden = 'ClimbTogether\.Integration\b' }
)

$pureFolders = '^src/(Net/(Api|Wire|Pure|Session)/|Net/Transport/(?!Steam/)|Core/(CtLog|LoadableTypes)\.cs$)'
$wholeRegistryUsers = '^src/Game/Players/(DeathFlow|PlayersModule)\.cs$'
$unityTokens = '\b(UnityEngine|BepInEx|HarmonyLib|Steamworks)\b'

$registry = [IO.File]::ReadAllText((Join-Path $src 'Net\Api\MessageRegistry.cs'))
$bases = [regex]::Matches($registry, 'const ushort (\w+Base) = (\d+);') | ForEach-Object { [pscustomobject]@{ Name = $_.Groups[1].Value; Value = [int]$_.Groups[2].Value } } | Sort-Object Value
$ranges = @{}
for ($i = 0; $i -lt $bases.Count; $i++) {
    $size = if ($i + 1 -lt $bases.Count) { $bases[$i + 1].Value - $bases[$i].Value } else { 65536 - $bases[$i].Value }
    $ranges[$bases[$i].Name] = $size
}
$rangeOwners = @(
    @{ Folder = '^src/Net/(Session|Api)/'; Base = 'CoreBase' },
    @{ Folder = '^src/Net/Repl/'; Base = 'ReplBase' },
    @{ Folder = '^src/Net/Pure/Voice'; Base = 'VoiceBase' },
    @{ Folder = '^src/Game/World/'; Base = 'WorldBase' },
    @{ Folder = '^src/Game/Players/'; Base = 'PlayersBase' },
    @{ Folder = '^src/Game/Entities/'; Base = 'EntitiesBase' },
    @{ Folder = '^src/Game/Interact/'; Base = 'InteractBase' },
    @{ Folder = '^src/Game/Economy/'; Base = 'EconomyBase' },
    @{ Folder = '^src/Game/Events/'; Base = 'EventsBase' },
    @{ Folder = '^src/UI/'; Base = 'UiBase' },
    @{ Folder = '^src/Integration/'; Base = 'IntegrationBase' }
)
$messageIds = @{}

$sharedFields = [regex]::Matches([IO.File]::ReadAllText((Join-Path $src 'Core\GameFields.cs')), 'Ref<(\w+), [\w.]+>\("(\w+)"\)') | ForEach-Object { [pscustomobject]@{ Type = $_.Groups[1].Value; Field = $_.Groups[2].Value } }

foreach ($f in $csFiles) {
    $code = Remove-Strings $f.Text

    if ($code -match '//|/\*') { Add-Failure 'no-comments' "$($f.Rel) contains a comment" }

    foreach ($r in $layerRules) {
        if ($f.Rel -match $r.From -and $code -cmatch $r.Forbidden) { Add-Failure $r.Name "$($f.Rel) references $($Matches[0])" }
    }

    if ($f.Rel -match $pureFolders -and $code -cmatch $unityTokens) { Add-Failure 'pure-net' "$($f.Rel) references $($Matches[0])" }

    if ($f.Text -match '"\d+\.\d+\.\d+"' -and $f.Rel -match '^src/Core/') { Add-Failure 'single-version' "$($f.Rel) hard-codes a version string" }

    if ($f.Rel -match '^src/(Game|Integration)/' -and $f.Rel -notmatch $wholeRegistryUsers -and $code -cmatch 'PlayerRegistry\.All\b') { Add-Failure 'players-in-run' "$($f.Rel) loops over PlayerRegistry.All, which includes players who left to the menu; use PlayerRegistry.InRun" }

    if ($f.Rel -ne 'src/Net/Unity/NetScene.cs' -and $f.Text -match '"(Main-Menu|Game-Main|GM_MainMenu)"') { Add-Failure 'single-scene-name' "$($f.Rel) spells scene name $($Matches[0]); use NetScene" }

    if ($f.Rel -ne 'src/Core/ConfigKeys.cs' -and $f.Text -cmatch '(?<!ConfigKeys)\.Bind\s*(<[^>]*>)?\s*\(\s*("|new ConfigDefinition|(ClimbTogether\.)?ConfigKeys\.)') { Add-Failure 'single-config-binder' "$($f.Rel) binds a config key directly; use ConfigKeys.Bind" }

    if ([IO.Path]::GetFileNameWithoutExtension($f.Path) -match '\D\d+$') { Add-Failure 'file-naming' "$($f.Rel) has a numbered file name" }

    if ($f.Rel -ne 'src/Core/GameFields.cs') {
        foreach ($sf in $sharedFields) {
            if ($f.Text -match ('(Ref|RefAccess|Field)\s*<\s*' + $sf.Type + '\s*,[^>]*>\s*\(\s*"' + $sf.Field + '"')) { Add-Failure 'single-field-map' "$($f.Rel) maps $($sf.Type).$($sf.Field); use GameFields" }
        }
    }

    $owner = $null
    foreach ($o in $rangeOwners) { if ($f.Rel -match $o.Folder) { $owner = $o.Base; break } }
    foreach ($m in [regex]::Matches($code, 'MsgIds\.(\w+Base)\s*\+\s*(\d+)')) {
        $base = $m.Groups[1].Value; $n = [int]$m.Groups[2].Value
        if (-not $ranges.ContainsKey($base)) { Add-Failure 'message-ids' "$($f.Rel) uses unknown range $base"; continue }
        if ($base -ne $owner) { Add-Failure 'message-ids' "$($f.Rel) uses $base + $n but its folder owns $(if ($owner) { $owner } else { 'no range' })" }
        if ($n -ge $ranges[$base]) { Add-Failure 'message-ids' "$($f.Rel) uses $base + $n past the end of the range (size $($ranges[$base]))" }
    }
    $idPattern = if ($f.Rel -match '^src/Net/Session/') { 'MsgIds\.(\w+Base)\s*\+\s*(\d+)' } else { '\[NetMessage\(MsgIds\.(\w+Base)\s*\+\s*(\d+)\b' }
    foreach ($m in [regex]::Matches($code, $idPattern)) {
        $key = "$($m.Groups[1].Value)+$([int]$m.Groups[2].Value)"
        if ($messageIds.ContainsKey($key)) {
            if ($messageIds[$key] -eq $f.Rel) { Add-Failure 'message-ids' "$key is declared twice in $($f.Rel)" }
            else { Add-Failure 'message-ids' "$key is used by $($messageIds[$key]) and $($f.Rel)" }
        }
        $messageIds[$key] = $f.Rel
    }
    if ($code -match '\[NetMessage\((?!MsgIds\.\w+Base\s*\+\s*\d+\s*[,)])(?!CoreIds\.)') { Add-Failure 'message-ids' "$($f.Rel) declares a message id that is not MsgIds.<Range>Base + n" }
}

foreach ($s in Get-ChildItem -Path (Join-Path $root 'scripts') -Recurse -Filter *.ps1) {
    foreach ($line in [IO.File]::ReadAllLines($s.FullName)) {
        if ($line -match '^\s*<?#') { Add-Failure 'no-comments' "$(Get-Rel $s.FullName) contains a comment"; break }
    }
}
foreach ($p in Get-ChildItem -Path $root -Recurse -Filter *.csproj | Where-Object { $_.FullName -notmatch '\\(bin|obj|\.claude)\\' -and (Get-Rel $_.FullName) -notmatch '^sdk/' }) {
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
