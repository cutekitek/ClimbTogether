using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal sealed class RopePath
    {
        public const int MaxCorners = 12;
        private const float SweepStep = 0.25f;
        private const float ClearMemory = 3f;
        private const float SlideSpeed = 2f;
        private const float SlideFriction = 0.25f;

        private static readonly float[] Pushes = { 0.06f, 0.12f, 0.2f };
        private static readonly float[] Fan = { 0.25f, 0.5f, 0.75f };

        public readonly List<Vector3> Corners = new List<Vector3>();
        private Vector3 _a, _b, _clearA, _clearB;
        private int _middle;

        public static int Wraps, Unwraps, Failures, Slides;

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
            for (int i = 0; i < Corners.Count; i++) Corners[i] += by;
        }

        public void Update(Vector3 a, Vector3 b, float dt)
        {
            MoveEnd(true, a);
            MoveEnd(false, b);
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
                if (Corners.Count >= MaxCorners || !RopeSolids.Clear(n, clear)) return;
                Vector3 lo = clear, hi = p;
                for (int i = 0; i < 10; i++)
                {
                    Vector3 mid = (lo + hi) * 0.5f;
                    if (RopeSolids.Clear(n, mid)) lo = mid; else hi = mid;
                }
                if (!TryCorner(n, lo, hi, clear - p, out var c)) { Failures++; return; }
                if (atA) Corners.Insert(0, c); else Corners.Add(c);
                Wraps++;
                clear = lo;
            }
        }

        private static bool TryCorner(Vector3 n, Vector3 lo, Vector3 hi, Vector3 back, out Vector3 corner)
        {
            corner = default;
            if (!RopeSolids.Hit(n, hi, out var h1)) return false;
            if (!RopeSolids.Hit(hi, n, out var h2)) h2 = h1;
            Vector3 q = (h1.point - h2.point).sqrMagnitude < 0.25f ? (h1.point + h2.point) * 0.5f : h1.point;
            Vector3 along = (hi - n).normalized;
            Vector3 outward = Vector3.ProjectOnPlane(back, along).normalized;
            Vector3 normals = Vector3.ProjectOnPlane(h1.normal + h2.normal, along).normalized;
            Vector3 dir = (outward + normals).sqrMagnitude > 0.05f ? (outward + normals).normalized : outward;
            if (dir == Vector3.zero) return false;
            foreach (float push in Pushes)
            {
                corner = q + dir * push;
                if (RopeSolids.ClearBothWays(n, corner) && RopeSolids.ClearBothWays(corner, lo)) return true;
                corner = q + outward * push;
                if (RopeSolids.ClearBothWays(n, corner) && RopeSolids.ClearBothWays(corner, lo)) return true;
            }
            return false;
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
            if (!RopeSolids.ClearBothWays(p, n)) return false;
            Vector3 foot = Foot(p, c, n);
            if ((foot - c).sqrMagnitude < 0.0004f) return true;
            if (!RopeSolids.ClearBothWays(c, foot)) return false;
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
            if (!RopeSolids.ClearBothWays(p, moved) || !RopeSolids.ClearBothWays(moved, n)) return;
            Corners[i] = moved;
            Slides++;
        }
    }
}
