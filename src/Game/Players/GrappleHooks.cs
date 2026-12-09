using System;
using System.Collections.Generic;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public enum HookPhase : byte { Released = 0, Latched = 1, Flick = 2 }

    [NetMessage(MsgIds.PlayersBase + 54, RateLimit = 30)]
    public struct HookStateMsg : INetMessage
    {
        public byte Hand;
        public HookPhase Phase;
        public ushort Level;
        public Vector3 Local;

        public void Write(BitWriter w)
        {
            w.WriteBits(Hand, 1);
            w.WriteBits((uint)Phase, 2);
            if (Phase == HookPhase.Released) return;
            w.WriteVarUInt(Level);
            w.WritePos(Local);
        }

        public void Read(BitReader r)
        {
            Hand = (byte)r.ReadBits(1);
            Phase = (HookPhase)r.ReadBits(2);
            if (Phase == HookPhase.Released) return;
            Level = (ushort)r.ReadVarUInt();
            Local = r.ReadPos();
        }
    }

    internal static class GrappleHooks
    {
        private const float FlickSeconds = 0.2f, Thickness = 0.05f;

        private static readonly AccessTools.FieldRef<HandItem_GrapplingHook, bool> HasPoint = AccessTools.FieldRefAccess<HandItem_GrapplingHook, bool>("hasGrappledPoint");
        private static readonly AccessTools.FieldRef<HandItem_GrapplingHook, bool> Grappling = AccessTools.FieldRefAccess<HandItem_GrapplingHook, bool>("isGrappling");
        private static readonly AccessTools.FieldRef<HandItem_GrapplingHook, float> Distance = AccessTools.FieldRefAccess<HandItem_GrapplingHook, float>("grappleDistance");
        private static readonly AccessTools.FieldRef<HandItem_GrapplingHook, LayerMask> Mask = AccessTools.FieldRefAccess<HandItem_GrapplingHook, LayerMask>("grappleMask");
        private static readonly AccessTools.FieldRef<HandItem_GrapplingHook, MeshRenderer> HookMesh = AccessTools.FieldRefAccess<HandItem_GrapplingHook, MeshRenderer>("hookMesh");
        private static readonly AccessTools.FieldRef<HandItem, ENT_Player.Hand> HandOf = AccessTools.FieldRefAccess<HandItem, ENT_Player.Hand>("hand");

        public static int Sent, Received, Yanks, Eats;

        private sealed class Remote
        {
            public HookPhase Phase;
            public ushort Level;
            public Vector3 Local;
            public string Prefab;
            public string BuiltFor;
            public float Until;
            public GameObject Rope;
            public float Length = 1f, Width = 1f;
        }

        private static readonly Dictionary<int, Remote> _remote = new Dictionary<int, Remote>();
        private static readonly bool[] _latchedSent = new bool[2];
        private static readonly List<(NetBody nb, NetId id, int frame)> _watch = new List<(NetBody, NetId, int)>();

        internal struct GrappleState { public bool Active; public bool Had; public bool Grappling; public bool Hit; public bool Grabbed; public NetBody Body; public Vector3 Point; }

        public static void Init() => Net.On<HookStateMsg>(OnState);

        public static void Reset()
        {
            foreach (var r in _remote.Values) if (r.Rope != null) UnityEngine.Object.Destroy(r.Rope);
            _remote.Clear();
            _latchedSent[0] = _latchedSent[1] = false;
            _watch.Clear();
        }

        private static int Key(byte peer, int hand) => peer * 2 + hand;

        public static void OnPeerLeft(byte peer)
        {
            for (int hand = 0; hand < 2; hand++)
            {
                int key = Key(peer, hand);
                if (!_remote.TryGetValue(key, out var r)) continue;
                if (r.Rope != null) UnityEngine.Object.Destroy(r.Rope);
                _remote.Remove(key);
            }
        }

        private static int HandIndex(HandItem_GrapplingHook h)
        {
            try { var hand = HandOf(h); return hand != null ? Mathf.Clamp(hand.id, 0, 1) : 0; } catch { return 0; }
        }

        private static bool IsLocal(HandItem_GrapplingHook h)
        {
            try { var hand = HandOf(h); return hand != null && hand.GetPlayer() == ENT_Player.GetPlayer(); } catch { return false; }
        }

        internal static GrappleState BeforeGrapple(HandItem_GrapplingHook h)
        {
            var st = default(GrappleState);
            if (!Net.Active || h == null || !IsLocal(h)) return st;
            st.Active = true;
            st.Had = HasPoint(h);
            st.Grappling = Grappling(h);
            if (st.Had) return st;
            var cam = Camera.main;
            if (cam == null) return st;
            if (!Physics.SphereCast(cam.transform.position, 0.1f, cam.transform.forward, out var hit, Distance(h), Mask(h))) return st;
            st.Hit = true;
            st.Point = hit.point;
            var go = hit.collider.gameObject;
            var nb = go.GetComponent<NetBody>();
            if (nb == null || !nb.IsRegistered) return st;
            st.Body = nb;
            if (!nb.HasAuthority && !nb.HeldLocally && go.GetComponent<Rigidbody>() != null) { nb.OnLocalGrab(); st.Grabbed = true; }
            return st;
        }

        internal static void AfterGrapple(HandItem_GrapplingHook h, GrappleState st)
        {
            if (!st.Active) return;
            if (st.Grabbed && st.Body != null) st.Body.OnLocalRelease();
            int hand = HandIndex(h);
            bool has = HasPoint(h);
            if (!st.Had && has)
            {
                _latchedSent[hand] = true;
                SendState(hand, HookPhase.Latched, h.grapplePoint);
            }
            else if (!st.Had && st.Hit && st.Grappling && !Grappling(h))
            {
                SendState(hand, HookPhase.Flick, st.Point);
                if (st.Body != null)
                {
                    _watch.Add((st.Body, st.Body.Id, Time.frameCount));
                    Yanks++;
                }
            }
        }

        internal static void AfterLetGo(HandItem_GrapplingHook h)
        {
            if (!Net.Active || h == null || !IsLocal(h)) return;
            int hand = HandIndex(h);
            if (!_latchedSent[hand]) return;
            _latchedSent[hand] = false;
            SendState(hand, HookPhase.Released, Vector3.zero);
        }

        private static void SendState(int hand, HookPhase phase, Vector3 world)
        {
            var m = new HookStateMsg { Hand = (byte)hand, Phase = phase };
            if (phase != HookPhase.Released) m.Level = LevelSpace.ToLocal(world, out m.Local);
            Net.Send(m, Target.Others, Delivery.Reliable);
            Sent++;
            CtLog.Debug($"[Hook] sent hand {hand} {phase} at {world}");
        }

        public static void Tick()
        {
            for (int i = _watch.Count - 1; i >= 0; i--)
            {
                var (nb, id, frame) = _watch[i];
                if (Time.frameCount - frame < 2) continue;
                _watch.RemoveAt(i);
                if (nb != null) continue;
                Eats++;
                try { Items.AfterWorldItemEaten(id); } catch (Exception e) { CtLog.Error("[Hook] eaten item", e); }
            }
        }


        private static void OnState(HookStateMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.Hand > 1) return;
            Received++;
            CtLog.Debug($"[Hook] #{ctx.Sender} hand {m.Hand} {m.Phase} level {m.Level} at {m.Local}");
            var rp = RemotePlayers.GetOrAdd(ctx.Sender);
            int key = Key(ctx.Sender, m.Hand);
            if (!_remote.TryGetValue(key, out var r)) _remote[key] = r = new Remote();
            r.Phase = m.Phase;
            r.Level = m.Level;
            r.Local = m.Local;
            r.Prefab = rp?.Held[m.Hand].Prefab ?? "";
            r.Until = m.Phase == HookPhase.Flick ? Time.time + FlickSeconds : float.PositiveInfinity;
        }

        public static void LateTick()
        {
            foreach (var kv in _remote)
            {
                var r = kv.Value;
                byte peer = (byte)(kv.Key / 2);
                int hand = kv.Key % 2;
                bool show = r.Phase != HookPhase.Released && Time.time < r.Until;
                Vector3 from = default, to = default;
                RemotePlayers.All.TryGetValue(peer, out var rp);
                if (show && rp != null)
                {
                    string held = rp.Held[hand].Prefab ?? "";
                    if (held.Length > 0 && held != r.Prefab) r.Prefab = held;
                    if (r.BuiltFor != r.Prefab && r.Prefab.Length > 0)
                    {
                        if (r.Rope != null) UnityEngine.Object.Destroy(r.Rope);
                        r.BuiltFor = r.Prefab;
                        r.Rope = BuildRope(r.Prefab, r);
                    }
                }
                if (r.Rope == null) continue;
                if (show)
                {
                    show = rp != null && rp.Held[hand].Prefab == r.Prefab && rp.Avatar != null && rp.Avatar.Visible
                           && LevelSpace.TryToWorld(r.Level, r.Local, out to);
                    if (show)
                    {
                        var hr = rp.Avatar.Hands != null && rp.Avatar.Hands.Length > hand ? rp.Avatar.Hands[hand] : null;
                        from = hr != null && hr.Shown && hr.Root != null ? hr.Root.transform.position : rp.Avatar.HandPoint(hand);
                    }
                }
                if (!show)
                {
                    if (r.Rope.activeSelf) r.Rope.SetActive(false);
                    if (r.Phase == HookPhase.Flick && Time.time >= r.Until) r.Phase = HookPhase.Released;
                    continue;
                }
                Vector3 d = to - from;
                float len = d.magnitude;
                if (len < 0.01f) { r.Rope.SetActive(false); continue; }
                if (!r.Rope.activeSelf) r.Rope.SetActive(true);
                r.Rope.transform.SetPositionAndRotation(from, Quaternion.LookRotation(d));
                r.Rope.transform.localScale = new Vector3(Thickness / r.Width, Thickness / r.Width, len / r.Length);
            }
        }

        private static GameObject BuildRope(string prefab, Remote r)
        {
            try
            {
                var io = string.IsNullOrEmpty(prefab) ? null : CL_AssetManager.GetItemObjectPrefab(prefab);
                var hook = io?.itemData?.handItemAsset as HandItem_GrapplingHook;
                var src = hook != null ? HookMesh(hook) : null;
                var mf = src != null ? src.GetComponent<MeshFilter>() : null;
                if (src == null || mf == null || mf.sharedMesh == null)
                {
                    CtLog.Warn($"[Hook] no rope mesh for held item '{prefab}'");
                    return null;
                }
                var go = new GameObject("CT_RemoteHookRope");
                go.SetActive(false);
                var f = go.AddComponent<MeshFilter>();
                f.sharedMesh = mf.sharedMesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = src.sharedMaterials;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                var b = mf.sharedMesh.bounds;
                r.Length = Mathf.Max(0.001f, b.max.z);
                r.Width = Mathf.Max(0.001f, Mathf.Max(b.size.x, b.size.y));
                return go;
            }
            catch (Exception e)
            {
                CtLog.Warn("[Hook] rope build failed: " + e.Message);
                return null;
            }
        }

        public static string Describe()
        {
            int shown = 0;
            foreach (var r in _remote.Values) if (r.Rope != null && r.Rope.activeSelf) shown++;
            return $"hook sent={Sent} rx={Received} yanks={Yanks} eats={Eats} ropes={_remote.Count} shown={shown}";
        }
    }

    [HarmonyPatch(typeof(HandItem_GrapplingHook), "Grapple")]
    internal static class Patch_HandItem_GrapplingHook_Grapple_Sync
    {
        private static void Prefix(HandItem_GrapplingHook __instance, out GrappleHooks.GrappleState __state) => __state = GrappleHooks.BeforeGrapple(__instance);
        private static void Postfix(HandItem_GrapplingHook __instance, GrappleHooks.GrappleState __state) => GrappleHooks.AfterGrapple(__instance, __state);
    }

    [HarmonyPatch(typeof(HandItem_GrapplingHook), nameof(HandItem_GrapplingHook.LetGo))]
    internal static class Patch_HandItem_GrapplingHook_LetGo_Sync
    {
        private static void Postfix(HandItem_GrapplingHook __instance) => GrappleHooks.AfterLetGo(__instance);
    }

    [HarmonyPatch(typeof(HandItem_GrapplingHook), "OnDisable")]
    internal static class Patch_HandItem_GrapplingHook_OnDisable_Sync
    {
        private static void Postfix(HandItem_GrapplingHook __instance) => GrappleHooks.AfterLetGo(__instance);
    }
}
