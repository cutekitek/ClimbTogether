using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Developer automation for unattended multi-instance tests. Inert unless one of these command-line flags is given:
    /// <list type="bullet">
    /// <item><c>-ct-autoplay [gamemode]</c>: from the main menu, start a run (default: GM_Campaign).
    ///   In a session only the host autoplays; with <c>-ct-wait-peers N</c> it waits until N players are connected.</item>
    /// <item><c>-ct-selftest</c>: log a one-line status (session, peers, players, levels, objects, module debug) every 5 s.</item>
    /// <item><c>-ct-quit-after S</c>: quit the game after S seconds (realtime).</item>
    /// <item><c>-ct-fps N</c> / <c>-ct-res WxH</c>: frame cap and windowed resolution for test instances (re-enforced over
    /// the game's own settings; launch-two.ps1 passes 10 fps and 1280x720 by default).</item>
    /// <item><c>-ct-quiet</c>: no sound and no input capture (cursor free, keyboard/mouse/gamepads disabled); the
    ///   launch script adds it by default.</item>
    /// <item><c>-ct-do "T:action;T:action"</c>: scripted actions, T = seconds after Game-Main loaded.
    ///   Actions: <c>tp N</c> (teleport the local player to level instance N's spawn point), <c>tpbreak</c> (next breakroom above), <c>kill</c> (kill the local
    ///   player), <c>up M</c> (teleport M metres straight up), <c>status</c>.</item>
    /// <item><c>-ct-menu-do "T:action;T:action"</c>: same actions, T = seconds after the FIRST Main-Menu load (gamemode
    ///   lobby tests: <c>gmopen [mode]</c>, <c>gmback</c>, <c>gmsetting id on|off</c>, <c>gmtrinket name</c>, <c>gmready</c>,
    ///   <c>gmplay</c>, <c>gmstatus</c>, <c>gmdump</c>, <c>trinketscan</c>; in a run <c>gmperks</c>).</item>
    /// </list>
    /// </summary>
    public sealed class DevModule : CtModule
    {
        public override string Name => "Dev";
        public override int Order => 1000;

        private string _autoplay;      // null = off, "" = default gamemode
        private int _waitPeers = 1;
        private bool _selftest;
        private float _quitAfter = -1f;
        private bool _autoplayDone;
        private float _nextStatus;
        private float _menuSince = -1f;
        private float _gameSince = -1f;
        private readonly System.Collections.Generic.List<(float t, string action)> _script = new System.Collections.Generic.List<(float, string)>();
        private int _scriptPos;
        private readonly System.Collections.Generic.List<(float t, string action)> _menuScript = new System.Collections.Generic.List<(float, string)>();
        private int _menuScriptPos;
        private float _firstMenuAt = -1f;
        private static readonly System.Collections.Generic.List<(double at, string action)> _atNetTime = new System.Collections.Generic.List<(double, string)>();

        public override void Init()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                string next = i + 1 < args.Length && !args[i + 1].StartsWith("-") ? args[i + 1] : null;
                switch (a)
                {
                    case "-ct-autoplay": _autoplay = next ?? ""; break;
                    case "-ct-wait-peers": if (int.TryParse(next, out int n)) _waitPeers = Mathf.Clamp(n, 1, NetConst.MaxPlayers); break;
                    case "-ct-selftest": _selftest = true; break;
                    case "-ct-quiet": QuietTest.Enabled = true; break;
                    case "-ct-fps": if (int.TryParse(next, out int fps)) QuietTest.Fps = Mathf.Clamp(fps, 5, 240); break;
                    case "-ct-res": QuietTest.ParseRes(next); break;
                    case "-ct-do":
                        if (next == null) break;
                        foreach (var part in next.Split(';'))
                        {
                            int c = part.IndexOf(':');
                            if (c > 0 && float.TryParse(part.Substring(0, c), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float t))
                                _script.Add((t, part.Substring(c + 1).Trim()));
                        }
                        _script.Sort((x, y) => x.t.CompareTo(y.t));
                        break;
                    case "-ct-menu-do":
                        if (next == null) break;
                        foreach (var part in next.Split(';'))
                        {
                            int c = part.IndexOf(':');
                            if (c > 0 && float.TryParse(part.Substring(0, c), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float t))
                                _menuScript.Add((t, part.Substring(c + 1).Trim()));
                        }
                        _menuScript.Sort((x, y) => x.t.CompareTo(y.t));
                        break;
                    case "-ct-quit-after": if (float.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float s)) _quitAfter = s; break;
                }
            }
            if (_autoplay != null || _selftest || _quitAfter > 0)
                CtLog.Info($"[Dev] autoplay={(_autoplay ?? "off")} waitPeers={_waitPeers} selftest={_selftest} quitAfter={_quitAfter}");
        }

        public override void OnSceneLoaded(string sceneName)
        {
            _menuSince = sceneName == "Main-Menu" ? Time.realtimeSinceStartup : -1f;
            if (sceneName == "Main-Menu" && _firstMenuAt < 0f) _firstMenuAt = Time.realtimeSinceStartup;
            if (sceneName == "Game-Main") { _gameSince = Time.realtimeSinceStartup; _scriptPos = 0; } else _gameSince = -1f;
            if (_selftest) CtLog.Info($"[SelfTest] scene loaded: {sceneName}");
        }

        public override void LateUpdate() => QuietTest.Tick();

        public override void Update()
        {
            float now = Time.realtimeSinceStartup;
            QuietTest.Tick();
            if (_quitAfter > 0 && now > _quitAfter)
            {
                CtLog.Info("[Dev] quit-after reached, quitting");
                _quitAfter = -1f;
                Application.Quit();
            }

            if (_selftest && now >= _nextStatus)
            {
                _nextStatus = now + 5f;
                CtLog.Info("[SelfTest] " + Status());
            }

            if (_autoplay != null && !_autoplayDone && _menuSince > 0 && now - _menuSince > 3f) TryAutoplay();

            while (_firstMenuAt > 0 && _menuScriptPos < _menuScript.Count && now - _firstMenuAt >= _menuScript[_menuScriptPos].t)
                RunAction(_menuScript[_menuScriptPos++].action);
            while (_gameSince > 0 && _scriptPos < _script.Count && now - _gameSince >= _script[_scriptPos].t)
                RunAction(_script[_scriptPos++].action);
            for (int i = _atNetTime.Count - 1; i >= 0; i--)
                if (Net.Time >= _atNetTime[i].at) { var a = _atNetTime[i].action; _atNetTime.RemoveAt(i); CtLog.Info($"[Dev] (net time {Net.Time:F3})"); RunAction(a); }
        }

        internal static void RunAction(string action)
        {
            CtLog.Info("[Dev] action: " + action);
            try
            {
                var parts = action.Split(' ');
                var player = ENT_Player.GetPlayer();
                if ((parts[0] == "host" || parts[0] == "client") && parts.Length > 1)
                {
                    // "host <action>" / "client <action>": run only on that side
                    if ((parts[0] == "host") == Net.IsHost) RunAction(action.Substring(parts[0].Length + 1));
                    return;
                }
                switch (parts[0])
                {
                    case "tp":
                    {
                        ushort lvl = ushort.Parse(parts[1]);
                        if (!LevelSpace.TryGetLevel(lvl, out var t)) { CtLog.Warn($"[Dev] level {lvl} not loaded"); return; }
                        var m = t.GetComponent<M_Level>();
                        var pos = m != null ? m.GetSpawnPosition() : t.position + Vector3.up * 2f;
                        player.Teleport(pos);
                        CtLog.Info($"[Dev] teleported to level {lvl} at {pos}");
                        break;
                    }
                    case "tpbreak":
                    {
                        // next breakroom (M_Level.safeArea) above the local player's level
                        ushort cur = PlayerRegistry.Local != null ? PlayerRegistry.Local.Level : (ushort)0;
                        int best = int.MaxValue;
                        foreach (var kv in LevelSpace.Levels)
                        {
                            var ml = kv.Value != null ? kv.Value.GetComponent<M_Level>() : null;
                            if (ml != null && ml.safeArea && kv.Key > cur && kv.Key < best) best = kv.Key;
                        }
                        if (best == int.MaxValue) { CtLog.Warn("[Dev] no breakroom above level " + cur); return; }
                        LevelSpace.TryGetLevel((ushort)best, out var bt);
                        var pos = Game.Players.Breakrooms.SpawnPoint(bt.GetComponent<M_Level>(), out var anchor);
                        player.Teleport(pos);
                        CtLog.Info($"[Dev] teleported to breakroom level {best} ({bt.name}) at {pos} anchor={(anchor != null ? anchor.name : "none")} active={bt.gameObject.activeInHierarchy}");
                        break;
                    }
                    case "up":
                        player.Teleport(player.transform.position + Vector3.up * float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case "kill":
                        player.Kill("ct-test", null);
                        break;
                    case "shot":
                    {
                        // in-game screenshot to BepInEx/ct-logs/<name>.png (works with the window in the background)
                        string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
                        System.IO.Directory.CreateDirectory(dir);
                        string file = System.IO.Path.Combine(dir, (parts.Length > 1 ? parts[1] : "shot") + ".png");
                        ScreenCapture.CaptureScreenshot(file);
                        CtLog.Info("[Dev] screenshot -> " + file);
                        break;
                    }
                    case "look":
                    {
                        // turn the local camera toward the nearest remote player (for screenshots)
                        NetPlayer target = null; float best = float.MaxValue;
                        foreach (var np in PlayerRegistry.All)
                        {
                            if (np.IsLocal) continue;
                            float d = (np.Position - player.transform.position).sqrMagnitude;
                            if (d < best) { best = d; target = np; }
                        }
                        if (target == null) { CtLog.Warn("[Dev] nobody to look at"); return; }
                        var dir = target.Position - player.transform.position;
                        player.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y, 0f));
                        CtLog.Info($"[Dev] looking at {target.Name} ({Mathf.Sqrt(best):F1} m)");
                        break;
                    }
                    case "fwd":
                    {
                        var f = player.transform.forward; f.y = 0f; f.Normalize();
                        player.Teleport(player.transform.position + f * float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    }
                    case "where":
                    {
                        var cc = player.GetComponent<CharacterController>();
                        ushort lv = LevelSpace.ToLocal(player.transform.position, out _);
                        bool lvActive = LevelSpace.TryGetLevel(lv, out var lvt) && lvt.gameObject.activeInHierarchy;
                        CtLog.Info($"[Dev] where: pos={player.transform.position} health={player.health:F1} level={lv} levelActive={lvActive} dead={player.dead} cCon={(cc != null && cc.enabled)} grounded={(cc != null && cc.isGrounded)} locked={player.IsLocked()}");
                        break;
                    }
                    case "tpnear":
                    {
                        // teleport next to the nearest AI entity whose type name contains the argument (e.g. Turret)
                        string want = parts.Length > 1 ? parts[1] : "Turret";
                        AIGameEntity best = null; float bd = float.MaxValue;
                        foreach (var e in UnityEngine.Object.FindObjectsByType<AIGameEntity>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (e == null || e.dead || e.GetType().Name.IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            float d = (e.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = e; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no entity matching " + want); return; }
                        var dest = best.transform.position + best.transform.forward * 4f + Vector3.up * 1.5f;
                        player.Teleport(dest);
                        CtLog.Info($"[Dev] teleported near {best.GetType().Name} '{best.name}' at {best.transform.position} (level {LevelSpace.LevelOf(best.transform)})");
                        break;
                    }
                    case "spawnnear":
                    case "spawnat":
                    {
                        bool atFeet = parts[0] == "spawnat";
                        // host: spawn an AI entity prefab (name fragment) 6 m from a player (peer id, default: first remote)
                        string want = parts.Length > 1 ? parts[1] : "Crawler";
                        NetPlayer who = null;
                        if (parts.Length > 2 && byte.TryParse(parts[2], out byte peerId)) who = PlayerRegistry.Get(peerId);
                        if (who == null) foreach (var np in PlayerRegistry.All) if (!np.IsLocal) { who = np; break; }
                        if (who == null) who = PlayerRegistry.Local;
                        GameObject prefab = null; var names = new StringBuilder();
                        var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
                        if (dbs != null)
                            foreach (var holder in dbs)
                            {
                                var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                                if (db?.entityPrefabs == null) continue;
                                foreach (var go in db.entityPrefabs)
                                {
                                    if (go == null || go.GetComponent<GameEntity>() == null) continue;
                                    names.Append(go.name).Append(' ');
                                    if (prefab == null && go.name.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) prefab = go;
                                }
                            }
                        if (prefab == null) { CtLog.Warn($"[Dev] no AI prefab matching {want}; available: {names}"); return; }
                        var tgt = who.TargetObject != null ? who.TargetObject.transform : player.transform;
                        var fwd = tgt.forward; fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
                        var spawnPos = atFeet ? who.Position - Vector3.up * 0.9f : who.Position + fwd * 6f + Vector3.up * 1f;
                        var spawned = UnityEngine.Object.Instantiate(prefab, spawnPos, Quaternion.LookRotation(-fwd));
                        bool routed = SpawnRouting.Announce(spawned);
                        CtLog.Info($"[Dev] spawned {prefab.name} near {who.Name} (peer {who.Peer}) replicated={routed}");
                        break;
                    }
                    case "sync":
                    {
                        // "sync <netTime> <action...>": run the action when the shared session clock reaches netTime
                        double at = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                        _atNetTime.Add((at, string.Join(" ", parts, 2, parts.Length - 2)));
                        CtLog.Info($"[Dev] scheduled '{string.Join(" ", parts, 2, parts.Length - 2)}' at net time {at} (now {Net.Time:F1})");
                        break;
                    }
                    case "pickup":
                    {
                        Item_Object best = null; float bd = 6f * 6f;
                        foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (io == null || !io.CanPickup() || io.itemData == null) continue;
                            float d = (io.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = io; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no item within 6 m"); return; }
                        StaticIds.TryGet(best.transform, out var sid);
                        var ni = best.GetComponent<NetObject>();
                        string itemName = best.itemData.itemName;
                        Inventory.instance.AddItemToHand(best.itemData, player.hands[0]);
                        CtLog.Info($"[Dev] pickup '{itemName}' id={(ni != null ? ni.Id.ToString() : sid.ToString())} (local accept; host arbitrates)");
                        break;
                    }
                    case "inventory":
                    {
                        var names = new System.Collections.Generic.List<string>();
                        foreach (var h in player.hands) { var it = h != null ? h.GetHandItem() : null; if (it != null) names.Add(it.name); }
                        CtLog.Info("[Dev] hands: " + (names.Count == 0 ? "empty" : string.Join(", ", names)));
                        break;
                    }
                    case "tpitem":
                    {
                        // teleport next to the nearest pickup-able world item (any distance, active levels only)
                        Item_Object best = null; float bd = float.MaxValue;
                        foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (io == null || !io.CanPickup() || io.itemData == null || io.GetComponent<NetObject>() == null) continue;
                            float d = (io.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = io; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no synced item in active levels"); return; }
                        player.Teleport(best.transform.position + Vector3.up * 0.8f);
                        CtLog.Info($"[Dev] teleported to item '{best.itemData.itemName}' id={best.GetComponent<NetObject>().Id} ({Mathf.Sqrt(bd):F1} m away)");
                        break;
                    }
                    case "vend":
                    {
                        // press the nearest vending-machine slot (slot index argument optional) like the local player would
                        ENV_VendingMachine_Slot best = null; float bd = 8f * 8f;
                        foreach (var sl in UnityEngine.Object.FindObjectsByType<ENV_VendingMachine_Slot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            float d = (sl.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = sl; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no vending slot within 8 m"); return; }
                        int before = CL_GameManager.runRoaches;
                        best.Interact();
                        CtLog.Info($"[Dev] pressed vending slot '{best.name}' roaches {before} -> {CL_GameManager.runRoaches} (local view)");
                        break;
                    }
                    case "roaches":
                        CtLog.Info($"[Dev] roaches: run={CL_GameManager.runRoaches}");
                        break;
                    case "gantryshock":
                    {
                        // host: put the nearest gantry turret 2 m above a remote player and fire its (patched) shock
                        DEN_GantryTurret g = null; float bd = float.MaxValue;
                        foreach (var t in UnityEngine.Object.FindObjectsByType<DEN_GantryTurret>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            float d = (t.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; g = t; }
                        }
                        NetPlayer victim = null;
                        foreach (var np in PlayerRegistry.All) if (!np.IsLocal && np.Alive) { victim = np; break; }
                        if (g == null || victim == null) { CtLog.Warn("[Dev] need a gantry turret and a remote player"); return; }
                        g.transform.position = victim.Position + Vector3.up * 2f;
                        g.canShockPlayer = true;
                        int before = Game.Entities.GantryShockPatch.RemoteShocks;
                        g.ShockPlayer();
                        CtLog.Info($"[Dev] gantry shock fired over {victim.Name}: remote shocks {before} -> {Game.Entities.GantryShockPatch.RemoteShocks}");
                        break;
                    }
                    case "vendbuy":
                    {
                        // buy slot N from the nearest vending machine through ENV_VendingMachine.Buy (networked path)
                        ENV_VendingMachine m = null; float bd = 8f * 8f;
                        foreach (var vm in UnityEngine.Object.FindObjectsByType<ENV_VendingMachine>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            float d = (vm.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; m = vm; }
                        }
                        if (m == null) { CtLog.Warn("[Dev] no vending machine within 8 m"); return; }
                        int slot = parts.Length > 1 ? int.Parse(parts[1]) : 0;
                        int before = CL_GameManager.runRoaches;
                        m.Buy(slot);
                        CtLog.Info($"[Dev] vending buy slot {slot} on '{m.name}': roaches {before} -> {CL_GameManager.runRoaches} (local view; host validates)");
                        break;
                    }
                    case "tpseat":
                    {
                        VEH_ControlSeat best = null; float bd = float.MaxValue;
                        foreach (var st in UnityEngine.Object.FindObjectsByType<VEH_ControlSeat>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                        {
                            float d = (st.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = st; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no vehicle control seat in the loaded world"); return; }
                        player.Teleport(best.transform.position + Vector3.up * 1.2f);
                        CtLog.Info($"[Dev] teleported to control seat '{best.name}' level {LevelSpace.LevelOf(best.transform)}");
                        break;
                    }
                    case "seat":
                    case "unseat":
                    {
                        VEH_ControlSeat best = null; float bd = 10f * 10f;
                        foreach (var st in UnityEngine.Object.FindObjectsByType<VEH_ControlSeat>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            float d = (st.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = st; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no control seat within 10 m"); return; }
                        if (parts[0] == "seat") best.StartControl(); else best.EndControl();
                        StaticIds.TryGet(best.transform, out var seatId);
                        CtLog.Info($"[Dev] {parts[0]} '{best.name}' {seatId}: occupant now {Game.Interact.Vehicles.OccupantOf(seatId)} (claims {Game.Interact.Vehicles.Claims}, denials {Game.Interact.Vehicles.Denials})");
                        break;
                    }
                    case "census":
                    {
                        // where are the multiplayer-sensitive devices in the loaded world? (includes inactive levels)
                        string Count<T>() where T : Component
                        {
                            var found = UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                            var lv = new System.Collections.Generic.SortedSet<int>();
                            foreach (var c in found) lv.Add(LevelSpace.LevelOf(c.transform));
                            return $"{typeof(T).Name}={found.Length}" + (found.Length > 0 ? "@L" + string.Join(",", lv) : "");
                        }
                        CtLog.Info($"[Dev] census ({CL_GameManager.gamemode?.name}): {Count<ENV_BearTrap>()} {Count<ENV_Rope>()} {Count<CL_Handhold_Rope>()} {Count<VEH_ControlSeat>()} {Count<VEH_Driveable>()} {Count<VEH_Crane>()} {Count<ENV_Electrifier>()} {Count<ENV_WarpFissure>()}");
                        break;
                    }
                    case "tprope":
                    {
                        CL_Handhold_Rope best = null; float bd = float.MaxValue;
                        foreach (var r in UnityEngine.Object.FindObjectsByType<CL_Handhold_Rope>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                        {
                            float d = (r.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = r; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no rope handhold in the loaded world"); return; }
                        player.Teleport(best.transform.position - Vector3.up * 0.6f);
                        CtLog.Info($"[Dev] teleported to rope handhold '{best.name}' at {best.transform.position}");
                        break;
                    }
                    case "grabrope":
                    case "ropehang":
                    {
                        // ropehang: teleport to the nearest rope handhold anywhere and grab it in the same frame (no fall)
                        bool anywhere = parts[0] == "ropehang";
                        CL_Handhold_Rope best = null; float bd = anywhere ? float.MaxValue : 4f * 4f;
                        foreach (var r in UnityEngine.Object.FindObjectsByType<CL_Handhold_Rope>(anywhere ? FindObjectsInactive.Include : FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            float d = (r.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = r; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no rope handhold within 4 m"); return; }
                        if (anywhere) player.Teleport(best.transform.position - Vector3.up * 0.6f);
                        var hand = player.hands[0];
                        var info = Clickable.InteractionInfo.CreateNewInfo(player, hand, "dev");
                        info.interactionPoint = best.transform.position;
                        hand.GrabHold(best.transform, best.transform.position, info);
                        best.Interact(info);
                        CtLog.Info($"[Dev] grabbed rope handhold '{best.name}'");
                        break;
                    }
                    case "release":
                        player.DropHang(0.5f);
                        CtLog.Info("[Dev] released holds");
                        break;
                    case "branchgen":
                    {
                        // teleport to the nearest side-branch generator (secret shortcut etc.) and fire it
                        UT_BranchGenerator best = null; float bd = float.MaxValue;
                        foreach (var g in UnityEngine.Object.FindObjectsByType<UT_BranchGenerator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                        {
                            if (g == null || g.branch == null || g.branch.Count == 0) continue;
                            if (parts.Length > 1 && g.name.IndexOf(parts[1], StringComparison.OrdinalIgnoreCase) < 0) continue; // branchgen [NameFragment]
                            float d = (g.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = g; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no branch generator"); return; }
                        var at = best.startTransform != null ? best.startTransform.position : best.transform.position;
                        player.Teleport(at + Vector3.up * 0.5f);
                        CtLog.Info($"[Dev] firing branch generator '{best.name}' level {LevelSpace.LevelOf(best.transform)} ({best.branch.Count} options, teleport={best.teleportPlayerIntoBranch} switch={best.switchToBranchAfterGenerating} deleteRoot={best.deleteRootBranch})");
                        best.Generate();
                        break;
                    }
                    case "branches":
                    {
                        var wl = WorldLoader.instance;
                        if (wl == null) return;
                        foreach (var b in ClimbTogether.Game.World.DevWorldAccess.Branches(wl))
                            CtLog.Info($"[Dev] branch {b.id}: {b.levelTracker?.Count ?? 0} levels{(b == wl.currentBranch ? " (current)" : "")} parent={(b.parentLevel != null && b.parentLevel.GetLevel() != null ? b.parentLevel.GetLevel().name : "-")}");
                        break;
                    }
                    case "tptrap":
                    {
                        ENV_BearTrap best = null; float bd = float.MaxValue;
                        foreach (var t in UnityEngine.Object.FindObjectsByType<ENV_BearTrap>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                        {
                            float d = (t.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = t; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no active bear trap"); return; }
                        player.Teleport(best.transform.position + Vector3.up * 0.4f);
                        CtLog.Info($"[Dev] teleported onto bear trap '{best.name}' level {LevelSpace.LevelOf(best.transform)}");
                        break;
                    }
                    case "killnear":
                    {
                        // kill the nearest GameEntity whose name contains the fragment (within 30 m of any player)
                        string want = parts.Length > 1 ? parts[1] : "Barrel";
                        GameEntity best = null; float bd = 30f * 30f;
                        foreach (var ge in UnityEngine.Object.FindObjectsByType<GameEntity>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (ge == null || ge.name.IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            foreach (var np in PlayerRegistry.All)
                            {
                                float d = (ge.transform.position - np.Position).sqrMagnitude;
                                if (d < bd) { bd = d; best = ge; }
                            }
                        }
                        if (best == null) { CtLog.Warn("[Dev] nothing matching " + want + " near a player"); return; }
                        CtLog.Info($"[Dev] killing '{best.name}' ({Mathf.Sqrt(bd):F1} m from nearest player)");
                        var dmg = Damageable.DamageInfo.CreateDamageInfo(9999f, "dev");
                        dmg.position = best.transform.position;
                        best.Damage(dmg);
                        break;
                    }
                    case "pause":
                        CL_GameManager.gMan.Pause();
                        CtLog.Info($"[Dev] paused: timeScale={Time.timeScale}");
                        break;
                    case "unpause":
                        CL_GameManager.gMan.UnPause();
                        CtLog.Info($"[Dev] unpaused: timeScale={Time.timeScale}");
                        break;
                    case "time":
                        CtLog.Info($"[Dev] time: timeScale={Time.timeScale} paused={CL_GameManager.gMan.isPaused} realtime={Time.realtimeSinceStartup:F1} gameTime={Time.time:F1}");
                        break;
                    // ---- gamemode lobby (UI/Lobby): setup screen sync, per-player loadouts, ready/play
                    case "gmopen": UI.Lobby.LobbyDev.OpenSetup(parts.Length > 1 ? parts[1] : ""); break;
                    case "gmback": UI.Lobby.LobbyActions.Back(); break;
                    case "gmsetting": UI.Lobby.LobbyActions.SetSetting(parts.Length > 1 ? parts[1] : "hardmode", parts.Length < 3 || parts[2] != "off"); break;
                    case "gmtrinket": UI.Lobby.LobbyActions.ToggleTrinket(parts.Length > 1 ? parts[1] : ""); break;
                    case "gmready": UI.Lobby.LobbyActions.PressPlay(); break;
                    case "gmplay": UI.Lobby.LobbyActions.PressPlay(); break;
                    case "uiclick": CtLog.Info("[Dev] uiclick " + UI.Lobby.UiClicks.Click(action.Length > 8 ? action.Substring(8) : "play")); break; // real EventSystem click: play | back | trinket NAME
                    case "gmstatus": CtLog.Info("[Dev] lobby: " + UI.Lobby.LobbyDebug.Describe()); break;
                    case "gmdump": UI.Lobby.LobbyDev.Dump(); break;
                    case "trinketscan": UI.Lobby.LobbyDev.TrinketScan(); break;
                    case "gmperks": CtLog.Info("[Dev] perks: " + (player != null && player.perks != null ? string.Join(",", player.perks.Where(p => p != null).Select(p => p.id + "x" + p.stackAmount)) : "no player")); break;
                    case "menu":
                        UI.MultiplayerMenu.Toggle();
                        CtLog.Info("[Dev] multiplayer menu open=" + UI.MultiplayerMenu.IsOpen);
                        break;
                    case "targets":
                    {
                        var m = typeof(Game.Entities.EntitiesDebug).GetMethod("Targets", new[] { typeof(Vector3), typeof(float) });
                        CtLog.Info("[Dev] targets: " + (m != null ? (string)m.Invoke(null, new object[] { player.transform.position, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 80f }) : "EntitiesDebug.Targets not available"));
                        break;
                    }
                    case "barnacles":
                        CtLog.Info("[Dev] barnacles:" + Game.Entities.EntitiesDebug.Barnacles(player.transform.position,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 80f));
                        break;
                    case "tpbarnacle":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.TeleportToBarnacle(player));
                        break;
                    case "hittongue":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.HitGrabbingTongue(player,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1f));
                        break;
                    case "cleargrapple":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.ClearGrapple(player));
                        break;
                    // ---- play-test 3 (Entities): scissors projectile, movable turrets, vent thing (EntitiesDebugPlaytest3.cs)
                    case "scissorsinfo":
                        CtLog.Info("[Dev] scissors: " + Game.Entities.EntitiesDebug.ScissorsInfo());
                        break;
                    case "throwscissors":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.ThrowScissors(player));
                        break;
                    case "projectiles":
                        CtLog.Info("[Dev] projectiles:" + Game.Entities.EntitiesDebug.Projectiles(player.transform.position,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 120f));
                        break;
                    case "turrets":
                        CtLog.Info("[Dev] turrets:" + Game.Entities.EntitiesDebug.Turrets(player.transform.position,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 60f));
                        break;
                    case "tpturret":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.TeleportToTurret(player));
                        break;
                    case "grabturret":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.GrabTurret(player));
                        break;
                    case "dropturret":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.DropTurret(player));
                        break;
                    case "turretoff":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.TurretOff(player));
                        break;
                    case "turn":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.Turn(player,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 90f));
                        break;
                    case "vents":
                        CtLog.Info("[Dev] vents:" + Game.Entities.EntitiesDebug.Vents(player.transform.position,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 120f));
                        break;
                    case "tpvent":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.TeleportToVent(player,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 6f,
                            parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                        break;
                    case "hitvent":
                        // "hitvent [amount] [grab]": grab = only if an arm is holding someone
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.HitVent(player,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1f,
                            parts.Length > 2 && parts[2] == "grab"));
                        break;
                    case "lookvent":
                    case "lookaway":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.LookAtVent(player, parts[0] == "lookaway"));
                        break;
                    // play-test 5: interactable entities audit, moth riding, gantry aim (EntitiesDebugInteract.cs)
                    case "interactscan":
                        CtLog.Info("[Dev] interactscan: " + Game.Entities.EntitiesDebug.InteractScan());
                        break;
                    case "eventscan":
                        CtLog.Info("[Dev] eventscan: " + Game.Entities.EntitiesDebug.EventScan(parts.Length > 1 ? parts[1] : "GantryTurret"));
                        break;
                    case "ents":
                        CtLog.Info("[Dev] ents:" + Game.Entities.EntitiesDebug.Ents(parts.Length > 1 ? parts[1] : "", player.transform.position));
                        break;
                    case "pickupent":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.PickupEntity(player, parts.Length > 1 ? parts[1] : "SlugGrub", parts.Length > 2 && parts[2] == "tp"));
                        break;
                    case "pullbattery":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.PullBattery(player));
                        break;
                    case "grabprop":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.GrabEntityProp(player));
                        break;
                    // Core play-test pass (EntitiesDebugCore.cs)
                    case "proxyinfo":
                        CtLog.Info("[Dev] proxyinfo: " + Game.Entities.EntitiesDebug.ProxyInfo());
                        break;
                    case "walls":
                        CtLog.Info("[Dev] walls:" + Game.Entities.EntitiesDebug.Walls());
                        break;
                    case "hitpart":    // hitpart ENTITY PART [amount]: local player's hit on an entity hitbox (puppets forward it)
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.HitPart(player, parts.Length > 1 ? parts[1] : "Turret", parts.Length > 2 ? parts[2] : "Gun",
                            parts.Length > 3 ? float.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture) : 3f));
                        break;
                    case "lookent":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.LookAtEntity(player, parts.Length > 1 ? parts[1] : "Turret"));
                        break;
                    case "turretstate":
                        CtLog.Info("[Dev] turretstate:" + Game.Entities.EntitiesDebug.TurretState());
                        break;
                    case "encounters": // host: player trigger zones that start entity encounters, run for remote players too ("encounters off|on")
                        if (parts.Length > 1) Game.Entities.EncounterZones.Enabled = parts[1] != "off";
                        CtLog.Info("[Dev] encounters: " + Game.Entities.EntitiesDebug.Encounters());
                        break;
                    case "carriables":
                        CtLog.Info("[Dev] carriables:" + Game.Entities.EntitiesDebug.Carriables(player.transform.position,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 40f));
                        break;
                    case "grabmoth":
                        CtLog.Info("[Dev] " + Game.Entities.EntitiesDebug.GrabMoth(player));
                        break;
                    case "moths":
                        CtLog.Info("[Dev] moths:" + Game.Entities.EntitiesDebug.Moths(player.transform.position));
                        break;
                    case "aims":
                        CtLog.Info("[Dev] aims:" + Game.Entities.EntitiesDebug.Aims(player.transform.position,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 120f));
                        break;
                    // ---- end play-test 3
                    case "tpobj":
                    {
                        // teleport next to the nearest active component whose type name equals the argument
                        // (e.g. UT_Door, UT_TriggerZone, ENV_RoachTrader, ENV_Barterer, ENV_Recycler, OS_Computer_Interface)
                        string want = parts.Length > 1 ? parts[1] : "UT_Door";
                        MonoBehaviour best = null; float bd = float.MaxValue;
                        foreach (var c in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (c == null || c.GetType().Name != want) continue;
                            float d = (c.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = c; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no active " + want); return; }
                        var dest = best.transform.position + best.transform.forward * 2f + Vector3.up * 1f;
                        player.Teleport(dest);
                        StaticIds.TryGet(best.transform, out var sid);
                        CtLog.Info($"[Dev] teleported near {want} '{best.name}' {sid} at {best.transform.position} (level {LevelSpace.LevelOf(best.transform)})");
                        break;
                    }
                    case "doors":
                    {
                        // door states within R m (default 40) + gate counters
                        float r = parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 40f;
                        var sb = new StringBuilder();
                        foreach (var d in UnityEngine.Object.FindObjectsByType<UT_Door>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (d == null || (d.transform.position - player.transform.position).sqrMagnitude > r * r) continue;
                            StaticIds.TryGet(d.transform, out var id);
                            sb.Append($"{d.name}{id}:{(d.IsOpen() ? "open" : "closed")}{(d.locked ? "+locked" : "")}; ");
                        }
                        CtLog.Info($"[Dev] doors within {r} m: {sb} | {Game.Interact.Doors.Describe()}");
                        break;
                    }
                    case "bazaar":
                    {
                        // sale items ("unpurchased") within 40 m and their replication ids
                        var sb = new StringBuilder();
                        int n = 0;
                        foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (io == null || io.itemData == null || !io.itemData.HasTag("unpurchased")) continue;
                            if ((io.transform.position - player.transform.position).sqrMagnitude > 40f * 40f) continue;
                            var ni = io.GetComponent<Game.Interact.NetItem>();
                            sb.Append($"{io.itemData.prefabName}${io.itemData.worth}@{(ni != null && ni.IsRegistered ? ni.Id.ToString() : "unsynced")}; ");
                            n++;
                        }
                        CtLog.Info($"[Dev] bazaar: {n} items for sale nearby: {sb} | {Game.Interact.Bazaar.Describe()}");
                        break;
                    }
                    case "status":
                        CtLog.Info("[SelfTest] " + Status());
                        break;
                    // ---- per-player artifact altar (Game/Interact/ArtifactAltar.cs) ----
                    case "altars":
                        CtLog.Info("[Dev] altars:" + Game.Interact.ArtifactAltar.Describe(player.transform.position));
                        break;
                    case "tpaltar":
                        CtLog.Info("[Dev] " + Game.Interact.ArtifactAltar.TeleportTo(player));
                        break;
                    case "takeartifact":
                        CtLog.Info("[Dev] " + Game.Interact.ArtifactAltar.Take(player, parts.Length > 1 && int.TryParse(parts[1], out int ai) ? ai : 0));
                        break;
                    // ---- per-player guaranteed items (Game/Interact/PerPlayerItems*.cs) ----
                    case "itemscan":
                        CtLog.Info("[Dev] itemscan: " + Game.Interact.PerPlayerItemsScan.Run(parts.Length > 1 ? parts[1] : null));
                        break;
                    case "ppitems":
                        CtLog.Info("[Dev] ppitems: " + Game.Interact.PerPlayerItems.Report(player.transform.position,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 40f));
                        break;
                    case "tpppitem":
                    {
                        // "tpppitem [prefab fragment]": stand next to the nearest active per-player item (original or copy) and look at it
                        Item_Object best = null; float bd = float.MaxValue;
                        foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (io == null || io.itemData == null || io.itemData.inventory != null || !Game.Interact.PerPlayerItems.IsPerPlayer(io.itemData.prefabName)) continue;
                            if (parts.Length > 1 && io.itemData.prefabName.IndexOf(parts[1], StringComparison.OrdinalIgnoreCase) < 0) continue;
                            float d = (io.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = io; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no per-player item in active levels"); return; }
                        // stand ~1.6 m away on the side with a clear line of sight and look down at the item (screenshots)
                        var target = best.transform.position;
                        var stand = target + Vector3.up * 0.8f;
                        for (int k = 0; k < 8; k++)
                        {
                            var d = Quaternion.Euler(0f, k * 45f, 0f) * Vector3.forward;
                            var cand = target + d * 1.6f + Vector3.up * 0.9f;
                            if (!Physics.Linecast(target + Vector3.up * 0.3f, cand, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                                && Physics.Raycast(cand, Vector3.down, 2.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) { stand = cand; break; }
                        }
                        player.Teleport(stand);
                        var look = target - (stand + Vector3.up * 0.6f);
                        float yaw = Quaternion.LookRotation(new Vector3(look.x, 0f, look.z).sqrMagnitude > 0.01f ? new Vector3(look.x, 0f, look.z) : player.transform.forward).eulerAngles.y;
                        float pitch = Mathf.Atan2(-look.y, new Vector2(look.x, look.z).magnitude) * Mathf.Rad2Deg;
                        player.SetPlayerRotation(new Vector3(pitch, yaw, 0f));
                        CtLog.Info($"[Dev] teleported to {best.itemData.prefabName} at {best.transform.position} ({Mathf.Sqrt(bd):F1} m away, level {LevelSpace.LevelOf(best.transform)})");
                        break;
                    }
                    case "tptag":
                    {
                        // "tptag tag": stand on the nearest world item carrying that item tag (e.g. artifact), any distance
                        string tag = parts.Length > 1 ? parts[1] : "artifact";
                        Item_Object best = null; float bd = float.MaxValue;
                        foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (io == null || io.itemData == null || io.itemData.inventory != null || !io.itemData.HasTag(tag)) continue;
                            float d = (io.transform.position - player.transform.position).sqrMagnitude;
                            if (d < bd) { bd = d; best = io; }
                        }
                        if (best == null) { CtLog.Warn("[Dev] no world item tagged " + tag); break; }
                        player.Teleport(best.transform.position + Vector3.up * 0.8f);
                        CtLog.Info($"[Dev] teleported to {best.itemData.prefabName} ({tag}) {best.GetComponent<NetObject>()?.Id} at {best.transform.position}");
                        break;
                    }
                    case "itemorigin":
                        // "itemorigin [fragment] [R]": hierarchy path (with component types) of active world items near the player
                        CtLog.Info("[Dev] itemorigin: " + Game.Interact.PerPlayerItemsScan.Origins(player.transform.position,
                            parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 60f));
                        break;
                    case "chamber":
                    {
                        // "chamber enter|leave|status": the nearest bazaar hatch's UT_ChamberLoader (Interact/Chambers.cs)
                        string what = parts.Length > 1 ? parts[1] : "status";
                        var l = Game.Interact.Chambers.NearestLoader(player.transform.position);
                        if (what == "enter" && l != null) l.EnterChamber();
                        else if (what == "leave" && l != null) l.LeaveChamber();
                        CtLog.Info($"[Dev] chamber {what}: loader {(l != null ? l.name + " at " + l.transform.position + (l.isActiveAndEnabled ? "" : " (inactive)") : "none")} | {Game.Interact.Chambers.Describe()} | pos {player.transform.position}");
                        break;
                    }
                    case "bazaarput":
                    case "bazaarpress":
                    case "counter":
                        CtLog.Info("[Dev] " + Game.Interact.BazaarDev.Run(parts[0], player));
                        break;
                    case "compscan":
                    {
                        // "compscan Type": level / chamber prefabs containing that component (writes ct-logs/compscan.txt)
                        string res = Game.Interact.PerPlayerItemsScan.Components(parts.Length > 1 ? parts[1] : "ENV_RoachTrader");
                        string file = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs", "compscan.txt");
                        System.IO.File.AppendAllText(file, $"== {(parts.Length > 1 ? parts[1] : "ENV_RoachTrader")}{res}\n");
                        CtLog.Info($"[Dev] compscan -> {file} ({res.Split('\n').Length - 1} lines)");
                        break;
                    }
                    case "replacers":
                    {
                        // CL_GameManager.replacementScopes (perks/trinkets/events that swap spawned entities, e.g. food bar → beans)
                        var sb = new StringBuilder();
                        var gm = CL_GameManager.gMan;
                        if (gm?.replacementScopes != null)
                            foreach (var r in gm.replacementScopes)
                                sb.Append($"{(r.replacementPrefab != null ? r.replacementPrefab.name : "null")} tags=[{string.Join(",", r.entityReplaceTags ?? new string[0])}] ignore=[{string.Join(",", r.entityIgnoreTags ?? new string[0])}] chance={r.replaceChance} onEnable={r.replaceOnEnable} disable={r.disableOnReplace}; ");
                        var perks = new System.Collections.Generic.List<string>();
                        if (player?.perks != null) foreach (var p in player.perks) if (p != null) perks.Add(p.name);
                        CtLog.Info($"[Dev] replacers ({gm?.replacementScopes?.Count ?? 0}): {sb} | perks: {string.Join(",", perks)}");
                        break;
                    }
                    case "bag":
                    {
                        var inv = Inventory.instance;
                        var names = new System.Collections.Generic.List<string>();
                        if (inv != null)
                        {
                            foreach (var h in inv.itemHands) if (h?.currentItem != null) names.Add("hand:" + h.currentItem.prefabName);
                            foreach (var it in inv.bagItems) if (it != null) names.Add(it.prefabName);
                        }
                        CtLog.Info($"[Dev] bag ({names.Count}): {string.Join(", ", names)}");
                        break;
                    }
                    case "pickupall":
                    {
                        // "pickupall [all] [R]": pick up every per-player item (or every item) within R m (default 8) into the
                        // bag, like a greedy player (tests that copies are real world items and the reservation)
                        int n = 0;
                        bool any = parts.Length > 1 && parts[1] == "all";
                        float pr = parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 8f;
                        foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                        {
                            if (io == null || io.itemData == null || io.itemData.inventory != null || !io.CanPickup()) continue;
                            if (!any && !Game.Interact.PerPlayerItems.IsPerPlayer(io.itemData.prefabName)) continue;
                            if ((io.transform.position - player.transform.position).sqrMagnitude > pr * pr) continue;
                            var ni = io.GetComponent<NetObject>();
                            CtLog.Info($"[Dev] pickupall: {io.itemData.prefabName} id={(ni != null ? ni.Id.ToString() : "-")}");
                            Inventory.instance.AddItemToHand(io.itemData, player.hands[n % 2]);
                            if (io.itemData.inventory != null) { io.gameObject.SetActive(false); n++; }   // like ENT_Player.Interact
                        }
                        CtLog.Info($"[Dev] pickupall: {n} item(s) | {Game.Interact.Items.Describe()}");
                        break;
                    }
                    case "spawnitem":
                    {
                        // "spawnitem Prefab|fragment": drop a fresh item 1 m in front of the player (replicated by the item
                        // adoption); then "pickup". Default: the first flashlight (Item_Object_Flashlight) in the asset database.
                        string pf = parts.Length > 1 ? parts[1] : "";
                        Item_Object asset = pf.Length > 0 ? CL_AssetManager.GetItemObjectPrefab(pf) : null;
                        var names = new StringBuilder();
                        var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
                        if (asset == null && dbs != null)
                            foreach (var holder in dbs)
                            {
                                var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                                if (!(AccessTools.Field(typeof(WKAssetDatabase), "itemPrefabs")?.GetValue(db) is IEnumerable items)) continue;
                                foreach (var o in items)
                                {
                                    var io0 = (o as GameObject)?.GetComponent<Item_Object>() ?? o as Item_Object;
                                    if (io0 == null) continue;
                                    names.Append(io0.name).Append(' ');
                                    bool match = pf.Length == 0 ? io0 is Item_Object_Flashlight : io0.name.IndexOf(pf, StringComparison.OrdinalIgnoreCase) >= 0;
                                    if (asset == null && match) asset = io0;
                                }
                            }
                        if (asset == null) { CtLog.Warn($"[Dev] no item prefab matching '{pf}'; available: {names}"); return; }
                        pf = asset.name;
                        var fwd = player.transform.forward; fwd.y = 0f; fwd.Normalize();
                        var io = UnityEngine.Object.Instantiate(asset, player.transform.position + fwd + Vector3.up * 0.5f, Quaternion.identity, WorldLoader.GetCurrentLevelParentRoot());
                        CtLog.Info($"[Dev] spawned item {pf} at {io.transform.position}");
                        break;
                    }
                    case "swaphands":
                    {
                        // the vanilla "Hand-Swap" key (Inventory.SwapHands): moves the held item to the other hand
                        AccessTools.Method(typeof(Inventory), "SwapHands")?.Invoke(Inventory.instance, null);
                        var h = Inventory.instance.itemHands;
                        CtLog.Info($"[Dev] swaphands -> L={h[0].currentItem?.prefabName ?? "-"} R={h[1].currentItem?.prefabName ?? "-"} | {Game.Interact.Items.Describe()}");
                        break;
                    }
                    case "held":
                    {
                        // replicated held items of every remote player (prefab, lamp on, intensity), hands + body lamp
                        var sb = new StringBuilder();
                        foreach (var rp in Game.Players.RemotePlayers.All.Values)
                        {
                            sb.Append(rp.Name).Append(": ");
                            for (int i = 0; i < rp.Held.Length; i++)
                                sb.Append(i).Append('=').Append(string.IsNullOrEmpty(rp.Held[i].Prefab) ? "-" : rp.Held[i].Prefab)
                                  .Append(rp.Held[i].LampOn ? $"(lamp {rp.Held[i].Intensity:F2})" : "").Append(' ');
                            sb.Append(rp.Avatar != null && rp.Avatar.Visible ? "[visible] " : "[hidden] ");
                        }
                        CtLog.Info("[Dev] held: " + (sb.Length == 0 ? "no remote players" : sb.ToString()));
                        break;
                    }
                    // ---- sprite hands on remote avatars (Players/RemoteHands, HandSprites*) ----
                    case "handsinfo":   // dump the local hand rig (renderers, materials, layers, animator, cosmetics) -> ct-logs/handsinfo.txt
                        CtLog.Info("[Dev] handsinfo: " + Game.Players.HandSpritesDebug.DumpLocalRig(parts.Length > 1 ? parts[1] : ""));
                        break;
                    case "hands":       // remote sprite hands (style, skins, shown, sprite / item + animator state); "hands dump [suffix]" -> ct-logs/remotehands*.txt
                        CtLog.Info("[Dev] hands: " + (parts.Length > 1 && parts[1] == "dump"
                            ? Game.Players.HandSpritesDebug.DumpRemote(parts.Length > 2 ? parts[2] : "")
                            : Game.Players.HandSpritesDebug.Describe()));
                        break;
                    case "useitem":     // useitem [hand 0/1] [hold s]: use the item in that hand (fire down, up after hold s; default 0, 0.1)
                        CtLog.Info("[Dev] useitem: " + Game.Players.HandSpritesDebug.UseItem(parts.Length > 1 ? int.Parse(parts[1]) : 0,
                            parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0.1f));
                        break;
                    case "grabhold":    // grabhold [0|1|both]: grab the nearest handhold (not a rope) within 3.5 m
                        CtLog.Info("[Dev] grabhold: " + Game.Players.HandSpritesDebug.GrabHold(parts.Length > 1 && parts[1] != "both" ? int.Parse(parts[1]) : -1));
                        break;
                    case "tphold":      // tphold [radius] [up]: stand below/in front of the nearest wall handhold (radius m, default 25; searched from up m above the feet)
                        CtLog.Info("[Dev] tphold: " + Game.Players.HandSpritesDebug.TpHold(
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 25f,
                            parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 1.5f));
                        break;
                    case "tpbehind":    // tpbehind [dist] [side]: dist m behind the nearest remote player (default 2.5), side m to their right, facing their way
                        CtLog.Info("[Dev] tpbehind: " + Game.Players.HandSpritesDebug.TpBehind(
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 2.5f,
                            parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                        break;
                    case "handskinsend": // handskinsend <id|off>: replicate that hand cosmetic id instead of the real one (observer fallback test)
                        Game.Players.HandLook.DebugSkinOverride = parts.Length > 1 && parts[1] != "off" ? parts[1] : null;
                        CtLog.Info("[Dev] handskinsend: " + (Game.Players.HandLook.DebugSkinOverride ?? "off"));
                        break;
                    case "handscan":    // handscan [tolerance]: every item view model, remote size vs the owner's on-screen size -> ct-logs/handscan.txt
                        CtLog.Info("[Dev] handscan: " + Game.Players.HandScan.ScanAll(parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1.3f));
                        break;
                    case "handforce":   // handforce <prefab|off> [hand]: draw that item in the nearest remote player's hand (default hand 1)
                        CtLog.Info("[Dev] handforce: " + Game.Players.HandSpritesDebug.ForceItem(parts.Length > 1 ? parts[1] : "off", parts.Length > 2 ? int.Parse(parts[2]) : 1));
                        break;
                    case "handlegacy":  // handlegacy on|off: size newly built item rigs like 0.3.3 (before/after comparisons)
                        Game.Players.HandScan.LegacySizing = parts.Length > 1 && parts[1] == "on";
                        CtLog.Info("[Dev] handlegacy: " + Game.Players.HandScan.LegacySizing);
                        break;
                    case "triggerkill": // kill the local player from inside a physics trigger callback (like a kill volume)
                        CtLog.Info("[Dev] triggerkill: " + Game.Players.TriggerKiller.Spawn());
                        break;
                    case "leave":       // leave the session (the other side sees the player leave)
                        CtLog.Info("[Dev] leave: leaving the session");
                        SessionControl.Leave();
                        break;
                    case "handdefer":   // handdefer on|off: off = build the killcam corpse hands immediately (0.3.3 bug repro)
                        Game.Players.RemoteHand.DeferStatic = !(parts.Length > 1 && parts[1] == "off");
                        CtLog.Info("[Dev] handdefer: " + Game.Players.RemoteHand.DeferStatic);
                        break;
                    case "handcycle":   // handcycle [interval s] [hand]: every item view model in turn in the nearest remote hand -> ct-logs/handcycle.txt
                        CtLog.Info("[Dev] handcycle: " + Game.Players.HandSpritesDebug.CycleItems(
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 0.25f, parts.Length > 2 ? int.Parse(parts[2]) : 1));
                        break;
                    case "lookhands":   // aim the camera (yaw + pitch) at the nearest remote player's hands; "lookhands head" at the head
                        CtLog.Info("[Dev] lookhands: " + Game.Players.HandSpritesDebug.LookAtRemote(parts.Length > 1 && parts[1] == "head"));
                        break;
                    case "handskins":   // hand cosmetics known here: id(palette count)
                        CtLog.Info("[Dev] handskins: " + Game.Players.HandSpritesDebug.ListSkins());
                        break;
                    case "handskin":    // handskin <id|none> [palette] [hand 0/1]: put a hand cosmetic on the local hands (not saved)
                        CtLog.Info("[Dev] handskin: " + Game.Players.HandSpritesDebug.SetLocalSkin(parts.Length > 1 ? parts[1] : "none",
                            parts.Length > 2 ? int.Parse(parts[2]) : -1, parts.Length > 3 ? int.Parse(parts[3]) : -1));
                        break;
                    // ---- death mass life cycle / hatches (MassProgression, Hatches) ----
                    case "massscan":
                        CtLog.Info("[Dev] massscan: " + MassScan.Run(parts.Length > 1 ? parts[1] : ""));
                        break;
                    case "doorgates": // every gated / missed door-closing player zone in all level prefabs -> ct-logs/doorgates.txt
                        CtLog.Info("[Dev] doorgates: " + MassScan.DoorGates());
                        break;
                    case "tplevel":   // tplevel NameFragment [up]: spawn point of the first loaded level matching
                        CtLog.Info("[Dev] " + MassScan.TeleportToLevel(player, parts.Length > 1 ? parts[1] : "Interlude",
                            parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                        break;
                    case "tpname":    // tpname Name Fragment With Spaces [dist]: next to the nearest active object whose name matches
                    {
                        float dist = 2f;
                        int last = parts.Length;
                        if (parts.Length > 2 && float.TryParse(parts[parts.Length - 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dd)) { dist = dd; last--; }
                        string frag = parts.Length > 1 ? string.Join(" ", parts, 1, last - 1) : "SiloDoor";
                        CtLog.Info("[Dev] " + MassScan.TeleportToNamed(player, frag, dist));
                        break;
                    }
                    case "press":     // press NameFragment: press the nearest CL_Button whose name matches (as the local player)
                        CtLog.Info("[Dev] " + MassScan.Press(player, parts.Length > 1 ? parts[1] : "Prop_Button_02_Switch"));
                        break;
                    case "mass":      // mass flags + session / per-peer world-script state (MassGate)
                        CtLog.Info("[Dev] mass: " + Game.Entities.MassGate.DescribeState() + " | " + Game.Entities.MassLevels.Describe());
                        break;
                    case "tpseal":    // tpseal [dist]: in front of the first active seal button (Silos→Pipeworks large hatch)
                        CtLog.Info("[Dev] " + Game.Interact.Hatches.DevGoSeal(player, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1.2f));
                        break;
                    case "pressseal": // press the first active seal button as the local player
                        CtLog.Info("[Dev] " + Game.Interact.Hatches.DevPressSeal(player));
                        break;
                    case "tphatch":   // tphatch [dy]: into (or dy m above) the nearest animator-hatch close trigger
                        CtLog.Info("[Dev] " + Game.Interact.Hatches.DevGoHatchTrigger(player, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                        break;
                    case "tplift":    // tplift [m]: into the nearest lift cabin, or m metres beside it
                        CtLog.Info("[Dev] " + Game.Interact.Lifts.DevGoLift(player, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                        break;
                    case "presslift": // press the nearest lift's start button as the local player
                        CtLog.Info("[Dev] " + Game.Interact.Lifts.DevPressLift(player));
                        break;
                    case "lifts":     // lift state (segment, lerp, who is outside) + counters
                        CtLog.Info("[Dev] lifts: " + Game.Interact.Lifts.Dump(player.transform.position) + " | " + Game.Interact.Lifts.Describe());
                        break;
                    case "hatches":   // hatches [R]: seal buttons + door-like animator bools within R m (default 60)
                        CtLog.Info("[Dev] hatches: " + Game.Interact.Hatches.Dump(player.transform.position,
                            parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 60f) + " | " + Game.Interact.Hatches.Describe() + " | " + Game.Interact.Doors.Describe());
                        break;
                    // ---- admin moves / run-end saves (Game/Players/AdminMoves.cs, World/ProgressionGuards.cs) ----
                    case "cmd":       // cmd <console line>: run a game console line, e.g. "cmd ct_respawn all" ("-ct-do" splits on ';')
                        if (CommandConsole.instance == null) { CtLog.Warn("[Dev] no console"); break; }
                        CommandConsole.instance.ExecuteCommand(action.Substring(4), false);
                        break;
                    case "saves":     // run-end save state: runHasEnded, allowed, saves written, save folder
                        CtLog.Info($"[Dev] saves: runHasEnded={CL_GameManager.runHasEnded} allowed={Game.World.ProgressionGuards.RunEndSaveAllowed} written={Game.World.ProgressionGuards.RunEndSaves} folder={ShipmatesIO.PersistentDataPath}");
                        break;
                    // ---- group transits: Hadal Diver dive / teleport (Game/World/GroupTransit*.cs, Dev/DiverScan.cs) ----
                    case "diverscan": // diverscan [levelFilter]: branch generators / teleporters / diver wiring -> ct-logs/diverscan.txt
                        CtLog.Info("[Dev] diverscan: " + DiverScan.Run(parts.Length > 1 ? parts[1] : ""));
                        break;
                    case "diver":       // group transit state (diver, local / host stages, branches)
                        CtLog.Info("[Dev] diver: " + Game.World.GroupTransit.Describe());
                        break;
                    case "diversummon": // what the lever's timer does: HadalDiver_Root.SetActive(true) on this machine
                        CtLog.Info("[Dev] " + Game.World.GroupTransit.DevSummon());
                        break;
                    case "diverboard":  // jump into the pull zone (the vanilla trigger fires by physics)
                        CtLog.Info("[Dev] " + Game.World.GroupTransit.DevBoard(player));
                        break;
                    case "diverdomain": // run the EnterDomain chain as the local player's own trigger
                        CtLog.Info("[Dev] " + Game.World.GroupTransit.DevDomain(player));
                        break;
                    case "diverexit":   // climb to the head's teleport trigger ("Trigger - Exit" + head target radius)
                        CtLog.Info("[Dev] " + Game.World.GroupTransit.DevExit(player));
                        break;
                    case "massstop":    // host: death mass inactive and 200 m down (session-wide write), for level-tester runs
                    {
                        var f = DEN_DeathFloor.instance;
                        if (f == null) { CtLog.Warn("[Dev] no death mass"); break; }
                        f.SetActive(false);
                        f.SetHeight(f.transform.position.y - 200f);
                        CtLog.Info($"[Dev] mass stopped at y {f.transform.position.y:F1} active={f.IsActive()}");
                        break;
                    }
                    // ---- breakroom respawn rule + Abyss nearest-player mass chase (logic in Dev/AbyssScan.cs,
                    //      Game/Players/RespawnRule.cs, Game/Entities/MassAbyss.cs) ----
                    case "abyssscan":   // what chases in the Abyss: mass / DEN_Face prefabs, spawners, face controllers -> ct-logs/abyssscan.txt
                        CtLog.Info("[Dev] " + AbyssScan.Run());
                        break;
                    case "abyss":       // runtime: mass, live faces, local region, chase rule
                        CtLog.Info("[Dev] abyss: " + AbyssScan.Runtime());
                        break;
                    case "massrel":     // host: "massrel DY [off]" mass active (or parked), DY metres relative to the local player (rubber band off, speed ~0)
                    {
                        var f = DEN_DeathFloor.instance;
                        if (f == null) { CtLog.Warn("[Dev] no death mass"); break; }
                        float dy = parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : -30f;
                        f.SetHeight(player.transform.position.y + dy);
                        f.SetActive(!(parts.Length > 2 && parts[2] == "off"));   // "off": parked (no kill), players may be below it
                        f.SetSpeedMultiplier(0.02f);
                        f.SetRubberbandActive(false);
                        CtLog.Info($"[Dev] mass at y {f.transform.position.y:F1} (me {player.transform.position.y:F1}) active={f.IsActive()}");
                        break;
                    }
                    case "massbetween": // host: "massbetween F" park the mass (inactive) at lerp(lowest, highest player y, F)
                        CtLog.Info("[Dev] " + AbyssScan.MassBetween(parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 0.7f));
                        break;
                    case "tpfloor":     // "tpfloor NameFragment": the floor under that loaded level's spawn point
                        CtLog.Info("[Dev] tpfloor: " + AbyssScan.TpFloor(player, parts.Length > 1 ? parts[1] : "Intro"));
                        break;
                    case "faces":       // distance of every living player to every active DEN_Face
                        CtLog.Info("[Dev] faces: " + AbyssScan.FaceDistances());
                        break;
                    case "tpspot":      // "tpspot NameFragment": the breakroom respawn spot of that loaded level
                        CtLog.Info("[Dev] " + Game.Players.RespawnRule.DevTeleport(player, parts.Length > 1 ? parts[1] : "Shaft_Intro"));
                        break;
                    case "respawnstate":
                        CtLog.Info("[Dev] respawn: " + Game.Players.RespawnRule.Describe());
                        break;
                    // ---- scripted world effects + interactables audit (Game/Interact/WorldFx*.cs, Dev/LevelProbe.cs, Dev/InteractAudit.cs) ----
                    case "findtext":  // findtext FRAG: level objects / strings / UnityEvent args containing FRAG -> ct-logs/findtext.txt
                        CtLog.Info("[Dev] findtext: " + LevelProbe.FindText(action.Length > 9 ? action.Substring(9) : ""));
                        break;
                    case "leveldump": // leveldump LEVEL [PATH]: hierarchy + components + event wiring -> ct-logs/leveldump-LEVEL.txt
                        CtLog.Info("[Dev] leveldump: " + LevelProbe.Dump(parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? parts[2] : ""));
                        break;
                    case "assetdump": // assetdump FRAG: fields of ScriptableObjects (regions, subregions...) -> ct-logs/assetdump.txt
                        CtLog.Info("[Dev] assetdump: " + LevelProbe.AssetDump(parts.Length > 1 ? parts[1] : ""));
                        break;
                    case "interactaudit": // every interactive type + where it occurs -> ct-logs/interactaudit.tsv
                        CtLog.Info("[Dev] interactaudit: " + InteractAudit.Run());
                        break;
                    case "eventtargets": // eventtargets TypeA,TypeB: aggregated UnityEvent targets of those components in all levels
                        CtLog.Info("[Dev] eventtargets: " + InteractAudit.EventTargets(parts.Length > 1 ? parts[1] : "UT_ItemInteractor"));
                        break;
                    case "insertuse": // insertuse [pathFrag]: use the held item on the nearest UT_ItemInteractor / UT_InsertableItem
                        CtLog.Info("[Dev] insertuse: " + InteractAuditDev.InsertUse(player, action.Length > 10 ? action.Substring(10) : ""));
                        break;
                    case "recharge":  // recharge the held item at the nearest UT_ItemRecharger
                        CtLog.Info("[Dev] recharge: " + InteractAuditDev.RechargeHeld(player));
                        break;
                    case "objpos":    // objpos NameFrag: level-local positions (moving geometry comparisons between peers)
                        CtLog.Info("[Dev] objpos: " + InteractAuditDev.ObjPos(action.Length > 7 ? action.Substring(7) : ""));
                        break;
                    case "objstate":  // objstate PathFrag: active / insert / door / lever state of matching objects
                        CtLog.Info("[Dev] objstate: " + InteractAuditDev.ObjState(action.Length > 9 ? action.Substring(9) : ""));
                        break;
                    case "objenable": // objenable PathFrag: activate the first inactive object matching (seed-gated props)
                        CtLog.Info("[Dev] objenable: " + InteractAuditDev.ObjEnable(action.Length > 10 ? action.Substring(10) : ""));
                        break;
                    case "syncstats": // counters of the audit fixes (world FX replay, item inserts, mover phase)
                        CtLog.Info($"[Dev] syncstats: {Game.Interact.WorldFxSpawns.Describe()} | {Game.Interact.ItemInserts.Describe()} | {Game.Interact.MoverPhase.Describe()}");
                        break;
                    case "moverkick": // moverkick NameFrag: desync this machine's looping path movers (phase sync check)
                        CtLog.Info("[Dev] moverkick:" + InteractAuditDev.MoverKick(parts.Length > 1 ? parts[1] : "Crusher"));
                        break;
                    case "firezone":  // firezone Zone Name [peer]: that player's body (local or proxy) enters the nearest matching UT_TriggerZone
                        CtLog.Info("[Dev] firezone: " + WorldFxDev.FireZone(player, parts));
                        break;
                    case "fxstate":   // fxstate [cloneName]: world FX replay counters, live session events, active vignettes
                        CtLog.Info("[Dev] fxstate: " + WorldFxDev.FxState(parts.Length > 1 ? parts[1] : ""));
                        break;
                    case "prefabdump": // prefabdump Name: hierarchy + wiring of a root prefab -> ct-logs/prefabdump-Name.txt
                        CtLog.Info("[Dev] prefabdump: " + WorldFxDev.PrefabDump(parts.Length > 1 ? parts[1] : ""));
                        break;
                    // ---- Core: breakables + zone relay (Dev/CoreDev.cs) ----
                    case "hitbreak":      // hitbreak NameFrag [amount]: the local player hits the nearest active UT_Damage whose name matches (like a hammer swing)
                        CtLog.Info("[Dev] hitbreak: " + CoreDev.HitBreak(player, parts.Length > 1 ? parts[1] : "ElectricalBox", parts.Length > 2 && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ha) ? ha : 1f));
                        break;
                    case "zonerelayscan": // zonerelayscan [levelFilter]: player zones relayed / blocked / gated in all level prefabs -> ct-logs/zonerelay.txt
                        CtLog.Info("[Dev] zonerelayscan: " + Game.Interact.ZoneRelay.Scan(parts.Length > 1 ? parts[1] : ""));
                        break;
                    case "boxstate":      // boxstate [NameFrag]: live UT_Damage health / dead, toggle, closed bollards of the controller it drives
                        CtLog.Info("[Dev] boxstate: " + CoreDev.BoxState(parts.Length > 1 ? parts[1] : "ElectricalBox"));
                        break;
                    case "hitglass":      // hitglass [amount]: the local player hits the nearest FX_Glass pane at its centre
                        CtLog.Info("[Dev] hitglass: " + CoreDev.HitGlass(player, parts.Length > 1 && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ga) ? ga : 5f));
                        break;
                    case "glassstate":    // shattered regions of the glass panes within 40 m
                        CtLog.Info("[Dev] glassstate: " + CoreDev.GlassStates(player));
                        break;
                    case "zwalls":        // deathwalls: started, point index, level-local position
                        CtLog.Info("[Dev] walls: " + CoreDev.Walls());
                        break;
                    // ---- end Core
                    // ---- end scripted world effects + interactables audit
                    // ---- Endless Abyss: door closers, start, skyboxes (Dev/AbyssDev.cs, Dev/DoorCloserScan.cs) ----
                    case "tpzone":      // tpzone NameFragment [fwd]: onto the floor of the nearest active trigger zone with that name
                    {
                        float fz = 0f;
                        int last = parts.Length;
                        if (parts.Length > 2 && float.TryParse(parts[parts.Length - 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fzz)) { fz = fzz; last--; }
                        CtLog.Info("[Dev] " + AbyssDev.TeleportIntoZone(player, parts.Length > 1 ? string.Join(" ", parts, 1, last - 1) : "Trigger", fz));
                        break;
                    }
                    case "zones":       // zones [R]: active player trigger zones nearby (bounds, run-once, gated)
                        CtLog.Info("[Dev] zones:" + AbyssDev.Zones(player.transform.position, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 60f));
                        break;
                    case "doorclosers": // every door / hatch / level closer behind the players in all level prefabs -> ct-logs/doorclosers.txt
                        CtLog.Info("[Dev] doorclosers: " + DoorCloserScan.Run());
                        break;
                    case "tpentry":     // tpentry LevelFragment [m]: to that level's entrance, m metres toward its exit
                        CtLog.Info("[Dev] " + AbyssDev.TeleportToEntrance(player, parts.Length > 1 ? parts[1] : "Breakroom", parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 2f));
                        break;
                    case "lookname":    // lookname Fragment: turn toward the nearest object with that name (remembered for lookback)
                        CtLog.Info("[Dev] " + AbyssDev.LookAtNamed(player, parts.Length > 1 ? string.Join(" ", parts, 1, parts.Length - 1) : "Skybox"));
                        break;
                    case "comps":       // comps TypeName: live components of that type (position, root, level)
                        CtLog.Info("[Dev] comps: " + AbyssDev.Components(parts.Length > 1 ? parts[1] : "DEN_PathSteerer"));
                        break;
                    case "lookback":    // turn toward the spot of the last lookname
                        CtLog.Info("[Dev] " + AbyssDev.LookBack(player));
                        break;
                    case "fissures":    // warp fissures: state, open amount, cheat flag
                        CtLog.Info("[Dev] fissures: " + AbyssDev.Fissures());
                        break;
                    case "skyboxes":    // WorldLoader skyboxes (the Endless Abyss nest)
                        CtLog.Info("[Dev] skyboxes: " + AbyssDev.Skyboxes());
                        break;
                    // ---- pings + death notices (UI/Pings.cs, UI/DeathNotices.cs) ----
                    case "ping":        // ping where the camera looks (same path as the ping key, minus the input gates)
                        CtLog.Info("[Dev] ping: " + UI.Pings.PingFromCamera());
                        break;
                    case "pingat":      // pingat X Y Z: ping at a world position (this machine's world space)
                        CtLog.Info("[Dev] pingat: " + UI.Pings.RequestAt(new Vector3(
                            float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
                            float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture),
                            float.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture))));
                        break;
                    case "pingrel":     // pingrel FWD UP [RIGHT]: ping relative to the local player (metres along its yaw)
                    {
                        var f = player.transform.forward; f.y = 0f; f.Normalize();
                        var rgt = Vector3.Cross(Vector3.up, f);
                        float pf = float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                        float pu = parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0f;
                        float pr = parts.Length > 3 ? float.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture) : 0f;
                        CtLog.Info("[Dev] pingrel: " + UI.Pings.RequestAt(player.transform.position + f * pf + Vector3.up * pu + rgt * pr));
                        break;
                    }
                    case "pings":       // active pings with their screen placement (on-screen / edge arrow) and distance
                        CtLog.Info("[Dev] pings: " + UI.Pings.Describe());
                        break;
                    case "pitch":       // pitch D: look D degrees down (negative = up), keeping the yaw
                        player.SetPlayerRotation(new Vector3(float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), player.transform.eulerAngles.y, 0f));
                        break;
                    case "adminrespawn": // host: admin-respawn peer N (default 1) next to the default anchor (same as ct_respawn)
                        CtLog.Info("[Dev] adminrespawn: " + Game.Players.AdminMoves.HostMove(Game.Players.AdminMoves.KRespawn,
                            new[] { parts.Length > 1 ? byte.Parse(parts[1]) : (byte)1 }, Game.Players.AdminMoves.DefaultAnchor()));
                        break;
                    case "pinggate":    // would the ping key be accepted right now?
                        CtLog.Info("[Dev] pinggate: " + (UI.Pings.InputAllowed(out var why) ? "allowed" : "blocked: " + why) + " key=" + UI.UiConfig.PingKeyValue);
                        break;
                    case "mousebinds":  // Rewired mouse map of player 0: which element is bound to which action (is MMB free?)
                    case "keybinds":    // same for the keyboard map
                    {
                        var sb = new StringBuilder();
                        var rp = Rewired.ReInput.isReady ? Rewired.ReInput.players.GetPlayer(0) : null;
                        if (rp == null) { CtLog.Warn("[Dev] binds: Rewired not ready"); break; }
                        var ct = parts[0] == "keybinds" ? Rewired.ControllerType.Keyboard : Rewired.ControllerType.Mouse;
                        foreach (var map in rp.controllers.maps.GetAllMaps(ct))
                        {
                            if (map == null) continue;
                            sb.Append(" [map cat ").Append(map.categoryId).Append(" layout ").Append(map.layoutId).Append(map.enabled ? "" : " off").Append(']');
                            foreach (var aem in map.AllMaps)
                                sb.Append(' ').Append(aem.elementIdentifierName).Append('=').Append(Rewired.ReInput.mapping.GetAction(aem.actionId)?.name ?? ("#" + aem.actionId)).Append(';');
                        }
                        CtLog.Info("[Dev] " + parts[0] + ":" + sb);
                        break;
                    }
                    case "killas":      // killas TYPE: kill the local player with that death type (death notice wording)
                        player.Kill(parts.Length > 1 ? parts[1] : "", null);
                        break;
                    default:
                        // player grabbing (Dev/PlayerGrabDev.cs)
                        string grab = player != null ? PlayerGrabDev.Run(parts, player) : null;
                        if (grab != null) { CtLog.Info("[Dev] " + parts[0] + ": " + grab); break; }
                        // item pickups / thrown objects (Dev/ItemsDev.cs)
                        string itemDev = player != null ? ItemsDev.Run(parts, player) : null;
                        if (itemDev != null) { CtLog.Info("[Dev] " + parts[0] + ": " + itemDev); break; }
                        string flow = WorldFlowDev.Run(parts, player); // lift gate / restart avatars (Dev/WorldFlowDev.cs)
                        if (flow != null) { CtLog.Info("[Dev] " + parts[0] + ": " + flow); break; }
                        string creature = player != null ? CreatureDev.Run(parts, player) : null;   // Dev/CreatureDev.cs
                        if (creature != null) { CtLog.Info("[Dev] " + parts[0] + ": " + creature); break; }
                        string eco = EconomyDev.Run(parts, player); if (eco != null) { CtLog.Info("[Dev] " + parts[0] + ": " + eco); break; } // Dev/EconomyDev.cs
                        string hitKeys = ImpactDev.Run(parts, player) ?? UI.KeyBindsDev.Run(parts); if (hitKeys != null) { CtLog.Info("[Dev] " + parts[0] + ": " + hitKeys); break; } // Dev/ImpactDev.cs, UI/KeyBindsDev.cs
                        string split = SplitDev.Run(parts, player); if (split != null) { CtLog.Info("[Dev] " + parts[0] + ": " + split); break; } // Dev/SplitDev.cs
                        string massDev = MassDev.Run(parts, player); if (massDev != null) { CtLog.Info("[Dev] " + parts[0] + ": " + massDev); break; } // Dev/MassDev.cs
                        string doorSw = DoorSwitchDev.Run(parts, player); if (doorSw != null) { CtLog.Info("[Dev] " + parts[0] + ": " + doorSw); break; } // Dev/DoorSwitchDev.cs
                        string rejoin = RejoinDev.Run(parts, player); if (rejoin != null) { CtLog.Info("[Dev] " + parts[0] + ": " + rejoin); break; } // Dev/RejoinDev.cs
                        string ride = RideDev.Run(parts, player); if (ride != null) { CtLog.Info("[Dev] " + parts[0] + ": " + ride); break; } // Dev/RideDev.cs
                        if (!UI.Voice.VoiceDev.Run(parts)) CtLog.Warn("[Dev] unknown action " + action); // voice actions: UI/Voice/VoiceDev.cs
                        break;
                }
            }
            catch (Exception e) { CtLog.Error("[Dev] action failed: " + action, e); }
        }

        private void TryAutoplay()
        {
            if (Net.Active && !Net.IsHost) { _autoplayDone = true; return; } // clients follow the host
            if (Net.Active && Net.PlayerCount < _waitPeers) return;
            if (!Net.Active && _waitPeers > 1) return; // waiting for -ct-host to come up
            // "-ct-autoplay levels:LevelA,LevelB": the vanilla level tester (console "loadlevels") with that playlist,
            // e.g. a campaign interlude that is otherwise hours of climbing away (per-player items testing)
            bool levels = _autoplay.StartsWith("levels:", StringComparison.OrdinalIgnoreCase);
            var gm = FindGamemode(levels ? "GM_Level_Tester" : _autoplay);
            if (gm == null) return; // databases not ready yet
            if (levels && AccessTools.Field(typeof(CL_GameManager), "gamemodeArgs")?.GetValue(null) is System.Collections.Generic.List<string> gmArgs)
            {
                gmArgs.Clear();
                gmArgs.AddRange(_autoplay.Substring(7).Split(',').Select(s => s.Trim()).Where(s => s.Length > 0));
                CtLog.Info("[Dev] autoplay: level tester playlist " + string.Join(",", gmArgs));
            }
            _autoplayDone = true;
            CtLog.Info($"[Dev] autoplay: starting gamemode '{gm.gamemodeName}' ({gm.name}) scene {gm.gamemodeScene}");
            CL_GameManager.gamemode = gm;
            SceneManager.LoadScene(gm.gamemodeScene);
        }

        private static bool _listed;

        private static M_Gamemode FindGamemode(string name)
        {
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            if (dbs == null) return null;
            M_Gamemode first = null, campaign = null;
            var names = new StringBuilder();
            foreach (var holder in dbs)
            {
                var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder);
                var list = db == null ? null : AccessTools.Field(db.GetType(), "gamemodeAssets")?.GetValue(db) as IEnumerable;
                if (list == null) continue;
                foreach (M_Gamemode gm in list)
                {
                    if (gm == null) continue;
                    names.Append(gm.gamemodeName).Append('/').Append(gm.name).Append("; ");
                    if (!string.IsNullOrEmpty(name) && (gm.gamemodeName == name || gm.name == name)) return gm;
                    if (first == null) first = gm;
                    if (gm.name == "GM_Campaign") campaign = gm;
                }
            }
            if (!_listed && names.Length > 0) { _listed = true; CtLog.Info("[Dev] gamemodes: " + names); }
            if (string.IsNullOrEmpty(name)) return campaign ?? first;
            return null;
        }

        /// <summary>One-line state summary, also usable from the console/overlay.</summary>
        public static string Status()
        {
            var sb = new StringBuilder();
            sb.Append($"scene={SceneManager.GetActiveScene().name} t={Net.Time:F1} ");
            sb.Append($"session={SessionControl.State} host={Net.IsHost} me={Net.LocalPeer} ");
            sb.Append("peers=[").Append(string.Join(",", Net.Peers.Select(p => $"{p.Id}:{p.Name}:{p.RttMs:F0}ms{(p.InGame ? ":in" : "")}"))).Append("] ");
            sb.Append("players=[").Append(string.Join(",", PlayerRegistry.All.Select(p => $"{p.Peer}:{(p.Alive ? "A" : "D")}@{p.Position.y:F1}/L{p.Level}"))).Append("] ");
            sb.Append($"levels={LevelSpace.Levels.Count} objs={Replicator.Objects.Count}");
            foreach (var d in DebugDescribers.Value)
            {
                try { sb.Append(" | ").Append(d.Name).Append(": ").Append(d.Invoke()); }
                catch (Exception e) { sb.Append(" | ").Append(d.Name).Append(": ERR ").Append(e.GetType().Name); }
            }
            return sb.ToString();
        }

        /// <summary>Every static <c>Describe()</c> returning string on a type whose name ends with "Debug" (module debug surfaces).</summary>
        private static readonly Lazy<(string Name, Func<string> Invoke)[]> DebugDescribers = new Lazy<(string, Func<string>)[]>(() =>
            typeof(DevModule).Assembly.GetTypes()
                .Where(t => t.Name.EndsWith("Debug") && t.Namespace != null && t.Namespace.StartsWith("ClimbTogether"))
                .Select(t => (t, m: t.GetMethod("Describe", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)))
                .Where(x => x.m != null && x.m.ReturnType == typeof(string))
                .Select(x => (x.t.Name, (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), x.m)))
                .ToArray());
    }
}

