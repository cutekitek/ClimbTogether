using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal struct RopeEnd
    {
        public bool Valid;
        public Vector3 Pos;
        public ushort Level;
        public RopeBody Body;
    }

    internal sealed class ChainLink
    {
        public const float JumpDistance = 4f;
        public const float ReelSpeed = 2.5f;
        public const float ReelLead = 0.5f;
        public const float StuckOver = 2.5f;
        public const float StuckSeconds = 3f;
        public const float DisagreeSeconds = 0.4f;
        public const float DisagreeLimit = 1f;
        public const float SendInterval = 0.1f;
        public const float UntangleInterval = 0.25f;
        public const float WeightGrace = 0.6f;

        public readonly byte A, B;
        public readonly RopePath Path = new RopePath();
        public bool Active;
        public float Extra;
        public RopeEnd EndA, EndB;
        public Vector3 VelA, VelB;
        public Vector3 PinchedAt;
        public float StretchPeak;
        public bool Taut;
        public int Loosened;
        public bool LeadsUp;
        private readonly RopeGrip[] _gripsA = new RopeGrip[2], _gripsB = new RopeGrip[2];

        private readonly List<Vector3> _world = new List<Vector3>();
        private readonly List<Vector3> _lastSent = new List<Vector3>();
        private List<RopeCorner> _hostCorners;
        private float _agreedAt, _hostAt, _stuckSince = -1f, _sentAt = -100f, _untangleAt, _weightedUntil;
        private bool _adoptNow, _freed;
        private bool _sendAll = true;

        public static bool DevTangle;
        public static int Resets, Adopted, Unstuck, Sent;

        public ChainLink(byte a, byte b)
        {
            A = a;
            B = b;
            _untangleAt = Time.time + UntangleInterval * (1f + (a * 3 + b) % 8 / 8f);
        }

        public bool Has(byte peer) => A == peer || B == peer;
        public bool Is(byte a, byte b) => A == a && B == b;
        public RopeGrip[] Grips(bool atA) => atA ? _gripsA : _gripsB;
        public byte Other(byte peer) => A == peer ? B : A;
        public float Over(float length) => Path.Length - length - Extra;
        public void Resend() => _sendAll = true;

        public void SetHost(List<RopeCorner> corners, bool freed)
        {
            _adoptNow |= freed;
            _hostCorners = corners;
            _hostAt = Time.time;
        }

        public void Shift(Vector3 by)
        {
            Path.Shift(by);
            EndA.Pos += by;
            EndB.Pos += by;
            for (int i = 0; i < _lastSent.Count; i++) _lastSent[i] += by;
        }

        public void Step(RopeEnd a, RopeEnd b, float length, float dt, bool simulate)
        {
            bool usable = a.Valid && b.Valid && AreaRules.SameArea(a.Level, b.Level);
            if (!usable) { Active = false; return; }
            bool jumped = Active && ((a.Pos - EndA.Pos).sqrMagnitude > JumpDistance * JumpDistance || (b.Pos - EndB.Pos).sqrMagnitude > JumpDistance * JumpDistance);
            if (!Active || jumped)
            {
                Active = true;
                Path.Reset(a.Pos, b.Pos);
                Extra = Mathf.Max(0f, Path.Length - length);
                VelA = VelB = Vector3.zero;
                StretchPeak = 0f;
                Taut = Extra > 0f;
                _stuckSince = -1f;
                _agreedAt = Time.time;
                _sendAll = true;
                Resets++;
                CtLog.Info($"[Chained] rope {A}-{B} {(jumped ? "restarted after a jump" : "tied")}: {Path.Length:0.0} m apart, {Extra:0.0} m to reel in");
            }
            else
            {
                float k = 1f - Mathf.Exp(-dt / 0.06f);
                VelA = Vector3.Lerp(VelA, (a.Pos - EndA.Pos) / dt, k);
                VelB = Vector3.Lerp(VelB, (b.Pos - EndB.Pos) / dt, k);
                if (simulate) Path.Update(a.Pos, b.Pos, dt);
                else Path.Follow(a.Pos, b.Pos);
            }
            EndA = a;
            EndB = b;
            if (Net.IsHost) Untangle();
            else Reconcile(simulate);
            Reel(length, dt);
            Unstick(length);
        }

        private void Untangle()
        {
            if (EndA.Body == RopeBody.Loose || EndB.Body == RopeBody.Loose) _weightedUntil = Time.time + WeightGrace;
            if (DevTangle) return;
            bool weighted = Time.time < _weightedUntil;
            if (Time.time < _untangleAt) { Path.SearchDetour(weighted); return; }
            _untangleAt = Time.time + UntangleInterval;
            if (!Path.Untangle(weighted)) return;
            Loosened++;
            _freed = _sendAll = true;
        }

        private void Reel(float length, float dt)
        {
            if (Extra <= 0f) return;
            float floor = Path.Length - length - ReelLead;
            Extra = Mathf.Max(0f, Mathf.Min(Extra, Mathf.Max(Extra - ReelSpeed * dt, floor)));
        }

        private void Unstick(float length)
        {
            if (Over(length) < StuckOver) { _stuckSince = -1f; return; }
            if (_stuckSince < 0f) { _stuckSince = Time.time; return; }
            if (Time.time - _stuckSince < StuckSeconds) return;
            _stuckSince = -1f;
            Unstuck++;
            CtLog.Info($"[Chained] rope {A}-{B} stuck {Over(length):0.0} m too long around {Path.Corners.Count} corner(s): straightened");
            Path.Reset(EndA.Pos, EndB.Pos);
            Extra = Mathf.Max(0f, Path.Length - length);
        }

        private void Reconcile(bool predicted)
        {
            if (_hostCorners == null) return;
            _world.Clear();
            foreach (var c in _hostCorners)
            {
                if (!LevelSpace.TryToWorld(c.Level, c.Local, out var w)) return;
                _world.Add(w);
            }
            if (Alike(_world, Path.Corners, 0.5f)) { _agreedAt = Time.time; _adoptNow = false; return; }
            float apart = Time.time - _agreedAt;
            if (predicted && !_adoptNow && (apart < DisagreeSeconds || apart < DisagreeLimit && Time.time - _hostAt < DisagreeSeconds)) return;
            Path.Adopt(_world);
            if (_adoptNow) Loosened++;
            _adoptNow = false;
            _agreedAt = Time.time;
            if (predicted) Adopted++;
        }

        private static bool Alike(List<Vector3> a, List<Vector3> b, float tolerance)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if ((a[i] - b[i]).sqrMagnitude > tolerance * tolerance) return false;
            return true;
        }

        public void HostSend()
        {
            if (!Active || Time.unscaledTime - _sentAt < SendInterval) return;
            if (!_sendAll && Alike(_lastSent, Path.Corners, 0.15f)) return;
            _sendAll = false;
            _sentAt = Time.unscaledTime;
            _lastSent.Clear();
            _lastSent.AddRange(Path.Corners);
            var list = new List<RopeCorner>(Path.Corners.Count);
            foreach (var c in Path.Corners)
            {
                ushort level = LevelSpace.ToLocal(c, out var local);
                list.Add(new RopeCorner { Level = level, Local = local });
            }
            Sent++;
            Net.Send(new ChainPathMsg { A = A, B = B, Corners = list, Freed = _freed }, Target.Others, Delivery.Reliable);
            _freed = false;
        }
    }
}
