# Launches two windowed White Knuckle instances through the r2modman profile for local co-op testing:
#   instance 1: Local transport, hosts            (-ct-local -ct-host -ct-name Host)
#   instance 2: no Steam networking, joins host   (-ct-nosteam -ct-join 127.0.0.1:<port> -ct-name Client)
# BepInEx is injected the same way r2modman does it: the game folder's winhttp.dll (Unity Doorstop 4) is pointed at
# the profile's preloader with --doorstop-enabled / --doorstop-target-assembly.
# Deploy first (scripts/deploy.ps1). Extra mod flags can be appended with -ExtraArgs (e.g. '-ct-verbose').
# Instances are quiet by default (-ct-quiet: no sound, no keyboard/mouse/gamepad capture, free cursor) and focus is
# handed back to the window that was active before each launch; pass -Loud for normal sound and input.
# Saves are isolated by default (-ct-save-dir <profile>\BepInEx\ct-saves): test runs never write the real
# %USERPROFILE%\AppData\LocalLow\Dark Machine\White Knuckle save; pass -RealSave to use it.
#
# Usage: powershell -ExecutionPolicy Bypass -File scripts/launch-two.ps1 [-DelaySeconds 8] [-Port 27777] [-Fps 10] [-Width 1280 -Height 720] [-ExtraArgs '-ct-verbose']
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

# Test instances are capped (default 1280x720 windowed at 10 fps, enforced by the mod over the game's own settings) to
# keep resource use low; pass -Fps 0 for no cap.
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
        # give focus back once the game window has appeared (it grabs focus when it opens)
        for ($i = 0; $i -lt 40 -and $proc.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 250; $proc.Refresh() }
        Start-Sleep -Milliseconds 500
        if ($prev -ne [System.IntPtr]::Zero) { [CtLaunch.Win]::SetForegroundWindow($prev) | Out-Null }
    }
}

if ($SinglePlayer) {
    # one instance, no session (vanilla behaviour with the mod loaded): log unity-single.log; -ct-autoplay still works
    Start-Instance 'single' "-ct-name Single"
    return
}
Start-Instance 'host' "-ct-local -ct-port $Port -ct-host -ct-name Host"
if ($HostOnly) { return }
Write-Host "Waiting $DelaySeconds s for the host to start listening..."
Start-Sleep -Seconds $DelaySeconds
Start-Instance 'client' "-ct-nosteam -ct-port $Port -ct-join 127.0.0.1:$Port -ct-name Client"
Write-Host "Unity logs: $logDir   BepInEx log: $(Join-Path $ProfileDir 'BepInEx\LogOutput.log')"
