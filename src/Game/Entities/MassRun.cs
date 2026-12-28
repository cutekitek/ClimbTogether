using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Entities
{
    public static class MassRun
    {
        private static float _teamBest;
        private static readonly MassMath.DeathWatch _deaths = new MassMath.DeathWatch();
        private static readonly List<KeyValuePair<byte, bool>> _buf = new List<KeyValuePair<byte, bool>>();
        private static readonly HashSet<byte> _forgotten = new HashSet<byte>();
        public static int Resets { get; private set; }
        public static int Forgotten { get; private set; }

        internal static void Reset()
        {
            _teamBest = 0f;
            _deaths.Reset();
            _forgotten.Clear();
            Holding = false;
        }

        internal static void OnSceneLoaded(string scene)
        {
            Reset();
            if (!Net.Active) return;
            Resets++;
            MassControl.Clear();
            CtLog.Info($"[Entities] mass state reset for the new scene '{scene}' (gate, level multipliers, effects, target)");
        }

        internal static void HostTick()
        {
            _buf.Clear();
            var all = PlayerRegistry.InRun;
            for (int i = 0; i < all.Count; i++) _buf.Add(new KeyValuePair<byte, bool>(all[i].Peer, all[i].Alive));
            var died = _deaths.Update(_buf);
            for (int i = 0; i < died.Count; i++)
            {
                Forgotten++;
                var gone = PlayerRegistry.Get(died[i]);
                if (gone == null) MassControl.ForgetPeer(died[i]);
                else
                {
                    MassGate.KeepPeer(died[i], Away(gone));
                    MassLevels.KeepPeer(died[i]);
                }
                _forgotten.Add(died[i]);
                CtLog.Info($"[Entities] mass: {(gone == null ? "forgot the location state of" : "set aside the location state of dead")} #{died[i]}");
            }
            if (_forgotten.Count == 0) return;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (!AIPlayer.Placed(p) || !_forgotten.Remove(p.Peer)) continue;
                InheritFromNearest(p);
            }
        }

        private static void InheritFromNearest(NetPlayer p)
        {
            NetPlayer src = null; float best = float.MaxValue;
            var all = PlayerRegistry.InRun;
            for (int i = 0; i < all.Count; i++)
            {
                var o = all[i];
                if (o == p || !AIPlayer.Placed(o) || _forgotten.Contains(o.Peer)) continue;
                float d = (o.Position - p.Position).sqrMagnitude;
                if (d < best) { best = d; src = o; }
            }
            bool copied = src != null && MassGate.Inherit(p.Peer, src.Peer);
            if (src != null) MassLevels.Inherit(p.Peer, src.Peer);
            bool restored = false;
            if (copied) { MassGate.DropKept(p.Peer); MassLevels.DropKept(p.Peer); }
            else { restored = MassGate.RestoreKept(p.Peer); MassLevels.RestoreKept(p.Peer); }
            CtLog.Info($"[Entities] mass: {p} is alive again and takes " +
                       (copied ? $"the mass state of {src} ({UnityEngine.Mathf.Sqrt(best):0} m away)" : restored ? "its own mass state from before the death" : "the session state (nothing else recorded)"));
            if (copied || restored) MassGate.Enforce(DEN_DeathFloor.instance, MassControl.ChaseTarget(), "revive of " + p);
        }


        internal static bool Away(NetPlayer p) => p != null && MassMath.IsAwayLevel(p.Level);

        internal static NetPlayer LowestPresent() => PlayerRegistry.Lowest(p => AIPlayer.Placed(p) && !Away(p));

        public static bool Holding { get; private set; }

        internal static void HoldIfAllAway(DEN_DeathFloor f, NetPlayer chased)
        {
            bool hold = false;
            if (chased == null)
            {
                var all = PlayerRegistry.InRun;
                for (int i = 0; i < all.Count; i++) if (all[i] != null && all[i].Alive) { hold = true; break; }
            }
            if (hold != Holding)
            {
                Holding = hold;
                CtLog.Info(hold ? "[Entities] mass holds: every living player is in a chamber (another area)"
                                : "[Entities] mass resumes: a living player is back in the world (or nobody is alive)");
            }
            if (hold && f != null) f.SetUpdateSpeedMultiplier(0f);
        }

        public static float BestTravelDistance(CL_GameManager gm)
        {
            float own = gm != null ? gm.GetPlayerBestTravelDistance() : 0f;
            if (!Net.IsHost) return own;
            _teamBest = MassMath.TeamBest(_teamBest, own, MassControl.TravelDistance());
            return _teamBest;
        }

        public static string Describe() => $"run resets {Resets} forgotten {Forgotten} teamBest {_teamBest:0}{(Holding ? " HOLD (all away)" : "")}";

        internal static int RewriteBestReads(List<CodeInstruction> list)
        {
            var bestM = AccessTools.Method(typeof(CL_GameManager), nameof(CL_GameManager.GetPlayerBestTravelDistance));
            var helper = AccessTools.Method(typeof(MassRun), nameof(BestTravelDistance));
            if (bestM == null || helper == null) return 0;
            int n = 0;
            foreach (var ci in list)
                if ((ci.opcode == OpCodes.Callvirt || ci.opcode == OpCodes.Call) && ci.operand is MethodInfo m && m == bestM)
                { ci.opcode = OpCodes.Call; ci.operand = helper; n++; }
            return n;
        }
    }
}
