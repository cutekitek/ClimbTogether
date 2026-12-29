using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClimbTogether.Game.Players.Chained
{
    internal static class RopeView
    {
        private const float WaistDrop = 0.25f;
        private const float Overlap = 0.02f;
        private const float WaistAhead = 0.22f;
        private const float NearCamera = 15f;
        private const float FarCamera = 45f;
        private const int FarStride = 2;
        private const int HiddenStride = 6;
        private const float HoldsWithin = 3f;
        private const float HoldsUntil = 3.5f;

        private sealed class Drawn
        {
            public GameObject Root;
            public readonly RopeBodySim Sim = new RopeBodySim();
            public readonly List<Transform> Segments = new List<Transform>();
            public readonly List<ChainHold> Holds = new List<ChainHold>();
            public bool Fresh = true;
            public bool HoldsOn;
            public int Loosened;
        }

        private static readonly Dictionary<ChainLink, Drawn> _drawn = new Dictionary<ChainLink, Drawn>();
        private static readonly List<ChainLink> _gone = new List<ChainLink>();
        private static readonly List<Vector3> _line = new List<Vector3>();
        private static readonly List<Vector3> _holdLine = new List<Vector3>();
        private static readonly List<RopePin> _pins = new List<RopePin>();
        private static readonly List<Vector2> _map = new List<Vector2>();
        private static readonly Plane[] _planes = new Plane[6];
        private static float _offset;

        public static void Clear()
        {
            if (_drawn.Count == 0) return;
            foreach (var d in _drawn.Values) if (d.Root != null) Object.Destroy(d.Root);
            _drawn.Clear();
        }

        public static void Draw(List<ChainLink> links, float length)
        {
            _gone.Clear();
            foreach (var kv in _drawn) if (!Has(links, kv.Key) || kv.Value.Root == null) _gone.Add(kv.Key);
            foreach (var l in _gone) { if (_drawn[l].Root != null) Object.Destroy(_drawn[l].Root); _drawn.Remove(l); }
            float offset = LevelSpace.WorldOffset().y;
            if (offset != _offset)
            {
                var by = Vector3.up * (offset - _offset);
                _offset = offset;
                foreach (var d in _drawn.Values) d.Sim.Shift(by);
            }
            if (links.Count == 0 || !RopeSkin.Ready) return;
            var cam = Camera.main;
            if (cam != null) GeometryUtility.CalculateFrustumPlanes(cam, _planes);
            foreach (var l in links)
            {
                bool show = l.Active && Line(l);
                if (!_drawn.TryGetValue(l, out var d))
                {
                    if (!show) continue;
                    d = _drawn[l] = new Drawn { Root = new GameObject($"CT_ChainRope_{l.A}_{l.B}") };
                }
                if (d.Root.activeSelf != show) d.Root.SetActive(show);
                if (!show) { d.Fresh = true; continue; }
                if (d.Loosened != l.Loosened) { d.Loosened = l.Loosened; d.Sim.SlipFree(); }
                Pins(l);
                d.Sim.Stride = Stride(d, cam, l.Has(Net.LocalPeer));
                d.Sim.Update(_line, _pins, length + l.Extra, length, d.Fresh ? 0f : Time.deltaTime);
                d.Fresh = false;
                Place(d);
                if (l.Has(Net.LocalPeer)) Holds(d, l);
            }
        }

        public static string Describe(ChainLink link) =>
            _drawn.TryGetValue(link, out var d) && d.Sim.Count > 0 ? $"nodes={d.Sim.Count} sag={Mathf.Min(d.Sim.Shown[0].y, d.Sim.Shown[d.Sim.Count - 1].y) - d.Sim.Lowest:0.00} stride={d.Sim.Stride} motion={d.Sim.Motion * 1000f:0.0}mm" : "not drawn";

        private static int Stride(Drawn d, Camera cam, bool mine)
        {
            if (d.Fresh || cam == null) return 1;
            var bounds = new Bounds(_line[0], Vector3.zero);
            for (int i = 1; i < _line.Count; i++) bounds.Encapsulate(_line[i]);
            for (int i = 0; i < d.Sim.Count; i++) bounds.Encapsulate(d.Sim.Shown[i]);
            bounds.Expand(0.5f);
            float gap = bounds.SqrDistance(cam.transform.position);
            if (mine) return GeometryUtility.TestPlanesAABB(_planes, bounds) ? 1 : FarStride;
            if (gap > FarCamera * FarCamera || !GeometryUtility.TestPlanesAABB(_planes, bounds)) return HiddenStride;
            return gap > NearCamera * NearCamera ? FarStride : 1;
        }

        private static bool Has(List<ChainLink> links, ChainLink link)
        {
            for (int i = 0; i < links.Count; i++) if (links[i] == link) return true;
            return false;
        }

        private static bool Line(ChainLink link)
        {
            if (!Waist(link.A, out var a) || !Waist(link.B, out var b)) return false;
            _line.Clear();
            _line.Add(a);
            _line.AddRange(link.Path.Corners);
            _line.Add(b);
            return true;
        }

        private static void Place(Drawn d)
        {
            var at = d.Sim.Shown;
            int count = d.Sim.Count - 1;
            while (d.Segments.Count < count) d.Segments.Add(Create(d.Root.transform));
            Vector3 up = Vector3.right;
            for (int i = 0; i < d.Segments.Count; i++)
            {
                var s = d.Segments[i];
                bool on = i < count;
                Vector3 along = on ? at[i + 1] - at[i] : Vector3.zero;
                float len = along.magnitude;
                on &= len > 0.002f;
                if (s.gameObject.activeSelf != on) s.gameObject.SetActive(on);
                if (!on) continue;
                Vector3 side = Vector3.ProjectOnPlane(up, along);
                if (side.sqrMagnitude < 1e-4f) side = Vector3.ProjectOnPlane(Mathf.Abs(along.y) > 0.7f * len ? Vector3.forward : Vector3.up, along);
                up = side.normalized;
                s.SetPositionAndRotation(at[i], Quaternion.LookRotation(along, up));
                s.localScale = new Vector3(1f, 1f, len + Overlap);
            }
        }

        private static void Pins(ChainLink l)
        {
            _pins.Clear();
            bool atA = Gripped(l.Grips(true));
            var grips = l.Grips(atA);
            float taut = RopeClimb.Length(_line);
            _map.Clear();
            _map.Add(Vector2.zero);
            if (Gripped(grips) && RopeClimb.HoldLine(l, atA, _holdLine))
            {
                bool swap = grips[0].On && grips[1].On && grips[1].Material < grips[0].Material;
                for (int n = 0; n < 2; n++)
                {
                    var g = grips[swap ? 1 - n : n];
                    if (!g.On) continue;
                    _pins.Add(new RopePin { Along = atA ? 1f - g.Material : g.Material, Pos = RopeClimb.PointAt(_holdLine, g.Arc) });
                    if (g.Arc > _map[_map.Count - 1].x + 0.05f) _map.Add(new Vector2(g.Arc, g.Material));
                }
            }
            _map.Add(new Vector2(Mathf.Max(taut, _map[_map.Count - 1].x + 0.05f), 1f));
            float along = 0f;
            for (int c = 1; c < _line.Count - 1; c++)
            {
                along += (_line[c] - _line[c - 1]).magnitude;
                float at = Material(atA ? taut - along : along);
                _pins.Add(new RopePin { Along = atA ? 1f - at : at, Pos = _line[c] });
            }
        }

        private static bool Gripped(RopeGrip[] g) => g[0].On || g[1].On;

        private static float Material(float arc)
        {
            for (int i = 1; i < _map.Count; i++)
                if (arc <= _map[i].x || i == _map.Count - 1)
                    return Mathf.Lerp(_map[i - 1].y, _map[i].y, Mathf.InverseLerp(_map[i - 1].x, _map[i].x, arc));
            return 1f;
        }

        private static void Holds(Drawn d, ChainLink l)
        {
            var p = ENT_Player.playerObject;
            bool on = p != null && !Spectator.IsOutOfPlay(p) && RopeClimb.Climbable(l);
            if (!on && !d.HoldsOn) return;
            d.HoldsOn = on;
            Vector3 eye = on ? p.cam.transform.position : default;
            ChainHold left = on ? ChainHold.Of(p.hands[0]) : null, right = on ? ChainHold.Of(p.hands[1]) : null;
            while (d.Holds.Count < d.Segments.Count) d.Holds.Add(null);
            for (int i = 0; i < d.Holds.Count; i++)
            {
                var h = d.Holds[i];
                bool was = h != null && h.gameObject.activeSelf;
                float reach = was ? HoldsUntil : HoldsWithin;
                bool want = on && i < d.Sim.Count - 1 && (was && (h == left || h == right) || (d.Segments[i].position - eye).sqrMagnitude < reach * reach);
                if (want && h == null) h = d.Holds[i] = ChainHold.Create(d.Segments[i], p);
                if (h == null) continue;
                h.Link = l;
                h.Index = i;
                h.Count = d.Sim.Count;
                if (was != want) h.gameObject.SetActive(want);
            }
        }

        private static Transform Create(Transform root)
        {
            var go = new GameObject("Segment");
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = RopeSkin.Mesh;
            var look = go.AddComponent<MeshRenderer>();
            look.sharedMaterial = RopeSkin.Material;
            look.shadowCastingMode = ShadowCastingMode.Off;
            return go.transform;
        }

        public static bool Waist(byte peer, out Vector3 pos)
        {
            if (!Centre(peer, out pos)) return false;
            float yaw = peer == Net.LocalPeer ? ENT_Player.playerObject.transform.eulerAngles.y : RemotePlayers.All[peer].Current.Yaw;
            pos += Vector3.down * WaistDrop + Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * WaistAhead;
            return true;
        }

        public static bool Centre(byte peer, out Vector3 pos)
        {
            pos = default;
            if (peer == Net.LocalPeer)
            {
                var p = ENT_Player.playerObject;
                if (p == null) return false;
                pos = p.transform.position;
                return true;
            }
            if (!RemotePlayers.All.TryGetValue(peer, out var rp) || !rp.Resolved) return false;
            pos = rp.WorldPos;
            return true;
        }
    }
}
