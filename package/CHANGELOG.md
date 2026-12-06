# Changelog

## 1.0.0

First release: co-op White Knuckle for up to 4 players over Steam lobbies or a direct LAN connection. The host runs the world; everyone needs the same mod version.

**Shared run**
- Levels, side branches and shortcuts, creatures, items, events and the death mass are kept in sync by the host. Pausing pauses the game for everyone and never gets stuck.
- The death mass chases the lowest living player (the nearest one in the Abyss), stops at sealed hatches like in single player, and holds while every living player is away in a chamber.
- Doors, hatches, lifts, trams and elevators wait for the whole team: a door that closes behind players, a door-closing switch or a ride only goes once every living player has passed or is aboard.
- Gamemode lobby: when the host opens a gamemode's setup screen, every player sees it, picks their own trinkets and bindings, and presses READY. World-changing bindings are the host's choice.

**Players**
- Other players are drawn with their own hand cosmetics, held items and animations, and a teammate's flashlight lights the world.
- Grab a teammate who holds out a free hand and hang from them; chains share the load and the momentum.
- Death and respawn: a dead player watches a killcam, then spectates a living teammate. Any computer terminal has a RESPAWN button that brings back all dead teammates next to the player who pressed it, for roaches from the team pool. Team disk lives revive everyone at a break room. The run ends only when everyone is dead.
- Rejoining after a crash restores your place, health, items and perks. New players joining a running game start next to a teammate.
- Co-op saves: the host's SAVE & EXIT saves the multiplayer run, and Continue (co-op) brings everyone back. Your single-player save is never touched.

**World and items**
- Items, props, handholds, pitons, buttons, levers, machines, vending, the Bazaar, item inserts, ropes, traps and world devices behave the same for everyone, also when a client triggers them or a thrown object, bullet, melee weapon or grappling hook hits them.
- Guaranteed equipment, start kits, artifact choices, the trinket pouch and the Endless artifact chambers are per player: each player gets their own share.
- Roach income scales with the number of players; perk effects that change the world work for the whole team; time-slowing trinkets and ads are removed in multiplayer.
- Creatures react to every player, clients can hit, carry and ride them, and enemies keep working while the host is dead.

**Communication**
- Proximity voice chat (Steam voice or a built-in codec) with range, voice activation or push-to-talk, per-player volume and mute, and mic settings in the Audio settings tab.
- Chat (T), pings (V), death notices, and a network stats overlay (F8).
- Multiplayer window (F7, or the MULTIPLAYER button in the main and pause menus) with a player list, host commands and a KEY BINDINGS tab where every mod key can be rebound.

**Notes**
- Leaderboards are disabled while the mod is installed. Achievements and stats are not saved mid-run.
- Settings are in BepInEx/config, grouped into General, Network, Rules, Respawn, Economy, Items, Players, Voice, UI, Keys and Debug.
