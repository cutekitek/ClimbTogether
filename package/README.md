# ClimbTogether

ClimbTogether is a multiplayer mod for White Knuckle. Its goal is to fully synchronize every aspect of the game between players, so that playing together feels as immersive as possible. The mod was originally made for playing with a friends of mine, but after some testing I decided to make it publicly available.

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
- **Economy.** A shared pool of roaches, income is multiplied by the number of players. Perks that change the world (for example, ones that speed up the mass) apply to the whole team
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

---

# ClimbTogether (Русский)

ClimbTogether - это мультиплеерный мод для White Knuckle. Его цель - полноценно синхронизировать все аспекты игры между игроками, чтобы совместная игра ощущалась как можно более иммерсивной. Изначально мод создавался для игры с друзьями, но после некоторого тестирования я решил выложить его в открытый доступ.

## Зачем вообще делать новый мод
Сначала мы играли с другими модами, но нас не устраивала синхронизация в них. Существа, объекты в мире и игровые события синхронизировались не полностью, из за чего казалось, что мы находимся в разных мирах. В своём моде я постарался корректно синхронизировать все игровые события, чтобы действия каждого игрока влияли на мир у всех. Также я добавил функции, которых, по моему мнению, не хватало в других модах: голосовой чат с учётом расстояния, метки от игроков,корректное отображение косметики, камера наблюдения за живыми игроками после смерти.

## Что синхронизировано
- **Мир и уровни.** Хост генерирует уровни, побочные ветки и секретные срезки, и у всех игроков они одинаковые. Уровень не выгружается, пока в нём кто-то находится.
- **Масса смерти.** Преследует самого нижнего живого игрока (в Бездне - ближайшего)
- **Существа.** Реагируют на всех игроков, а не только на хоста. Клиенты могут бить, убивать, переносить существ и летать на них. Враждебные сущности выбирают одного из игроков в качестве цели
- **Предметы.** Подбор, выбрасывание, использование и предметы в руках других игроков видны всем. Напримери фонарик напарника освещает мир
- **Гарантированное снаряжение.** Предметы необходимы для прохождения некоторых этапов синхронизированы для каждого игрока. Другой игрок не может забрать лишние
- **Двери, люки, лифты и трамваи.** Закрываются и уезжают только тогда, когда все живые игроки прошли или находятся внутри. Это касается лифта в interlude, вагонетки в комнате ожидания abyss
- **Кнопки, рычаги и механизмы.** Срабатывают у всех, нажатие одного игрока триггерит соответсвующее событие для всех других игроков
- **Устройства в мире.** Торговые автоматы, Базар, принтеры, переработчики, ловушки, верёвки, лампы, радио и прочие устройства в одинаковом состоянии у всех
- **Экономика.** Общий пул жуков, доход умножается на число игроков. Перки, меняющие мир(например ускоряющие массу), действуют на всю команду
- **События.** Игровые события запускаются хостом и проходят одинаково у всех
- **Пауза.** Пауза останавливает игру у всех
- **Смерть и возрождение.** Мёртвый игрок смотрит killcam, затем наблюдает за живыми напарниками. На любом компьютере есть кнопка RESPAWN, которая возрождает всех мёртвых рядом с нажавшим (за тараканов из общего пула). Забег заканчивается, только когда мертвы все.
- **Переподключение.** После вылета игрок возвращается на своё место с тем же здоровьем, предметами и перками. Новые игроки появляются рядом с напарником.
- **Косметика и руки.** Руки других игроков рисуются с их косметикой, позами и анимациями предметов
- **Захват игроков.** Можно схватиться за напарника, который протянул свободную руку, и висеть на нём. Корректно проработана физика взаимодействия: цепочка игроков весит больше одного, поэтому стамина у игрока который держит другого стамина тратится быстрее.

## Как играть
1. Откройте меню мультиплеера клавишей **F7** или кнопкой **MULTIPLAYER** в главном меню или меню паузы.
2. **Через Steam (по умолчанию):** хост нажимает **HOST**, затем **INVITE FRIENDS** (или копирует код и отправляет его друзьям). Друзья принимают приглашение Steam или вставляют код в поле *Lobby / code* и нажимают **JOIN**.
3. **По локальной сети:** выберите *Transport* = **Local**. Хост нажимает **HOST** (порт 27777, UDP и TCP). Остальные вводят `ip-хоста:27777` и нажимают **JOIN**.
4. Хост выбирает режим в главном меню. Экран настройки режима открывается у всех: каждый выбирает свои тринкеты и биндинги и нажимает **READY**. Модификаторы, меняющие общий мир, помечены HOST и выбираются хостом.
5. Хост нажимает **PLAY** - забег начинается у всех.

У всех игроков должна быть одна и та же версия мода и игры.

## Управление
- F7  Меню мультиплеера 
- T Чат (Enter - отправить, Esc - отмена)
- V:  Метка в точке, куда вы смотрите
- B: Рация для голосового чата
- F8: Оверлей сетевой статистики 
- ЛКМ / E :  После смерти: следующий напарник
- ПКМ / Q :  После смерти: предыдущий напарник 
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

Работоспособность остальных режимов не проверялась. Буду рад, если вы проверите их и оставите issue на GitHub, если найдёте какие-то баги.

## Использовангие ИИ
Мод почти полностью написан с использованием ИИ. Очень сложно сделать мод такого размера(более 50к строк кода) в одиночку за разумное время. Перед релизом мода в общий доступ я посмотрел исходники самостоятельно и почистил ИИ слоп(большую его часть), так что теперь с кодовой базой в целом можно нормально работать.
