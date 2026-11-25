# ClimbTogether (developer README)

BepInEx 5 / Harmony co-op mod for White Knuckle (Unity 6000.3.9f1, Mono), up to 4 players.
The player-facing description is in [package/README.md](package/README.md).

Read [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) before you change code: it holds the rules, the shared contracts
(`src/Net`, `src/Core`) and which workstream may patch which game method. Background and the decompiler analysis
are in [docs/IMPLEMENTATION_PLAN.md](docs/IMPLEMENTATION_PLAN.md) and [docs/analysis/](docs/analysis/).

## Prerequisites
- .NET SDK (any version that builds `netstandard2.1`).
- White Knuckle installed at `C:\Program Files (x86)\Steam\steamapps\common\White Knuckle` (game assemblies are
  referenced from `White Knuckle_Data\Managed`).
- An r2modman profile with BepInEx 5.4.23 at `%APPDATA%\r2modmanPlus-local\WhiteKnuckle\profiles\game`
  (BepInEx and HarmonyX are referenced from its `BepInEx\core`).
- Other paths: `-p:GameDir=... -p:ProfileDir=...` on any `dotnet build`.

No NuGet packages and no downloads: everything is in the repo.

## Build
```powershell
dotnet build -c Release          # -> bin\Release\ClimbTogether.dll (not deployed)
```

## Test
```powershell
cd tests; dotnet run -c Release  # custom [Test] runner over the Unity-free folders
```
Only `src/Core/CtLog.cs`, `src/Net/{Api,Wire,Transport (minus Steam),Session,Pure}` are compiled into the tests,
so those folders must never reference UnityEngine, BepInEx or game types.

## Deploy to the r2modman profile
```powershell
powershell -ExecutionPolicy Bypass -File scripts\deploy.ps1   # dotnet build -c Release -p:Deploy=true
```
Copies `ClimbTogether.dll`/`.pdb` to `<profile>\BepInEx\plugins\ClimbTogether`. Close the game first.

## Two local instances
```powershell
powershell -ExecutionPolicy Bypass -File scripts\launch-two.ps1 [-ExtraArgs '-ct-verbose'] [-HostOnly]
```
Starts two windowed instances through the profile (Doorstop 4: `--doorstop-enabled true
--doorstop-target-assembly <profile>\BepInEx\core\BepInEx.Preloader.dll`):
- instance 1: `-ct-local -ct-host -ct-name Host`
- instance 2: `-ct-nosteam -ct-join 127.0.0.1:27777 -ct-name Client`

Unity logs go to `<profile>\BepInEx\ct-logs`. Other dev flags: `-ct-port N`, `-ct-verbose`, and the Dev module's
`-ct-autoplay`, `-ct-wait-peers N`, `-ct-selftest`, `-ct-quit-after S` (see `src/Dev/DevModule.cs`).

## Package for Thunderstore
```powershell
powershell -ExecutionPolicy Bypass -File scripts\pack.ps1      # -> dist\ClimbTogether-<version>.zip
```
The zip holds `ClimbTogether.dll` plus `package/manifest.json`, `README.md`, `CHANGELOG.md` and `icon.png`.
When you bump the version, change `package/manifest.json`, `<Version>` in the csproj and `Plugin.Version` together
(`pack.ps1` warns when they differ). `scripts\make-icon.ps1` regenerates the icon.

## In game
| Key | Action |
|---|---|
| F7 (`General.MenuKey`) | Multiplayer menu (also a MULTIPLAYER button in the main and pause menus) |
| T (`UI.ChatKey`) | Chat while in a session |
| F8 (`UI.OverlayKey`) | Network overlay: state, peers, RTT/loss, traffic, module debug text |

Config file: `<profile>\BepInEx\config\climbtogether.coop.cfg`.

## Layout
| Folder | What |
|---|---|
| `src/Core` | plugin entry, module host, patch verifier, config, logging |
| `src/Net` | network contracts (`ClimbTogether.Networking`): facade, wire format, session, transports, replication |
| `src/Game/*` | gameplay sync modules (world, players, entities, interact, economy, events) |
| `src/UI` | menu, chat, toasts, net overlay (`ClimbTogether.UI`) |
| `src/Dev` | command-line test automation |
| `tests` | unit tests for the Unity-free code |
| `package`, `scripts` | Thunderstore files, build/deploy/launch scripts |

### Plugging into the UI
- Post a local chat notice: `ChatFeed.System("X died")`. Host broadcast: `ChatFeed.BroadcastSystem(text)`.
- Toast: `Toasts.Show(text, ToastKind.Info)` / `Toasts.Error(text)`.
- Traffic stats in the F8 overlay: `NetOverlay.RegisterSource(INetStatsSource)` (or a `DelegateNetStatsSource`).
- Debug text in the overlay: `NetOverlay.RegisterDebugSection("World", () => ...)`, or a static `Describe()` on a
  type named `*Debug` (picked up automatically).
