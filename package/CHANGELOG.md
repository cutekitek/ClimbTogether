# Changelog

## 0.3.13

Everyone needs this version: it does not connect with 0.3.12.

- Respawning is now done only from a computer: every terminal has a RESPAWN button (desktop icon, and "Respawn" next to Exit in the title bar, so apps covering the desktop can't hide it). One press brings back all dead teammates next to the player who pressed it, placed like ct_respawn, at 5 roaches each from the team pool (as many as the team can pay for). Reaching a break room no longer respawns anyone. ct_respawn, the F7 menu and team disk lives still work. [Rules] RespawnMethod (ComputerButtonOnly, or the old WhenTeammateReachesBreakroom / NextBreakroom).
- Door-closing switches (buttons, levers, wheels, also hit by thrown objects) run once for everyone and close the door on every machine. A switch that would close a door is refused while a teammate is still in the doorway or would be left behind on the other side ("Wait — X is still in the doorway"). Opening is never blocked; dead and spectating players don't block.
- Nest waiting room: hitting the elevator cable drops it for everyone.
- Abyss waiting room: the tram runs for everyone and leaves only when every living player is inside ("waiting for X to get in"). Late joiners catch up.
- The Shaft→Pier service elevator falls only once every living player has got past it, and the Nest end-escape elevator (Akiravator) leaves only with everyone aboard, for everybody at once.
- Grabbing a teammate: you can grab another player only while they hold out a free hand (grab button held with an empty hand). You can still grab them anywhere on their body. If they let go of the button, you drop after a moment. A reaching hand shows as an open hand.
- The trinket pouch before the Nest is per player, like the flashlight: one each, and nobody can take a teammate's. Before, the first player took the only one.

## 0.3.12

Everyone needs this version: it does not connect with 0.3.11.

- Rejoining after a crash works. The host remembers every player for the whole run (place, health, items in the same slots, perks, buffs) and gives it back when they rejoin: no fresh start kit, no trip to the start pad. A rejoining player can't die before they are placed, and gets the current world (doors opened while they were gone, the mass height). A relaunched client replaces its old connection instead of joining as a second player. New players joining a running game start next to a teammate. [Rejoin] RestorePlayers, NewcomersJoinTeam.
- Co-op saves. The host's SAVE & EXIT saves the multiplayer run (Sessions/ClimbTogether/coop-<mode>.ctsave), and Continue (co-op) brings everyone back with their own items and perks. Your single-player continue save is never touched. A client's SAVE & EXIT just leaves; the host keeps their record.
- Disk lives (the break-room computer's save app) work for the team: when everyone is dead and the team has a disk life, everyone is revived at that break room, like in single player. With no disk life it is game over and the co-op save is removed, as vanilla does.
- New KEY BINDINGS tab in the multiplayer window (F7): every key of the mod can be rebound (mouse buttons too), unbound or reset, with warnings when a key is also used by another mod key or a game control. Spectator next/previous and skip-killcam keys are now bindable.
- Buttons hit by a thrown rebar or spear, a bullet, a flare, a melee weapon or the grappling hook are now pressed for everyone when a client hits them (e.g. the Interlude prison buttons).
- Endless: the mass chases again. A restart used to keep the previous run's mass state (often the break room's slow goo), so the mass barely moved. The Endless speed tiers use the team's best distance.
- Endless: the Rho artifact portal takes only the player who uses it and stays usable for the others. Teammates inside a chamber are hidden instead of floating above the break room (chat and the F8 overlay say who is where), doors wait for them, and the mass ignores players in a chamber (it holds if everyone is in one).

## 0.3.11

Everyone needs this version: it does not connect with 0.3.10.

- Pause never gets stuck any more. Before, pressing END RUN, RESTART or leaving from the pause menu (as a client or the host) left everyone else frozen. Now the host keeps track of who is really paused, everyone re-sends their state every 2 s, and a paused game heals itself if a message is lost or a player leaves, dies or loads.
- Respawn button on the break-room computers: open RESPAWN on the desktop to bring back a dead teammate at that break room. It costs 5 roaches from the team pool ([Rules] ComputerRespawn, ComputerRespawnCost). Respawning when a break room loads still works as before.
- ct_respawn and break-room respawns place you safely on the floor instead of sometimes inside it.
- Roach income is multiplied by the number of players (deposit slots, Roach Banker, recycler, recycled disks, win banking). Spending is not scaled. [Economy] RoachIncomeScalesWithPlayers / RoachIncomeFactor.
- In multiplayer, Calming Buddy is removed from the trinket pool and the CHILL OUT ad from Neurotech Advertising (the perk keeps its other ads). Both slow time for everyone. To remove the whole Neurotech perk, add Perk_NeurotechAds to [Economy] SessionBannedPerks.
- Funniest Timeline, Pheromone Glands and Employee Motivator now work for the whole team. If any player has Funniest Timeline or Pheromone Glands, the roach spawns change for everyone, the same way. The mass speeds up by the strongest living player's Employee Motivator.
- The Nest prison's exit shutter (L_CargoDoor) opens when a client walks through the alternate entrance's trigger, also when the host is dead or elsewhere.
- Items: a kit copy (flashlight, handgun, ammo...) that a player dropped can be picked up by anyone again. ct_resync, late joins and level loads never remove items from anyone's hands or bag (cans of beans included).
- Voice is much louder. The mic volume now also works on Steam voice. Each speaker is levelled automatically ([Voice] AutoGain), voices get a +14 dB playback boost ([Voice] PlaybackBoostDb), and the per-player volume goes up to 400 %.

## 0.3.10

Everyone needs this version: it does not connect with 0.3.9.

- Clients can hit and kill grubs (and roaches, rats, etc.) that were spawned during play or dropped by a player. Before, only level-placed ones could be hit. Killing such a grub near the Mother angers her at that player, the same for everyone.
- Button presses are no longer lost for a player who is still loading. Presses made while someone loads (or before they join) run on their machine once their level is ready, so counters and what they drive end up the same for everyone. Example: the Nest prison's field buttons, the Mother's focus and the probe doors.
- Creatures killed before a loading player's level finished starting now die properly there (e.g. barnacles kept their tongue).

## 0.3.9

Everyone needs this version: it does not connect with 0.3.8.

- Picked-up items no longer vanish for clients. Before, the item sometimes only showed up in the bag view at the spot where it was picked up. If the host refuses a pickup, the item now goes back into the world instead of being destroyed.
- Thrown rebar (and rebar rope, bone and explosive rebar) bounces off players instead of getting stuck inside their bodies. It embeds wherever it lands next.
- Explosive beetles launch every player in range, the same for everyone. That holds whether the host or a client kills one, including when a client clicks, hits or shoots it.
- Beetles a client puts on the Bazaar counter stay on the counter and count for its value, as in single player.
- Nest: the Mother's anger is shared. If any player angers her (3 hits, or killing or eating a grub near her), she turns hostile for everyone and crushes only that player. The field buttons, doors and the probe end the same way for everyone.
- Elevators: the lift no longer gets stuck after its first stop. Before, everyone counted as outside, the button stayed locked and "waiting for players" kept repeating. Players who die during the ride are no longer waited for, even if they respawn elsewhere.
- Restart: the client's character stays visible to the host after a restart, also after several in a row. A client restarting from the end screen no longer ends up in an empty world.
- Voice settings: the Audio settings tab has a Voice Chat section with mic volume (now 200 % by default), input device, and a live level bar with a draggable voice-activation marker. A Test Mic toggle lets you check your level (and Hear Myself to listen to it) outside a game.
- Pause menu: the MULTIPLAYER button no longer ends up in the Settings tab row, where it pushed GAMEPLAY under SAVE AND CLOSE.

## 0.3.8

Everyone needs this version: it does not connect with 0.3.7.

- Grab other players: aim at a teammate's body and grab it like a handhold. You hang from them and get carried along when they climb, swing or ride something, and keep their momentum when you let go. The player holding you feels the weight: their grip drains faster and climbing is slower, and the more players hang in a chain, the heavier it gets. Catching a falling player jerks the one who catches them, and if the top of a chain lets go, everyone falls together. You can't grab yourself or form a loop. Hands let go when the held player dies, respawns or leaves. Host setting: [Players] PlayerGrabbing (on by default; a client can turn it off only for themself).
- Proximity voice chat: you hear nearby players from their position, and they fade out with distance (40 m by default). Uses Steam voice when every player has it; otherwise a built-in codec. Voice activation by default; push-to-talk on B or off in [Voice]. Dead players hear everyone and talk only to other dead players. In the lobby everyone hears everyone.
- The host turns voice chat on or off (and sets the range) in the lobby settings ("PROXIMITY VOICE CHAT") or in the F7 window. When it is off, nobody's microphone is opened.
- Pause menu: a player list with a speaking indicator, a volume slider (0-200%) and a mute button for each player, plus mute-mic and input-mode buttons for yourself. Volumes and mutes are remembered per player.
- Fixed: perk computers broke for clients (an error every time a computer started).

## 0.3.7

Everyone needs this version: it does not connect with 0.3.6 or 0.3.5.

- Pings: press V to mark a spot for everyone. The ping shows the player's name, their colour and the distance; when it is off screen, an arrow at the screen edge points to it. Pings fade after 8 s. Middle mouse is the game's alternate hand-swap, so the key defaults to V; change it with [UI] PingKey (PingKey = Mouse2 is middle mouse, but it also swaps hands).
- Death notices: when a player dies, everyone gets a red notice with the cause ("Alex fell to their death", "was killed by a Barnacle", ...). Turn off with [UI] DeathToasts = false.
- Core: clients can destroy the electrical boxes. The bollards move for everyone (before, the box only exploded for the client). Breakable catwalks, ladders and glass panes now break the same way for every player.
- Core: contact drones (and other ramming fliers) hurt clients too.
- Turrets destroyed by a client fall apart the same way for everyone (no more gun blown off while the body stays intact on the other machine).
- Trigger zones that start enemies, moving walls, spawners or machines also fire when a client walks in, not only the host. Example: the moving walls in Core Interrupt 04 now start while the host is dead or elsewhere. Drones, the wall mass, pseudopods and trackers switch to a living player when the host dies.

## 0.3.6

Connects with 0.3.5 (same protocol), but everyone should update.

- Gamemode lobby: clients can pick trinkets and bindings and press READY again. The setup screen opened on a client from the main menu's root page was drawn but not clickable (the game's Play page stayed inactive); the client now opens the Play page first, like clicking Play.
- No more NullReferenceException flood (UI_PressButtonOnInput / UI_FirstSelect / UI_HideIfTargetUnselected) while the F7 multiplayer window is open: it now pauses the menu's mouse input instead of switching off the whole UI event system.

## 0.3.5

Both players need this version: it does not connect with 0.3.4.

- Gamemode lobby: when the host opens a gamemode's setup screen (trinkets and bindings), every player sees it. Each player picks their own trinkets and bindings; bindings that change the shared world (Hunted, No Perks, No Shops, Pitons And Beans, Roach Mode, Survival Mode) are the host's choice and marked HOST. The host's Hard Mode / Iron Knuckle settings show read-only on clients. Clients press READY; a "READY x/y" count with player names sits next to BACK, and the host's PLAY asks for a second press if not everyone is ready.
- The host's menu choices (Hard Mode, trinkets, bindings) are no longer lost when starting a run in a session.
- Respawn: a dead player now spectates until a living teammate reaches the next breakroom above the death point (at least 5 s), instead of respawning there right away. The old behaviour is the config option [Rules] RespawnRule = NextBreakroom.
- Abyss: the Face and the death mass chase the nearest living player instead of the lowest.
- Deadman's Handle: the nuke's flash, red tint, shockwave and screen shake play for every player, whoever triggers it. Other scripted effects that only the host spawned also appear for clients now.
- Endless Abyss: the start no longer drops players into the void; the break-room door waits for the last player; the nest from the previous round disappears.
- Door gating: every door that closes behind players (142 places, list in docs/analysis/08-door-closers.md) waits for the last living player; a teammate high above no longer counts as having passed.
- Inserting items (powercells, keycards, rechargers) works for clients and everyone sees the result; crushers and other looping machines move in step for every player.

## 0.3.4

Both players need this version: it does not connect with 0.3.3.

- Bazaar: every player sees the same items for sale and can buy them; a bought item stops being "for sale" for everyone and the payment disappears for everyone. Re-entering keeps the stock, late joiners see it too.
- After the Rotten Duct shortcut, the random artifact in the Duct → Abyss room is per player: every player gets their own random greater artifact.
- Moths (Abyss) and bloodbugs: clients can ride and steer them; everyone sees the flight.
- Drones, bloodbugs, adenocells and sprider creatures can be grabbed and carried by clients (like turrets).
- Gantry turret (Core): its head turns toward its target for every player. Pulling a powercell out of it as a client now knocks it out for real.
- Creatures picked up as items (roaches, rats, slug grubs, spiders) disappear for everyone.
- Doors: the Nest break room bulkheads after the Hadal Diver, and 23 more door-close triggers (mostly in the Nest), only close once every living player has passed. Door gating also works in the very first level of a run.
- Host commands (console): ct_players, ct_respawn <player|all> [to <player>], ct_tp <player|all> [to <player>], ct_tpto <player> (clients only with client cheats allowed). The F7 player list has Respawn / Bring / Go to buttons.
- Saving: when every player is dead (or the run is won), each player's game saves the run like single player (stats, roaches, unlocks, logbook). Your single-player "continue" save is never deleted; leaderboards stay off; nothing is saved mid-run.
- Held items on other players (handgun, crossbow, roaches, and 18 more) are no longer drawn several times too large.
- Fixed an error spam on a player who died in a kill zone, and an error when leaving a session while dead.

## 0.3.3

Both players need this version: it does not connect with 0.3.2.

- Other players' hands are drawn with their own hand cosmetic (skin and palette) instead of plain spheres: the grab pose on handholds, ropes and ladders, the open hand on buttons, every held item with its real animations (swings, charging, shooting, reloading, eating, pumping the flashlight) and item skins, stamina fill, buff tint, hurt flash, and the hands dropping away on death. A cosmetic the other player doesn't have installed falls back to the default hands tinted in that player's colour.
- New settings under [Players]: RemoteHandStyle (Sprites, Primitives or Both; default Sprites), RemoteHandSize, RemoteHandReach.

## 0.3.2

Both players need this version: it does not connect with 0.3.1.

- Vent thing: reacts to every player again. It reaches for the nearest player (and switches to a closer one while it isn't holding anyone), flees when any player looks at it, and a grabbed player feels the grab on their own screen while everyone sees the arm holding them. Any player's hit frees them.
- Interlude lift (Pipeworks → Habitation "ascend"): the lift only starts when every living player is inside the cabin ("waiting for X to get in" otherwise), and it moves the same way and at the same time for everyone. Players who join later get the lift where it is.
- Hadal Diver: when someone jumps in, everyone jumps in; when someone reaches the teleport at the head, everyone is teleported into the shortcut together. Dead players follow the group and respawn on the new path. Nobody is left in a deleted level.
- Endless modes: every player gets their own full start kit (Endless Core: pitons, beans, crossbow, pouch; Endless Nest and the other Endless starts likewise). Each player can take one share; the rest stays reserved for teammates.
- Fixed beans being doubled when several players have the "Pitons And Beans" binding.
- Death mass: a teammate taking a secret shortcut alone no longer switches the mass off (or moves it) for the players who stayed on the main path.

## 0.3.1

Both players need this version: it does not connect with 0.3.0.

- Artifact altar (the Rho device before the Abyss): every player gets their own pair of artifacts to choose from. Each player only sees their own pair, and taking one only removes their own other choice.
- Main menu: the MULTIPLAYER button no longer wraps onto two lines and overlaps SETTINGS / QUIT.

## 0.3.0

Fixes from the second Steam play test. Both players need this version: it does not connect with 0.2.0.

- Death mass: it stops at the second rest room when the large hatch is sealed (Silos → Pipeworks, also Sink → Pipeworks) and starts again with the next region's elevator, as in single player. Endless mode keeps the continuous mass. The stop no longer undoes itself when the mass switches to chasing another player.
- The seal button only works once every living player has climbed up to the rest room; otherwise it says who the group is waiting for.
- Hatches between rooms in the Silos close for every player, and only once the last living player has passed.
- Every player gets their own set of guaranteed equipment (flashlight and flare gun before the Service Shaft, handgun and ammo before the Nest, and the other guaranteed tools). Each player can take one; the rest stay reserved for teammates who haven't taken theirs. Players who join later get theirs too.
- Scissors artifact: thrown scissors no longer chase teammates; every player sees the same throw and return.
- Turrets can be picked up and moved by every player, not only the host.
- Vent thing: every player sees the same arm reach, grab and pull the same player; hitting the arm frees them.

## 0.2.0

Fixes from the first Steam play test. Both players need this version: it does not connect with 0.1.0.

- Secret shortcuts / side branches no longer break the world. The host generates every branch, every player gets the same levels, only the player who entered switches into it, and nobody's level is deleted while someone is in it. This fixes the "No Rooms Left" error and the death mass stopping or not hurting the other player afterwards.
- Pausing pauses the game for everyone (shows who paused). The game resumes when everyone who paused closes their menu.
- Killcam: after dying, the camera shows your body and the killer for a few seconds (Space/LMB to skip), then follows a living teammate (Q/E or mouse buttons to switch) until you respawn.
- Items held by other players are visible in their hands, and a teammate's flashlight really lights the world.
- Moving an item to the other hand no longer makes it disappear on the client.
- Doors are synchronized and a door that closes behind you now waits until every living player has passed.
- Bazaar items for sale appear for every player.
- Recycler and vending/barter effects play for every player.
- Breakroom computers are per player: your own perk offers and rerolls, and the host is no longer pulled into a client's computer.
- Barnacles: hitting a tongue that holds a player (yourself or a teammate) frees them for every player; tongues no longer hang to the floor on clients.
- Death mass: it no longer stalls because of a dead player's or the host's location, world scripts only affect it through the player it is chasing, and the mass kill check never fires on a dead/spectating player.

## 0.1.0

- First release: co-op for up to 4 players over Steam lobbies or a direct LAN connection.
- Shared run: levels, creatures, items, events and the death mass are kept in sync by the host.
- Dead players respawn at the next breakroom. The run ends only when everyone is dead.
- The death mass chases the lowest living player.
- Multiplayer menu (F7, or the MULTIPLAYER button in the main and pause menus), chat (T), network stats overlay (F8).
- Leaderboards, achievements and stat saving are disabled during a session.
