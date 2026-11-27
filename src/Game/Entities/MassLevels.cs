using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Level mass multipliers (<c>M_Level.massSpeedMult</c>, read by DEN_DeathFloor.Update for the level the chased
    /// player is in) changed by world scripts through <c>M_Level.SetMassSpeedMult</c>.
    /// <list type="bullet">
    /// <item>Inside a player-location chain (e.g. M1_Intro_01 "Mass Stopper" enter 0 / exit 1, Silos safe room
    /// "SafeRoomMassSpeedExit" → 1) the value is that player's own view of the level: the host keeps it per peer and
    /// level and uses it while that peer is chased (a client forwards it with <see cref="MassLevelMultMsg"/>). Before,
    /// the host's own exit trigger switched a safe room back to 1 for a teammate still standing in it, and a client's
    /// exit never reached the host.</item>
    /// <item>Anywhere else (button chains such as the Sink→Pipeworks "Button_Main_Seal" → 0, load states) it is a
    /// session-wide change: the field is written on the host and older per-peer values of that level are dropped.</item>
    /// </list>
    /// </summary>
    public static class MassLevels
    {
        private static readonly Dictionary<(byte peer, ushort level), float> _over = new Dictionary<(byte, ushort), float>();
        public static int Local, Session, Forwarded;

        internal static void Init() => Net.On<MassLevelMultMsg>(OnMsg);

        internal static void Clear() { _over.Clear(); Local = Session = Forwarded = 0; }

        internal static void ForgetPeer(byte peer)
        {
            List<(byte, ushort)> rm = null;
            foreach (var k in _over.Keys) if (k.peer == peer) (rm ?? (rm = new List<(byte, ushort)>())).Add(k);
            if (rm != null) foreach (var k in rm) _over.Remove(k);
        }

        /// <summary>M_Level.SetMassSpeedMult prefix. True = run vanilla (write the field).</summary>
        internal static bool BeforeSet(M_Level lvl, float f)
        {
            if (!Net.Active || lvl == null || float.IsNaN(f) || float.IsInfinity(f)) return true;
            ushort id = LevelSpace.LevelOf(lvl.transform);
            bool location = !Net.Suppressed && MassGate.InLocation;
            if (Net.IsClient)
            {
                // clients do not simulate the mass: the local field is irrelevant, the host needs this player's view
                if (location && MassGate.LocationPeer == Net.LocalPeer && id != LevelSpace.NoLevel)
                {
                    Forwarded++;
                    Net.Send(new MassLevelMultMsg { Level = id, Value = f }, Target.Host);
                }
                return true;
            }
            if (location)
            {
                if (MassGate.LocationPeer != Net.LocalPeer) return false;   // proxy-fired trigger: the owner reports it
                Set(Net.LocalPeer, id, f, lvl);
                return false;
            }
            Session++;
            List<(byte, ushort)> rm = null;
            foreach (var k in _over.Keys) if (k.level == id) (rm ?? (rm = new List<(byte, ushort)>())).Add(k);
            if (rm != null) foreach (var k in rm) _over.Remove(k);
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

        /// <summary>Transpiled over <c>ldfld M_Level::massSpeedMult</c> in DEN_DeathFloor.Update (host): the chased
        /// player's own value for that level if their location scripts changed it.</summary>
        public static float For(M_Level lvl)
        {
            if (lvl == null) return 1f;
            float v = lvl.massSpeedMult;
            if (!Net.IsHost || _over.Count == 0) return v;
            var p = MassControl.ChaseTarget();
            if (p == null) return v;
            ushort id = LevelSpace.LevelOf(lvl.transform);
            return _over.TryGetValue((p.Peer, id), out var o) ? o : v;
        }

        public static string Describe() => $"levelMult local {Local} session {Session} forwarded {Forwarded} overrides {_over.Count}";
    }

    /// <summary>Client → host: a location script of this client's player set a level's mass multiplier.</summary>
    [NetMessage(MsgIds.WorldBase + 18, RateLimit = 10)]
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

    /// <summary>
    /// Player-location scopes for <see cref="MassGate"/>: chains fired by one player's position. Priority.First so the
    /// scope is open before other prefixes (Doors' zone gate) decide whether vanilla runs; the finalizer always closes it.
    /// </summary>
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
