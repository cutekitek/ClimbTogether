using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public readonly struct RopeKey : IEquatable<RopeKey>
    {
        public readonly NetId Id; public readonly byte Owner; public readonly uint Seq;
        public RopeKey(NetId id, byte owner, uint seq) { Id = id; Owner = owner; Seq = seq; }
        public bool Equals(RopeKey o) => Id.Equals(o.Id) && Owner == o.Owner && Seq == o.Seq;
        public override bool Equals(object o) => o is RopeKey k && Equals(k);
        public override int GetHashCode() => (int)Id.Value * 31 + Owner * 7919 + (int)Seq;
        public override string ToString() => Seq != 0 ? $"projectile {Owner}#{Seq}" : Id.ToString();
    }

    public static class Ropes
    {
        internal static readonly AccessTools.FieldRef<CL_Handhold_Rope, ENV_Rope> RopeOf = AccessTools.FieldRefAccess<CL_Handhold_Rope, ENV_Rope>("rope");

        private sealed class Remote { public byte Peer; public Vector3 LocalPos; public Vector3 Vel; public float Time; public bool Has; }

        private static readonly Dictionary<ENV_Rope, (RopeKey id, CL_Handhold_Rope[] segs)> _mine = new Dictionary<ENV_Rope, (RopeKey, CL_Handhold_Rope[])>();
        private static readonly Dictionary<ENV_Rope, Remote> _remote = new Dictionary<ENV_Rope, Remote>();
        private static readonly Dictionary<RopeKey, byte> _holders = new Dictionary<RopeKey, byte>();
        private static float _nextSample;

        public static int Grabs, SamplesOut, SamplesIn;

        public static void Init()
        {
            Net.On<RopeHold>(OnHold);
            Net.On<RopeSample>(OnSample);
        }

        public static void Reset() { _mine.Clear(); _remote.Clear(); _holders.Clear(); }
        internal static void Prune() => InteractScope.PruneDestroyed(_remote);

        public static void OnPeerLeft(byte peer)
        {
            var gone = new List<ENV_Rope>();
            foreach (var kv in _remote) if (kv.Value.Peer == peer) gone.Add(kv.Key);
            foreach (var r in gone) _remote.Remove(r);
            if (!Net.IsHost) return;
            var ids = new List<RopeKey>();
            foreach (var kv in _holders) if (kv.Value == peer) ids.Add(kv.Key);
            foreach (var id in ids)
            {
                _holders.Remove(id);
                Net.Send(Hold(id, false, NetConst.InvalidPeer), Target.Others);
            }
        }

        private static RopeHold Hold(RopeKey k, bool held, byte peer) => new RopeHold { Id = k.Id, Owner = k.Owner, Seq = k.Seq, Held = held, Peer = peer };

        private static bool TryKey(ENV_Rope rope, out RopeKey key)
        {
            key = default;
            var origin = rope.GetComponentInParent<Game.Entities.ProjectileOrigin>();
            if (origin != null && origin.Seq != 0) { key = new RopeKey(NetId.None, Net.LocalPeer, origin.Seq); return true; }
            var rep = rope.GetComponentInParent<Game.Entities.ProjectileReplica>();
            if (rep != null) { if (rep.Seq == 0) return false; key = new RopeKey(NetId.None, rep.Owner, rep.Seq); return true; }
            if (StaticIds.TryGet(rope.transform, out var id)) { key = new RopeKey(id, NetConst.InvalidPeer, 0); return true; }
            var no = rope.GetComponentInParent<NetObject>();
            if (no == null || !no.IsRegistered || !no.Id.IsDynamic) return false;
            key = new RopeKey(no.Id, NetConst.InvalidPeer, 0);
            return true;
        }

        private static ENV_Rope Resolve(RopeKey k)
        {
            if (k.Seq == 0 && k.Id.IsDynamic) return Replicator.TryGet(k.Id, out var no) && no != null ? no.GetComponentInChildren<ENV_Rope>() : null;
            if (k.Seq == 0) return InteractScope.Resolve<ENV_Rope>(k.Id);
            var p = Game.Entities.ProjectileSync.Find(k.Owner, k.Seq);
            return p != null ? p.GetComponentInChildren<ENV_Rope>() : null;
        }


        internal static void AfterGrab(CL_Handhold_Rope seg)
        {
            if (!Net.Active || Net.Suppressed || seg == null) return;
            var rope = RopeOf(seg);
            if (rope == null || _mine.ContainsKey(rope) || !TryKey(rope, out var id)) return;
            var segs = rope.meshRoot != null ? rope.meshRoot.GetComponentsInChildren<CL_Handhold_Rope>(true) : new[] { seg };
            _mine[rope] = (id, segs);
            _remote.Remove(rope);
            Grabs++;
            if (Net.IsHost)
            {
                _holders[id] = Net.LocalPeer;
                Net.Send(Hold(id, true, Net.LocalPeer), Target.Others);
            }
            else Net.Send(Hold(id, true, Net.LocalPeer), Target.Host);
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
                var m = new RopeSample { Id = kv.Value.id.Id, Owner = kv.Value.id.Owner, Seq = kv.Value.id.Seq, LocalPos = rope.transform.InverseTransformPoint(rb.position), Vel = rope.transform.InverseTransformVector(rb.linearVelocity) };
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
                        Net.Send(Hold(id, false, NetConst.InvalidPeer), Target.Others);
                    }
                }
                else Net.Send(Hold(id, false, Net.LocalPeer), Target.Host);
            }
        }

        private static bool StillHeld(CL_Handhold_Rope[] segs)
        {
            if (segs == null) return false;
            foreach (var s in segs) if (s != null && s.GetHolding()) return true;
            return false;
        }


        private static void OnHold(RopeHold m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var key = new RopeKey(m.Id, m.Owner, m.Seq);
            if (Net.IsHost)
            {
                var r = Resolve(key);
                if (r == null) return;
                if (m.Held)
                {
                    if (!InteractScope.InRange(ctx.Sender, r.transform.position, 40f)) return;
                    _holders[key] = ctx.Sender;
                    _mine.Remove(r);
                    SetRemote(r, ctx.Sender);
                    Net.Send(Hold(key, true, ctx.Sender), Target.Others);
                }
                else
                {
                    if (!_holders.TryGetValue(key, out var h) || h != ctx.Sender) return;
                    _holders.Remove(key);
                    _remote.Remove(r);
                    Net.Send(Hold(key, false, NetConst.InvalidPeer), Target.Others);
                }
                return;
            }
            if (!ctx.FromHost) return;
            var rope = Resolve(key);
            if (rope == null) return;
            if (!m.Held || m.Peer == NetConst.InvalidPeer) { _remote.Remove(rope); return; }
            if (m.Peer == Net.LocalPeer) { _remote.Remove(rope); return; }
            _mine.Remove(rope);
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
            var key = new RopeKey(m.Id, m.Owner, m.Seq);
            if (Net.IsHost)
            {
                if (!_holders.TryGetValue(key, out var h) || h != ctx.Sender) return;
                Net.Send(m, Target.AllExcept(ctx.Sender), Delivery.Unreliable);
            }
            else if (!ctx.FromHost) return;
            var rope = Resolve(key);
            if (rope == null || _mine.ContainsKey(rope) || !_remote.TryGetValue(rope, out var s)) return;
            if (m.LocalPos.sqrMagnitude > 200f * 200f) return;
            s.LocalPos = m.LocalPos; s.Vel = m.Vel; s.Time = Time.time; s.Has = true;
            SamplesIn++;
        }

        private static bool Finite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        internal static void BeforeRopeFixedUpdate(ENV_Rope rope)
        {
            if (_remote.Count == 0 || !_remote.TryGetValue(rope, out var s) || !s.Has) return;
            float age = Time.time - s.Time;
            if (age > 1f) return;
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
