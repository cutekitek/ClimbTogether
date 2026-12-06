[Русский](README_RU.md)
# ClimbTogether

ClimbTogether is a multiplayer mod for White Knuckle. Its goal is to fully synchronize every aspect of the game between players, so that playing together feels as immersive as possible. The mod was originally made for playing with friends, but after some testing I decided to make it publicly available.

## Why make a new mod at all
At first we played with other mods, but we were not happy with their synchronization. Creatures, objects in the world and game events were not fully synchronized, which made it feel like we were in different worlds. In my mod I tried to correctly synchronize all game events, so that every player's actions affect the world for everyone. I also added features that, in my opinion, were missing in other mods: distance-based voice chat, player pings, correct display of cosmetics, a camera for watching living players after death.

## What is synchronized
- **World and levels.** The host generates the levels, side branches and secret shortcuts, and they are the same for all players. A level is not unloaded while someone is in it.
- **Death mass.** Chases the lowest living player (in the Abyss, the nearest one)
- **Creatures.** React to all players, not only to the host. Clients can hit, kill, carry creatures and fly on them. Hostile entities pick one of the players as their target
- **Items.** Picking up, dropping, using, and the items in other players' hands are visible to everyone. For example, a teammate's flashlight lights up the world
- **Guaranteed equipment.** Items needed to get through some stages are synchronized for each player. Another player cannot take the extra ones
- **Doors, hatches, lifts and trams.** Close and leave only when all living players have passed or are inside. This applies to the lift in Interlude and the cart in the Abyss waiting room
- **Buttons, levers and mechanisms.** Work for everyone: one player's press triggers the corresponding event for all other players
- **Devices in the world.** Vending machines, the Bazaar, printers, recyclers, traps, ropes, lamps, radios and other devices are in the same state for everyone
- **Economy.** A shared pool of bugs, income is multiplied by the number of players. Perks that change the world (for example, ones that speed up the mass) apply to the whole team
- **Events.** Game events are started by the host and play out the same for everyone
- **Pause.** Pause stops the game for everyone
- **Death and respawn.** A dead player watches the killcam, then spectates living teammates. Every computer has a RESPAWN button that revives all dead players next to the one who pressed it (for roaches from the shared pool). The run ends only when everyone is dead.
- **Reconnecting.** After a crash, a player returns to their place with the same health, items and perks. New players appear next to a teammate.
- **Cosmetics and hands.** Other players' hands are drawn with their cosmetics, poses and item animations
- **Grabbing players.** You can grab a teammate who holds out a free hand and hang from them. The physics of the interaction is properly worked out: a chain of players weighs more than one, so the stamina of a player holding another drains faster.

## How to play
1. Open the multiplayer menu with **F7** or with the **MULTIPLAYER** button in the main menu or the pause menu.
2. **Through Steam (default):** the host clicks **HOST**, then **INVITE FRIENDS** (or copies the code and sends it to friends). Friends accept the Steam invite or paste the code into the *Lobby / code* field and click **JOIN**.
3. **Over a local network:** choose *Transport* = **Local**. The host clicks **HOST** (port 27777, UDP and TCP). The others enter `host-ip:27777` and click **JOIN**.
4. The host chooses a mode in the main menu. The mode setup screen opens for everyone: each player picks their own trinkets and bindings and clicks **READY**. Modifiers that change the shared world are marked HOST and are chosen by the host.
5. The host clicks **PLAY** - the run starts for everyone.

All players must have the same version of the mod and the game.

## Controls
- F7  Multiplayer menu 
- T Chat (Enter - send, Esc - cancel)
- V:  Ping at the spot you are looking at
- B: Push-to-talk for voice chat
- F8: Network statistics overlay 
- LMB / E :  After death: next teammate
- RMB / Q :  After death: previous teammate 
- Space: Skip the killcam 

Any key can be rebound in the **KEY BINDINGS** tab of the multiplayer menu.

## Console commands
| Command | Description |
|---|---|
| `ct_status` | Session status |
| `ct_peers` | List of connected players: id, name, ping, loss |
| `ct_players` | Players: number, alive or dead, level, branch |
| `ct_events` | Running game events |
| `ct_netgraph` | Turn the network graph on or off |
| `ct_kick <name\|id>` | Host: kick a player |
| `ct_resync [name\|id]` | Host: resend the world state to one or all players |
| `ct_respawn <player\|all> [to <player>]` | Host: revive dead players next to yourself or next to the given player |
| `ct_tp <player\|all> [to <player>]` | Host: teleport living players to yourself or to the given player |
| `ct_tpto <player>` | Teleport to a player (for clients - only if the host allowed cheats) |

## What has been tested
- A full campaign playthrough
- Endless Superstructure
- Endless Abyss

The other modes have not been tested. I will be glad if you test them and open an issue on GitHub if you find any bugs.

## Use of AI
The mod is almost entirely written with the use of AI. It is very hard to make a mod of this size (more than 50k lines of code) alone in a reasonable time. Before releasing the mod publicly I looked through the sources myself and cleaned up the AI slop (most of it), so now the codebase is generally fine to work with.
