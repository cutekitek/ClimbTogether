using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>One hand of a player as the reach rule sees it (sampled on the owner's machine).</summary>
    public struct ReachHand
    {
        /// <summary>Holds nothing: no handhold / prop / button (interact state none) and no item in that hand.</summary>
        public bool Free;
        /// <summary>The hand's grab input is held (or toggled on with the vanilla toggle-grab setting).</summary>
        public bool Pressed;
        /// <summary>The hand may interact at all (not locked, not driving a computer, the player is not move-locked).</summary>
        public bool Usable;

        public bool Reaching => Free && Pressed && Usable;
    }

    /// <summary>Why a grab of another player is refused (player grabbing, see Game/Players/PlayerGrab).</summary>
    public enum GrabRefusal : byte { None = 0, Self, Loop, NotReaching, TargetGone, Disabled }

    /// <summary>
    /// The reach rule of player grabbing: a player (the supporter) can be grabbed only while at least one of their hands
    /// is free and "active" (empty, its grab input held: reaching out). The grabber may take hold anywhere on the
    /// supporter's body. Holders let go once the supporter has had no reaching hand for <see cref="DropGrace"/> s
    /// ("you hold my reaching hand"). A hand that holds a wall, a player, a prop or an item never reaches, so in a chain
    /// each supporter needs a spare reaching hand: a supporter whose both hands hold something is not grabbable.
    /// </summary>
    public static class GrabReach
    {
        /// <summary>Holders let go after the supporter has had no reaching hand this long (s): jitter of the button / sample.</summary>
        public const float DropGrace = 0.15f;
        /// <summary>The host accepts a new link to a supporter that stopped reaching at most this long ago (s): the grabber saw it a relay hop later.</summary>
        public const float HostNewLinkSlack = 0.35f;
        /// <summary>The host makes holders let go when the supporter has not reached for this long (s) and they still hold on (backstop).</summary>
        public const float HostDropAfter = 0.6f;

        /// <summary>Bit i set: hand i reaches.</summary>
        public static byte Mask(in ReachHand h0, in ReachHand h1) => (byte)((h0.Reaching ? 1 : 0) | (h1.Reaching ? 2 : 0));

        public static string Describe(byte mask) => mask == 0 ? "none" : mask == 1 ? "hand0" : mask == 2 ? "hand1" : "both";

        /// <summary>
        /// The local decision before a grab (and the host's on a new link, with <paramref name="reachOk"/> from
        /// <see cref="ReachTable.AcceptsNewLink"/>): self, loop, then the reach rule.
        /// </summary>
        public static GrabRefusal Check(IReadOnlyList<GrabLinks> table, byte grabber, byte target, bool reachOk)
        {
            if (grabber == target) return GrabRefusal.Self;
            if (ChainMath.WouldCycle(table, grabber, target)) return GrabRefusal.Loop;
            if (!reachOk) return GrabRefusal.NotReaching;
            return GrabRefusal.None;
        }

        /// <summary>
        /// Does the link table agree with the masks: every supporter with a hand on them has a hand that is not reported
        /// as holding something? (A reaching hand is free, so it can never be one the table shows holding.)
        /// </summary>
        public static bool SupporterHasSpareHand(IReadOnlyList<GrabLinks> table, byte supporter)
        {
            if (!ChainMath.TryGet(table, supporter, out var l)) return true;   // no report: nothing held
            return l.H0.Kind == GrabTarget.None || l.H1.Kind == GrabTarget.None;
        }
    }

    /// <summary>
    /// Every player's reach mask as last received, with the time it last changed between "reaching" and "not
    /// reaching". Peers never heard from do not reach. Times are any monotonic clock in seconds.
    /// </summary>
    public sealed class ReachTable
    {
        private const int Max = 16;
        private readonly byte[] _mask = new byte[Max];
        private readonly bool[] _known = new bool[Max];
        private readonly float[] _zeroSince = new float[Max];    // when the mask last became 0
        private readonly bool[] _everReached = new bool[Max];

        public byte MaskOf(byte peer) => peer < Max ? _mask[peer] : (byte)0;
        public bool Known(byte peer) => peer < Max && _known[peer];
        public bool Reaching(byte peer) => MaskOf(peer) != 0;

        /// <summary>Stores a peer's mask; returns true when it changed.</summary>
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

        /// <summary>Seconds since the peer last reached (0 while reaching, +inf if never).</summary>
        public float NotReachingFor(byte peer, float now)
        {
            if (peer >= Max || !_known[peer] || !_everReached[peer]) return float.PositiveInfinity;
            if (_mask[peer] != 0) return 0f;
            return now - _zeroSince[peer];
        }

        /// <summary>Grabbers' machines: hands on this supporter must let go (no reaching hand for <paramref name="grace"/> s).</summary>
        public bool HoldersMustDrop(byte peer, float now, float grace = GrabReach.DropGrace) => NotReachingFor(peer, now) >= grace;

        /// <summary>Host: a newly reported link to this supporter is accepted (reaching now or within <paramref name="slack"/> s).</summary>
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
