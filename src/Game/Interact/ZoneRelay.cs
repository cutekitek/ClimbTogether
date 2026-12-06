using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Game.Entities;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    public static class ZoneRelay
    {
        public const float MaxZoneDistance = 30f;

        private static readonly AccessTools.FieldRef<UT_TriggerZone, bool> HasRun = AccessTools.FieldRefAccess<UT_TriggerZone, bool>("hasRun");
        private static readonly AccessTools.FieldRef<UT_TriggerZone, bool> HasRunExit = AccessTools.FieldRefAccess<UT_TriggerZone, bool>("hasRunExit");

        private static readonly Dictionary<int, (bool enter, bool exit)> _cls = new Dictionary<int, (bool, bool)>();

        public static int Sent, Run, AlreadyRun, Rejected;

        public static bool Disabled;

        public static void Init()
        {
            Net.On<ZoneRelayMsg>(OnMsg);
            foreach (var a in Environment.GetCommandLineArgs())
                if (string.Equals(a, "-ct-no-zonerelay", StringComparison.OrdinalIgnoreCase)) Disabled = true;
        }

        public static void Reset() => _cls.Clear();


        private static readonly HashSet<string> HostRun = new HashSet<string>
        {
            "UT_Door", "UT_SimpleAnimatorController", "UT_PathMover", "UT_Platform",
            "ENV_Electrifier", "ENV_Electrifier_System", "CL_Lamp", "ENV_Radio",
            "ENV_DenizenSecurityLockout", "ENV_BearTrap", "ENV_WarpFissure", "UT_Damage",
            "CL_Button", "CL_ToggleButton", "CL_HoldButton", "CL_HoldLever", "UT_InsertableItem", "UT_ItemInteractor",
            "DEN_DeathwallManager", "DEN_Deathwall", "UT_FaceController", "ENV_DenizenWaveZone", "ENV_TickEggSack",
            "UT_GantryTurret_Controller",
            "UT_SpawnEntityByID", "UT_ObjectSpawner", "UT_SPT_Spawner", "UT_TriggerSpawner", "UT_RadiusSpawner",
            "UT_SpawnEntity", "UT_SpawnTableSpawner", "UT_MeshFaceSpawner",
        };

        private static readonly HashSet<string> LocalOnly = new HashSet<string>
        {
            "ENT_Player", "CL_GameManager", "CL_CameraControl", "Inventory",
            "UT_Teleport", "UT_SeamlessTeleporter", "UT_Portal", "UT_PlayerForceMover", "UT_PlayerTakeOver", "UT_CameraTakeover",
            "UT_PlayerController", "UT_FollowPlayer", "UT_GetPlayer", "UT_AddItemsToPlayer", "UT_PerkGiver", "UT_PerkHolder",
            "UT_BuffPlayer", "UT_DamagePlayer", "UT_InstantDeath", "UT_ItemDumper", "UT_BadgeGiver", "UT_CosmeticSetter",
            "UT_CheckpointController", "UT_TravelDistanceCheckpoint", "UT_RaceController", "UT_GameStateController",
            "UT_BranchGenerator", "UT_ChamberLoader", "UT_WorldLoaderController", "UT_SessionEventController",
            "UT_ItemDetector", "UT_InventoryChecker", "UT_HandholdGenerator",
        };

        internal static (bool enter, bool exit) Classify(UT_TriggerZone tz)
        {
            if (tz == null) return (false, false);
            int key = tz.GetInstanceID();
            if (_cls.TryGetValue(key, out var c)) return c;
            c = (false, false);
            try
            {
                if (TargetsPlayers(tz.entityTags) && StaticIds.TryGet(tz.transform, out var id) && id.IsStatic)
                {
                    bool mass = MassScopes.ReachesMass(tz, tz.onEnter, tz.onExit);
                    if (!mass || OpensDoor(tz.onEnter) || OpensDoor(tz.onExit)) c = (Relayable(tz.onEnter, out _), Relayable(tz.onExit, out _));
                }
                else if (!StaticIds.TryGet(tz.transform, out _)) return c;
            }
            catch (Exception e) { CtLog.Debug("[ZoneRelay] classify: " + e.Message); }
            _cls[key] = c;
            return c;
        }

        private static bool TargetsPlayers(string[] tags)
        {
            if (tags == null) return false;
            foreach (var t in tags) if (t == "Player") return true;
            return false;
        }

        internal static bool Relayable(UnityEventBase ev, out string why)
        {
            why = null;
            if (ev == null || ev.GetPersistentEventCount() == 0) return false;
            string host = null, local = null;
            Walk(ev, 0, new HashSet<UnityEventBase>(), ref host, ref local);
            if (local != null) { why = "local: " + local; return false; }
            why = host;
            return host != null;
        }

        private static void Walk(UnityEventBase ev, int depth, HashSet<UnityEventBase> seen, ref string host, ref string local)
        {
            if (ev == null || depth > 6 || !seen.Add(ev)) return;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var target = ev.GetPersistentTarget(i);
                if (target == null) continue;
                string m = ev.GetPersistentMethodName(i) ?? "";
                string tn = target.GetType().Name;
                if (LocalOnly.Contains(tn)) { if (local == null) local = $"{tn}@{target.name}.{m}"; continue; }
                if (host == null && IsHostRun(target, tn, m)) host = $"{tn}@{target.name}.{m}";
                if (target is UT_ActivatableController ac) WalkGroups(ac, depth, seen, ref host, ref local);
                foreach (var sub in CloserRules.Relayed(ev, i, target, m, CloserRules.Rules.Current))
                    Walk(sub, depth + 1, seen, ref host, ref local);
            }
        }

        internal static bool OpensDoor(UnityEventBase ev) => OpensDoor(ev, 0, new HashSet<UnityEventBase>());

        private static bool OpensDoor(UnityEventBase ev, int depth, HashSet<UnityEventBase> seen)
        {
            if (ev == null || depth > 6 || !seen.Add(ev)) return false;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var target = ev.GetPersistentTarget(i);
                if (target == null) continue;
                string m = ev.GetPersistentMethodName(i) ?? "";
                if (target is UT_Door && m == "Open") return true;
                foreach (var sub in CloserRules.Relayed(ev, i, target, m, CloserRules.Rules.Current))
                    if (OpensDoor(sub, depth + 1, seen)) return true;
            }
            return false;
        }

        private static void WalkGroups(UT_ActivatableController ac, int depth, HashSet<UnityEventBase> seen, ref string host, ref string local)
        {
            if (ac.activatableGroups == null || depth > 6) return;
            foreach (var g in ac.activatableGroups)
            {
                if (g?.activatables == null) continue;
                foreach (var go in g.activatables)
                {
                    if (go == null) continue;
                    if (host == null && go.GetComponent<UT_Door>() != null) host = $"UT_Door@{go.name} (controller group)";
                    var tg = go.GetComponent<UT_Toggle>();
                    if (tg != null) { Walk(tg.activateEvent, depth + 1, seen, ref host, ref local); Walk(tg.deactivateEvent, depth + 1, seen, ref host, ref local); }
                    var sub = go.GetComponent<UT_ActivatableController>();
                    if (sub != null && sub != ac) WalkGroups(sub, depth + 1, seen, ref host, ref local);
                }
            }
        }

        private static bool IsHostRun(UnityEngine.Object target, string tn, string m)
        {
            if (HostRun.Contains(tn)) return true;
            if (target is AIGameEntity) return true;
            if (target is GameObject go && m == "SetActive")
                return go.GetComponentInChildren<GameEntity>(true) != null || go.GetComponentInChildren<DEN_Deathwall>(true) != null
                    || go.GetComponentInChildren<UT_SpawnEntityByID>(true) != null || go.GetComponentInChildren<UT_ObjectSpawner>(true) != null;
            return false;
        }


        internal static void BeforeVanilla(UT_TriggerZone tz, Collider other, bool enter)
        {
            if (!Net.IsClient || Disabled || Net.Suppressed || tz == null || other == null) return;
            if (tz.runOnce && (enter ? HasRun(tz) : HasRunExit(tz))) return;
            var tagger = other.GetComponent<ObjectTagger>();
            if (tagger == null || tz.entityTags == null || !tagger.HasTagInList(tz.entityTags)) return;
            if (tz.ignoreTags != null && tz.ignoreTags.Length > 0 && tagger.HasTagInList(tz.ignoreTags)) return;
            var lp = other.GetComponentInParent<ENT_Player>();
            if (lp == null || lp.dead) return;
            var local = PlayerRegistry.Local;
            if (local != null && !local.Alive) return;
            var c = Classify(tz);
            if (!(enter ? c.enter : c.exit) || !StaticIds.TryGet(tz.transform, out var id)) return;
            Net.Send(new ZoneRelayMsg { Id = id, Exit = !enter }, Target.Host, Delivery.Reliable);
            Sent++;
            CtLog.Info($"[ZoneRelay] local player {(enter ? "entered" : "left")} zone '{tz.name}' ({id}): reported to the host");
        }


        private static void OnMsg(ZoneRelayMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || Disabled) return;
            var tz = InteractScope.Resolve<UT_TriggerZone>(m.Id);
            var sender = PlayerRegistry.Get(ctx.Sender);
            if (tz == null || sender == null || !sender.Alive) { Rejected++; return; }
            var c = Classify(tz);
            if (!(m.Exit ? c.exit : c.enter)) { Rejected++; return; }
            var col = tz.GetComponent<Collider>();
            float d = col != null ? Mathf.Sqrt(col.bounds.SqrDistance(sender.Position)) : Vector3.Distance(tz.transform.position, sender.Position);
            if (d > MaxZoneDistance)
            {
                Rejected++;
                CtLog.Debug($"[ZoneRelay] rejected zone '{tz.name}' from #{ctx.Sender}: {d:0} m away");
                return;
            }
            if (tz.runOnce && (m.Exit ? HasRunExit(tz) : HasRun(tz)))
            {
                AlreadyRun++;
                CtLog.Debug($"[ZoneRelay] zone '{tz.name}' from #{ctx.Sender}: already run here");
                return;
            }
            if (!tz.runOnce && col != null && OtherLivingInside(col.bounds, ctx.Sender, out var who))
            {
                AlreadyRun++;
                CtLog.Debug($"[ZoneRelay] zone '{tz.name}' {(m.Exit ? "exit" : "enter")} from #{ctx.Sender}: #{who} is inside");
                return;
            }
            var body = sender.TargetObject != null ? sender.TargetObject.transform : tz.transform;
            bool pushed = TriggerActor.Push(ctx.Sender, tz.transform);
            try
            {
                if (m.Exit) { HasRunExit(tz) = true; tz.onExit?.Invoke(body); }
                else { HasRun(tz) = true; tz.onEnter?.Invoke(body); }
                Run++;
                CtLog.Info($"[ZoneRelay] ran zone '{tz.name}' ({m.Id}) {(m.Exit ? "exit" : "enter")} for #{ctx.Sender}");
            }
            catch (Exception e) { CtLog.Warn($"[ZoneRelay] zone '{tz.name}' chain: {e.Message}"); }
            finally { if (pushed) TriggerActor.Pop(); }
        }

        private static bool OtherLivingInside(Bounds b, byte except, out byte who)
        {
            who = NetConst.InvalidPeer;
            b.Expand(0.5f);
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == null || p.Peer == except || !p.Alive || p.TargetObject == null || !b.Contains(p.Position)) continue;
                who = p.Peer;
                return true;
            }
            return false;
        }

        public static string Describe() => $"zonerelay sent={Sent} run={Run} alreadyRun={AlreadyRun} rejected={Rejected}{(Disabled ? " DISABLED" : "")}";


        internal static string Scan(string levelFilter)
        {
            var sb = new StringBuilder();
            int relayed = 0, blocked = 0, gated = 0, mass = 0, total = 0;
            var rows = new StringBuilder();
            foreach (var lvl in ClimbTogether.Dev.LevelProbe.LevelPrefabs())
            {
                if (!string.IsNullOrEmpty(levelFilter) && lvl.name.IndexOf(levelFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                foreach (var tz in lvl.GetComponentsInChildren<UT_TriggerZone>(true))
                {
                    if (tz == null || !TargetsPlayers(tz.entityTags)) continue;
                    total++;
                    if (Doors.ClosesDoorPublic(tz.onEnter) || Doors.ClosesDoorPublic(tz.onExit)) { gated++; rows.Append($"GATED   {lvl.name} :: {tz.name}\n"); continue; }
                    bool doorOpen = OpensDoor(tz.onEnter) || OpensDoor(tz.onExit);
                    if (!doorOpen && MassScopes.ReachesMass(tz, tz.onEnter, tz.onExit)) { mass++; rows.Append($"MASS    {lvl.name} :: {tz.name}\n"); continue; }
                    bool e = Relayable(tz.onEnter, out var we), x = Relayable(tz.onExit, out var wx);
                    if ((e || x) && doorOpen && MassScopes.ReachesMass(tz, tz.onEnter, tz.onExit)) { relayed++; rows.Append($"RELAY   {lvl.name} :: {tz.name}  [mass + door open: {we ?? wx}]\n"); continue; }
                    if (e || x) { relayed++; rows.Append($"RELAY   {lvl.name} :: {tz.name}  [{(e ? "enter: " + we : "")}{(x ? " exit: " + wx : "")}]\n"); }
                    else if ((we ?? wx) != null && (we ?? wx).StartsWith("local")) { blocked++; rows.Append($"BLOCKED {lvl.name} :: {tz.name}  [{we ?? wx}]\n"); }
                }
            }
            sb.Append($"zonerelay scan '{levelFilter}': {total} player zones, {relayed} relayed, {blocked} blocked (local-only target), {gated} door-gated, {mass} mass\n");
            sb.Append(rows);
            string file = ClimbTogether.Dev.LevelProbe.OutFile("zonerelay.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{total} zones, {relayed} relayed, {blocked} blocked, {gated} gated, {mass} mass -> {file}";
        }
    }

    [NetMessage(MsgIds.InteractBase + 6, RateLimit = 20)]
    public struct ZoneRelayMsg : INetMessage
    {
        public NetId Id; public bool Exit;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Exit); }
        public void Read(BitReader r) { Id = NetId.Read(r); Exit = r.ReadBool(); }
    }
}
