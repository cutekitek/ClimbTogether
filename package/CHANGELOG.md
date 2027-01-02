# Changelog

## 1.3.1

All players in the lobby need this version. Saves from 1.3.0 still work.

### Mass
I decided to refactor mass related triggers. Triggers that lower, slow or stop the mass activate on the first player, triggers that start, speed up or raise it wait until the last player passes them. A slow zone slows the mass for everyone while at least one living player is inside(break or secret rooms).

### Fixes
- Pitons, rebar and items that the host places or drops after visiting the Bazaar are no longer invisible to other players.
- The returning spear artifact is now visible to other players when it is thrown, and they can grab it.
- Thrown scissors, grapple pitons and homing rockets are no longer shown at a quarter of their size to other players.
- Clients now hear the enemy sounds that were missing: barnacles, the Hunter's bark, drones and bloodbugs winding up a charge, and turrets spotting a target.
- Hits and explosions from clients now push creatures back, and their fire sets creatures ablaze.
- Players 5 and 6 now see the right roach count.
- A player who quits to the menu but stays in the lobby is no longer chased by the mass, no longer holds up doors, lifts and rides, and no longer affects Survivor's Guilt, Strength in Numbers and paid respawns.
- Items dropped by a player killed by a hit from another player's game are now visible to everyone.
- Every player's starting roaches now go to the team's shared roaches. Before, only the host's did.
- Roaches that clients carry when the run is won are no longer lost.
- Clients keep what they stored in equipment lockers after Continue or a rejoin, and no longer get copies of the host's locker items.
- Perk terminals that a client has already used stay used after Continue or a rejoin.
- The host's perks that constantly change the mass speed or spawn a hunter now stop working while the host is dead, as they already did for other players.
- Spooky Action can no longer pull a teammate who is using a computer or waiting for a perk injection, which left them stuck.
- Clients now see and hear the gantry turret charging and warning before its shock.
- Glass broken by a player running into it now breaks for everyone, and players who join late see glass that is already broken.
- The Face now follows the level speed of the player it is chasing, including the zones of that level that slow the mass.
- The Mother now counts grubs from the whole team. Before, each player had to bring all of them alone to get the reward.
- The first Flashgun shot after equipping it no longer fails to hurt enemies when a client fires it.
- Woolly hoppers bursting from an egg sack near a client no longer fly toward the host.
- A tick now always bites the player it is attached to, and lets go when that player dies.
- The Mass Damper trinket and Rho's Protection blessing now slow the Face when a client has them.
- The host no longer gets the Hunter's screen effect when it is only close to a teammate.
 - Rooms no longer disappear under players who are still walking from one area into the next, such as at the entrance to the Infested Labs.
- The mass no longer turns itself back on after a player dies in the locked toilet of Habitation.
- A mass that wakes up far below the team now catches up at a limited speed.
- The Ascend lift no longer gets stuck after its countdown. It does not wait for players who are already above it, and leaves 10 seconds later if somebody else is still missing.
- Shots fired by the host no longer throw teammates away when PVP is off.
- Androids now play their walking animations for clients.
- The Engraved Door event is no longer visible only to the host: every player now sees the doors and is affected by them.
- The phantom hand from the Scissors artifact no longer stays after a team revive.
- The door after the Rotten Duct no longer locks out a player who walked in and then went back.
- The artifact after the Rotten Duct is now given to every player even if the team takes a while to reach it.
- A piton in another player's hand is no longer covered by the Piton Enthusiast model.
- Disconnecting from a run with unlimited roaches no longer puts 999 roaches into the client's bank, and disconnecting from a normal run gives a client only their share of the team's roaches.
- Mic mode can now be chosen in the audio settings, not only in the pause menu.
- When the host refuses a loadout, for example because of a modded trinket, the player is now told why.
- A respawn next to a teammate who is hanging or falling now looks for solid ground instead of dropping the player straight into the void.
- If a respawn bought at a computer cannot be completed, the roaches are returned.

## 1.3.0

## ATTENTION! Saves from older version will not work. You should start new run

This mostly bug fix release. I've tried to fix all the bugs you reported on GitHub and the Discord server, but there were so many that I might have missed some.

### Players
- Up to **6 players** can play together (was 4).
- New character: **Gordon Freeman**.
- Dead players drop their ordinary items (rebar, food, pitons and so on), so teammates can pick them up. Artifacts, trinkets, the hammer and items in the Entangled Pouch are kept. The host can turn this off with the **Drop items on death** run setting or the `DropItemsOnDeath` config option.
- Teammates who get close to your camera fade out instead of just disappearing.
- Hammer skins are visible to other players.

### Run Config
- The start run screen has a new **Run Config** tab with the multiplayer settings of the run. The host sets them and everyone sees them.
- **PVP** (off by default). Players can hurt each other with hammers, rebar, guns, the flare gun, pitons, explosives and every other weapon.
- **Unlocks & achievements** (off by default). Players earn achievements, and what one player buys in a hideout or discovers is saved for everyone. Leaderboards stay off.
- **Multiplayer perks**, **Multiply roaches** and **Drop items on death** (on by default) are there too.
- The proximity voice chat switch is now only in the multiplayer menu.

### Multiplayer perks
- **Strength in Numbers** reaches twice as far: full effect within 16 m, fading out at 40 m (was 8 m and 20 m).
- **Spooky Action** charges in 0.3 s (was 1 s)

### Synchronization
- Creatures choose their targets better: Teeth now hunts any player, not only the host, and creatures stop chasing players who are dead.
- Players who join late see an angered Mother as angry, and teammates perk stacks with the right count.
- Joining while the host is on a side branch builds the right levels.
- Entangled Pouch contents are kept in co-op saves.
- Less network traffic for creatures and objects that do not move.

### Fixes
- Refactored disk save and load logic. Should work more stable now.
- The Translocator and other charging items no longer stop recharging.
- The mass no longer starts rising again after a death and revive if it was stopped.
- The hallway to the artifacts in the Abyss interlude no longer turns into a void for clients after a disk revive.
- Players no longer get stuck at the entrance to the Body Cavity.
- The elevator in Habitation waits until everyone is on it before it falls.
- The service shaft elevator no longer leaves without a teammate who climbed above it, trapping them behind an invisible wall.
- Hosting from the pause menu during a run no longer leaves the host stuck. The run now restarts when you do this.
- Items no longer disappear when picked up right after being dropped.
- Items no longer look mirrored to other players in flipped levels.
- Items in the Entangled Pouch no longer drift, and ammo used straight from it no longer comes back.
- Items put into a slot that another player has already used are returned to the bag.
- Harvesting a creature with the cleaver now removes the carcass for everyone, and all players can see and pick up the meat.
- Grenades that stick to a player stay on that player for everyone, and everyone sees the explosion.
- Grenades that go off in the hand or in the air now explode for everyone, once and in the right place.
- Rebar and other projectiles that bounce off a player now fly the same way for everyone.
- Pitons and other items that drop when a handhold breaks are now shared between players.
- Players who grab the Hadal Diver away from its tail now board it properly, and riding past the domain entrance no longer leaves them outside.
- The Hadal Diver now swims in step for all players, so teammates riding it stay on its body instead of flying next to it.
- If the host dies inside the Hadal Diver, the other players are no longer frozen in place when they reach its exit.
- Players who reach the Hadal Diver's exit first no longer have to wait for the host to leave it too.
- Levels built while a player is inside the Hadal Diver are no longer missing for them afterwards.
- The room after the Hadal Diver break room no longer disappears under the players when the Mother event is skipped.
- Going through a rift now takes the whole team to the new area, no matter who uses it and even if the host is dead. Before, clients stayed behind and the mass disappeared.
- The mass no longer jumps up for a moment when the last button of the Mother trial is pressed, which killed teammates waiting lower in the room. It is now pushed away at once.
- Players who are using a computer when the team goes into the Bazaar no longer get stuck in place. They leave the computer automatically and go in with the team.
- The Woolly Hopper no longer goes for items in the Entangled Pouch.
- Toggle buttons no longer end up in opposite positions for different players.
- Players standing on moving objects no longer jitter.
- Rejoined players are no longer pulled back when they move right after joining.
- The camera no longer moves while the game is paused.
- Key bindings no longer trigger while typing in chat.
- Tick egg sacks no longer react to players through walls.
- The `deathgoo-stop` and `deathgoo-goaway` commands work in multiplayer.

## 1.2.0
Updated for winter update

### Co-op perks
New perks that only appear in multiplayer runs with at least two players:
- **Leg Up**: teammates hanging from you drain grip half as fast, jump 50% higher off your hand and no longer drag you down.
- **Strength in Numbers**: +10% speed, climb speed, jump height and stamina regen for you and everyone nearby for each living teammate close to you, up to +45%. A vignette shows when it is active.
- **Survivor's Guilt**: big movement and stamina bonuses while every teammate is dead, and respawning the team costs half.
- **Spooky Action**: hold drop while aiming at a teammate within 30 m, even through walls, to teleport to them; crouch to pull them to you instead.
- **Entangled Pouch** (trinket): a pouch shared by everyone who carries one. 5 slots, +2 for each other carrier.
- The host can turn co-op perks off with the **Co-op perks** run setting or the `CoopPerks` config option.

### Players
- New character: **Miku**, with twin tails that swing with physics.
- Players' characters fall as ragdolls when they die.
- The game pauses for everyone when a player disconnects and waits for them to reconnect. The host can press P to continue; the absent player then rejoins dead and spectates.

### Run Config
- The start run screen has a new **Run Config** tab with the multiplayer settings of the run. The host sets them and everyone sees them.
- **PVP** (off by default). Players can hurt each other with hammers, rebar, guns, the flare gun, pitons, explosives and every other weapon.
- **Unlocks & achievements** (off by default). Players earn achievements, and what one player buys in a hideout or discovers is saved for everyone. Leaderboards stay off.
- **Multiplayer perks**, **Multiply roaches** and **Drop items on death** (on by default) are there too.
- The proximity voice chat switch is now only in the multiplayer menu.

### Synchronization
- During a run every player uses the host's facility upgrades, item unlocks and experience, so everyone gets the same items, perks and breakroom modules.
- Items lost on death go into one shared Recovery Locker pool; buying it gives the pool back once for the team.
- Equipment lockers are personal and no longer duplicate items for other players.
- Lightning strikes are timed by the host and hit the same way for everyone.
- Woolly hoppers leap into bags and get thrown the same way on every side.
- The pseudopod and the Rat King's slam and spin-up effects are now synchronized, and rat lings no longer get stuck when their target leaves.
- Items from dead creatures arrive dead on other players' side.
- A printer uses one charge per recipe instead of one per player.
- Vending machine stock is synced as soon as it is rolled.
- Deathwalls are synchronized for every player, however far they are.

### Fixes
- Hostile creatures switch to a closer player instead of chasing one player across the map, and stop chasing dead players.
- Personal perks such as Piton Enthusiast no longer spawn ghost pitons for other players.
- Perks that speed up the mass only work while their owner is alive.
- Perks that slow down time are turned off in multiplayer, so time runs at the same speed for everyone.
- Disks under Anomalous Bonds are converted correctly on death.
- Disk saves keep working in continued runs.
- Respawning no longer wipes the pockets of revived players.
- A dead player is let go by whatever was pulling them.
- Gantry turret shocks hit every player in range, not only the host.
- Clients can pick up items in private chambers the host is not in.
- Absent players no longer keep old levels loaded in long runs, and device states of forgotten levels are dropped.
- Flying creatures and colliders no longer break the physics when their state goes bad.

## 1.1.0

### Player Models
Instead of a placeholder character, players can now choose an animated character model. Currently available options include:
- Neko Arc
- The merchant cockroach from the Bazaar

### Fixes
- Hadal Diver: Players being pulled toward the Diver no longer take fall damage upon impact and will now land correctly on top of it.
- The following elements are now synchronized across all players:
  - Items in vending machines, drones on overhead cranes, and the battery handle; 
  - Re-dropped items, the "Mother" entity's pull effect, and the lifting of heavy objects; 
  - The service elevator and the laboratory branch.
- Hunters will now complete their kill animation on the player they were pursuing.
- The selected perk card is now retained when the pool of available "cockroach" characters changes.
- Removed redundant teleports that occurred while riding the Diver.
- Branch areas are now removed only when all players have left them.
- Nest doors remain open for players who are lagging behind.
- Proximity triggers, door-closing mechanisms, and levers now function correctly for each individual player.
- When a player respawns, their "death location" marker is reset.
