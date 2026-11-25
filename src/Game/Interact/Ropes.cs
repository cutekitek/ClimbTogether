using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// ENV_Rope swinging. The rope's verlet nodes are simulated locally on every peer from the root and the end
    /// weight (ENV_Rope.target Rigidbody); only the end weight is replicated.
    /// <list type="bullet">
    /// <item>Holder = the last player who grabbed one of the rope's CL_Handhold_Rope segments (host arbitrates;
    /// grabs are applied optimistically). The holder simulates the weight with its own swing input and streams its
    /// pose/velocity relative to the rope root (~15 Hz, unreliable; floating-origin independent).</item>
    /// <item>Everyone else drives the weight from the latest sample in ENV_Rope.FixedUpdate (prefix), so the rope
    /// and the remote avatar's hands swing together. With nobody holding it, each peer lets it settle locally.</item>
    /// <item>The game has no rope cut / re-anchor (ENV_Rope has no such state in this build), so attach/detach is
    /// the only authoritative state. It is transient and not part of the join ledger.</item>
    /// </list>
    /// </summary>
    public static class Ropes
    {
        internal static readonly AccessTools.FieldRef<CL_Handhold_Rope, ENV_Rope> RopeOf = AccessTools.FieldRefAccess<CL_Handhold_Rope, ENV_Rope>("rope");

        private sealed class Remote { public byte Peer; public Vector3 LocalPos; public Vector3 Vel; public float Time; public bool Has; }

        /// <summary>Ropes the local player holds (id, its segments).</summary>
        private static readonly Dictionary<ENV_Rope, (NetId id, CL_Handhold_Rope[] segs)> _mine = new Dictionary<ENV_Rope, (NetId, CL_Handhold_Rope[])>();
        /// <summary>Ropes held by another peer, driven from samples.</summary>
        private static readonly Dictionary<ENV_Rope, Remote> _remote = new Dictionary<ENV_Rope, Remote>();
        /// <summary>Host: rope id → holding peer.</summary>
        private static readonly Dictionary<NetId, byte> _holders = new Dictionary<NetId, byte>();
        private static float _nextSample;

        public static int Grabs, SamplesOut, SamplesIn;

        public static void Init()
        {
            Net.On<RopeHold>(OnHold);
            Net.On<RopeSample>(OnSample);
        }

        public static void Reset() { _mine.Clear(); _remote.Clear(); _holders.Clear(); }

        public static void OnPeerLeft(byte peer)
        {
            var gone = new List<ENV_Rope>();
            foreach (var kv in _remote) if (kv.Value.Peer == peer) gone.Add(kv.Key);
            foreach (var r in gone) _remote.Remove(r);
            if (!Net.IsHost) return;
            var ids = new List<NetId>();
            foreach (var kv in _holders) if (kv.Value == peer) ids.Add(kv.Key);
            foreach (var id in ids)
            {
                _holders.Remove(id);
                Net.Send(new RopeHold { Id = id, Held = false, Peer = NetConst.InvalidPeer }, Target.Others);
            }
        }

        // ---------------- local grab / release ----------------

        /// <summary>CL_Handhold_Rope.Interact postfix (only the local player's hands call it).</summary>
        internal static void AfterGrab(CL_Handhold_Rope seg)
        {
            if (!Net.Active || Net.Suppressed || seg == null) return;
            var rope = RopeOf(seg);
            if (rope == null || _mine.ContainsKey(rope) || !StaticIds.TryGet(rope.transform, out var id)) return;
            var segs = rope.meshRoot != null ? rope.meshRoot.GetComponentsInChildren<CL_Handhold_Rope>(true) : new[] { seg };
            _mine[rope] = (id, segs);
            _remote.Remove(rope);            // we drive it now
            Grabs++;
            if (Net.IsHost)
            {
                _holders[id] = Net.LocalPeer;
                Net.Send(new RopeHold { Id = id, Held = true, Peer = Net.LocalPeer }, Target.Others);
            }
            else Net.Send(new RopeHold { Id = id, Held = true, Peer = Net.LocalPeer }, Target.Host);
        }

        internal static void Tick()
        {
            if (!Net.Active || _mine.Count == 0) return;
            bool sample = Time.time >= _nextSample;
            if (sample) _nextSample = Time.time + 1f / 15f;
            List<ENV_Rope> released = null;
            foreach (var kv in _mine)
            {
                var rope = kv.Key;
                if (rope == null || !StillHeld(kv.Value.segs)) { (released ?? (released = new List<ENV_Rope>())).Add(rope); continue; }
                if (!sample) continue;
                var rb = rope.GetTargetRigidbody();
                if (rb == null) continue;
                var m = new RopeSample { Id = kv.Value.id, LocalPos = rope.transform.InverseTransformPoint(rb.position), Vel = rope.transform.InverseTransformVector(rb.linearVelocity) };
                Net.Send(m, Net.IsHost ? Target.Others : Target.Host, Delivery.Unreliable);
                SamplesOut++;
            }
            if (released == null) return;
            foreach (var rope in released)
            {
                var id = _mine[rope].id;
                _mine.Remove(rope);
                if (Net.IsHost)
                {
                    if (_holders.TryGetValue(id, out var h) && h == Net.LocalPeer)
                    {
                        _holders.Remove(id);
                        Net.Send(new RopeHold { Id = id, Held = false, Peer = NetConst.InvalidPeer }, Target.Others);
                    }
                }
                else Net.Send(new RopeHold { Id = id, Held = false, Peer = Net.LocalPeer }, Target.Host);
            }
        }

        private static bool StillHeld(CL_Handhold_Rope[] segs)
        {
            if (segs == null) return false;
            foreach (var s in segs) if (s != null && s.GetHolding()) return true;
            return false;
        }

        // ---------------- network ----------------

        private static void OnHold(RopeHold m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (Net.IsHost)
            {
                var r = InteractScope.Resolve<ENV_Rope>(m.Id);
                if (r == null) return;
                if (m.Held)
                {
                    if (!InteractScope.InRange(ctx.Sender, r.transform.position, 40f)) return;
                    _holders[m.Id] = ctx.Sender;
                    _mine.Remove(r);                     // the newest grabber drives the weight
                    SetRemote(r, ctx.Sender);
                    Net.Send(new RopeHold { Id = m.Id, Held = true, Peer = ctx.Sender }, Target.Others);
                }
                else
                {
                    if (!_holders.TryGetValue(m.Id, out var h) || h != ctx.Sender) return;
                    _holders.Remove(m.Id);
                    _remote.Remove(r);
                    Net.Send(new RopeHold { Id = m.Id, Held = false, Peer = NetConst.InvalidPeer }, Target.Others);
                }
                return;
            }
            if (!ctx.FromHost) return;
            var rope = InteractScope.Resolve<ENV_Rope>(m.Id);
            if (rope == null) return;
            if (!m.Held || m.Peer == NetConst.InvalidPeer) { _remote.Remove(rope); return; }
            if (m.Peer == Net.LocalPeer) { _remote.Remove(rope); return; }
            _mine.Remove(rope);                          // someone grabbed after us: they drive it, we just hang on
            SetRemote(rope, m.Peer);
        }

        private static void SetRemote(ENV_Rope rope, byte peer)
        {
            if (!_remote.TryGetValue(rope, out var s)) _remote[rope] = s = new Remote();
            if (s.Peer != peer) s.Has = false;
            s.Peer = peer;
        }

        private static void OnSample(RopeSample m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Finite(m.LocalPos) || !Finite(m.Vel)) return;
            if (Net.IsHost)
            {
                if (!_holders.TryGetValue(m.Id, out var h) || h != ctx.Sender) return;
                Net.Send(m, Target.AllExcept(ctx.Sender), Delivery.Unreliable);
            }
            else if (!ctx.FromHost) return;
            var rope = InteractScope.Resolve<ENV_Rope>(m.Id);
            if (rope == null || _mine.ContainsKey(rope) || !_remote.TryGetValue(rope, out var s)) return;
            if (m.LocalPos.sqrMagnitude > 200f * 200f) return;
            s.LocalPos = m.LocalPos; s.Vel = m.Vel; s.Time = Time.time; s.Has = true;
            SamplesIn++;
        }

        private static bool Finite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        /// <summary>ENV_Rope.FixedUpdate prefix: pull the end weight of a remotely held rope to the holder's pose.</summary>
        internal static void BeforeRopeFixedUpdate(ENV_Rope rope)
        {
            if (_remote.Count == 0 || !_remote.TryGetValue(rope, out var s) || !s.Has) return;
            float age = Time.time - s.Time;
            if (age > 1f) return;                               // stale: simulate locally
            var rb = rope.GetTargetRigidbody();
            if (rb == null) return;
            var vel = rope.transform.TransformVector(s.Vel);
            var target = rope.transform.TransformPoint(s.LocalPos) + vel * Mathf.Min(age, 0.2f);
            rb.position = Vector3.Lerp(rb.position, target, 0.35f);
            rb.linearVelocity = vel;
        }

        public static string Describe() => $"ropes mine={_mine.Count} remote={_remote.Count} holders={_holders.Count} grabs={Grabs} samples out/in={SamplesOut}/{SamplesIn}";
    }
}
