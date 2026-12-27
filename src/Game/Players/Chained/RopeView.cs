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

        private sealed class Drawn
        {
            public GameObject Root;
            public readonly RopeBodySim Sim = new RopeBodySim();
            public readonly List<Transform> Segments = new List<Transform>();
            public bool Fresh = true;
        }

        private static readonly Dictionary<ChainLink, Drawn> _drawn = new Dictionary<ChainLink, Drawn>();
        private static readonly List<ChainLink> _gone = new List<ChainLink>();
        private static readonly List<Vector3> _line = new List<Vector3>();
        private static float _offset;

        public static void Clear()
        {
            if (_drawn.Count == 0) return;
            foreach (var d in _drawn.Values) if (d.Root != null) Object.Destroy(d.Root);
            _drawn.Clear();
        }

        public static void Draw(IReadOnlyList<ChainLink> links, float length)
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
            if (!RopeSkin.Ready) return;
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
                d.Sim.Update(_line, length + l.Extra, length, d.Fresh ? 0f : Time.deltaTime);
                d.Fresh = false;
                Place(d);
            }
        }

        public static string Describe(ChainLink link) =>
            _drawn.TryGetValue(link, out var d) && d.Sim.Count > 0 ? $"nodes={d.Sim.Count} sag={Mathf.Min(d.Sim.Shown[0].y, d.Sim.Shown[d.Sim.Count - 1].y) - d.Sim.Lowest:0.00}" : "not drawn";

        private static bool Has(IReadOnlyList<ChainLink> links, ChainLink link)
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

        private static bool Waist(byte peer, out Vector3 pos)
        {
            pos = default;
            if (peer == Net.LocalPeer)
            {
                var p = ENT_Player.playerObject;
                if (p == null) return false;
                pos = p.transform.position + Vector3.down * WaistDrop;
                return true;
            }
            if (!RemotePlayers.All.TryGetValue(peer, out var rp) || !rp.Resolved) return false;
            pos = rp.WorldPos + Vector3.down * WaistDrop;
            return true;
        }
    }
}
