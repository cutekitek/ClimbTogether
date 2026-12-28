using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class MassLevels
    {
        private static readonly Dictionary<(byte peer, ushort level), float> _over = new Dictionary<(byte, ushort), float>();
        private static readonly Dictionary<(byte peer, ushort level), float> _kept = new Dictionary<(byte, ushort), float>();
        public static int Local, Session, Forwarded;

        internal static void Init() => Net.On<MassLevelMultMsg>(OnMsg);

        internal static void Clear() { _over.Clear(); _kept.Clear(); Local = Session = Forwarded = 0; }

        internal static void ForgetPeer(byte peer) { RemoveWhere(_over, k => k.peer == peer); DropKept(peer); }

        internal static void DropKept(byte peer) => RemoveWhere(_kept, k => k.peer == peer);

        internal static void KeepPeer(byte peer)
        {
            foreach (var kv in _over) if (kv.Key.peer == peer) _kept[kv.Key] = kv.Value;
            RemoveWhere(_over, k => k.peer == peer);
        }

        internal static void RestoreKept(byte peer)
        {
            foreach (var kv in _kept) if (kv.Key.peer == peer && !_over.ContainsKey(kv.Key)) _over[kv.Key] = kv.Value;
            DropKept(peer);
        }

        private static void RemoveWhere(Dictionary<(byte peer, ushort level), float> map, Predicate<(byte peer, ushort level)> match)
        {
            foreach (var k in new List<(byte peer, ushort level)>(map.Keys)) if (match(k)) map.Remove(k);
        }

        internal static void Inherit(byte to, byte from)
        {
            if (to == from) return;
            List<KeyValuePair<(byte, ushort), float>> add = null;
            foreach (var kv in _over) if (kv.Key.peer == from) (add ?? (add = new List<KeyValuePair<(byte, ushort), float>>())).Add(kv);
            if (add != null) foreach (var kv in add) _over[(to, kv.Key.Item2)] = kv.Value;
        }

        internal static bool BeforeSet(M_Level lvl, float f)
        {
            if (!Net.Active || lvl == null || float.IsNaN(f) || float.IsInfinity(f)) return true;
            ushort id = LevelSpace.LevelOf(lvl.transform);
            bool location = !Net.Suppressed && MassGate.InLocation;
            if (Net.IsClient)
            {
                if (location && MassGate.LocationPeer == Net.LocalPeer && id != LevelSpace.NoLevel)
                {
                    Forwarded++;
                    Net.Send(new MassLevelMultMsg { Level = id, Value = f }, Target.Host);
                }
                return true;
            }
            if (location)
            {
                if (MassGate.LocationPeer != Net.LocalPeer) return false;
                Set(Net.LocalPeer, id, f, lvl);
                return false;
            }
            Session++;
            RemoveWhere(_over, k => k.level == id);
            RemoveWhere(_kept, k => k.level == id);
            CtLog.Info($"[Entities] level {lvl.name} ({id}) mass multiplier {lvl.massSpeedMult:0.##} -> {f:0.##} for the whole session");
            return true;
        }

        private static void Set(byte peer, ushort id, float f, M_Level lvl)
        {
            if (id == LevelSpace.NoLevel) return;
            f = Mathf.Clamp(f, 0f, 100f);
            _over[(peer, id)] = f;
            Local++;
            CtLog.Info($"[Entities] level {(lvl != null ? lvl.name : id.ToString())} mass multiplier for #{peer}: {f:0.##}");
        }

        private static void OnMsg(MassLevelMultMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || float.IsNaN(m.Value) || float.IsInfinity(m.Value)) return;
            if (!LevelSpace.TryGetLevel(m.Level, out var t) || t == null) return;
            var p = PlayerRegistry.Get(ctx.Sender);
            if (p != null && !p.Alive) return;
            Set(ctx.Sender, m.Level, m.Value, t.GetComponent<M_Level>());
        }

        public static float For(M_Level lvl)
        {
            if (lvl == null) return 1f;
            float v = lvl.massSpeedMult;
            if (!Net.IsHost || (_over.Count == 0 && _kept.Count == 0)) return v;
            var p = MassControl.ChaseTarget();
            if (p != null) return ForPlayer(lvl, p);
            return _kept.TryGetValue((MassGate.KeptChased, LevelSpace.LevelOf(lvl.transform)), out var k) ? k : v;
        }

        internal static float ForPlayer(M_Level lvl, NetPlayer p)
        {
            if (lvl == null) return 1f;
            if (!Net.IsHost || p == null || _over.Count == 0) return lvl.massSpeedMult;
            return _over.TryGetValue((p.Peer, LevelSpace.LevelOf(lvl.transform)), out var o) ? o : lvl.massSpeedMult;
        }

        public static string Describe() => $"levelMult local {Local} session {Session} forwarded {Forwarded} overrides {_over.Count}";
    }

    [NetMessage(MsgIds.EntitiesBase + 12, RateLimit = 10)]
    public struct MassLevelMultMsg : INetMessage
    {
        public ushort Level; public float Value;
        public void Write(BitWriter w) { w.WriteVarUInt(Level); w.WriteFloat(Value); }
        public void Read(BitReader r) { Level = (ushort)r.ReadVarUInt(); Value = r.ReadFloat(); }
    }

    [HarmonyPatch(typeof(M_Level), nameof(M_Level.SetMassSpeedMult))]
    internal static class Patch_M_Level_SetMassSpeedMult
    {
        private static bool Prefix(M_Level __instance, float f) => MassLevels.BeforeSet(__instance, f);
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerEnter")]
    internal static class Patch_MassScope_TriggerEnter
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Collider other, out bool __state) => __state = Net.Active && MassGate.EnterLocation(MassGate.PeerOf(other));
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerExit")]
    internal static class Patch_MassScope_TriggerExit
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Collider other, out bool __state) => __state = Net.Active && MassGate.EnterLocation(MassGate.PeerOf(other));
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
    }

    [HarmonyPatch(typeof(UT_PlayerTriggerRadius), "FixedUpdate")]
    internal static class Patch_MassScope_PlayerRadius
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer);
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
    }

    [HarmonyPatch(typeof(M_Level), nameof(M_Level.OnEnter))]
    internal static class Patch_MassScope_LevelEnter
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer);
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
    }
}
