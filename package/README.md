# ClimbTogether

Co-op multiplayer for White Knuckle. Up to **4 players** climb the same run together: the same levels, the same
creatures, the same items and the same death mass.

## Rules
- **Up to 4 players**, including the host.
- **Dying is not the end.** A dead player watches the others until a living teammate brings them back: every
  computer has a **RESPAWN** icon on its desktop, and *Respawn all* puts every dead teammate right next to the player
  at the computer (5 roaches each from the team's roaches, `[Rules] ComputerRespawnCost`). The host can also bring
  players back with `ct_respawn` or the F7 menu, and saved disk lives revive the whole team when everybody is dead.
  The old automatic respawn at the next breakroom is a host option (`[Rules] RespawnMethod = WhenTeammateReachesBreakroom`
  or `NextBreakroom`).
- **Game over only when everyone is dead at the same time.**
- **The death mass chases the lowest living player.** Don't fall behind.
- **Free roaming.** There is no tether: split up, race ahead or wait for your friends.

## Hosting and joining
Open the multiplayer menu with **F7**, or with the **MULTIPLAYER** button in the main menu or the pause menu.

**Steam (default)**
1. The host clicks **HOST**, then **INVITE FRIENDS** (or copies the join code and sends it).
2. Friends accept the Steam invite, or paste the code into *Lobby / code* and click **JOIN**.

**LAN / direct connection**
1. Set *Transport* to **Local** in the menu.
2. The host clicks **HOST**. The game listens on port 27777 (UDP and TCP; change it with `LocalPort` in the config).
3. Other players enter `host-ip:27777` and click **JOIN**.

All players need the same version of ClimbTogether and the same game version.

## Controls
| Key | Action |
|---|---|
| F7 | Multiplayer menu |
| T | Chat (in a session). Enter sends, Esc cancels. |
| F8 | Network stats overlay |
| B | Push-to-talk (only with `[Voice] InputMode = PushToTalk`) |
| V | Ping (marks the spot you look at for everyone) |
| Left mouse / E / ], right mouse / Q / [ | While dead: spectate the next / previous teammate |
| Space | Skip the killcam |

Change any of these in the multiplayer menu's **KEY BINDINGS** tab: click a key, then press the new key or mouse
button (Esc cancels). They are saved to `BepInEx/config/climbtogether.coop.cfg` and apply at once.

## Proximity voice chat
Talk to the players near you. Voices come from the other players' heads and fade out with distance (40 m by default).
- **The host decides.** The *PROXIMITY VOICE CHAT* row in the gamemode setup screen (or *Voice chat* in the F7 menu,
  with the range) turns it on or off for everybody. When it is off, nobody's microphone is used.
- **Talking:** by default your voice is sent when you speak (voice activity). Set `[Voice] InputMode = PushToTalk` to
  talk only while you hold **B** (`PushToTalkKey`), or `Off` to only listen. A green *MIC* tag in the lower left shows
  when you are sending.
- **Pause menu player list:** every player with their colour and a speaking dot, a volume slider (0–400 %) and a
  **MUTE** button for each teammate, and **MUTE MIC** / input mode buttons for yourself. Volumes and mutes are saved
  per player. The list is there even when the host turned voice off (greyed out).
- **Dead players** hear everyone, wherever they are, but only other dead players hear them.
- In the main menu lobby everyone in the session hears everyone.
- The microphone is opened only while you are in a session with voice chat on (or while you test it on the Audio
  settings tab), and closed when you leave, mute it or set `InputMode = Off`. `[Voice] Enabled = false` turns voice chat off completely on your side.
- **Microphone setup:** in the game's own *Settings → VIDEO/AUDIO → Audio* tab (main menu or pause menu), the
  *Voice Chat* section under *Other* has:
  - *Mic Volume* (0–400 %, default 200 %, which is +6 dB; very loud peaks are softened instead of distorting);
  - *Input Device* (Default, or pick a microphone);
  - *Voice Activation*: a live level meter. The slider handle with the yellow line is the activation threshold: drag
    it so the bar turns green when you talk but stays grey when you are quiet;
  - *Test Mic*: opens your microphone for the meter while this tab is open, even outside a session (it closes when
    you leave the tab). In a session with your mic on, the meter already shows it (*Mic Live*);
  - *Hear Myself*: hear your own voice as the others hear it (off by default; use headphones).
- Steam voice is used when every player runs Steam and you use the default device; a chosen device always uses the
  built-in codec (Steam voice can only record the system default device). Voice uses the game's master volume, plus
  `[Voice] OutputVolume`.
- **Loudness:** every player's voice is levelled automatically on your side (quiet microphones are boosted, loud ones
  turned down, silence is never boosted). The pause-menu list shows the current boost (*AGC +9*). Voices are then
  raised to sit with the game's own sound. If they are too loud or too quiet for you:
  - lower or raise `[Voice] PlaybackBoostDb` (default 14);
  - change one player's volume in the pause menu;
  - set `[Voice] AutoGain = false` to turn the levelling off.

## Known limitations
- This is an early version (0.1.0). Expect desyncs, especially with physics props and rare events.
- Leaderboard uploads are always disabled while ClimbTogether is installed, single player included. Achievements and
  stat/session saving are additionally turned off while you are in a session; your profile is restored when it ends.
- If the game updates and some of the mod's hooks no longer fit, multiplayer is switched off and the menu shows a red
  warning. Single player keeps working.
- Host migration is not supported. If the host leaves, the session ends.

## Compatibility
- **Not compatible with WhiteKnuckleTogether.** Both mods change the same systems, so remove it before you install
  ClimbTogether.
- Other mods that change levels, enemies or items may desync unless every player runs them.
