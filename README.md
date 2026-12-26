[Русский](README_RU.md)
# ClimbTogether

ClimbTogether is a multiplayer mod for White Knuckle. Its goal is to fully synchronize every aspect of the game between players, so that playing together feels as immersive as possible. The mod was originally made for playing with friends, but after some testing I decided to make it publicly available. Although the mod has been tested over the last few months by several groups of people, it may still have bugs that we did not manage to catch, especially in the story modes of the game. You can leave a bug report on my [Discord](https://discord.gg/EaeXm9s4EE) server or in an issue on [GitHub](https://github.com/cutekitek/ClimbTogether).

Huge thanks to these people for their help with testing and finding bugs
- super4eburek
- Quadrant
- Цикада
- 𝓐𝓼𝓸𝓵𝓿𝓮𝓲
- The Lucky
- FireKat0n

## Why make a new mod at all
At first we played with other mods, but we were not happy with their synchronization. Creatures, objects in the world and game events were not fully synchronized, which made it feel like we were in different worlds. In my mod I tried to correctly synchronize all game events, so that every player's actions affect the world for everyone. I also added features that, in my opinion, were missing in other mods (more on them below). My mod is made for playing with friends, so it has no public lobbies. If you want to invite other players, you can copy the lobby code and send it to them.

## Features
- **Full world synchronization.** Levels, creatures, items, doors, devices, events, the economy and the death mass are the same for every player. Details are in [What is synchronized](#what-is-synchronized).
- **Steam and local network.** Play through the Steam network or over a local network by IP.
- **Shared lobby.** The host picks the mode and the world modifiers, each player picks their own trinkets and bindings. Bindings that affect the world globally can only be turned on by the host.
- **Co-op perks.** Five perks and a trinket that only exist in multiplayer and are made for playing as a team. See [Co-op perks](#co-op-perks). They can be turned off in the **Run Config** tab before the run starts
- **Animated player characters.** Teammates are shown as 3D characters with properly worked out animations. Three characters come with the mod, and you can make your own. See [Character models](#character-models).
- **Grabbing players.** You can grab a teammate's free hand and hang from them, with weight and stamina worked out.
- **Death, spectating and respawn.** A killcam, then a camera that follows living teammates, and a RESPAWN button on every computer.
- **Reconnecting.** A player who dropped out returns to their place with the same health, items and perks. The game is paused until they reconnect or the host continues the game.
- **Voice chat.** Distance-based voice chat. Microphone settings can be changed in the game's audio settings.
- **Text chat and pings.** Chat with the team and pings in the world.
- **Multiplayer menu.** A full multiplayer menu in the style of the game, which can be opened during a run.

## Installation
### With a mod manager (I recommend this)
1. Install a Thunderstore mod manager such as [r2modman](https://thunderstore.io/package/ebkr/r2modman/) or [Gale](https://thunderstore.io/package/Kesomannen/GaleModManager/) and choose White Knuckle.
2. Find **ClimbTogether** and click install. The manager installs BepInEx and the characters together with the mod.
3. Start the game through the mod manager.

### By hand
1. Install [BepInExPack 5.4.2305](https://thunderstore.io/package/BepInEx/BepInExPack/) into the game folder (next to the game's `.exe`) and start the game once, so BepInEx creates its folders.
2. Download `ClimbTogether-<version>.zip` from the [releases](https://github.com/cutekitek/ClimbTogether/releases) page.
3. Create the folder `BepInEx/plugins/ClimbTogether/` and copy the **contents** of the `plugins` folder from the archive into it. You should end up with `BepInEx/plugins/ClimbTogether/ClimbTogether.dll` next to the `assets` and `characters` folders.
4. Start the game. If the **MULTIPLAYER** button appears in the main menu, the mod is loaded.

To update the mod, replace the files with the ones from the new archive. All players must have the same version of the mod and the game.

## How to play
1. Open the multiplayer menu with **F7** or with the **MULTIPLAYER** button in the main menu or the pause menu.
2. **Through Steam (default):** the host clicks **HOST**, then **INVITE FRIENDS** (or copies the code and sends it to friends). Friends accept the Steam invite or paste the code into the *Lobby / code* field and click **JOIN**.
3. **Over a local network:** choose *Transport* = **Local**. The host clicks **HOST** (port 27777, UDP and TCP). The others enter `host-ip:27777` and click **JOIN**.
4. The host chooses a mode in the main menu. The mode setup screen opens for everyone: each player picks their own trinkets and bindings and clicks **READY**. Modifiers that change the shared world are marked HOST and are chosen by the host.
5. The host clicks **PLAY** - the run starts for everyone.

## What is synchronized
- **World and levels.** The host generates the levels, side branches and secret shortcuts, and they are the same for all players. A level is not unloaded while someone is in it. When the host goes into a side branch (skips count as side branches), clients have to follow the host.
- **Mass and the Face.** Chases the lowest living player (in the Abyss, the nearest one). Perks and items that affect the speed of the mass are synchronized.
- **Creatures.** React to all players, not only to the host. Hostile entities pick one of the players as their target and switch to whoever comes closer
- **Items.** Picking up, dropping, using, and the items in other players' hands are visible to everyone. For example, a teammate's flashlight lights up the world
- **Guaranteed equipment.** Items needed to get through some stages are duplicated for each player. Another player cannot take the extra ones
- **Doors, hatches, lifts and trams.** Close and leave only when all living players have passed or are inside. This applies to the lift in Interlude and the cart in the Abyss waiting room
- **Buttons, levers and mechanisms.** Work for everyone: one player's press triggers the corresponding event for all other players
- **Devices in the world.** Vending machines, the Bazaar, printers, recyclers, traps, ropes, lamps, radios, lightning and other devices are in the same state for everyone
- **Economy.** A shared pool of roaches, income is multiplied by the number of players. Perks that change the world (for example, ones that speed up the mass) apply to the whole team while their owner is alive. Perks that only help their owner, like Piton Enthusiast, stay personal. Perks that slow down time are turned off, because time must run at the same speed for everyone
- **Progression.** During a run everyone uses the host's breakroom upgrades, unlocked items and experience, so all players have the same items, perks and breakroom modules
- **Events.** Game events are started by the host and play out the same for everyone. This includes the weather on levels and the loudspeaker
- **Pause.** Pause stops the game for everyone
- **Death and respawn.** A dead player's character falls as a ragdoll and drops the ordinary items they were carrying (rebar, food, pitons and so on), so teammates can pick them up. Artifacts, trinkets, the hammer and items in the Entangled Pouch stay with the player. The host can turn this off with the **Drop items on death** setting in the **Run Config** tab. A dead player watches the killcam, then spectates living teammates. Every computer has a RESPAWN button that revives all dead players next to the one who pressed it (for roaches from the shared pool). The run ends only when everyone is dead
- **Reconnecting.** When a player disconnects, the game pauses for everyone until they reconnect, and they return to their place with the same health, items and perks. The host can press P to continue without them; they then rejoin dead and spectate until the normal respawn rules bring them back. New players appear next to a teammate
- **Player characters.** Other players are shown as animated 3D characters. Each one has its own animations for walking, jumping, grabbing on and so on
- **Grabbing players.** You can grab a teammate who holds out a free hand and hang from them. The physics of the interaction is properly worked out: a chain of players weighs more than one, so the stamina of a player holding another drains faster

## Run Config
The start run screen has a **Run Config** tab with the multiplayer settings of the run. The host changes them, everyone else sees them

| Setting | Default | What it does |
|---|---|---|
| **Multiplayer perks** | on | Adds the [co-op perks](#co-op-perks) and the Entangled Pouch |
| **PVP** | off | Players can hurt each other with every item that hurts creatures: hammers, rebar, guns, the flare gun, pitons, explosives and so on |
| **Unlocks & achievements** | off | Players earn achievements. Breakroom upgrades, unlocks and new places that one player buys or discovers are saved for everyone. Leaderboards are always off |
| **Multiply roaches** | on | Roach income is multiplied by the number of players |
| **Drop items on death** | on | Dead players drop their ordinary items |

## Co-op perks
Co-op perks have been added to the game. They can be turned off with the **Multiplayer perks** setting in the **Run Config** tab before the run starts

| Perk | Cost | What it does |
|---|---|---|
| **Leg Up** | 5 | Teammates hanging from you drain grip half as fast and jump 50% higher off your hand. Their weight no longer drags you down, and you drain 20% less grip while carrying them. |
| **Strength in Numbers** | 10, stacks up to 3 | You and everyone within 40 m (full effect within 16 m) get +10% speed, climb speed, jump height and stamina regen for each living teammate near you, up to 3. Several owners of the perk add up, up to +45%. |
| **Survivor's Guilt** | 5 | When every teammate is dead: +50% speed and climb speed, +30% jump height, +50% stamina regen and 33% less grip drain. Respawning your team costs half. |
| **Spooky Action** | 10 | Hold drop with a free hand while aiming at a teammate within 30 m to teleport to them. Crouch while doing it to pull them to you instead. 30 s cooldown. |

**Entangled Pouch** is a new trinket. It gives a pouch shared by everyone who has one: an item put in by one player can be taken out by another. It holds 5 items, +2 for each other owner, and can store different items, except large ones (like rebar) and roaches

## Character models
The mod lets you pick your own 3D avatar. Avatars have full animations for interactions (for example walking, jumping, reloading and so on) and show the item in your hand.

- The mod comes with four characters: **Neko** (the default), **Soach** (the trader beetle from the Bazaar), **Miku** and **Gordon Freeman**. They are installed together with the mod; their files are in the [models](models) folder of the repository.
- Pick a character in the **CHARACTERS** tab of the multiplayer menu. Other players see it only if they have the same character installed
- To add a character by hand, copy its folder (for example `models/neko`) into `BepInEx/plugins/<mod folder>/characters/`, next to `ClimbTogether.dll`.
- How to make your own character: [models/README.md](models/README.md)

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

The other modes have not been tested much, but in general they should work correctly. I will be glad if you test them and open an issue on GitHub if you find any bugs.

## Use of AI
The mod is almost entirely written with the use of AI. It is very hard to make a mod of this size (more than 50k lines of code) alone in a reasonable time. Before releasing the mod publicly I looked through the sources myself and cleaned up the AI slop (most of it), so now the codebase is generally fine to work with. The player models and animations are taken from open sources (Sketchfab and Mesh2Motion).
