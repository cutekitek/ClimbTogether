using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>How dead players come back in a session (host rule, <c>[Rules] RespawnMethod</c>).</summary>
    public enum RespawnMethod
    {
        /// <summary>Default: only the RESPAWN button of a computer (plus the host's ct_respawn and team disk lives).</summary>
        ComputerButtonOnly,
        /// <summary>0.3.4-0.3.12 default: also automatically at the next break room above the death point, once a living
        /// teammate has reached it (at least 5 s after the death).</summary>
        WhenTeammateReachesBreakroom,
        /// <summary>Also automatically at the next break room above the death point as soon as it exists.</summary>
        NextBreakroom,
    }

    /// <summary>
    /// Unity-free rules of the computer RESPAWN button (unit-tested): which terminals show it, which automatic respawn
    /// paths a respawn method allows, and which dead teammates one "Respawn all" press brings back.
    /// </summary>
    public static class RespawnButtonMath
    {
        /// <summary>Request target meaning "every dead teammate" (not a peer id; 255 is NetConst.InvalidPeer).</summary>
        public const byte AllTargets = 254;

        /// <summary>
        /// The automatic break-room respawn (DeathFlow.TickHost → RespawnRule) runs only for the two old methods. The
        /// admin respawn (ct_respawn / F7 menu) and the team disk lives (everybody dead) are not automatic respawns of
        /// one player and stay on with every method.
        /// </summary>
        public static bool AutomaticBreakroomRespawn(RespawnMethod m) => m != RespawnMethod.ComputerButtonOnly;

        /// <summary>
        /// Which computers show the RESPAWN icon: every OS_Computer_Interface terminal in a session, in every gamemode,
        /// except one inside a per-player chamber (M_Chamber: only its owner has that room, teammates could not be put
        /// next to them).
        /// </summary>
        public static bool ShowsButton(bool inSession, bool inChamber) => inSession && !inChamber;

        public enum Refusal { None, Disabled, GameOver, RequesterDead, NotAtComputer, NotATerminal, NobodyDead, AlreadyRespawning, CannotAfford }

        public struct DeadMate
        {
            public byte Peer;
            /// <summary>Seconds since the death (longest dead comes back first when the pool cannot pay for all).</summary>
            public float DeadSeconds;
            /// <summary>Already being respawned (an earlier press or admin respawn that has not landed yet).</summary>
            public bool Busy;
            public DeadMate(byte peer, float deadSeconds, bool busy) { Peer = peer; DeadSeconds = deadSeconds; Busy = busy; }
        }

        public sealed class Plan
        {
            public Refusal Refusal;
            /// <summary>Peers respawned by this press, in order.</summary>
            public readonly List<byte> Respawn = new List<byte>();
            /// <summary>Dead peers left dead because the pool could not pay for them.</summary>
            public readonly List<byte> Unpaid = new List<byte>();
            public int TotalCost;
            public bool Ok => Refusal == Refusal.None;
        }

        /// <summary>
        /// Host plan for one press of "Respawn all" (or, with <paramref name="only"/> set, for one chosen teammate).
        /// Order: longest dead first, then peer id. Each respawn costs <paramref name="cost"/> from the shared pool; when
        /// the pool cannot pay for everybody, as many as it can pay for come back and the rest stay dead (listed in
        /// <see cref="Plan.Unpaid"/>). Refused when the pool cannot pay for even one.
        /// </summary>
        public static Plan PlanPress(bool enabled, bool gameOver, bool requesterAlive, float requesterDistance, float maxDistance,
                                     bool isTerminal, IList<DeadMate> dead, int pool, int cost, byte only = AllTargets)
        {
            var plan = new Plan();
            if (!enabled) { plan.Refusal = Refusal.Disabled; return plan; }
            if (gameOver) { plan.Refusal = Refusal.GameOver; return plan; }
            if (!requesterAlive) { plan.Refusal = Refusal.RequesterDead; return plan; }
            if (!(requesterDistance <= maxDistance)) { plan.Refusal = Refusal.NotAtComputer; return plan; }   // also NaN / no computer
            if (!isTerminal) { plan.Refusal = Refusal.NotATerminal; return plan; }
            var want = new List<DeadMate>();
            bool anyBusy = false;
            if (dead != null)
                foreach (var d in dead)
                {
                    if (only != AllTargets && d.Peer != only) continue;
                    if (d.Busy) { anyBusy = true; continue; }
                    want.Add(d);
                }
            if (want.Count == 0) { plan.Refusal = anyBusy ? Refusal.AlreadyRespawning : Refusal.NobodyDead; return plan; }
            want.Sort((a, b) => a.DeadSeconds != b.DeadSeconds ? b.DeadSeconds.CompareTo(a.DeadSeconds) : a.Peer.CompareTo(b.Peer));
            cost = Math.Max(0, cost);
            pool = Math.Max(0, pool);
            int left = pool;
            foreach (var d in want)
            {
                if (cost > 0 && left < cost) { plan.Unpaid.Add(d.Peer); continue; }
                left -= cost;
                plan.TotalCost += cost;
                plan.Respawn.Add(d.Peer);
            }
            if (plan.Respawn.Count == 0) plan.Refusal = Refusal.CannotAfford;
            return plan;
        }

        public static string Describe(Refusal r, int cost)
        {
            switch (r)
            {
                case Refusal.None: return "ok";
                case Refusal.Disabled: return "the host has turned the respawn button off";
                case Refusal.GameOver: return "the run is over";
                case Refusal.RequesterDead: return "you are dead";
                case Refusal.NotAtComputer: return "you are not at the computer";
                case Refusal.NotATerminal: return "this computer cannot respawn players";
                case Refusal.NobodyDead: return "no dead teammates";
                case Refusal.AlreadyRespawning: return "they are already respawning";
                case Refusal.CannotAfford: return $"not enough roaches (each respawn costs {cost})";
            }
            return r.ToString();
        }

        /// <summary>Text of the button's dialog line about the price: "Cost: 10 roaches for 2 (team has 7)" and so on.</summary>
        public static string CostLine(int deadCount, int pool, int cost)
        {
            if (cost <= 0) return "Free";
            int total = cost * deadCount;
            string s = deadCount > 1 ? $"Cost: {cost} roaches each, {total} for {deadCount} (team has {pool})" : $"Cost: {cost} roaches (team has {pool})";
            if (pool < cost) s += "\nNot enough roaches";
            else if (pool < total) s += $"\nEnough roaches for {pool / cost} of {deadCount}";
            return s;
        }

        /// <summary>
        /// Where the RESPAWN desktop icon goes. Desktop icons are placed by anchored position from the desktop's top-right
        /// corner (x and y are negative). The spot must keep the icon and its label inside the desktop
        /// (<paramref name="width"/> x <paramref name="height"/>) and clear of the other icons. Tried in order: under the
        /// shortest column; then every row (top down) of the existing columns, of the columns right of the rightmost one
        /// and of the columns left of the leftmost one. (0.3.12 always put it under the shortest column, which on a
        /// desktop with one full column was below the bottom edge: Nest break room, icon cut off.)
        /// </summary>
        public static void IconSpot(IList<KeyValuePair<float, float>> icons, float width, float height, out float x, out float y,
                                    float colStep = 100f, float rowStep = 50f)
        {
            float minX = -width + colStep * 0.5f, maxX = -colStep * 0.5f, maxY = -40f, minY = -height + 40f;
            if (icons == null || icons.Count == 0) { x = Math.Max(minX, Math.Min(maxX, -64f)); y = Math.Max(minY, -64f); return; }
            bool Fits(float cx, float cy)
            {
                if (cx < minX - 0.01f || cx > maxX + 0.01f || cy > maxY + 0.01f || cy < minY - 0.01f) return false;
                foreach (var i in icons)
                    if (Math.Abs(i.Key - cx) < colStep * 0.9f && Math.Abs(i.Value - cy) < rowStep * 0.9f) return false;
                return true;
            }
            // columns: icons whose x rounds to the same 20 units
            var columns = new List<List<KeyValuePair<float, float>>>();
            foreach (var i in icons)
            {
                var col = columns.Find(c => Math.Abs(c[0].Key - i.Key) < 20f);
                if (col == null) columns.Add(new List<KeyValuePair<float, float>> { i }); else col.Add(i);
            }
            float Lowest(List<KeyValuePair<float, float>> c) { float m = float.MaxValue; foreach (var i in c) m = Math.Min(m, i.Value); return m; }
            columns.Sort((a, b) => Lowest(b).CompareTo(Lowest(a)));      // shortest column (highest lowest icon) first
            foreach (var c in columns)
            {
                float cx = c[0].Key, cy = Lowest(c) - rowStep;
                if (Fits(cx, cy)) { x = cx; y = cy; return; }
            }
            float top = float.MinValue, right = float.MinValue, left = float.MaxValue;
            foreach (var i in icons) { top = Math.Max(top, i.Value); right = Math.Max(right, i.Key); left = Math.Min(left, i.Key); }
            var xs = new List<float>();
            foreach (var c in columns) xs.Add(c[0].Key);
            for (int k = 1; k <= 4; k++) { xs.Add(right + k * colStep); xs.Add(left - k * colStep); }
            foreach (float cx in xs)
                for (float cy = Math.Min(top, maxY); cy >= minY - 0.01f; cy -= rowStep)
                    if (Fits(cx, cy)) { x = cx; y = cy; return; }
            // nothing free: under the shortest column, as before
            x = columns[0][0].Key; y = Lowest(columns[0]) - rowStep;
        }
    }
}
