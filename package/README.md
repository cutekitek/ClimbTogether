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

- The mod comes with four characters: **Neko** (the default), **Soach** (the trader beetle from the Bazaar), **Miku** and **Gordon Freeman**. They are installed together with the mod; their files are in the [models](https://github.com/cutekitek/ClimbTogether/tree/main/models) folder of the repository.
- Pick a character in the **CHARACTERS** tab of the multiplayer menu. Other players see it only if they have the same character installed
- To add a character by hand, copy its folder (for example `models/neko`) into `BepInEx/plugins/<mod folder>/characters/`, next to `ClimbTogether.dll`.
- How to make your own character: [models/README.md](https://github.com/cutekitek/ClimbTogether/tree/main/models/README.md)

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

---

# ClimbTogether (Русский)

ClimbTogether - это мультиплеерный мод для White Knuckle. Его цель - полноценно синхронизировать все аспекты игры между игроками, чтобы совместная игра ощущалась как можно более иммерсивной. Изначально мод создавался для игры с друзьями, но после некоторого тестирования я решил выложить его в открытый доступ. Хотя мод и тестировался последние несколько месяцев несколькими группами людей, в нем все еще могут быть баги которые нам не удалось отловить, особенно в сюжетных режимах игры. Вы можете оставить баг репорт на моем сервере [дискорд](https://discord.gg/EaeXm9s4EE) или в issue на [github](https://github.com/cutekitek/ClimbTogether).

Огромная благодарность этим людям за помощь в тестировании и поиске багов
- super4eburek
- Quadrant
- Цикада
- 𝓐𝓼𝓸𝓵𝓿𝓮𝓲
- The Lucky
- FireKat0n

## Зачем вообще делать новый мод
Сначала мы играли с другими модами, но нас не устраивала синхронизация в них. Существа, объекты в мире и игровые события синхронизировались не полностью, из за чего казалось, что мы находимся в разных мирах. В своём моде я постарался корректно синхронизировать все игровые события, чтобы действия каждого игрока влияли на мир у всех. Также я добавил функции, которых, по моему мнению, не хватало в других модах(о них ниже). Мой мод рассчитан на игру с друзьями, поэтому в нем нет публичных лобби. Если хотите пригласить других игроков можете скопировать и отправить им код лобби.

## Возможности
- **Полная синхронизация мира.** Уровни, существа, предметы, двери, устройства, события, экономика и масса смерти одинаковы у всех игроков. Подробности - в разделе [Что синхронизировано](#что-синхронизировано).
- **Steam и локальная сеть.** Игра через сеть Steam или по локальной сети по IP.
- **Общее лобби.** Хост выбирает режим и модификаторы мира, каждый игрок выбирает свои тринкеты и биндинги. Биндинги которые влияют на мир в глобально может включить только хост.
- **Кооперативные перки.** Пять перков и тринкет, которые есть только в мультиплеере и рассчитаны на командную игру. См. [Кооперативные перки](#кооперативные-перки). Можно отключить перед началом забега
- **Анимированные персонажи игроков.** Тиммейты показываются 3D-персонажами с проработанными анимациями. С модом идут три персонажа, можно сделать своего. См. [Модели персонажей](#модели-персонажей).
- **Захват игроков.** Можно схватиться за свободную руку тиммейта и висеть на нём, вес и стамина проработаны.
- **Смерть, наблюдение и возрождение.** Killcam, затем камера, следующая за живыми тиммейтами, и кнопка RESPAWN на каждом компьютере.
- **Переподключение.** Вылетевший игрок возвращается на своё место с тем же здоровьем, предметами и перками, игра ставиться на паузу пока он не переподключиться или хост не продолжит игру.
- **Голосовой чат.** Голосовой чат с учётом расстояния. Можно настроить параметры микрофона в разделе настроек звука игры.
- **Текстовый чат и метки.** Чат с командой и метки в мире.
- **Мультиплеер меню** Реализовано полноценное мультиплеер меню в стиле игры которое можно открывать во время забега.

## Установка
### Через менеджер модов (рекомендую)
1. Установите менеджер модов Thunderstore, например [r2modman](https://thunderstore.io/package/ebkr/r2modman/) или [Gale](https://thunderstore.io/package/Kesomannen/GaleModManager/), и выберите White Knuckle.
2. Найдите **ClimbTogether** и нажмите установить. Менеджер сам поставит BepInEx и персонажей вместе с модом.
3. Запускайте игру через менеджер модов.

### Вручную
1. Установите [BepInExPack 5.4.2305](https://thunderstore.io/package/BepInEx/BepInExPack/) в папку игры (рядом с `.exe` игры) и один раз запустите игру, чтобы BepInEx создал свои папки.
2. Скачайте `ClimbTogether-<версия>.zip` со страницы [релизов](https://github.com/cutekitek/ClimbTogether/releases).
3. Создайте папку `BepInEx/plugins/ClimbTogether/` и скопируйте в неё **содержимое** папки `plugins` из архива. В итоге должен получиться `BepInEx/plugins/ClimbTogether/ClimbTogether.dll` рядом с папками `assets` и `characters`.
4. Запустите игру. Если в главном меню появилась кнопка **MULTIPLAYER**, мод загружен.

Чтобы обновить мод, замените файлы на файлы из нового архива. У всех игроков должна быть одна и та же версия мода и игры.

## Как играть
1. Откройте меню мультиплеера клавишей **F7** или кнопкой **MULTIPLAYER** в главном меню или меню паузы.
2. **Через Steam (по умолчанию):** хост нажимает **HOST**, затем **INVITE FRIENDS** (или копирует код и отправляет его друзьям). Друзья принимают приглашение Steam или вставляют код в поле *Lobby / code* и нажимают **JOIN**.
3. **По локальной сети:** выберите *Transport* = **Local**. Хост нажимает **HOST** (порт 27777, UDP и TCP). Остальные вводят `ip-хоста:27777` и нажимают **JOIN**.
4. Хост выбирает режим в главном меню. Экран настройки режима открывается у всех: каждый выбирает свои тринкеты и биндинги и нажимает **READY**. Модификаторы, меняющие общий мир, помечены HOST и выбираются хостом.
5. Хост нажимает **PLAY** - забег начинается у всех.

## Что синхронизировано
- **Мир и уровни.** Хост генерирует уровни, побочные ветки и секретные срезки, и у всех игроков они одинаковые. Уровень не выгружается, пока в нём кто-то находится. При переходе на побочную ветку(таковыми являются скипы) клиенты должны последовать за хостом.
- **Масса и лицо** Преследует самого нижнего живого игрока (в бездне ближайшего). Перки или предметы влияющие на скорость массы синхронизированы.
- **Существа.** Реагируют на всех игроков, а не только на хоста. Враждебные сущности выбирают одного из игроков в качестве цели и переключаются на того, кто оказался ближе
- **Предметы.** Подбор, выбрасывание, использование и предметы в руках других игроков видны всем. Например, фонарик тиммейта освещает мир
- **Гарантированное снаряжение.** Предметы необходимы для прохождения некоторых этапов дублируются для каждого игрока. Другой игрок не может забрать лишние
- **Двери, люки, лифты и трамваи.** Закрываются и уезжают только тогда, когда все живые игроки прошли или находятся внутри. Это касается лифта в interlude, вагонетки в комнате ожидания abyss
- **Кнопки, рычаги и механизмы.** Срабатывают у всех, нажатие одного игрока триггерит соответсвующее событие для всех других игроков
- **Устройства в мире.** Торговые автоматы, Базар, принтеры, переработчики, ловушки, верёвки, лампы, радио, молнии и прочие устройства в одинаковом состоянии у всех
- **Экономика.** Общий пул жуков, доход умножается на число игроков. Перки, меняющие мир (например ускоряющие массу), действуют на всю команду, пока их владелец жив. Перки, которые помогают только владельцу, например Piton Enthusiast, остаются личными. Перки, замедляющие время, отключены, потому что время должно идти одинаково у всех
- **Прогрессия.** Во время забега все используют улучшения комнат отдыха, открытые предметы и опыт хоста, поэтому у всех игроков одни и те же предметы, перки и модули комнат отдыха
- **События.** Игровые события запускаются хостом и проходят одинаково у всех. Это касается погодных условий на уровнях и громкоговорителя
- **Пауза.** Пауза останавливает игру у всех
- **Смерть и возрождение.** Персонаж погибшего игрока падает рэгдоллом и роняет обычные предметы из инвентаря (арматуру, еду, крюки и т.д.), их могут подобрать тиммейты. Артефакты, тринкеты, молоток и предметы в Entangled Pouch остаются у игрока. Хост может отключить это настройкой **Drop items on death** на вкладке **Run Config**. Мёртвый игрок смотрит killcam, затем наблюдает за живыми тиммейтами. На любом компьютере есть кнопка RESPAWN, которая возрождает всех мёртвых рядом с нажавшим (за тараканов из общего пула). Забег заканчивается, только когда мертвы все
- **Переподключение.** Когда игрок отключается, игра ставится на паузу для всех, пока он не переподключится, и он возвращается на своё место с тем же здоровьем, предметами и перками. Хост может нажать P, чтобы продолжить без него; тогда при повторном входе он считается погибшим и наблюдает за игрой, пока его не возродят по обычным правилам. Новые игроки появляются рядом с тиммейтом
- **Персонажи игроков.** Другие игроки показываются анимированными 3D-персонажами. Для каждого есть свои анимации ходьбы, прыжка, зацепа и тд
- **Захват игроков.** Можно схватиться за тиммейта, который протянул свободную руку, и висеть на нём. Корректно проработана физика взаимодействия: цепочка игроков весит больше одного, поэтому стамина у игрока который держит другого стамина тратится быстрее

## Run Config
На экране начала забега есть вкладка **Run Config** с мультиплеерными настройками забега. Меняет их хост, остальные их видят

| Настройка | По умолчанию | Что делает |
|---|---|---|
| **Multiplayer perks** | вкл. | Добавляет [кооперативные перки](#кооперативные-перки) и Entangled Pouch |
| **PVP** | выкл. | Игроки могут ранить друг друга всеми предметами, которые ранят существ: молотками, арматурой, оружием, ракетницей, крюками, взрывчаткой и т.д. |
| **Unlocks & achievements** | выкл. | Игроки получают достижения. Улучшения комнат отдыха, открытия и новые места, которые купил или нашёл один игрок, сохраняются у всех. Таблицы лидеров всегда отключены |
| **Multiply roaches** | вкл. | Доход тараканов умножается на число игроков |
| **Drop items on death** | вкл. | Погибшие игроки роняют обычные предметы |

## Кооперативные перки
В игру добавлены кооперативные перки. Их можно отключить настройкой **Multiplayer perks** на вкладке **Run Config** перед началом забега

| Перк | Цена | Что делает |
|---|---|---|
| **Leg Up** | 5 | Тиммейты, висящие на вас, тратят хват вдвое медленнее и прыгают с вашей руки на 50% выше. Их вес больше не тянет вас вниз, а ваш хват, пока вы их держите, тратится на 20% медленнее. |
| **Strength in Numbers** | 10, до 3 стаков | Вы и все в радиусе 40 м (полный эффект в радиусе 16 м) получаете +10% к скорости, скорости лазания, высоте прыжка и восстановлению стамины за каждого живого тиммейта рядом, до 3. Несколько владельцев перка складываются, до +45%. |
| **Survivor's Guilt** | 5 | Когда все тиммейты мертвы: +50% к скорости и скорости лазания, +30% к высоте прыжка, +50% к восстановлению стамины и на 33% меньше расход хвата. Возрождение команды стоит вдвое дешевле. |
| **Spooky Action** | 10 | Удерживайте кнопку выброса свободной рукой, целясь в тиммейта в пределах 60 м чтобы телепортироваться к нему. Если при этом присесть, вы притянете его к себе. Перезарядка 30 с. |

**Entangled Pouch** - новый тринкет. Он даёт подсумок, общий для всех, у кого он есть: предмет, положенный одним игроком, может достать другой. Вмещает 5 предметов, +2 за каждого другого владельца, может хранить разные предметы, кроме больших(по типу арматур) и тараканов

## Модели персонажей
Мод предоставляет возможность выбрать своего 3d аватара. Для них реализованы полноценные анимации взаимодействия(например ходьба, прыжок, перезарядка и тд) а также отображение предметов в руке.

- В мод входят четыре персонажа: **Neko** (по умолчанию), **Soach** (жук-торговец из bazaar), **Miku** и **Gordon Freeman**. Они устанавливаются вместе с модом; их файлы лежат в папке [models](https://github.com/cutekitek/ClimbTogether/tree/main/models) репозитория.
- Персонаж выбирается во вкладке **CHARACTERS** меню мультиплеера. Другие игроки видят его, только если у них установлен тот же персонаж
- Чтобы добавить персонажа вручную, скопируйте его папку (например `models/neko`) в `BepInEx/plugins/<папка мода>/characters/`, рядом с `ClimbTogether.dll`.
- Как сделать своего персонажа: [models/README_RU.md](https://github.com/cutekitek/ClimbTogether/tree/main/models/README_RU.md)

## Управление
- F7  Меню мультиплеера 
- T Чат (Enter - отправить, Esc - отмена)
- V:  Метка в точке, куда вы смотрите
- B: Рация для голосового чата
- F8: Оверлей сетевой статистики 
- ЛКМ / E :  После смерти: следующий тиммейт
- ПКМ / Q :  После смерти: предыдущий тиммейт 
- Пробел: Пропустить killcam 

Любую клавишу можно переназначить во вкладке **KEY BINDINGS** меню мультиплеера.

## Команды консоли
| Команда | Описание |
|---|---|
| `ct_status` | Состояние сессии |
| `ct_peers` | Список подключённых игроков: id, имя, пинг, потери |
| `ct_players` | Игроки: номер, жив или мёртв, уровень, ветка |
| `ct_events` | Запущенные игровые события |
| `ct_netgraph` | Включить или выключить график сети |
| `ct_kick <имя\|id>` | Хост: выгнать игрока |
| `ct_resync [имя\|id]` | Хост: заново отправить состояние мира одному или всем игрокам |
| `ct_respawn <игрок\|all> [to <игрок>]` | Хост: возродить мёртвых игроков рядом с собой или с указанным игроком |
| `ct_tp <игрок\|all> [to <игрок>]` | Хост: телепортировать живых игроков к себе или к указанному игроку |
| `ct_tpto <игрок>` | Телепортироваться к игроку (клиентам - только если хост разрешил читы) |

## Что протестировано
- Полное прохождение кампании
- Бесконечная суперструктура
- Бесконечная бездна

Работоспособность остальных режимов особо не проверялась, но в целом они должны работать корректно. Буду рад, если вы проверите их и оставите issue на GitHub, если найдёте какие-то баги.

## Использование ИИ
Мод почти полностью написан с использованием ИИ. Очень сложно сделать мод такого размера(более 50к строк кода) в одиночку за разумное время. Перед релизом мода в общий доступ я посмотрел исходники самостоятельно и почистил ИИ слоп(большую его часть), так что теперь с кодовой базой в целом можно нормально работать. Модели и анимации игроков взяты из открытых источников(scetchfab и mesh2motion).