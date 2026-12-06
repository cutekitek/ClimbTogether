using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public enum RespawnMethod
    {
        ComputerButtonOnly,
        WhenTeammateReachesBreakroom,
        NextBreakroom,
    }

    public static class RespawnButtonMath
    {
        public const byte AllTargets = 254;

        public static bool AutomaticBreakroomRespawn(RespawnMethod m) => m != RespawnMethod.ComputerButtonOnly;

        public static bool ShowsButton(bool inSession, bool inChamber) => inSession && !inChamber;

        public enum Refusal { None, Disabled, GameOver, RequesterDead, NotAtComputer, NotATerminal, NobodyDead, AlreadyRespawning, CannotAfford }

        public struct DeadMate
        {
            public byte Peer;
            public float DeadSeconds;
            public bool Busy;
            public DeadMate(byte peer, float deadSeconds, bool busy) { Peer = peer; DeadSeconds = deadSeconds; Busy = busy; }
        }

        public sealed class Plan
        {
            public Refusal Refusal;
            public readonly List<byte> Respawn = new List<byte>();
            public readonly List<byte> Unpaid = new List<byte>();
            public int TotalCost;
            public bool Ok => Refusal == Refusal.None;
        }

        public static Plan PlanPress(bool enabled, bool gameOver, bool requesterAlive, float requesterDistance, float maxDistance,
                                     bool isTerminal, IList<DeadMate> dead, int pool, int cost, byte only = AllTargets)
        {
            var plan = new Plan();
            if (!enabled) { plan.Refusal = Refusal.Disabled; return plan; }
            if (gameOver) { plan.Refusal = Refusal.GameOver; return plan; }
            if (!requesterAlive) { plan.Refusal = Refusal.RequesterDead; return plan; }
            if (!(requesterDistance <= maxDistance)) { plan.Refusal = Refusal.NotAtComputer; return plan; }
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

        public static string CostLine(int deadCount, int pool, int cost)
        {
            if (cost <= 0) return "Free";
            int total = cost * deadCount;
            string s = deadCount > 1 ? $"Cost: {cost} roaches each, {total} for {deadCount} (team has {pool})" : $"Cost: {cost} roaches (team has {pool})";
            if (pool < cost) s += "\nNot enough roaches";
            else if (pool < total) s += $"\nEnough roaches for {pool / cost} of {deadCount}";
            return s;
        }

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
            var columns = new List<List<KeyValuePair<float, float>>>();
            foreach (var i in icons)
            {
                var col = columns.Find(c => Math.Abs(c[0].Key - i.Key) < 20f);
                if (col == null) columns.Add(new List<KeyValuePair<float, float>> { i }); else col.Add(i);
            }
            float Lowest(List<KeyValuePair<float, float>> c) { float m = float.MaxValue; foreach (var i in c) m = Math.Min(m, i.Value); return m; }
            columns.Sort((a, b) => Lowest(b).CompareTo(Lowest(a)));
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
            x = columns[0][0].Key; y = Lowest(columns[0]) - rowStep;
        }
    }
}
