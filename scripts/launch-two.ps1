param(
    [string]$GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\White Knuckle',
    [string]$ProfileDir = (Join-Path $env:APPDATA 'r2modmanPlus-local\WhiteKnuckle\profiles\game'),
    [int]$Port = 27777,
    [int]$DelaySeconds = 8,
    [int]$Width = 1280,
    [int]$Height = 720,
    [int]$Fps = 10,
    [string]$ExtraArgs = '',
    [switch]$HostOnly,
    [switch]$SinglePlayer,
    [switch]$Loud,
    [switch]$RealSave
)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $GameDir 'White Knuckle.exe'
$preloader = Join-Path $ProfileDir 'BepInEx\core\BepInEx.Preloader.dll'
if (-not (Test-Path $exe)) { throw "Game not found: $exe" }
if (-not (Test-Path $preloader)) { throw "BepInEx preloader not found in profile: $preloader" }
if (-not (Test-Path (Join-Path $GameDir 'winhttp.dll'))) {
    Write-Warning "winhttp.dll (Doorstop) is missing from the game folder; launch the profile once from r2modman so it installs it."
}
$plugin = Join-Path $ProfileDir 'BepInEx\plugins\ClimbTogether\ClimbTogether.dll'
if (-not (Test-Path $plugin)) { Write-Warning "ClimbTogether.dll is not deployed to the profile ($plugin). Run scripts/deploy.ps1." }
elseif (-not [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($plugin)).Contains("ClimbTogether.Dev`0")) {
    if (-not $RealSave) { throw "The deployed ClimbTogether.dll has no src/Dev code, so -ct-save-dir, -ct-fps and -ct-res would be ignored. Deploy with scripts/deploy.ps1 (it builds with -p:IncludeDev=true)." }
    Write-Warning "The deployed ClimbTogether.dll has no src/Dev code; -ct-fps and -ct-res will be ignored."
}

if ($Fps -gt 0) { $ExtraArgs = "-ct-fps $Fps -ct-res ${Width}x$Height $ExtraArgs" }
if (-not $Loud) { $ExtraArgs = "-ct-quiet $ExtraArgs" }
if (-not $RealSave) { $ExtraArgs = "-ct-save-dir `"$(Join-Path $ProfileDir 'BepInEx\ct-saves')`" $ExtraArgs" }
Add-Type -Namespace CtLaunch -Name Win -MemberDefinition @'
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
'@ -ErrorAction SilentlyContinue

$logDir = Join-Path $ProfileDir 'BepInEx\ct-logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

function Start-Instance([string]$label, [string]$modArgs) {
    $log = Join-Path $logDir "unity-$label.log"
    $argLine = "--doorstop-enabled true --doorstop-target-assembly `"$preloader`" " +
               "-screen-fullscreen 0 -screen-width $Width -screen-height $Height -monitor 1 " +
               "-logFile `"$log`" $modArgs $ExtraArgs"
    Write-Host "[$label] $exe $argLine"
    $prev = [CtLaunch.Win]::GetForegroundWindow()
    $proc = Start-Process -FilePath $exe -ArgumentList $argLine -WorkingDirectory $GameDir -PassThru
    if (-not $Loud) {
        for ($i = 0; $i -lt 40 -and $proc.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 250; $proc.Refresh() }
        Start-Sleep -Milliseconds 500
        if ($prev -ne [System.IntPtr]::Zero) { [CtLaunch.Win]::SetForegroundWindow($prev) | Out-Null }
    }
}

if ($SinglePlayer) {
    Start-Instance 'single' "-ct-name Single"
    return
}
Start-Instance 'host' "-ct-local -ct-port $Port -ct-host -ct-name Host"
if ($HostOnly) { return }
Write-Host "Waiting $DelaySeconds s for the host to start listening..."
Start-Sleep -Seconds $DelaySeconds
Start-Instance 'client' "-ct-nosteam -ct-port $Port -ct-join 127.0.0.1:$Port -ct-name Client"
Write-Host "Unity logs: $logDir   BepInEx log: $(Join-Path $ProfileDir 'BepInEx\LogOutput.log')"
