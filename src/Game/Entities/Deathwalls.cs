using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Scripted horizontal mass fronts (DEN_Deathwall, static level objects). The host's DEN_DeathwallManager moves
    /// them; this NetObject replicates started / path index / level-local position. Clients skip the manager entirely,
    /// start walls (OnDeathwallStart → onStart) and fire passed path points' onReached when the host does.
    /// DEN_Deathwall.Update (corruption direction, shake, proximity FX) stays local on every peer.
    /// </summary>
    public sealed class DeathwallNet : NetObject
    {
        public DEN_Deathwall Wall { get; private set; }
        internal bool Started;
        private bool _repStarted;
        private int _repIndex;
        private ushort _repLevel;
        private Vector3 _repLocal;
        private bool _hasPos;

        public override float SendRateHz => 8f;
        public override float RelevanceRadius => 250f;

        internal static DeathwallNet Attach(DEN_Deathwall w)
        {
            var n = w.GetComponent<DeathwallNet>() ?? w.gameObject.AddComponent<DeathwallNet>();
            n.Wall = w;
            return n;
        }

        public override void WriteState(BitWriter w)
        {
            if (Wall == null) { w.WriteBool(false); return; }
            w.WriteBool(Started);
            w.WriteVarUInt((uint)Mathf.Max(0, Wall.pointIndex));
            ushort lvl = LevelSpace.LevelOf(Wall.transform);
            Vector3 local = lvl == LevelSpace.NoLevel ? (Vector3)default : LevelSpace.ToLocal(lvl, Wall.transform.position);
            if (lvl == LevelSpace.NoLevel) lvl = LevelSpace.ToLocal(Wall.transform.position, out local);
            w.WriteVarUInt(lvl);
            w.WritePos(local);
        }

        public override void ReadState(BitReader r, double time)
        {
            bool started = r.ReadBool();
            int idx = (int)Mathf.Min(r.ReadVarUInt(), 4096u);
            ushort lvl = (ushort)r.ReadVarUInt();
            var local = r.ReadPos();
            if (r.Overflow || HasAuthority || Wall == null) return;
            _repLevel = lvl; _repLocal = local; _hasPos = true;
            if (started && !_repStarted)
            {
                _repStarted = true;
                if (!Started)
                {
                    Started = true;
                    try { using (Net.Suppress()) Wall.OnDeathwallStart(); }
                    catch (Exception e) { CtLog.Debug("[Entities] deathwall start: " + e.Message); }
                }
            }
            if (idx > _repIndex)
            {
                var pts = Wall.points;
                for (int i = _repIndex; i < idx && pts != null && i < pts.Count; i++)
                {
                    var p = pts[i];
                    try { using (Net.Suppress()) p?.onReached?.Invoke(); } catch (Exception e) { CtLog.Debug("[Entities] deathwall onReached: " + e.Message); }
                    if (p != null) p.onReached = null;
                }
                _repIndex = idx;
                Wall.pointIndex = idx;
            }
        }

        private void Update()
        {
            if (Wall == null || HasAuthority || !_hasPos || !Net.Active) return;
            if (!LevelSpace.TryToWorld(_repLevel, _repLocal, out var target)) return;
            var t = Wall.transform;
            float d = Vector3.Distance(t.position, target);
            t.position = d > 20f ? target : Vector3.MoveTowards(t.position, target, Mathf.Max(d * 6f, 1f) * Time.deltaTime);
        }
    }

    [HarmonyPatch]
    internal static class DeathwallPatches
    {
        /// <summary>Clients never run the deathwall manager (movement, chaining, auto-start are the host's).</summary>
        [HarmonyPatch(typeof(DEN_DeathwallManager), "Update")]
        [HarmonyPrefix]
        private static bool ManagerUpdatePrefix() => !Net.IsClient;

        /// <summary>Host: record starts for replication.</summary>
        [HarmonyPatch(typeof(DEN_Deathwall), nameof(DEN_Deathwall.OnDeathwallStart))]
        [HarmonyPostfix]
        private static void StartPostfix(DEN_Deathwall __instance)
        {
            var n = __instance.GetComponent<DeathwallNet>();
            if (n != null && (!Net.Active || Net.IsHost)) n.Started = true;
        }

        /// <summary>
        /// Host: the speed-up for walls behind "the current level" uses the lowest living player's level, the proximity
        /// slowdown uses the nearest living player, massResist is the team value.
        /// </summary>
        [HarmonyPatch(typeof(DEN_DeathwallManager), "UpdateDeathwallsInLevel")]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> UpdateTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = instructions.ToList();
            try
            {
                var distM = AccessTools.Method(typeof(DEN_Deathwall), nameof(DEN_Deathwall.GetDistanceToPoint));
                int dist = 0, lvl = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    var ci = list[i];
                    if ((ci.opcode == OpCodes.Callvirt || ci.opcode == OpCodes.Call) && Equals(ci.operand, distM))
                    {
                        ci.opcode = OpCodes.Call; ci.operand = AccessTools.Method(typeof(DeathwallPatches), nameof(DistanceToNearest)); dist++;
                    }
                    else if (ci.opcode == OpCodes.Ldfld && ci.operand is FieldInfo f && f.Name == "currentLevel" && f.FieldType == typeof(WorldLoader.LevelInfo))
                    {
                        list.Insert(i + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(DeathwallPatches), nameof(RefLevel))));
                        i++; lvl++;
                    }
                }
                int buffs = MassTranspiler.InsertBuffHelpers(list);
                if (dist != 1 || lvl != 1 || buffs != 1) CtLog.Warn($"[Entities] Deathwall rewrite partial: distance {dist}/1, level {lvl}/1, buffs {buffs}/1");
            }
            catch (Exception e) { CtLog.Warn("[Entities] Deathwall transpiler failed: " + e.Message); return instructions; }
            return list;
        }

        public static (Vector3, float) DistanceToNearest(DEN_Deathwall wall, Vector3 point)
        {
            var vanilla = wall.GetDistanceToPoint(point);
            if (!Net.IsHost) return vanilla;
            // a dead host's body follows the spectated teammate or waits in a break room: not a player near the wall
            var me = PlayerRegistry.Local;
            var best = me == null || me.Alive ? vanilla : (vanilla.Item1, float.NaN);
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                if (!all[i].Alive) continue;
                var d = wall.GetDistanceToPoint(all[i].Position);
                if (float.IsNaN(best.Item2) || (!float.IsNaN(d.Item2) && d.Item2 < best.Item2)) best = d;
            }
            return best;
        }

        public static WorldLoader.LevelInfo RefLevel(WorldLoader.LevelInfo vanilla)
        {
            if (!Net.IsHost) return vanilla;
            var p = PlayerRegistry.LowestAlive();
            if (p == null) return vanilla;
            try { return WorldLoader.GetClosestLevelToPosition(p.Position) ?? vanilla; } catch { return vanilla; }
        }
    }
}
