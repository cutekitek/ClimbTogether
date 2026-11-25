# ClimbTogether

Co-op multiplayer for White Knuckle. Up to **4 players** climb the same run together: the same levels, the same
creatures, the same items and the same death mass.

## Rules
- **Up to 4 players**, including the host.
- **Dying is not the end.** A dead player watches the others and respawns at the **next breakroom** above the spot
  where they died. The host can make it stricter in the config (`[Rules] RespawnMode = WhenTeammateReachesBreakroom`):
  then you only come back once a living teammate has reached that breakroom.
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

Keys can be changed in `BepInEx/config/climbtogether.coop.cfg`.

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
