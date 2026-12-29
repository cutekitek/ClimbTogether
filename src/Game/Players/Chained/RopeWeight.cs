using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal static class RopeWeight
    {
        private const float TautWithin = 0.15f;
        private const float AboveBy = 0.3f;
        private const float HangGrace = 0.5f;
        private const float EaseRate = 4f;
        private const float YankFrom = 4f;
        private const float YankCostPerSpeed = 0.2f;
        private const float YankMaxCost = 3f;
        private const float YankKeepsGrip = 1f;
        private const float YankSlack = 0.1f;
        private const float YankMemory = 0.15f;

        private static readonly float[] _hangsUntil = new float[16];
        private static readonly HashSet<byte> _group = new HashSet<byte>();
        private static readonly HashSet<byte> _counted = new HashSet<byte>();

        public static int Yanks;
        public static float LastYankSpeed, LastYankCost;

        public static float Carried { get; private set; }
        public static int Hanging { get; private set; }
        public static int Holders { get; private set; }

        public static void Reset()
        {
            Carried = 0f;
            Hanging = Holders = 0;
            System.Array.Clear(_hangsUntil, 0, _hangsUntil.Length);
        }

        public static void Step(List<ChainLink> links, float length, float dt)
        {
            foreach (var l in links)
            {
                if (!l.Active) continue;
                Mark(l, true, length);
                Mark(l, false, length);
            }
            byte me = Net.LocalPeer;
            _group.Clear();
            _group.Add(me);
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var l in links)
                    if (l.Active && _group.Contains(l.A) != _group.Contains(l.B)) { _group.Add(l.A); _group.Add(l.B); grew = true; }
            }
            float weight = 0f;
            bool mine = false;
            Hanging = Holders = 0;
            _counted.Clear();
            var table = PlayerGrab.TableWithLocal();
            foreach (var l in links)
            {
                if (!l.Active || !_group.Contains(l.A)) continue;
                Count(l.A, l.EndA.Body, table, ref weight, ref mine);
                Count(l.B, l.EndB.Body, table, ref weight, ref mine);
            }
            Carried = Mathf.MoveTowards(Carried, mine ? ChainedRules.WeightShare(weight, Holders) : 0f, EaseRate * dt);
        }

        private static void Mark(ChainLink l, bool atA, float length)
        {
            byte peer = atA ? l.A : l.B;
            if (peer >= _hangsUntil.Length) return;
            var body = (atA ? l.EndA : l.EndB).Body;
            if (body == RopeBody.Gripping || body == RopeBody.Fixed) _hangsUntil[peer] = 0f;
            if (body != RopeBody.Loose) return;
            if (RopeClimb.RopeOnly(peer) || l.Over(length) > -TautWithin && l.Path.Next(atA).y > l.Path.End(atA).y + AboveBy) _hangsUntil[peer] = Time.time + HangGrace;
        }

        private static void Count(byte peer, RopeBody body, List<GrabLinks> table, ref float weight, ref bool mine)
        {
            if (!_counted.Add(peer)) return;
            if (body >= RopeBody.Standing && peer < _hangsUntil.Length && Time.time < _hangsUntil[peer])
            {
                Hanging++;
                weight += ChainMath.Load(table, peer);
                return;
            }
            if (body != RopeBody.Gripping || !HoldsWorld(table, peer)) return;
            Holders++;
            if (peer == Net.LocalPeer) mine = true;
        }

        private static bool HoldsWorld(List<GrabLinks> table, byte peer) =>
            !ChainMath.TryGet(table, peer, out var l) || !l.HoldsAnyPlayer || l.H0.Kind == GrabTarget.World || l.H1.Kind == GrabTarget.World;

        public static void Yank(ENT_Player p, ChainLink l, bool atA, float length, float dt)
        {
            Vector3 me = l.Path.End(atA), other = l.Path.End(!atA);
            Vector3 inward = (l.Path.Next(atA) - me).normalized, otherInward = (l.Path.Next(!atA) - other).normalized;
            float speed = -Vector3.Dot(atA ? l.VelB : l.VelA, otherInward) - Vector3.Dot(atA ? l.VelA : l.VelB, inward);
            l.StretchPeak = Mathf.Max(speed, l.StretchPeak * Mathf.Exp(-dt / YankMemory));
            float over = l.Over(length);
            if (over < -YankSlack) { l.Taut = false; return; }
            if (over < 0f || l.Taut) return;
            l.Taut = true;
            if ((atA ? l.EndA : l.EndB).Body != RopeBody.Gripping) return;
            float cost = Mathf.Min((l.StretchPeak - YankFrom) * YankCostPerSpeed, YankMaxCost);
            if (cost <= 0f || p.hands == null) return;
            Yanks++;
            LastYankSpeed = l.StretchPeak;
            LastYankCost = cost;
            foreach (var h in p.hands)
                if (h != null && h.interactState == ENT_Player.InteractType.hanging)
                    h.gripStrength = Mathf.Min(h.gripStrength, Mathf.Max(YankKeepsGrip, h.gripStrength - cost));
            CL_CameraControl.Shake(0.02f + cost * 0.02f);
            CtLog.Info($"[Chained] yanked by #{l.Other(Net.LocalPeer)} at {l.StretchPeak:0.0} m/s: {cost:0.0} grip lost");
        }

        public static string Describe() => $"carried={Carried:0.00} hanging={Hanging} holders={Holders} yanks={Yanks} lastYank={LastYankSpeed:0.0}m/s/{LastYankCost:0.0}";
    }
}
