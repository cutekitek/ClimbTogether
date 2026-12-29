using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal sealed class RopePath
    {
        public const int MaxCorners = 12;
        private const float SweepStep = 0.25f;
        private const float ClearMemory = 3f;
        private const float RepairAfter = 0.25f;
        private const float WorthIt = 0.15f;
        private const float FullTurn = 260f;
        private const int AgreeTimes = 2;
        private const int SearchesPerStep = 2;
        private const float RestSeconds = 2f;
        private const float StillWithin = 0.05f;
        private const float RetrySeconds = 0.1f;
        private const float SlideSpeed = 2f;
        private const float SlideFriction = 0.25f;

        private static readonly float[] Pushes = { 0.06f, 0.12f, 0.2f };
        private static readonly float[] Detours = { 0.1f, 0.25f, 0.5f, 0.9f, 1.4f };
        private static readonly float[] Fan = { 0.25f, 0.5f, 0.75f };

        public readonly List<Vector3> Corners = new List<Vector3>();
        private Vector3 _a, _b, _clearA, _clearB;
        private int _middle, _agreed;
        private float _blocked;
        private int _pair, _ring, _tried, _from, _to;
        private bool _shortcut, _found, _restWeighted;
        private Vector3 _via;
        private float _restUntil;
        private readonly List<Vector3> _rest = new List<Vector3>();
        private Vector3 _failedAt, _failedTo;
        private float _retryAt;
        private static int _budget;

        public static int Wraps, Unwraps, Failures, Slides, Repairs, Untangles;

        public float Length { get; private set; }

        public Vector3 End(bool atA) => atA ? _a : _b;
        public Vector3 Next(bool atA) => Corners.Count == 0 ? (atA ? _b : _a) : atA ? Corners[0] : Corners[Corners.Count - 1];

        public void Reset(Vector3 a, Vector3 b)
        {
            Corners.Clear();
            _a = _clearA = a;
            _b = _clearB = b;
            Measure();
        }

        public void Adopt(List<Vector3> corners)
        {
            Corners.Clear();
            Corners.AddRange(corners);
            _clearA = _a;
            _clearB = _b;
            Measure();
        }

        public void Shift(Vector3 by)
        {
            _a += by; _b += by; _clearA += by; _clearB += by;
            _failedAt += by; _failedTo += by; _via += by;
            for (int i = 0; i < Corners.Count; i++) Corners[i] += by;
            for (int i = 0; i < _rest.Count; i++) _rest[i] += by;
        }

        public void Update(Vector3 a, Vector3 b, float dt)
        {
            MoveEnd(true, a);
            MoveEnd(false, b);
            Repair(dt);
            Unwrap(true);
            Unwrap(false);
            Tidy(dt);
            Measure();
        }

        public void Follow(Vector3 a, Vector3 b)
        {
            _a = _clearA = a;
            _b = _clearB = b;
            Measure();
        }

        private void Measure()
        {
            float sum = 0f;
            Vector3 at = _a;
            foreach (var c in Corners) { sum += (c - at).magnitude; at = c; }
            Length = sum + (_b - at).magnitude;
        }

        private void MoveEnd(bool atA, Vector3 to)
        {
            Vector3 from = atA ? _a : _b;
            float dist = (to - from).magnitude;
            int steps = Mathf.Clamp(Mathf.CeilToInt(dist / SweepStep), 1, 16);
            Vector3 clear = atA ? _clearA : _clearB;
            for (int i = 1; i <= steps; i++) Wrap(atA, ref clear, Vector3.Lerp(from, to, i / (float)steps));
            if ((to - clear).sqrMagnitude > ClearMemory * ClearMemory) clear = to;
            if (atA) { _a = to; _clearA = clear; } else { _b = to; _clearB = clear; }
        }

        private void Wrap(bool atA, ref Vector3 clear, Vector3 p)
        {
            for (int guard = 0; guard < 4; guard++)
            {
                Vector3 n = Next(atA);
                if (RopeSolids.Clear(n, p)) { clear = p; return; }
                if (Corners.Count >= MaxCorners || GaveUp(n, p) || !RopeSolids.Clear(n, clear)) return;
                Vector3 lo = clear, hi = p;
                for (int i = 0; i < 10; i++)
                {
                    Vector3 mid = (lo + hi) * 0.5f;
                    if (RopeSolids.Clear(n, mid)) lo = mid; else hi = mid;
                }
                if (!TryCorner(n, lo, hi, clear - p, out var c))
                {
                    Failures++;
                    _failedAt = p;
                    _failedTo = n;
                    _retryAt = Time.time + RetrySeconds;
                    return;
                }
                AddCorner(atA, c);
                Wraps++;
                clear = lo;
            }
        }

        private bool GaveUp(Vector3 n, Vector3 p) =>
            Time.time < _retryAt && (p - _failedAt).sqrMagnitude < StillWithin * StillWithin && (n - _failedTo).sqrMagnitude < StillWithin * StillWithin;

        private void AddCorner(bool atA, Vector3 c)
        {
            if (atA) Corners.Insert(0, c); else Corners.Add(c);
        }

        private static bool TryCorner(Vector3 n, Vector3 lo, Vector3 hi, Vector3 back, out Vector3 corner)
        {
            corner = default;
            bool there = RopeSolids.Hit(n, hi, out var h1), here = RopeSolids.Hit(hi, n, out var h2);
            if (!there && !here) return false;
            if (!there) h1 = h2;
            if (!here) h2 = h1;
            Vector3 along = (hi - n).normalized;
            Vector3 outward = Vector3.ProjectOnPlane(back, along).normalized;
            Vector3 normals = Vector3.ProjectOnPlane(h1.normal + h2.normal, along).normalized;
            Vector3 dir = (outward + normals).sqrMagnitude > 0.05f ? (outward + normals).normalized : outward;
            if (dir == Vector3.zero) return false;
            Vector3 middle = (h1.point + h2.point) * 0.5f;
            bool thin = (h1.point - h2.point).sqrMagnitude < 0.25f;
            foreach (float push in Pushes)
            {
                if (thin && Fits(n, lo, middle, dir, outward, push, out corner)) return true;
                if (Fits(n, lo, h1.point, dir, outward, push, out corner)) return true;
                if (Fits(n, lo, h2.point, dir, outward, push, out corner)) return true;
            }
            return false;
        }

        private static bool Fits(Vector3 n, Vector3 lo, Vector3 q, Vector3 dir, Vector3 outward, float push, out Vector3 corner)
        {
            corner = q + dir * push;
            if (Joins(n, corner, lo)) return true;
            corner = q + outward * push;
            return Joins(n, corner, lo);
        }

        private static bool Joins(Vector3 a, Vector3 corner, Vector3 b) => RopeSolids.Clear(a, corner) && RopeSolids.Clear(corner, b);

        private void Repair(float dt)
        {
            _blocked = RopeSolids.Clear(_a, Next(true)) && (Corners.Count == 0 || RopeSolids.Clear(_b, Next(false))) ? 0f : _blocked + dt;
            if (_blocked < RepairAfter || Corners.Count >= MaxCorners) return;
            _blocked = 0f;
            bool atA = !RopeSolids.Clear(_a, Next(true));
            if (!TryDetour(Next(atA), End(atA), out var c)) return;
            AddCorner(atA, c);
            if (atA) _clearA = _a; else _clearB = _b;
            Repairs++;
        }

        private static bool TryDetour(Vector3 n, Vector3 p, out Vector3 c)
        {
            foreach (float push in Detours) if (Around(n, p, push, out c)) return true;
            c = default;
            return false;
        }

        private static bool Around(Vector3 n, Vector3 p, float push, out Vector3 c)
        {
            c = default;
            bool there = RopeSolids.Hit(n, p, out var h1), here = RopeSolids.Hit(p, n, out var h2);
            if (!there && !here) return false;
            Vector3 along = (p - n).normalized;
            Vector3 side = Vector3.Cross(along, Mathf.Abs(along.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
            for (int i = 0; i < 12; i++)
            {
                Vector3 off = Quaternion.AngleAxis(i * 30f, along) * side * push;
                c = (there ? h1.point : h2.point) + off;
                if (Joins(n, c, p)) return true;
                if (!there || !here) continue;
                c = h2.point + off;
                if (Joins(n, c, p)) return true;
            }
            return false;
        }

        public static void NewStep() => _budget = SearchesPerStep;

        public bool Untangle(bool weighted)
        {
            int last = Corners.Count + 1;
            if (_found)
            {
                _found = false;
                if (_to > last || !Saves(_from, _to, _via, weighted) || !Joins(Point(_from), _via, Point(_to))) return false;
                Cut(_from, _to);
                Corners.Insert(_from, _via);
                return true;
            }
            int from = -1, to = -1;
            float best = WorthIt;
            for (int i = 0; i + 2 <= last; i++)
            {
                float arc = (Point(i + 1) - Point(i)).magnitude;
                Vector3 turn = Vector3.zero;
                for (int j = i + 2; j <= last; j++)
                {
                    arc += (Point(j) - Point(j - 1)).magnitude;
                    turn += Turn(j - 1);
                    float saved = arc - (Point(j) - Point(i)).magnitude;
                    if (saved <= best || weighted && !OneLoop(i, j, turn, Point(j)) || !RopeSolids.Clear(Point(i), Point(j))) continue;
                    best = saved;
                    from = i;
                    to = j;
                }
            }
            _shortcut = from >= 0;
            if (!_shortcut) { _agreed = 0; return false; }
            if (++_agreed < AgreeTimes) return false;
            Cut(from, to);
            return true;
        }

        private void Cut(int from, int to)
        {
            Corners.RemoveRange(from, to - from - 1);
            _agreed = 0;
            _shortcut = false;
            _clearA = _a;
            _clearB = _b;
            Measure();
            Untangles++;
        }

        public void SearchDetour(bool weighted)
        {
            if (Corners.Count == 0 || _found || _shortcut || _budget <= 0 || Resting(weighted)) return;
            int last = Corners.Count + 1, pairs = last * (last - 1) / 2;
            for (int n = 0; n < pairs; n++)
            {
                int pick = _pair % pairs, span = last;
                while (pick > last - span) { pick -= last - span + 1; span--; }
                if (!Saves(pick, pick + span, Point(pick), false) || weighted && Turned(pick, pick + span).magnitude < FullTurn)
                {
                    if (NextPair(pairs, weighted)) return;
                    continue;
                }
                _budget--;
                if (!Around(Point(pick), Point(pick + span), Detours[_ring], out var via))
                {
                    if (++_ring >= Detours.Length) NextPair(pairs, weighted);
                    return;
                }
                if (!Saves(pick, pick + span, via, weighted)) { NextPair(pairs, weighted); return; }
                _found = true;
                _from = pick;
                _to = pick + span;
                _via = via;
                _ring = _tried = 0;
                return;
            }
        }

        private bool NextPair(int pairs, bool weighted)
        {
            _ring = 0;
            _pair = (_pair + 1) % pairs;
            if (++_tried < pairs) return false;
            _tried = 0;
            _restUntil = Time.time + RestSeconds;
            _restWeighted = weighted;
            _rest.Clear();
            for (int i = 0; i <= Corners.Count + 1; i++) _rest.Add(Point(i));
            return true;
        }

        private bool Resting(bool weighted)
        {
            if (Time.time >= _restUntil) return false;
            bool still = weighted == _restWeighted && _rest.Count == Corners.Count + 2;
            for (int i = 0; still && i < _rest.Count; i++) still = (Point(i) - _rest[i]).sqrMagnitude < StillWithin * StillWithin;
            if (!still) _restUntil = 0f;
            return still;
        }

        private bool Saves(int i, int j, Vector3 via, bool weighted)
        {
            float arc = 0f;
            for (int k = i + 1; k <= j; k++) arc += (Point(k) - Point(k - 1)).magnitude;
            if (arc - (via - Point(i)).magnitude - (Point(j) - via).magnitude <= WorthIt) return false;
            return !weighted || OneLoop(i, j, Turned(i, j), via);
        }

        private Vector3 Turned(int i, int j)
        {
            Vector3 turn = Vector3.zero;
            for (int k = i + 1; k < j; k++) turn += Turn(k);
            return turn;
        }

        private bool OneLoop(int i, int j, Vector3 turn, Vector3 via)
        {
            if (turn.magnitude < FullTurn) return false;
            Vector3 centre = Vector3.zero;
            for (int k = i + 1; k < j; k++) centre += Point(k);
            centre /= j - i - 1;
            float wound = 0f;
            for (int k = i + 1; k <= j; k++) wound += Swept(Point(k - 1), Point(k), centre, turn);
            float left = Swept(Point(i), via, centre, turn) + Swept(via, Point(j), centre, turn);
            return Mathf.RoundToInt(Mathf.Abs(wound - left) / 360f) == 1;
        }

        private static float Swept(Vector3 a, Vector3 b, Vector3 centre, Vector3 axis) =>
            Vector3.SignedAngle(Vector3.ProjectOnPlane(a - centre, axis), Vector3.ProjectOnPlane(b - centre, axis), axis);

        private Vector3 Point(int i) => i == 0 ? _a : i > Corners.Count ? _b : Corners[i - 1];

        private Vector3 Turn(int i)
        {
            Vector3 into = Point(i) - Point(i - 1), away = Point(i + 1) - Point(i);
            return Vector3.Cross(into, away).normalized * Vector3.Angle(into, away);
        }

        private void Unwrap(bool atA)
        {
            while (Corners.Count > 0)
            {
                int i = atA ? 0 : Corners.Count - 1;
                if (!Removable(i)) return;
                Corners.RemoveAt(i);
                Unwraps++;
            }
        }

        private Vector3 Before(int i) => i == 0 ? _a : Corners[i - 1];
        private Vector3 After(int i) => i == Corners.Count - 1 ? _b : Corners[i + 1];

        private static Vector3 Foot(Vector3 p, Vector3 c, Vector3 n)
        {
            Vector3 d = n - p;
            float len = d.sqrMagnitude;
            return len < 1e-6f ? p : p + d * Mathf.Clamp01(Vector3.Dot(c - p, d) / len);
        }

        private bool Removable(int i)
        {
            Vector3 p = Before(i), c = Corners[i], n = After(i);
            if (!RopeSolids.Clear(p, n)) return false;
            Vector3 foot = Foot(p, c, n);
            if ((foot - c).sqrMagnitude < 0.0004f) return true;
            if (!RopeSolids.Clear(c, foot)) return false;
            foreach (float k in Fan)
                if (!RopeSolids.Clear(Vector3.Lerp(p, c, k), Vector3.Lerp(n, c, k))) return false;
            return true;
        }

        private void Tidy(float dt)
        {
            if (Corners.Count == 0) return;
            _middle = (_middle + 1) % Corners.Count;
            if (Removable(_middle)) { Corners.RemoveAt(_middle); Unwraps++; return; }
            for (int i = 0; i < Corners.Count; i++) Slide(i, dt);
        }

        private void Slide(int i, float dt)
        {
            Vector3 p = Before(i), c = Corners[i], n = After(i);
            Vector3 toP = (p - c).normalized, toN = (n - c).normalized;
            Vector3 pull = toP + toN;
            if (pull.sqrMagnitude < 0.01f) return;
            Vector3 inside = c + pull.normalized * 0.25f;
            if (!RopeSolids.Hit(p, inside, out var h1) || !RopeSolids.Hit(n, inside, out var h2)) return;
            Vector3 edge = Vector3.Cross(h1.normal, h2.normal);
            if (edge.sqrMagnitude < 0.04f) return;
            edge.Normalize();
            float drive = Vector3.Dot(pull, edge);
            if (Mathf.Abs(drive) <= SlideFriction * (pull - edge * drive).magnitude) return;
            Vector3 moved = c + edge * (Mathf.Sign(drive) * SlideSpeed * dt);
            if (!RopeSolids.Clear(p, moved) || !RopeSolids.Clear(moved, n)) return;
            Corners[i] = moved;
            Slides++;
        }
    }
}
