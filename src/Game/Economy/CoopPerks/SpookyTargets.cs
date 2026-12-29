using System.Collections.Generic;
using ClimbTogether.Game.Entities;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    internal static class SpookyOutline
    {
        private sealed class Entry
        {
            public Material Mat;
            public readonly MaterialPropertyBlock Block = new MaterialPropertyBlock();
            public readonly List<(Renderer r, Material[] orig)> Renderers = new List<(Renderer, Material[])>();
            public Color Last = new Color(-1f, 0f, 0f, 0f);
        }

        private static readonly Dictionary<byte, Entry> _on = new Dictionary<byte, Entry>();
        private static readonly List<Renderer> _scratch = new List<Renderer>();
        private static Shader _shader;
        private static bool _shaderMissingLogged;

        private static Material NewMaterial()
        {
            if (_shader == null) _shader = Shader.Find("Hidden/Internal-Colored");
            if (_shader == null)
            {
                if (!_shaderMissingLogged) { _shaderMissingLogged = true; CtLog.Warn("[CoopPerks] Spooky Action: no Hidden/Internal-Colored shader, teammates get no x-ray outline"); }
                return null;
            }
            var m = new Material(_shader) { name = "CT_SpookyXray", hideFlags = HideFlags.HideAndDontSave };
            m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetInt("_Cull", 0);
            m.SetInt("_ZWrite", 0);
            m.SetInt("_ZTest", 5);
            m.renderQueue = 3100;
            return m;
        }

        public static void Show(byte peer, RemoteAvatar avatar, Color c)
        {
            if (avatar == null) { Hide(peer); return; }
            if (!_on.TryGetValue(peer, out var e))
            {
                var mat = NewMaterial();
                if (mat == null) return;
                e = new Entry { Mat = mat };
                avatar.CollectRenderers(_scratch);
                foreach (var r in _scratch)
                {
                    var orig = r.sharedMaterials;
                    var arr = new Material[orig.Length + 1];
                    System.Array.Copy(orig, arr, orig.Length);
                    arr[orig.Length] = mat;
                    r.sharedMaterials = arr;
                    e.Renderers.Add((r, orig));
                }
                _on[peer] = e;
            }
            if (e.Last == c) return;
            e.Last = c;
            e.Mat.color = c;
            e.Block.Clear();
            e.Block.SetColor("_Color", c);
            foreach (var (r, orig) in e.Renderers)
            {
                if (r == null) continue;
                try { r.SetPropertyBlock(e.Block, orig.Length); } catch { }
            }
        }

        public static void Hide(byte peer)
        {
            if (!_on.TryGetValue(peer, out var e)) return;
            _on.Remove(peer);
            foreach (var (r, orig) in e.Renderers)
            {
                if (r == null) continue;
                try { r.SetPropertyBlock(null, orig.Length); } catch { }
                r.sharedMaterials = orig;
            }
            if (e.Mat != null) Object.Destroy(e.Mat);
        }

        public static void HideAll()
        {
            if (_on.Count == 0) return;
            foreach (var peer in new List<byte>(_on.Keys)) Hide(peer);
        }

        public static void HideExcept(HashSet<byte> keep)
        {
            if (_on.Count == 0) return;
            foreach (var peer in new List<byte>(_on.Keys)) if (!keep.Contains(peer)) Hide(peer);
        }
    }

    internal static class SpookyTargets
    {
        public struct Mate
        {
            public byte Peer;
            public RemotePlayer Remote;
            public NetPlayer Player;
            public Vector3 Pos;
            public float Distance;
            public bool InRange;
        }

        private static readonly List<Renderer> _renderers = new List<Renderer>();

        public static ushort LocalLevel(ENT_Player p) => p != null ? LevelSpace.ToLocal(p.transform.position, out _) : LevelSpace.NoLevel;

        public static bool Eligible(NetPlayer np, RemotePlayer rp)
        {
            if (np == null || np.IsLocal || !np.InRun || !np.Alive) return false;
            if (rp != null && rp.HasState && (rp.Current.Has(PoseFlags.Dead) || rp.Current.Has(PoseFlags.Spectating))) return false;
            return true;
        }

        public static bool Busy(byte peer)
        {
            if (peer == Net.LocalPeer) return Busy(ENT_Player.GetPlayer());
            return RemotePlayers.All.TryGetValue(peer, out var rp) && rp.HasState && rp.Current.Has(PoseFlags.Locked);
        }

        public static bool Busy(ENT_Player p) => p != null && (p.IsLocked() || Interact.Computers.AtComputer());

        public static bool SameSpace(ushort a, ushort b) => Game.World.SceneWorld.Indexed || (a != LevelSpace.NoLevel && a == b);

        public static bool SameLevel(ushort mine, NetPlayer np) => np != null && SameSpace(mine, np.Level);

        public static void Collect(ENT_Player p, List<Mate> into)
        {
            into.Clear();
            if (p == null) return;
            ushort level = LocalLevel(p);
            Vector3 me = p.transform.position;
            foreach (var rp in RemotePlayers.All.Values)
            {
                var np = PlayerRegistry.Get(rp.Peer);
                if (!Eligible(np, rp) || !SameLevel(level, np)) continue;
                Vector3 pos = rp.Proxy != null ? rp.Proxy.transform.position : np.Position;
                float d = Vector3.Distance(me, pos);
                into.Add(new Mate { Peer = rp.Peer, Remote = rp, Player = np, Pos = pos, Distance = d, InRange = d <= SpookyAction.Range });
            }
        }

        public static byte Pick(Camera cam, List<Mate> mates)
        {
            if (cam == null) return NetConst.InvalidPeer;
            var center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            byte best = NetConst.InvalidPeer;
            float bestScore = float.MaxValue;
            foreach (var m in mates)
            {
                if (!m.InRange || m.Remote == null) continue;
                Vector2 projected;
                bool hit = false;
                if (m.Remote.Avatar != null)
                {
                    m.Remote.Avatar.CollectRenderers(_renderers);
                    if (_renderers.Count > 0)
                    {
                        var b = _renderers[0].bounds;
                        for (int i = 1; i < _renderers.Count; i++) b.Encapsulate(_renderers[i].bounds);
                        if (ScreenRect(cam, b, out var rect, out projected))
                        {
                            rect.xMin -= SpookyAction.PickPadding; rect.yMin -= SpookyAction.PickPadding;
                            rect.xMax += SpookyAction.PickPadding; rect.yMax += SpookyAction.PickPadding;
                            if (rect.Contains(center)) hit = true;
                            float s = (projected - center).sqrMagnitude;
                            if (hit && s < bestScore) { bestScore = s; best = m.Peer; continue; }
                        }
                    }
                    var plate = cam.WorldToScreenPoint(m.Remote.Avatar.HeadPosition + Vector3.up * 0.45f);
                    if (plate.z > 0.1f)
                    {
                        var pr = new Rect(plate.x - 110f, plate.y - 6f, 220f, 66f);
                        if (pr.Contains(center))
                        {
                            float s = ((Vector2)plate - center).sqrMagnitude;
                            if (s < bestScore) { bestScore = s; best = m.Peer; }
                        }
                    }
                }
            }
            return best;
        }

        private static bool ScreenRect(Camera cam, Bounds b, out Rect rect, out Vector2 center)
        {
            rect = default; center = default;
            var c = b.center; var e = b.extents;
            float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
            int front = 0;
            for (int i = 0; i < 8; i++)
            {
                var corner = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
                var sp = cam.WorldToScreenPoint(corner);
                if (sp.z <= 0.05f) continue;
                front++;
                xMin = Mathf.Min(xMin, sp.x); yMin = Mathf.Min(yMin, sp.y);
                xMax = Mathf.Max(xMax, sp.x); yMax = Mathf.Max(yMax, sp.y);
            }
            if (front == 0) return false;
            rect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
            var cc = cam.WorldToScreenPoint(c);
            center = cc.z > 0f ? (Vector2)cc : rect.center;
            return true;
        }

        public static int FreeHand(ENT_Player p, int prefer = -1)
        {
            if (p == null || p.hands == null) return -1;
            if (prefer >= 0 && prefer < p.hands.Length && p.hands[prefer].IsFree()) return prefer;
            for (int i = 0; i < p.hands.Length; i++) if (p.hands[i].IsFree()) return i;
            return -1;
        }

        public static bool TryBelowBody(ENT_Player me, byte peer, out Vector3 pivot, out PlayerGrabBody body)
        {
            pivot = default;
            if (!PlayerGrab.Bodies.TryGetValue(peer, out body) || body == null || !body.gameObject.activeInHierarchy || body.Hold == null) return false;
            int mask = SpawnPlacement.WorldMask(me);
            var top = body.transform.position;
            float[] drops = { 1.25f, 1.0f, 1.5f };
            for (int d = 0; d < drops.Length; d++)
                for (int k = 0; k < 9; k++)
                {
                    var side = k == 0 ? Vector3.zero : Quaternion.Euler(0f, k * 45f, 0f) * Vector3.forward * 0.4f;
                    var c = top + Vector3.down * drops[d] + side;
                    if (SpawnPlacement.Blocked(c, mask, me)) continue;
                    pivot = c;
                    return true;
                }
            return false;
        }

        public static bool TryStand(ENT_Player me, Vector3 target, out Vector3 pivot)
        {
            pivot = default;
            int mask = SpawnPlacement.WorldMask(me);
            float[] radii = { 0.8f, 1.4f, 2.0f };
            for (int ri = 0; ri < radii.Length; ri++)
                for (int k = 0; k < 8; k++)
                {
                    var c = target + Quaternion.Euler(0f, k * 45f, 0f) * Vector3.forward * radii[ri];
                    if (!SpawnPlacement.TryStandNear(c, out var pv, out var floor, 1.5f, 3f, mask, me)) continue;
                    if (Mathf.Abs(floor.y - target.y) > 2.5f) continue;
                    var flat = pv - target; flat.y = 0f;
                    if (flat.magnitude > SpookyAction.ArrivalRadius + 0.3f) continue;
                    pivot = pv;
                    return true;
                }
            return false;
        }

        public static bool TryHandhold(ENT_Player me, Vector3 target, out CL_Handhold hold, out Vector3 pivot)
        {
            hold = null; pivot = default;
            int mask = SpawnPlacement.WorldMask(me);
            float bestD = float.MaxValue;
            foreach (var col in Physics.OverlapSphere(target, SpookyAction.ArrivalRadius, ~0, QueryTriggerInteraction.Collide))
            {
                if (col == null) continue;
                var h = col.GetComponentInParent<CL_Handhold>();
                if (h == null || !h.active || !h.isActiveAndEnabled || h.GetComponent<PlayerGrabBody>() != null || h.GetComponent<Players.Chained.ChainHold>() != null) continue;
                float d = Vector3.Distance(h.transform.position, target);
                if (d < bestD) { bestD = d; hold = h; }
            }
            if (hold == null) return false;
            var hp = hold.transform.position;
            var away = target - hp; away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = -hold.transform.forward;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
            away.Normalize();
            for (int k = 0; k < 8; k++)
            {
                var dir = Quaternion.Euler(0f, k * 45f, 0f) * away;
                var c = hp + dir * 0.45f + Vector3.down * 0.7f;
                if (SpawnPlacement.Blocked(c, mask, me)) continue;
                pivot = c;
                return true;
            }
            return false;
        }

        public static bool Riding(byte peer) => RideAuthority.IsRiding(peer);
    }
}
