using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal static class RopeView
    {
        private const float Thickness = 0.04f;
        private const float WaistDrop = 0.25f;

        private static readonly List<LineRenderer> _lines = new List<LineRenderer>();
        private static readonly Color Slack = new Color(0.55f, 0.47f, 0.36f), Taut = new Color(0.75f, 0.3f, 0.2f);
        private static Material _material;

        public static void Clear()
        {
            if (_lines.Count == 0) return;
            foreach (var l in _lines) if (l != null) Object.Destroy(l.gameObject);
            _lines.Clear();
        }

        public static void Draw(IReadOnlyList<ChainLink> links, float length)
        {
            while (_lines.Count < links.Count) _lines.Add(Create());
            for (int i = 0; i < _lines.Count; i++)
            {
                if (_lines[i] == null) _lines[i] = Create();
                var line = _lines[i];
                bool show = false;
                if (i < links.Count && links[i].Active) show = Place(line, links[i], length);
                if (line.enabled != show) line.enabled = show;
            }
        }

        private static bool Place(LineRenderer line, ChainLink link, float length)
        {
            if (!Waist(link.A, out var a) || !Waist(link.B, out var b)) return false;
            var corners = link.Path.Corners;
            line.positionCount = corners.Count + 2;
            line.SetPosition(0, a);
            for (int i = 0; i < corners.Count; i++) line.SetPosition(i + 1, corners[i]);
            line.SetPosition(corners.Count + 1, b);
            line.startColor = line.endColor = Color.Lerp(Slack, Taut, Mathf.Clamp01(link.Over(length) * 2f));
            return true;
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

        private static LineRenderer Create()
        {
            var go = new GameObject("CT_ChainRope");
            var line = go.AddComponent<LineRenderer>();
            if (_material == null) _material = new Material(Shader.Find("Sprites/Default"));
            line.sharedMaterial = _material;
            line.useWorldSpace = true;
            line.widthMultiplier = Thickness;
            line.numCornerVertices = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            return line;
        }
    }
}
