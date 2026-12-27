using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using ClimbTogether.Game.Economy.CoopPerks;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    public sealed class ChainedModule : CtModule
    {
        public override string Name => "Chained";
        public override int Order => 12;

        public override void Init() => Chain.Init();
        public override void Update() => Chain.Update();
        public override void FixedUpdate() => Chain.FixedUpdate();
        public override void LateUpdate() => Chain.LateUpdate();
        public override void OnSceneLoaded(string sceneName) => Chain.Reset();
        public override void OnSessionStarted() => Chain.Reset();
        public override void OnSessionEnded(string reason) => Chain.Reset();
        public override void OnPeerJoined(NetPeerInfo peer) => Chain.HostResend();
    }

    internal static class Chain
    {
        private const string BreakDeath = "ropebreak";

        private static ConfigEntry<float> _length;

        private static readonly List<byte> _known = new List<byte>();
        private static readonly List<byte> _order = new List<byte>();
        private static readonly List<byte> _tied = new List<byte>();
        private static readonly List<byte> _present = new List<byte>();
        private static readonly List<ChainLink> _links = new List<ChainLink>();
        private static readonly List<ChainLink> _old = new List<ChainLink>();
        private static readonly HashSet<byte> _cuts = new HashSet<byte>();
        private static readonly List<ChainLink> _pinched = new List<ChainLink>();
        private static uint _cutMask;
        private static bool _hostDirty;
        private static float _offset;
        private static float _steppedAt = -1f;

        internal static bool? DevForce;
        internal static float DevLength;

        internal static int Breaks;

        public static bool Enabled { get; private set; }
        public static float Length { get; private set; } = ChainedRules.DefaultLength;
        public static IReadOnlyList<ChainLink> Links => _links;

        public static void Init()
        {
            _length = ConfigKeys.Bind(ConfigKeys.Players, "ChainRopeLength", ChainedRules.DefaultLength, new ConfigDescription(
                "Length in metres of the rope between two neighbours in the Chained Together binding (the host's setting decides for the session).",
                new AcceptableValueRange<float>(ChainedRules.MinLength, ChainedRules.MaxLength)));
            Net.On<ChainTableMsg>(OnTable);
            Net.On<ChainPathMsg>(OnPath);
            Net.On<ChainBreakMsg>(OnBreak);
            Diagnostics.Register("Chained", Describe);
        }

        public static void Reset()
        {
            Enabled = false;
            _order.Clear();
            _tied.Clear();
            _links.Clear();
            _cuts.Clear();
            _cutMask = 0;
            DoorPinch.Reset();
            RopeWeight.Reset();
            _hostDirty = true;
            _steppedAt = -1f;
            RopeSolids.Reset();
            RopeView.Clear();
        }

        public static void HostResend()
        {
            _hostDirty = true;
            foreach (var l in _links) l.Resend();
        }

        public static void Update()
        {
            if (Net.IsHost) HostTable();
        }

        public static void LateUpdate()
        {
            if (Enabled && Net.Active) RopeView.Draw(_links, Length);
            else RopeView.Clear();
        }

        private static float HostLength() => DevLength > 0f ? DevLength : Mathf.Clamp(_length != null ? _length.Value : ChainedRules.DefaultLength, ChainedRules.MinLength, ChainedRules.MaxLength);

        private static bool HostWants()
        {
            if (ENT_Player.playerObject == null || CL_GameManager.gMan == null) return false;
            return DevForce ?? CL_GameManager.HasActiveFlag(CoopPerkIds.ChainedFlag);
        }

        private static void HostTable()
        {
            bool on = HostWants();
            float length = HostLength();
            _known.Clear();
            foreach (var p in Net.Peers) _known.Add(p.Id);
            ChainedRules.Arrange(_order, _known, _cuts);
            _present.Clear();
            if (on)
                foreach (byte peer in _order)
                    if (InPlay(peer)) _present.Add(peer);
            if (!on) _cuts.Clear();
            foreach (byte peer in _present)
                if (!_tied.Contains(peer)) ChainedRules.Retie(_order, _present, _cuts, peer);
            uint cutMask = ChainedRules.CutMask(_order, _present, _cuts);
            bool changed = on != Enabled || length != Length || cutMask != _cutMask || !ChainedRules.Same(_present, _tied);
            if (!changed && !_hostDirty) return;
            _hostDirty = false;
            Apply(on, length, _present, cutMask);
            Net.Send(new ChainTableMsg { Enabled = on, Length = length, Order = new List<byte>(_tied), Cuts = _cutMask }, Target.Others, Delivery.Reliable);
            foreach (var l in _links) l.Resend();
        }

        private static bool InPlay(byte peer)
        {
            var e = PlayerRegistry.Get(peer);
            if (e == null || !e.Alive) return false;
            return peer == Net.LocalPeer || RemotePlayers.All.TryGetValue(peer, out var rp) && rp.HasState && !rp.PoseDead;
        }

        private static void OnTable(ChainTableMsg m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || m.Order == null) return;
            if (!Finite.Ok(m.Length)) return;
            Apply(m.Enabled, Mathf.Clamp(m.Length, ChainedRules.MinLength, ChainedRules.MaxLength), m.Order, m.Cuts);
        }

        private static void Apply(bool on, float length, List<byte> order, uint cutMask)
        {
            if (on != Enabled || cutMask != _cutMask || !ChainedRules.Same(order, _tied))
                CtLog.Info($"[Chained] {(on ? $"on, {length:0.0} m, order {Show(order, cutMask)}" : "off")}");
            _cutMask = cutMask;
            if (!on) RopeWeight.Reset();
            Enabled = on;
            Length = length;
            if (!ReferenceEquals(order, _tied)) { _tied.Clear(); _tied.AddRange(order); }
            _old.Clear();
            _old.AddRange(_links);
            _links.Clear();
            for (int i = 0; on && i + 1 < _tied.Count; i++)
            {
                if ((cutMask & 1u << i) != 0) continue;
                byte a = _tied[i], b = _tied[i + 1];
                _links.Add(_old.Find(l => l.Is(a, b)) ?? new ChainLink(a, b));
            }
            _old.Clear();
        }

        private static string Show(List<byte> order, uint cutMask)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < order.Count; i++)
            {
                if (i > 0) sb.Append((cutMask & 1u << i - 1) != 0 ? " / " : "-");
                sb.Append(order[i]);
            }
            return sb.ToString();
        }

        private static bool Tied(byte peer)
        {
            foreach (var l in _links) if (l.Has(peer)) return true;
            return false;
        }

        private static void HostBreaks()
        {
            _pinched.Clear();
            DoorPinch.Tick(_links, _pinched);
            if (_pinched.Count == 0) return;
            foreach (var l in _pinched) _cuts.Add(l.A);
            HostTable();
            foreach (var l in _pinched)
            {
                ushort level = LevelSpace.ToLocal(l.PinchedAt, out var local);
                Net.Send(new ChainBreakMsg { A = l.A, B = l.B, LoneA = !Tied(l.A), LoneB = !Tied(l.B), At = new RopeCorner { Level = level, Local = local } }, Target.All, Delivery.Reliable);
            }
            _pinched.Clear();
        }

        private static void OnBreak(ChainBreakMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            Breaks++;
            byte me = Net.LocalPeer;
            CtLog.Info($"[Chained] rope {m.A}-{m.B} broken by a door (left alone: {(m.LoneA ? m.A + " " : "")}{(m.LoneB ? m.B + " " : "")})");
            if (m.A != me && m.B != me) return;
            var p = ENT_Player.playerObject;
            if (p == null || p.dead) return;
            if (m.A == me ? m.LoneA : m.LoneB) p.Kill(BreakDeath);
            else TipText.Show("A door cut your rope");
        }

        private static void OnPath(ChainPathMsg m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || m.Corners == null) return;
            foreach (var l in _links) if (l.Is(m.A, m.B)) { l.SetHost(m.Corners); return; }
        }

        public static void FixedUpdate()
        {
            if (!Enabled || !Net.Active) return;
            if (Time.fixedTime - _steppedAt >= Time.fixedDeltaTime * 1.5f) Step(ENT_Player.playerObject);
            if (Net.IsHost) HostBreaks();
        }

        private static void Step(ENT_Player p)
        {
            _steppedAt = Time.fixedTime;
            float offset = LevelSpace.WorldOffset().y;
            if (offset != _offset)
            {
                var by = Vector3.up * (offset - _offset);
                _offset = offset;
                foreach (var l in _links) l.Shift(by);
            }
            byte me = Net.LocalPeer;
            foreach (var l in _links)
            {
                l.Step(EndOf(l.A, p), EndOf(l.B, p), Length, Time.fixedDeltaTime, Net.IsHost || l.Has(me));
                if (Net.IsHost) l.HostSend();
            }
            RopeWeight.Step(_links, Length, Time.fixedDeltaTime);
        }

        private static RopeEnd EndOf(byte peer, ENT_Player p)
        {
            var end = new RopeEnd();
            var e = PlayerRegistry.Get(peer);
            if (e == null) return end;
            end.Level = e.Level;
            if (peer == Net.LocalPeer)
            {
                if (Spectator.IsOutOfPlay(p) || p.noclip) return end;
                end.Valid = true;
                end.Pos = p.transform.position;
                end.Body = p.IsMoveLocked() ? RopeBody.Fixed : p.IsHanging() ? RopeBody.Gripping : p.IsGrounded(false) || p.IsSwimming() ? RopeBody.Standing : RopeBody.Loose;
                return end;
            }
            if (!e.Alive || !RemotePlayers.All.TryGetValue(peer, out var rp) || rp.PoseDead || !RemotePlayers.TryAhead(rp, out end.Pos)) return end;
            end.Valid = true;
            var s = rp.Current;
            end.Body = s.Has(PoseFlags.Locked) ? RopeBody.Fixed : s.Has(PoseFlags.Hanging) ? RopeBody.Gripping : s.Has(PoseFlags.Grounded) || s.Has(PoseFlags.Swim) ? RopeBody.Standing : RopeBody.Loose;
            return end;
        }

        internal static void AfterMovement(ENT_Player p)
        {
            if (!Enabled || !Net.Active || p != ENT_Player.playerObject) return;
            Step(p);
            if (!PlayerGrabPatches.IsLocalLive(p) || p.IsMoveLocked()) return;
            byte me = Net.LocalPeer;
            foreach (var l in _links)
            {
                if (!l.Active || !l.Has(me)) continue;
                RopeWeight.Yank(p, l, l.A == me, Length, Time.fixedDeltaTime);
                RopePull.Apply(p, l, l.A == me, Length);
            }
        }

        public static string Describe()
        {
            if (!Enabled) return "off";
            var sb = new StringBuilder();
            sb.Append($"on {Length:0.0} m order={Show(_tied, _cutMask)}");
            foreach (var l in _links)
                sb.Append($" [{l.A}-{l.B} {(l.Active ? "" : "suspended ")}path={l.Path.Length:0.00} over={l.Over(Length):0.00} extra={l.Extra:0.00} corners={l.Path.Corners.Count} {l.EndA.Body}/{l.EndB.Body} {RopeView.Describe(l)}]");
            sb.Append($" wraps={RopePath.Wraps}/{RopePath.Unwraps} slides={RopePath.Slides} failed={RopePath.Failures} resets={ChainLink.Resets} adopted={ChainLink.Adopted} unstuck={ChainLink.Unstuck} sent={ChainLink.Sent} casts={RopeSolids.Casts} ignored={RopeSolids.Ignored} maxOver={RopePull.MaxOver:0.00} doors={DoorPinch.Watched}/{DoorPinch.Tested} pinches={DoorPinch.Pinches} breaks={Breaks} {RopeWeight.Describe()}");
            return sb.ToString();
        }
    }
}
