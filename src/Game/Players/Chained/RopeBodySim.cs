using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal struct RopePin
    {
        public float Along;
        public Vector3 Pos;
    }

    internal sealed class RopeBodySim
    {
        public const float Radius = 0.045f;
        private const float NodeSpacing = 0.35f;
        private const int MaxNodes = 64;
        private const float StepSeconds = 0.02f;
        private const int MaxStepsPerFrame = 3;
        private const int Iterations = 24;
        private const float Gravity = 9.81f;
        private const float Damping = 0.985f;
        private const float Friction = 0.55f;
        private const float MaxMove = 0.5f;
        private const float JumpDistance = 3f;
        private const int BlockedLimit = 4;
        private const float SlipSeconds = 0.35f;
        private const float SlipPull = 0.18f;
        private const float CalmMove = 0.0015f;
        private const float CalmSeconds = 0.5f;
        private const float SleepSeconds = 2f;
        private const float WakeMove = 0.004f;

        private Vector3[] _pos = new Vector3[0], _prev, _before, _shown, _swept, _mark;
        private int[] _blocked;
        private float _time, _slip, _calm, _sleep, _restLength;
        private int _probe, _tick;
        private readonly List<Vector3> _seen = new List<Vector3>();
        private Vector3 _lastA, _lastB;

        public int Count => _pos.Length;
        public Vector3[] Shown => _shown;
        public float Lowest { get; private set; }
        private int _stride = 1;
        public int Stride
        {
            get => _stride;
            set { if (value < _stride) Wake(); _stride = value; }
        }
        public static int Steps, Slept, Wakes;
        public float Motion { get; private set; }

        public void SlipFree()
        {
            _slip = SlipSeconds;
            Wake();
        }

        private void Wake() => _sleep = _calm = 0f;

        public void Shift(Vector3 by)
        {
            for (int i = 0; i < _pos.Length; i++) { _pos[i] += by; _prev[i] += by; _before[i] += by; _shown[i] += by; _swept[i] += by; _mark[i] += by; }
            for (int i = 0; i < _seen.Count; i++) _seen[i] += by;
            _lastA += by;
            _lastB += by;
        }

        public void Update(List<Vector3> line, List<RopePin> pins, float slackLength, float baseLength, float dt)
        {
            Vector3 a = line[0], b = line[line.Count - 1];
            float taut = 0f;
            for (int i = 1; i < line.Count; i++) taut += (line[i] - line[i - 1]).magnitude;
            int count = Mathf.Clamp(Mathf.CeilToInt(baseLength / NodeSpacing) + 1, 4, MaxNodes);
            if (count != _pos.Length || Far(a, _lastA) || Far(b, _lastB)) Restart(line, taut, count);
            _lastA = a;
            _lastB = b;
            float rest = Mathf.Max(slackLength, taut) / (count - 1);
            if (Disturbed(line, pins, rest)) { Wake(); Wakes++; }
            if (_sleep > 0f)
            {
                _sleep -= dt;
                Slept++;
                _shown[0] = a;
                _shown[count - 1] = b;
                return;
            }
            _time = Mathf.Min(_time + dt, StepSeconds * MaxStepsPerFrame);
            while (_time >= StepSeconds)
            {
                _time -= StepSeconds;
                System.Array.Copy(_pos, _before, count);
                Step(line, pins, taut, rest);
                Steps++;
                Settle(count);
            }
            float k = _time / StepSeconds;
            Lowest = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                _shown[i] = Vector3.Lerp(_before[i], _pos[i], k);
                Lowest = Mathf.Min(Lowest, _shown[i].y);
            }
            _shown[0] = a;
            _shown[count - 1] = b;
        }

        private bool Disturbed(List<Vector3> line, List<RopePin> pins, float rest)
        {
            int count = line.Count + pins.Count;
            bool moved = _seen.Count != count || Mathf.Abs(rest - _restLength) > 1e-4f;
            for (int i = 0; !moved && i < count; i++) moved = (Seen(line, pins, i) - _seen[i]).sqrMagnitude > WakeMove * WakeMove;
            if (!moved) return false;
            _restLength = rest;
            _seen.Clear();
            for (int i = 0; i < count; i++) _seen.Add(Seen(line, pins, i));
            return true;
        }

        private static Vector3 Seen(List<Vector3> line, List<RopePin> pins, int i) => i < line.Count ? line[i] : pins[i - line.Count].Pos;

        private void Settle(int count)
        {
            if (_tick != 0) return;
            float most = 0f, calm = CalmMove * _stride;
            for (int i = 1; i < count - 1; i++) most = Mathf.Max(most, (_pos[i] - _mark[i]).sqrMagnitude);
            System.Array.Copy(_pos, _mark, count);
            Motion = Mathf.Sqrt(most);
            _calm = most < calm * calm ? _calm + StepSeconds * _stride : 0f;
            if (_calm < CalmSeconds) return;
            _calm = CalmSeconds * 0.5f;
            _sleep = SleepSeconds;
        }

        private static bool Far(Vector3 p, Vector3 q) => (p - q).sqrMagnitude > JumpDistance * JumpDistance;

        private void Restart(List<Vector3> line, float taut, int count)
        {
            _pos = new Vector3[count];
            _blocked = new int[count];
            for (int i = 0; i < count; i++) _pos[i] = At(line, taut * i / (count - 1));
            _prev = (Vector3[])_pos.Clone();
            _before = (Vector3[])_pos.Clone();
            _shown = (Vector3[])_pos.Clone();
            _swept = (Vector3[])_pos.Clone();
            _mark = (Vector3[])_pos.Clone();
            _time = 0f;
            Wake();
        }

        private static Vector3 At(List<Vector3> line, float along)
        {
            for (int i = 1; i < line.Count; i++)
            {
                float len = (line[i] - line[i - 1]).magnitude;
                if (along <= len || i == line.Count - 1) return len < 1e-5f ? line[i] : Vector3.Lerp(line[i - 1], line[i], along / len);
                along -= len;
            }
            return line[line.Count - 1];
        }

        private void Step(List<Vector3> line, List<RopePin> pins, float taut, float rest)
        {
            int last = _pos.Length - 1;
            if (_slip > 0f)
            {
                _slip -= StepSeconds;
                for (int i = 0; i <= last; i++) _swept[i] = _prev[i] = _pos[i] = Vector3.Lerp(_pos[i], At(line, taut * i / last), i == 0 || i == last ? 1f : SlipPull);
                return;
            }
            Vector3 fall = Vector3.down * (Gravity * StepSeconds * StepSeconds);
            for (int i = 1; i < last; i++)
            {
                Vector3 move = Vector3.ClampMagnitude((_pos[i] - _prev[i]) * Damping, MaxMove);
                _prev[i] = _pos[i];
                _pos[i] += move + fall;
            }
            for (int pass = 0; pass < Iterations; pass++)
            {
                _pos[0] = line[0];
                _pos[last] = line[line.Count - 1];
                if ((pass & 1) == 0) for (int i = 0; i < last; i++) Hold(i, rest, last);
                else for (int i = last - 1; i >= 0; i--) Hold(i, rest, last);
                HoldPins(pins);
            }
            _pos[0] = line[0];
            _pos[last] = line[line.Count - 1];
            _tick = (_tick + 1) % _stride;
            for (int i = 1 + _tick; i < last; i += _stride) Collide(i);
            if (_tick == 0) for (int n = 0; n < 2; n++) Free(line, taut);
        }

        private void Hold(int i, float rest, int last)
        {
            Vector3 d = _pos[i + 1] - _pos[i];
            float len = d.magnitude;
            if (len <= rest || len < 1e-5f) return;
            float wa = i == 0 ? 0f : 1f, wb = i + 1 == last ? 0f : 1f;
            if (wa + wb <= 0f) return;
            Vector3 fix = d * ((len - rest) / len / (wa + wb));
            _pos[i] += fix * wa;
            _pos[i + 1] -= fix * wb;
        }

        private void HoldPins(List<RopePin> pins)
        {
            int last = _pos.Length - 1;
            foreach (var pin in pins)
            {
                float at = Mathf.Clamp(pin.Along * last, 1f, last - 1.001f);
                int i = (int)at;
                float w = at - i, u = 1f - w;
                Vector3 off = (pin.Pos - (_pos[i] * u + _pos[i + 1] * w)) / (u * u + w * w);
                _pos[i] += off * u;
                _pos[i + 1] += off * w;
            }
        }

        private void Collide(int i)
        {
            Vector3 from = _swept[i], to = _pos[i], move = to - from;
            float len = move.magnitude;
            bool touched = false;
            Vector3 normal = Vector3.up;
            if (len > 1e-5f && RopeSolids.Hit(from, to + move * (Radius / len), out var hit)) touched = Push(ref to, hit, ref normal);
            if (!touched && RopeSolids.Hit(to, to + Vector3.down * Radius, out hit)) touched = Push(ref to, hit, ref normal);
            _swept[i] = to;
            if (!touched) return;
            _pos[i] = to;
            _prev[i] = to - Vector3.ProjectOnPlane(to - _prev[i], normal) * Friction;
        }

        private static bool Push(ref Vector3 p, RaycastHit hit, ref Vector3 normal)
        {
            float gap = Vector3.Dot(p - hit.point, hit.normal);
            if (gap >= Radius) return false;
            p += hit.normal * (Radius - gap);
            normal = hit.normal;
            return true;
        }

        private void Free(List<Vector3> line, float taut)
        {
            int last = _pos.Length - 1;
            _probe = _probe % (last - 1) + 1;
            Vector3 safe = At(line, taut * _probe / last);
            if (!RopeSolids.Hit(safe, _pos[_probe], out var hit)) { _blocked[_probe] = 0; return; }
            if (++_blocked[_probe] < BlockedLimit) return;
            _blocked[_probe] = 0;
            _pos[_probe] = _prev[_probe] = _swept[_probe] = hit.point + hit.normal * Radius;
        }
    }
}
