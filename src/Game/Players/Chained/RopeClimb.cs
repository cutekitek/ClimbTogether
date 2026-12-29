using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal static class RopeClimb
    {
        private const float LeadsUpBy = 0.5f;
        private const float LeadsUpStill = 0.3f;
        private const float BodyBelowHand = 1.05f;
        private const float BodyAboveHand = 0.35f;
        private const float ClimbSpeed = 2.2f;
        private const float SettleSpeed = 3f;
        private const float MinArc = 0.3f;
        private const float SwingAccel = 8f;
        private const float SwingTopSpeed = 9f;
        private const float CalmRate = 0.8f;
        private const float ResendSeconds = 1f;
        private const float SteerPart = 0.5f;
        private const float LagLimit = 0.6f;
        private const float SlipAccel = 25f;
        private const float SlipSpeed = 1.6f;
        private const float LipNear = 0.9f;
        private const float LipClear = 0.1f;
        private const float BlockedRise = 0.6f;
        private const float SlipSink = 0.3f;
        private const float SlipMemory = 0.3f;
        private const float SlipRise = 0.35f;
        private const float MaxArc = 60f;

        private static readonly float[] SlipSides = { 0.15f, 0.3f, 0.5f, 0.8f, 1.1f };
        private static readonly ChainHold[] _held = new ChainHold[2];
        private static readonly List<Vector3> _line = new List<Vector3>();
        private static ChainLink _link;
        private static bool _atA;
        private static float _reach;
        private static bool _rising;
        private static Vector3 _slip;
        private static float _slipUntil, _slipSearchAt;
        private static float _sentAt;
        private static bool _sentAny;

        public static int Grabs, Slips;

        public static bool On(ChainLink l) => _link != null && _link == l;
        public static bool Slipping => _link != null && Time.time < _slipUntil;
        public static bool Holding => _link != null;

        public static void Reset()
        {
            _held[0] = _held[1] = null;
            _link = null;
            _rising = false;
            _slipUntil = _slipSearchAt = 0f;
            _sentAny = false;
        }

        public static bool Climbable(ChainLink l)
        {
            if (l == null || !l.Active) return false;
            if (On(l)) return true;
            bool atA = l.A == Net.LocalPeer;
            return l.LeadsUp = l.Path.Next(atA).y > l.Path.End(atA).y + (l.LeadsUp ? LeadsUpStill : LeadsUpBy);
        }

        public static bool RopeOnly(in GrabLinks l) =>
            (l.H0.Kind == GrabTarget.Rope || l.H1.Kind == GrabTarget.Rope) && !Other(l.H0) && !Other(l.H1);

        private static bool Other(GrabHand h) => h.Kind == GrabTarget.World || h.Kind == GrabTarget.Player;

        public static bool RopeOnly(byte peer) => ChainMath.TryGet(PlayerGrab.TableWithLocal(), peer, out var l) && RopeOnly(in l);

        public static bool RopeOnly(ENT_Player p)
        {
            bool rope = false;
            foreach (var h in p.hands)
            {
                if (ChainHold.Of(h) != null) rope = true;
                else if (PlayerGrab.Holding(h)) return false;
            }
            return rope;
        }

        public static bool HoldLine(ChainLink l, bool atA, List<Vector3> line)
        {
            line.Clear();
            if (!RopeView.Waist(atA ? l.B : l.A, out var far) || !RopeView.Centre(atA ? l.A : l.B, out var me)) return false;
            line.Add(far);
            var c = l.Path.Corners;
            for (int i = 0; i < c.Count; i++) line.Add(c[atA ? c.Count - 1 - i : i]);
            line.Add(me);
            return true;
        }

        public static float Length(List<Vector3> line)
        {
            float sum = 0f;
            for (int i = 1; i < line.Count; i++) sum += (line[i] - line[i - 1]).magnitude;
            return sum;
        }

        public static Vector3 PointAt(List<Vector3> line, float arc)
        {
            for (int i = 1; i < line.Count; i++)
            {
                Vector3 d = line[i] - line[i - 1];
                float len = d.magnitude;
                if (arc > len && i < line.Count - 1) { arc -= len; continue; }
                return line[i - 1] + (len < MinArc ? Vector3.down : d / len) * arc;
            }
            return line[line.Count - 1];
        }

        private static float ArcOf(List<Vector3> line, Vector3 p)
        {
            float best = float.MaxValue, at = 0f, before = 0f;
            for (int i = 1; i < line.Count; i++)
            {
                Vector3 d = line[i] - line[i - 1];
                float len = d.magnitude;
                float t = len < 1e-4f ? 0f : Mathf.Clamp(Vector3.Dot(p - line[i - 1], d) / len, 0f, len);
                float gap = len < 1e-4f ? (p - line[i]).sqrMagnitude : (p - line[i - 1] - d / len * t).sqrMagnitude;
                if (gap < best) { best = gap; at = before + t; }
                before += len;
            }
            return at;
        }

        public static void Step(ENT_Player p, List<ChainLink> links, float dt)
        {
            bool changed = false;
            for (int i = 0; i < 2; i++)
            {
                var hold = ChainHold.Of(p.hands[i]);
                if (hold != null && !Contains(links, hold.Link)) hold = null;
                if (hold == _held[i]) continue;
                changed = true;
                _held[i] = hold;
                foreach (var l in links) if (l.Has(Net.LocalPeer)) l.Grips(l.A == Net.LocalPeer)[i] = default;
                if (hold != null) Start(i, p.hands[i], hold);
            }
            if (_link != null && !Holds(0) && !Holds(1))
            {
                _link = null;
                for (int i = 0; i < 2 && _link == null; i++) if (_held[i] != null) Start(i, p.hands[i], _held[i]);
            }
            if (_link != null) Reach(p, dt);
            if (_link != null && _rising) SlipPast(p, dt); else _slipUntil = 0f;
            Swing(p, links, dt);
            if (changed || _link != null && Time.unscaledTime - _sentAt > ResendSeconds) Send();
        }

        private static bool Holds(int i) => _held[i] != null && _held[i].Link == _link;

        private static bool Contains(List<ChainLink> links, ChainLink l)
        {
            for (int i = 0; i < links.Count; i++) if (links[i] == l) return l.Active;
            return false;
        }

        private static void Start(int i, ENT_Player.Hand h, ChainHold hold)
        {
            var l = hold.Link;
            bool atA = l.A == Net.LocalPeer;
            if (!HoldLine(l, atA, _line)) return;
            float z = Mathf.Clamp01(h.holdPosition.z);
            h.holdPosition = Vector3.forward * z;
            float node = (hold.Index + z) / Mathf.Max(1, hold.Count - 1);
            float arc = ArcOf(_line, hold.transform.TransformPoint(h.holdPosition));
            float now = Length(_line);
            _reach = _link == l ? Mathf.Min(_reach, now + 0.1f) : now;
            _link = l;
            _atA = atA;
            l.Grips(atA)[i] = new RopeGrip { On = true, Material = atA ? 1f - node : node, Arc = arc };
            Grabs++;
        }

        private static bool TopArc(out float arc)
        {
            arc = float.MaxValue;
            foreach (var g in _link.Grips(_atA)) if (g.On) arc = Mathf.Min(arc, g.Arc);
            return arc < float.MaxValue;
        }

        private static void Reach(ENT_Player p, float dt)
        {
            if (!TopArc(out float top) || !HoldLine(_link, _atA, _line)) return;
            float low = top + BodyBelowHand, high = Mathf.Max(MinArc, top - BodyAboveHand);
            float want = SwingMode(p) ? 0f : Climb(p);
            _rising = want > 0f;
            if (want > 0f && _reach > high && Length(_line) - _reach < LagLimit) _reach = Mathf.Max(high, _reach - want * Speed(p) * dt);
            else if (want < 0f && _reach < low) _reach = Mathf.Min(low, _reach - want * Speed(p) * dt);
            else if (want == 0f && p.IsGrounded(false)) _reach = Mathf.Max(_reach, Length(_line));
            if (_reach < high) _reach = Mathf.MoveTowards(_reach, high, SettleSpeed * dt);
            if (_reach > low) _reach = Mathf.MoveTowards(_reach, low, SettleSpeed * dt);
        }

        private static float Climb(ENT_Player p)
        {
            float y = PlayerGrabPatches.InputAxis(p).y;
            if (Mathf.Abs(y) < 0.1f) return 0f;
            return Vector3.Dot(p.cam.transform.forward, Vector3.up) < -0.5f ? -y : y;
        }

        private static float Speed(ENT_Player p)
        {
            float load = GrabConfig.ClimbSlow && !Economy.CoopPerks.LegUp.IgnoreLoad ? ChainMath.ClimbFactor(PlayerGrab.LocalLoad) : 1f;
            return ClimbSpeed * load * (1f + p.curBuffs.GetBuff("addClimb")) / (1f + p.curBuffs.GetBuff("addSlow"));
        }

        public static Vector3 Heading(ENT_Player p, ChainLink l, bool atA, Vector3 inward)
        {
            var c = l.Path.Corners;
            if (!_rising || c.Count == 0) return inward;
            Vector3 me = l.Path.End(atA), lip = l.Path.Next(atA), flat = lip - me;
            flat.y = 0f;
            if (flat.magnitude > LipNear || me.y < lip.y - LipNear) return inward;
            if (me.y < lip.y + p.cCon.height * 0.5f + LipClear) return Vector3.up;
            Vector3 beyond = c.Count > 1 ? c[atA ? 1 : c.Count - 2] : l.Path.End(!atA);
            return (beyond - me).normalized;
        }

        private static void SlipPast(ENT_Player p, float dt)
        {
            ref Vector3 vel = ref PlayerGrabPatches.Vel(p);
            if (vel.y * PlayerGrab.VelScale > BlockedRise && p.cCon.velocity.y < BlockedRise * 0.5f)
            {
                vel.y = 0f;
                vel = Vector3.ClampMagnitude(vel, SlipSpeed / PlayerGrab.VelScale);
                if (Time.time >= _slipSearchAt && Over() > 0.05f)
                {
                    _slipSearchAt = Time.time + SlipMemory * 0.5f;
                    if (WayUp(p, out _slip)) { _slipUntil = Time.time + SlipMemory; Slips++; }
                }
            }
            if (!Slipping) return;
            vel.y = Mathf.Min(vel.y, -SlipSink / PlayerGrab.VelScale);
            if (Vector3.Dot(vel, _slip) * PlayerGrab.VelScale > SlipSpeed) return;
            vel += _slip * (SlipAccel * dt / PlayerGrab.VelScale);
        }

        private static bool WayUp(ENT_Player p, out Vector3 way)
        {
            way = default;
            Vector3 toRope = _link.Path.Next(_atA) - _link.Path.End(_atA);
            toRope.y = 0f;
            foreach (float side in SlipSides)
            {
                float best = float.MinValue;
                for (int i = 0; i < 12; i++)
                {
                    Vector3 dir = Quaternion.Euler(0f, i * 30f, 0f) * Vector3.forward;
                    if (!Free(p, dir * side) || !Free(p, dir * side + Vector3.up * SlipRise)) continue;
                    float score = Vector3.Dot(dir, toRope);
                    if (score <= best) continue;
                    best = score;
                    way = dir;
                }
                if (best > float.MinValue) return true;
            }
            return false;
        }

        private static bool Free(ENT_Player p, Vector3 by)
        {
            float radius = p.cCon.radius, half = Mathf.Max(0f, p.cCon.height * 0.5f - radius);
            Vector3 at = p.transform.position + p.cCon.center + by;
            return !Physics.CheckCapsule(at + Vector3.up * half, at - Vector3.up * half, radius, RopeSolids.Mask(), QueryTriggerInteraction.Ignore);
        }

        public static float Over() => HoldLine(_link, _atA, _line) ? Length(_line) - _reach : 0f;

        private static bool SwingMode(ENT_Player p)
        {
            var s = SettingsManager.settings;
            if (s.directionalSwing) return Mathf.Abs(Vector3.Dot(p.cam.transform.forward, Vector3.up)) < 0.5f;
            return InputManager.GetButton("Sprint").Pressed != s.inverseRopeSwing;
        }

        private static void Swing(ENT_Player p, List<ChainLink> links, float dt)
        {
            if (p.IsGrounded(false) || p.IsSwimming() || p.IsHanging() && !RopeOnly(p)) return;
            foreach (var l in links)
            {
                if (!l.Active || !l.Has(Net.LocalPeer)) continue;
                bool atA = l.A == Net.LocalPeer;
                Vector3 up = l.Path.Next(atA) - l.Path.End(atA);
                if (up.y < LeadsUpBy || (On(l) ? Over() : l.Over(Chain.Length)) < -0.1f) continue;
                up.Normalize();
                ref Vector3 vel = ref PlayerGrabPatches.Vel(p);
                var input = PlayerGrabPatches.InputAxis(p);
                bool climbing = On(l) && !SwingMode(p);
                if (climbing) input = new Vector3(input.x * SteerPart, 0f, 0f);
                if (input.sqrMagnitude < 0.01f)
                {
                    if (On(l)) vel -= Vector3.ProjectOnPlane(vel, up) * (1f - Mathf.Exp(-CalmRate * dt));
                    return;
                }
                Vector3 push = Vector3.ProjectOnPlane(p.transform.forward * input.y + p.transform.right * input.x, up);
                if (push.sqrMagnitude < 1e-4f) return;
                push.Normalize();
                float accel = SwingAccel * (climbing ? SteerPart : 1f);
                if (Vector3.Dot(vel, push) * PlayerGrab.VelScale < SwingTopSpeed) vel += push * (accel * dt / PlayerGrab.VelScale);
                return;
            }
        }

        private static void Send()
        {
            if (_link == null && !_sentAny) return;
            _sentAt = Time.unscaledTime;
            _sentAny = _link != null;
            var m = new ChainHoldMsg();
            if (_link != null)
            {
                var g = _link.Grips(_atA);
                m.Other = _link.Other(Net.LocalPeer);
                m.On0 = g[0].On; m.Material0 = g[0].Material; m.Arc0 = g[0].Arc;
                m.On1 = g[1].On; m.Material1 = g[1].Material; m.Arc1 = g[1].Arc;
            }
            Net.Send(m, Target.Others, Delivery.Reliable);
        }

        public static void OnHold(ChainHoldMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            foreach (var l in Chain.Links)
            {
                if (!l.Has(ctx.Sender)) continue;
                bool mine = l.Other(ctx.Sender) == m.Other;
                var g = l.Grips(l.A == ctx.Sender);
                g[0] = mine && m.On0 ? Grip(m.Material0, m.Arc0) : default;
                g[1] = mine && m.On1 ? Grip(m.Material1, m.Arc1) : default;
            }
        }

        private static RopeGrip Grip(float material, float arc) =>
            Finite.Ok(material) && Finite.Ok(arc) ? new RopeGrip { On = true, Material = Mathf.Clamp01(material), Arc = Mathf.Clamp(arc, 0f, MaxArc) } : default;

        public static string Describe()
        {
            if (_link == null || !TopArc(out float top)) return $"climb=no grabs={Grabs}";
            return $"climb={(_held[0] != null ? "L" : "")}{(_held[1] != null ? "R" : "")} hand={top:0.00} reach={_reach:0.00} over={Over():0.00} grabs={Grabs} slips={Slips}";
        }
    }
}
