using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// The reach rule of player grabbing (see <see cref="GrabReach"/> and docs/STATUS.md "Player grabbing: the reach
    /// rule"): a player can be grabbed only while one of their hands is free (no handhold, prop, button or item) and
    /// active (its grab input is held: reaching out). The grabber takes hold anywhere on the body.
    /// <list type="bullet">
    /// <item>Owner: samples its own hands every frame and sends the 2-bit mask on change (<see cref="GrabReachMsg"/>,
    /// relayed to everyone) plus a refresh every few seconds and to joiners.</item>
    /// <item>Every machine keeps the masks in <see cref="Table"/>: <see cref="PlayerGrab.CanGrab"/> (and so the handhold
    /// rule and the grab cursor) refuses a supporter without a reaching hand.</item>
    /// <item>Grabber's machine: a hand on a supporter who has had no reaching hand for <see cref="GrabReach.DropGrace"/>
    /// lets go ("you hold my reaching hand").</item>
    /// <item>Host: a new link to a supporter that has not reached within <see cref="GrabReach.HostNewLinkSlack"/> is
    /// refused (race settling), and holders still on a supporter who stopped reaching
    /// <see cref="GrabReach.HostDropAfter"/> ago get a drop (backstop).</item>
    /// </list>
    /// </summary>
    internal static class PlayerReach
    {
        public const float RefreshInterval = 4f;

        public static readonly ReachTable Table = new ReachTable();

        /// <summary>Dev (<c>reach</c>): the grab input of hand i is held until this unscaled time (see Dev/ReachDev).</summary>
        internal static readonly float[] DevHoldUntil = new float[2];
        /// <summary>Dev (<c>reach ... virtual</c>): the held input is seen by the reach rule only, not by the game (no grab memory).</summary>
        internal static readonly bool[] DevVirtual = new bool[2];

        private static byte _localMask;
        private static bool _sent;
        private static byte _lastSentMask;
        private static float _lastSentAt = -100f;
        private static bool _resend;
        private static readonly Dictionary<int, float> _hostDropSent = new Dictionary<int, float>();
        public static int Sent, Received, HolderDrops, HostRefusedNew, HostBackstopDrops;

        public static byte LocalMask => _localMask;

        public static void Init() => Net.On<GrabReachMsg>(OnReach);

        // ================= owner: sampling and sending =================

        /// <summary>Called from <see cref="PlayerGrab.Update"/> after the bodies and links were updated.</summary>
        public static void Update(ENT_Player p)
        {
            float now = Time.unscaledTime;
            _localMask = Sample(p);
            Table.Set(Net.LocalPeer, _localMask, now);
            bool changed = !_sent || _localMask != _lastSentMask;
            if (changed || _resend || now - _lastSentAt >= RefreshInterval)
            {
                if (changed) CtLog.Info($"[Grab] my free reaching hands: {GrabReach.Describe(_localMask)} ({HandStates(p)})");
                _sent = true; _resend = false; _lastSentMask = _localMask; _lastSentAt = now;
                Sent++;
                Net.Send(new GrabReachMsg { Mask = _localMask }, Target.Others, Delivery.Reliable);
            }
            DropHoldersOfNonReaching(p, now);
            if (Net.IsHost) HostBackstop(now);
        }

        private static byte Sample(ENT_Player p)
        {
            if (p == null || p.dead || Spectator.Active || p.hands == null || p.hands.Length < 2 || !PlayerGrab.Enabled) return 0;
            bool usable = true;
            try { if (p.IsMoveLocked() || p.noclip) usable = false; } catch { }
            try { if (OS_Manager.activeComputer != null && OS_Manager.activeComputer.canControl) usable = false; } catch { }
            var h0 = SampleHand(p.hands[0], 0, usable);
            var h1 = SampleHand(p.hands[1], 1, usable);
            return GrabReach.Mask(in h0, in h1);
        }

        private static string HandStates(ENT_Player p)
        {
            if (p == null || p.hands == null || p.hands.Length < 2) return "no player";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 2; i++)
            {
                var h = p.hands[i];
                bool pressed = Time.unscaledTime < DevHoldUntil[i];
                try { var b = InputManager.GetButton(h.fireButton); pressed |= b != null && b.Pressed; } catch { }
                sb.Append(i == 0 ? "" : ", ").Append($"hand{i} {h.interactState}{(h.inventoryHand?.currentItem != null ? " item" : "")}{(pressed ? " pressed" : "")}");
            }
            return sb.ToString();
        }

        private static ReachHand SampleHand(ENT_Player.Hand h, int i, bool usable)
        {
            var r = new ReachHand();
            if (h == null) return r;
            try
            {
                r.Free = h.IsFree() && h.currentInteract == null && h.grabTarget == null;
                r.Usable = usable && !h.IsLocked() && !h.lockHand;
                r.Pressed = Time.unscaledTime < DevHoldUntil[i];
                if (!r.Pressed && !string.IsNullOrEmpty(h.fireButton))
                {
                    var b = InputManager.GetButton(h.fireButton);
                    r.Pressed = b != null && b.Pressed;
                }
            }
            catch { r = default; }
            return r;
        }

        // ================= receiving =================

        private static void OnReach(GrabReachMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            Received++;
            if (Table.Set(ctx.Sender, m.Mask, Time.unscaledTime))
                CtLog.Info($"[Grab] {PlayerGrab.NameOf(ctx.Sender)} free reaching hands: {GrabReach.Describe(m.Mask)}");
        }

        // ================= holders let go =================

        private static void DropHoldersOfNonReaching(ENT_Player p, float now)
        {
            if (p == null || p.hands == null || !PlayerGrab.Enabled) return;
            for (int i = 0; i < 2 && i < p.hands.Length; i++)
            {
                var h = p.hands[i];
                byte s = PlayerGrab.HeldPeer(h);
                if (s == NetConst.InvalidPeer || !Table.HoldersMustDrop(s, now)) continue;
                HolderDrops++;
                float t = Table.NotReachingFor(s, now);
                CtLog.Info($"[Grab] {PlayerGrab.NameOf(s)} has no free reaching hand ({(float.IsInfinity(t) ? "never reached" : t.ToString("0.00") + " s")}): hand {i} lets go");
                try { h.DropHand(); } catch (Exception e) { CtLog.Debug("[Grab] reach drop: " + e.Message); }
            }
        }

        /// <summary>Host: may <paramref name="grabber"/>'s hand take a NEW hold on <paramref name="supporter"/>?</summary>
        internal static bool HostAcceptsNewLink(byte supporter)
        {
            bool ok = Table.AcceptsNewLink(supporter, Time.unscaledTime);
            if (!ok) HostRefusedNew++;
            return ok;
        }

        private static void HostBackstop(float now)
        {
            foreach (var l in PlayerGrab.HostEntries)
            {
                if (!l.HoldsAnyPlayer) continue;
                byte mask = 0; byte supporter = NetConst.InvalidPeer;
                for (int i = 0; i < 2; i++)
                {
                    var h = l.Hand(i);
                    if (!h.IsPlayer || Table.NotReachingFor(h.Peer, now) < GrabReach.HostDropAfter) continue;
                    mask |= (byte)(1 << i); supporter = h.Peer;
                }
                if (mask == 0) continue;
                int key = l.Peer * 32 + supporter;
                if (_hostDropSent.TryGetValue(key, out float t) && now - t < 1f) continue;
                _hostDropSent[key] = now;
                HostBackstopDrops++;
                CtLog.Info($"[Grab] host: {PlayerGrab.NameOf(l.Peer)} still holds {PlayerGrab.NameOf(supporter)}, who has not reached for {Table.NotReachingFor(supporter, now):0.00} s: drop (hands {mask})");
                PlayerGrab.HostSendDrop(l.Peer, mask, GrabDropReason.NotReaching);
            }
        }

        // ================= remote hands =================

        /// <summary>Draw this remote hand open (reaching) when its owner reports it free and reaching.</summary>
        internal static bool ShowOpen(byte peer, int hand, in HandPose hp, string heldPrefab)
        {
            if ((Table.MaskOf(peer) & (1 << hand)) == 0) return false;
            return !hp.IsGripping && !hp.CustomSprite && string.IsNullOrEmpty(heldPrefab);
        }

        // ================= life cycle =================

        public static void Resend() => _resend = true;

        public static void OnPeerLeft(byte peer) => Table.Remove(peer);

        public static void Reset()
        {
            Table.Clear();
            _sent = false; _localMask = 0; _resend = false;
            _hostDropSent.Clear();
            DevHoldUntil[0] = DevHoldUntil[1] = 0f;
            DevVirtual[0] = DevVirtual[1] = false;
        }

        public static string Describe() =>
            $"reach me={GrabReach.Describe(_localMask)} table=[{Table}] sent/recv={Sent}/{Received} holderDrops={HolderDrops} hostRefusedNew={HostRefusedNew} hostBackstop={HostBackstopDrops}";
    }
}
