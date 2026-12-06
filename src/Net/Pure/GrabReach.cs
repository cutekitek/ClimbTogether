using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public struct ReachHand
    {
        public bool Free;
        public bool Pressed;
        public bool Usable;

        public bool Reaching => Free && Pressed && Usable;
    }

    public enum GrabRefusal : byte { None = 0, Self, Loop, NotReaching, TargetGone, Disabled }

    public static class GrabReach
    {
        public const float DropGrace = 0.15f;
        public const float HostNewLinkSlack = 0.35f;
        public const float HostDropAfter = 0.6f;

        public static byte Mask(in ReachHand h0, in ReachHand h1) => (byte)((h0.Reaching ? 1 : 0) | (h1.Reaching ? 2 : 0));

        public static string Describe(byte mask) => mask == 0 ? "none" : mask == 1 ? "hand0" : mask == 2 ? "hand1" : "both";

        public static GrabRefusal Check(IReadOnlyList<GrabLinks> table, byte grabber, byte target, bool reachOk)
        {
            if (grabber == target) return GrabRefusal.Self;
            if (ChainMath.WouldCycle(table, grabber, target)) return GrabRefusal.Loop;
            if (!reachOk) return GrabRefusal.NotReaching;
            return GrabRefusal.None;
        }

        public static bool SupporterHasSpareHand(IReadOnlyList<GrabLinks> table, byte supporter)
        {
            if (!ChainMath.TryGet(table, supporter, out var l)) return true;
            return l.H0.Kind == GrabTarget.None || l.H1.Kind == GrabTarget.None;
        }
    }

    public sealed class ReachTable
    {
        private const int Max = 16;
        private readonly byte[] _mask = new byte[Max];
        private readonly bool[] _known = new bool[Max];
        private readonly float[] _zeroSince = new float[Max];
        private readonly bool[] _everReached = new bool[Max];

        public byte MaskOf(byte peer) => peer < Max ? _mask[peer] : (byte)0;
        public bool Known(byte peer) => peer < Max && _known[peer];
        public bool Reaching(byte peer) => MaskOf(peer) != 0;

        public bool Set(byte peer, byte mask, float now)
        {
            if (peer >= Max) return false;
            mask &= 3;
            bool changed = !_known[peer] || _mask[peer] != mask;
            if (_known[peer] && _mask[peer] != 0 && mask == 0) _zeroSince[peer] = now;
            if (!_known[peer] && mask == 0) { _zeroSince[peer] = float.NegativeInfinity; }
            if (mask != 0) _everReached[peer] = true;
            _known[peer] = true;
            _mask[peer] = mask;
            return changed;
        }

        public float NotReachingFor(byte peer, float now)
        {
            if (peer >= Max || !_known[peer] || !_everReached[peer]) return float.PositiveInfinity;
            if (_mask[peer] != 0) return 0f;
            return now - _zeroSince[peer];
        }

        public bool HoldersMustDrop(byte peer, float now, float grace = GrabReach.DropGrace) => NotReachingFor(peer, now) >= grace;

        public bool AcceptsNewLink(byte peer, float now, float slack = GrabReach.HostNewLinkSlack) => NotReachingFor(peer, now) <= slack;

        public void Remove(byte peer)
        {
            if (peer >= Max) return;
            _mask[peer] = 0; _known[peer] = false; _everReached[peer] = false; _zeroSince[peer] = 0f;
        }

        public void Clear() { for (byte i = 0; i < Max; i++) Remove(i); }

        public override string ToString()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < Max; i++) if (_known[i]) sb.Append('#').Append(i).Append(':').Append(GrabReach.Describe(_mask[i])).Append(' ');
            return sb.Length == 0 ? "-" : sb.ToString().TrimEnd();
        }
    }
}
