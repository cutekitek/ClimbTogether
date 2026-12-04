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
| V (`UI.PingKey`) | Ping: marks the spot you look at for every player in the session (also while spectating) |
| B (`Voice.PushToTalkKey`) | Push-to-talk, only with `Voice.InputMode = PushToTalk` (default: voice activity) |
| Left mouse / E / ] (`Spectator.NextPlayerKey*`) | While dead: spectate the next teammate (also skips the killcam) |
| Right mouse / Q / [ (`Spectator.PreviousPlayerKey*`) | While dead: spectate the previous teammate (also skips the killcam) |
| Space (`Spectator.SkipKillcamKey`) | Skip the killcam |
| Esc | Pause menu: in a session it also shows the player list with voice volumes and mutes |

Every key above except Esc can be rebound in the multiplayer window's **KEY BINDINGS** tab (main menu or pause menu):
click a key, press the new key or mouse button (Esc cancels), `x` unbinds, *Default* resets a row, *RESET ALL* every
row. Changes are saved to the config file at once and apply immediately; the row warns when another mod key or one of
the game's own bindings uses the same key. Design: docs/STATUS.md ("Key bindings tab").

**Pings.** Press the ping key to put a marker where your crosshair points (up to `UI.PingRange` = 300 m). Every player
sees it in the pinger's colour (the same per-player colour as the avatars: host cyan, then orange, green, magenta) with
the pinger's name and the distance in metres. When the spot is off screen or behind you, a coloured arrow at the screen
edge points toward it. Pings fade after `UI.PingSeconds` (8 s); each player has at most `UI.PingMaxPerPlayer` (3) at
once, a new one replaces their oldest. A short, quiet blip plays (`UI.PingVolume`, 0 = silent). Pings are ignored while
the chat, the F7 window, a game menu, the console or an in-game computer has the input, or while paused. The default key
is V because the middle mouse button already swaps hands in the vanilla bindings (Hand-Swap alt); set
`UI.PingKey = Mouse2` to use it anyway (it then also swaps your hands).

**Death notices.** When a player dies, everyone else gets a notification with the cause, e.g. "Alex fell to their death"
or "Alex was killed by Spitter", plus a chat line ("You ..." for your own death). `UI.DeathToasts = false` keeps only
the chat line.

**Proximity voice chat.** Players hear each other within the host's range (`[Voice] HostRange`, 40 m), from the
speaker's head, quieter with distance. The host switches it for everybody with the *PROXIMITY VOICE CHAT* row in the
gamemode setup screen (or *Voice chat* in the F7 window, which also sets the range); when it is off nobody's
microphone is opened. You talk by voice activity (default, `[Voice] ActivationThresholdDb` -42), push-to-talk
(`InputMode = PushToTalk`, key `PushToTalkKey` = B, unbound in the vanilla controls) or not at all (`Off`, listen
only). The pause menu shows every player with a speaking dot, a 0–400 % volume slider and a MUTE button (saved per
player in `PlayerSettings`), and MUTE MIC / input mode buttons for you. Dead players hear everyone; only other dead
players hear them. In the main menu lobby everyone hears everyone. Steam voice is used when every player has Steam,
else a built-in ADPCM codec. Design and tests: [docs/STATUS.md](docs/STATUS.md) ("Proximity voice chat").

**Microphone setup** (the game's own *Settings → VIDEO/AUDIO → Audio* tab, main menu or pause menu, section *Voice
Chat* under *Other*): *Mic Volume* (0–400 %, default 200 % = +6 dB, `[Voice] MicrophoneGain`), *Input Device*
(Default or any microphone, `MicrophoneDevice`), and *Voice Activation*: a live level meter whose slider handle (with
a yellow marker) is the activation threshold; drag it so the bar turns green when you speak but not when you are
quiet. *Test Mic* opens the microphone for the meter while the tab is open, even outside a session (it closes with the
tab; in a session with your mic live the meter already shows it). *Hear Myself* plays your voice back as the others
hear it (`MicTestLoopback`, off by default). A chosen device always uses Unity capture and the ADPCM codec, because
Steam voice records the system default device only.

**Loudness.** The mic volume reaches the others on both codecs: ADPCM frames are amplified before encoding, and
Steam frames carry the gain in their header for the receivers to apply. Every receiver levels each player's voice to
`[Voice] AutoGainTargetDb` (-16 dBFS) with an auto gain (`AutoGain`, on; at most +18 dB, silence never boosted,
limiter). The pause-menu list shows its current gain (`AGC +9`). Voices then get `PlaybackBoostDb` (+14 dB) and
may go above full scale in the mix, soft-limited at +8 dBFS, because the game's own sound is mixed that hot. They play
through no mixer group (`OutputMixer = None`). Per-player volume goes to 400 %. Measurements: docs/STATUS.md
("Loudness").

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
- Toast: `Toasts.Show(text, ToastKind.Info)` / `Toasts.Error(text)` (`ToastKind.Alert`: red, no warning log).
- Traffic stats in the F8 overlay: `NetOverlay.RegisterSource(INetStatsSource)` (or a `DelegateNetStatsSource`).
- Debug text in the overlay: `NetOverlay.RegisterDebugSection("World", () => ...)`, or a static `Describe()` on a
  type named `*Debug` (picked up automatically).
