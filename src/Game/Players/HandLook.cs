using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>One hand cosmetic as the owner applies it (Cosmetic_HandItem id + the per-player settings it carries).</summary>
    public struct HandSkinEntry
    {
        public string Id;
        public byte Palette;          // Cosmetic_HandItem.currentPaletteId
        public Vector3 Hsv;           // cosmeticData.hsv (the "setting-hsv" sliders)
        public float AccessoryOpacity;

        public void Write(BitWriter w)
        {
            w.WriteString(Id ?? "", 64);
            w.WriteByte(Palette);
            w.WriteHalf(Hsv.x); w.WriteHalf(Hsv.y); w.WriteHalf(Hsv.z);
            w.WriteRanged(Mathf.Clamp01(AccessoryOpacity), 0f, 1f, 7);
        }

        public static HandSkinEntry Read(BitReader r)
        {
            var e = new HandSkinEntry
            {
                Id = r.ReadString(64), Palette = r.ReadByte(),
                Hsv = new Vector3(r.ReadHalf(), r.ReadHalf(), r.ReadHalf()),
                AccessoryOpacity = r.ReadRanged(0f, 1f, 7),
            };
            if (float.IsNaN(e.Hsv.x) || float.IsNaN(e.Hsv.y) || float.IsNaN(e.Hsv.z) || e.Hsv.sqrMagnitude > 1e6f) e.Hsv = Vector3.zero;
            return e;
        }

        public bool Same(in HandSkinEntry o) => Id == o.Id && Palette == o.Palette && (Hsv - o.Hsv).sqrMagnitude < 1e-4f && Mathf.Abs(AccessoryOpacity - o.AccessoryOpacity) < 0.01f;
    }

    /// <summary>The cosmetics on both hands of one player (ENT_Player.Hand.currentCosmetics, usually one each).</summary>
    public sealed class HandSkin
    {
        public const int MaxPerHand = 3;
        public readonly HandSkinEntry[][] Hands = { new HandSkinEntry[0], new HandSkinEntry[0] };
        public int Version; // bumped on every change (observer re-resolves)

        public void Write(BitWriter w)
        {
            for (int h = 0; h < 2; h++)
            {
                var list = Hands[h];
                int n = Mathf.Min(list.Length, MaxPerHand);
                w.WriteBits((uint)n, 2);
                for (int i = 0; i < n; i++) list[i].Write(w);
            }
        }

        public void Read(BitReader r)
        {
            for (int h = 0; h < 2; h++)
            {
                int n = (int)r.ReadBits(2);
                var list = new HandSkinEntry[n];
                for (int i = 0; i < n; i++) list[i] = HandSkinEntry.Read(r);
                Hands[h] = list;
            }
            Version++;
        }

        public bool Same(HandSkin o)
        {
            for (int h = 0; h < 2; h++)
            {
                if (Hands[h].Length != o.Hands[h].Length) return false;
                for (int i = 0; i < Hands[h].Length; i++) if (!Hands[h][i].Same(in o.Hands[h][i])) return false;
            }
            return true;
        }

        public void CopyFrom(HandSkin o)
        {
            for (int h = 0; h < 2; h++) Hands[h] = (HandSkinEntry[])o.Hands[h].Clone();
            Version++;
        }

        public string Label()
        {
            string a = Hands[0].Length > 0 ? Hands[0][0].Id + "/" + Hands[0][0].Palette : "-";
            string b = Hands[1].Length > 0 ? Hands[1][0].Id + "/" + Hands[1][0].Palette : "-";
            return a == b ? a : a + "|" + b;
        }
    }

    /// <summary>
    /// Animator + renderer state of the item one hand holds (the HandItem view model: sprites animated by its Animator,
    /// whose parameters the item scripts set). Observers run the same controller on a visual copy and only follow this.
    /// </summary>
    public sealed class HandAnimState
    {
        public const int MaxLayers = 4, MaxParams = 31, MaxRenderers = 64;
        public struct Layer { public int Hash; public byte Entry; public float Time; public float Length; }

        public string Prefab = "";                 // Item.prefabName ("" = no item); must match HeldItems
        public string[] ItemCosmetics = new string[0]; // Cosmetic_Item ids on the HandItem (item skins: hammer → wrench...)
        public Layer[] Layers = new Layer[0];
        public byte[] ParamTypes = new byte[0];    // 0 float, 1 int, 2 bool (triggers are not sent)
        public float[] Params = new float[0];
        public int RendererCount;
        public ulong Visible;                      // per SpriteRenderer (hierarchy order): enabled and active
        public double Stamp;                       // receive side: sender's session time
        public int Version;

        public void Write(BitWriter w)
        {
            w.WriteString(Prefab ?? "", 64);
            w.WriteBits((uint)Mathf.Min(ItemCosmetics.Length, 3), 2);
            for (int i = 0; i < ItemCosmetics.Length && i < 3; i++) w.WriteString(ItemCosmetics[i] ?? "", 64);
            w.WriteBits((uint)Layers.Length, 3);
            foreach (var l in Layers)
            {
                w.WriteInt(l.Hash);
                w.WriteBits(l.Entry, 4);
                w.WriteHalf(l.Time);
                w.WriteHalf(l.Length);
            }
            w.WriteBits((uint)Params.Length, 5);
            for (int i = 0; i < Params.Length; i++)
            {
                w.WriteBits(ParamTypes[i], 2);
                switch (ParamTypes[i])
                {
                    case 0: w.WriteHalf(Params[i]); break;
                    case 1: w.WriteVarInt((int)Params[i]); break;
                    default: w.WriteBool(Params[i] != 0f); break;
                }
            }
            w.WriteBits((uint)RendererCount, 7);
            for (int i = 0; i < RendererCount; i++) w.WriteBool((Visible & (1UL << i)) != 0);
        }

        public void Read(BitReader r)
        {
            Prefab = r.ReadString(64);
            int nc = (int)r.ReadBits(2);
            ItemCosmetics = new string[nc];
            for (int i = 0; i < nc; i++) ItemCosmetics[i] = r.ReadString(64);
            int nl = (int)r.ReadBits(3);
            if (nl > MaxLayers) nl = MaxLayers;
            Layers = new Layer[nl];
            for (int i = 0; i < nl; i++)
            {
                Layers[i] = new Layer { Hash = r.ReadInt(), Entry = (byte)r.ReadBits(4), Time = r.ReadHalf(), Length = r.ReadHalf() };
                if (float.IsNaN(Layers[i].Time) || float.IsInfinity(Layers[i].Time)) Layers[i].Time = 0f;
                if (float.IsNaN(Layers[i].Length) || Layers[i].Length < 0.01f || Layers[i].Length > 600f) Layers[i].Length = 1f;
            }
            int np = (int)r.ReadBits(5);
            ParamTypes = new byte[np];
            Params = new float[np];
            for (int i = 0; i < np; i++)
            {
                ParamTypes[i] = (byte)r.ReadBits(2);
                switch (ParamTypes[i])
                {
                    case 0: Params[i] = r.ReadHalf(); if (float.IsNaN(Params[i]) || float.IsInfinity(Params[i])) Params[i] = 0f; break;
                    case 1: Params[i] = r.ReadVarInt(); break;
                    default: Params[i] = r.ReadBool() ? 1f : 0f; break;
                }
            }
            RendererCount = (int)r.ReadBits(7);
            if (RendererCount > MaxRenderers) RendererCount = MaxRenderers;
            Visible = 0;
            for (int i = 0; i < RendererCount; i++) if (r.ReadBool()) Visible |= 1UL << i;
            Version++;
        }

        public void CopyFrom(HandAnimState o)
        {
            Prefab = o.Prefab; ItemCosmetics = (string[])o.ItemCosmetics.Clone(); Layers = (Layer[])o.Layers.Clone();
            ParamTypes = (byte[])o.ParamTypes.Clone(); Params = (float[])o.Params.Clone();
            RendererCount = o.RendererCount; Visible = o.Visible; Stamp = o.Stamp; Version++;
        }

        public void Clear() { Prefab = ""; ItemCosmetics = new string[0]; Layers = new Layer[0]; ParamTypes = new byte[0]; Params = new float[0]; RendererCount = 0; Visible = 0; Version++; }
    }

    /// <summary>Owner → others, reliable, on change + 10 s refresh: the hand cosmetics of the sender.</summary>
    [NetMessage(PlayerMsgIds.HandSkin, RateLimit = 20)]
    public struct HandSkinMsg : INetMessage
    {
        public HandSkin Skin;
        public void Write(BitWriter w) => Skin.Write(w);
        public void Read(BitReader r) { Skin = new HandSkin(); Skin.Read(r); }
    }

    /// <summary>Owner → others, reliable, on change: animator / renderer state of the item in one hand.</summary>
    [NetMessage(PlayerMsgIds.HandAnim, RateLimit = 90)]
    public struct HandAnimMsg : INetMessage
    {
        public byte Hand;
        public HandAnimState State;
        public void Write(BitWriter w) { w.WriteBits(Hand, 1); State.Write(w); }
        public void Read(BitReader r) { Hand = (byte)r.ReadBits(1); State = new HandAnimState(); State.Read(r); }
    }

    /// <summary>
    /// Sprite-hand replication, owner side + receive + join sync.
    /// <list type="bullet">
    /// <item>Pose stream (PoseState.HandPose): pose sprite id, interact state, grip, hold point, on-screen direction,
    /// hidden flag, non-pose sprite hashes, buff tint (piggybacked, ~5 bytes per sample).</item>
    /// <item><see cref="HandSkinMsg"/>: the hand cosmetics (id, palette, hsv, accessory opacity) on change.</item>
    /// <item><see cref="HandAnimMsg"/>: per hand, the held item's Animator (target state per layer with an entry counter,
    /// normalized time, non-trigger parameters) and its SpriteRenderer visibility mask, on change. One-shot
    /// animations (swing, shot, eat, reload...) are state entries, so they are never lost (reliable).</item>
    /// </list>
    /// </summary>
    internal static class HandLook
    {
        private const float SkinRefresh = 10f, MaskOnlyInterval = 0.1f, ParamFloatEps = 0.04f;

        public static readonly HandSkin LocalSkin = new HandSkin();
        public static readonly HandAnimState[] LocalAnim = { new HandAnimState(), new HandAnimState() };
        private static readonly HandSkin _sample = new HandSkin();
        private static bool _skinSent;
        private static float _nextSkinRefresh;
        private static readonly bool[] _animSent = new bool[2];
        private static readonly float[] _lastMaskSend = new float[2];
        private static readonly bool[] _pending = new bool[2];
        private static readonly HandItem[] _lastItem = new HandItem[2];
        private static readonly List<SpriteRenderer>[] _itemRenderers = { new List<SpriteRenderer>(), new List<SpriteRenderer>() };

        /// <summary>Dev (handskinsend): replicate this cosmetic id instead of the real one (tests the observer fallback).</summary>
        public static string DebugSkinOverride;

        /// <summary>Messages sent (debug counters).</summary>
        public static int SkinSent, AnimSent;

        public static void ForceResend()
        {
            _skinSent = false;
            _animSent[0] = _animSent[1] = false;
        }

        // ---------------- pose piggyback ----------------

        public static void SampleView(ENT_Player p, ENT_Player.Hand h, ref HandPose hp)
        {
            try
            {
                var hi = h.GetHandItem();
                Transform vis = hi != null ? hi.transform : h.handModel;
                var cam = p.cam != null ? p.cam.transform : null;
                if (vis != null && cam != null)
                {
                    Vector3 c = cam.InverseTransformPoint(vis.position);
                    if (c.z > 0.05f) hp.View = new Vector2(c.x / c.z, c.y / c.z);
                }
                if (hi != null) hp.Hidden = !hi.gameObject.activeInHierarchy;
                else hp.Hidden = h.handSprite == null || !h.handSprite.enabled || !h.handSprite.gameObject.activeInHierarchy;
                if (hi == null && !GameAccess.IsPoseSprite(h))
                {
                    hp.CustomSprite = true;
                    hp.BgHash = HandRigs.NameHash(h.curBackgroundSprite);
                    hp.FgHash = HandRigs.NameHash(h.curForegroundSprite);
                }
            }
            catch (Exception e) { CtLog.Debug("[Hands] view sample: " + e.Message); }
        }

        // ---------------- local sampling + send (LateUpdate) ----------------

        public static void TickSend(ENT_Player p)
        {
            if (p == null || p.hands == null || p.hands.Length < 2) return;
            float now = Time.unscaledTime;

            SampleSkin(p, _sample);
            bool refresh = now >= _nextSkinRefresh;
            if (!_skinSent || refresh || !_sample.Same(LocalSkin))
            {
                LocalSkin.CopyFrom(_sample);
                _skinSent = true;
                _nextSkinRefresh = now + SkinRefresh;
                Net.Send(new HandSkinMsg { Skin = LocalSkin }, Target.Others, Delivery.Reliable);
                SkinSent++;
                CtLog.Debug("[Hands] skin " + LocalSkin.Label());
            }

            for (int i = 0; i < 2; i++)
            {
                var st = LocalAnim[i];
                SampleAnim(p.hands[i], i, st, out bool stateChange, out bool maskOnly);
                if (maskOnly) _pending[i] = true;
                if (!_animSent[i] || stateChange || (_pending[i] && now - _lastMaskSend[i] >= MaskOnlyInterval))
                {
                    _animSent[i] = true;
                    _pending[i] = false;
                    _lastMaskSend[i] = now;
                    st.Version++;
                    Net.Send(new HandAnimMsg { Hand = (byte)i, State = st }, Target.Others, Delivery.Reliable);
                    AnimSent++;
                }
            }
        }

        private static void SampleSkin(ENT_Player p, HandSkin into)
        {
            for (int h = 0; h < 2; h++)
            {
                var list = p.hands[h].currentCosmetics;
                int n = list == null ? 0 : Mathf.Min(list.Count, HandSkin.MaxPerHand);
                if (into.Hands[h].Length != n) into.Hands[h] = new HandSkinEntry[n];
                for (int i = 0; i < n; i++)
                {
                    var c = list[i];
                    into.Hands[h][i] = c == null || c.cosmeticData == null ? default : new HandSkinEntry
                    {
                        Id = DebugSkinOverride ?? c.cosmeticData.id ?? "",
                        Palette = (byte)Mathf.Clamp(c.currentPaletteId, 0, 255),
                        Hsv = c.cosmeticData.hsv,
                        AccessoryOpacity = c.accessoryOpacity,
                    };
                }
            }
        }

        /// <summary>
        /// Samples the held item's animator. Returns false when nothing needs sending. <paramref name="stateChange"/>:
        /// item, state entry or parameter changed (send now); <paramref name="maskOnly"/>: only renderer visibility or float parameters drifted (throttled).
        /// </summary>
        private static bool SampleAnim(ENT_Player.Hand hand, int i, HandAnimState st, out bool stateChange, out bool maskOnly)
        {
            stateChange = maskOnly = false;
            bool softChange = false;
            HandItem hi = null;
            try { hi = hand.GetHandItem(); } catch { }
            string prefab = "";
            try { prefab = hi != null && hi.item != null ? hi.item.prefabName ?? "" : ""; } catch { }
            if (hi == null || prefab.Length == 0)
            {
                _lastItem[i] = null;
                if (st.Prefab.Length == 0 && _animSent[i]) return false;
                st.Clear();
                stateChange = true;
                return true;
            }
            if (_lastItem[i] != hi)
            {
                _lastItem[i] = hi;
                _itemRenderers[i].Clear();
                hi.GetComponentsInChildren(true, _itemRenderers[i]);
                st.Clear();
                st.Prefab = prefab;
                try
                {
                    var cos = hi.itemCosmetics;
                    if (cos != null && cos.Count > 0)
                    {
                        var ids = new List<string>();
                        foreach (var c in cos) if (c != null && c.cosmeticInfo != null && ids.Count < 3) ids.Add(c.cosmeticInfo.id);
                        st.ItemCosmetics = ids.ToArray();
                    }
                }
                catch { }
                stateChange = true;
            }

            var a = hi.anim;
            if (a != null && a.isActiveAndEnabled && a.runtimeAnimatorController != null)
            {
                int nl = Mathf.Min(a.layerCount, HandAnimState.MaxLayers);
                if (st.Layers.Length != nl) { st.Layers = new HandAnimState.Layer[nl]; stateChange = true; }
                for (int l = 0; l < nl; l++)
                {
                    var info = a.IsInTransition(l) ? a.GetNextAnimatorStateInfo(l) : a.GetCurrentAnimatorStateInfo(l);
                    ref var L = ref st.Layers[l];
                    bool restarted = info.fullPathHash == L.Hash && info.normalizedTime + 0.05f < L.Time;
                    if (info.fullPathHash != L.Hash || restarted)
                    {
                        L.Hash = info.fullPathHash;
                        L.Entry = (byte)((L.Entry + 1) & 15);
                        stateChange = true;
                    }
                    L.Time = info.normalizedTime;
                    L.Length = info.length;
                }
                var pars = a.parameters;
                int np = 0;
                foreach (var par in pars) if (par.type != AnimatorControllerParameterType.Trigger) np++;
                np = Mathf.Min(np, HandAnimState.MaxParams);
                if (st.Params.Length != np) { st.Params = new float[np]; st.ParamTypes = new byte[np]; stateChange = true; }
                int k = 0;
                foreach (var par in pars)
                {
                    if (par.type == AnimatorControllerParameterType.Trigger || k >= np) continue;
                    float v; byte type;
                    switch (par.type)
                    {
                        case AnimatorControllerParameterType.Float: v = a.GetFloat(par.nameHash); type = 0; break;
                        case AnimatorControllerParameterType.Int: v = a.GetInteger(par.nameHash); type = 1; break;
                        default: v = a.GetBool(par.nameHash) ? 1f : 0f; type = 2; break;
                    }
                    bool diff = type == 0 ? Mathf.Abs(v - st.Params[k]) > ParamFloatEps : v != st.Params[k];
                    if (diff || st.ParamTypes[k] != type)
                    {
                        if (type == 0 && st.ParamTypes[k] == 0) softChange = true; else stateChange = true; // float drift: throttled like the mask
                        st.Params[k] = v; st.ParamTypes[k] = type;
                    }
                    k++;
                }
            }

            var rs = _itemRenderers[i];
            int nr = Mathf.Min(rs.Count, HandAnimState.MaxRenderers);
            ulong mask = 0;
            for (int r = 0; r < nr; r++)
                if (rs[r] != null && rs[r].enabled && rs[r].gameObject.activeInHierarchy) mask |= 1UL << r;
            if (nr != st.RendererCount || mask != st.Visible)
            {
                softChange = true;
                st.RendererCount = nr;
                st.Visible = mask;
            }
            if (softChange && !stateChange) maskOnly = true;
            return stateChange || maskOnly || !_animSent[i];
        }

        // ---------------- receive ----------------

        public static void OnSkin(HandSkinMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.Skin == null) return;
            var rp = RemotePlayers.GetOrAdd(ctx.Sender);
            if (rp == null) return;
            if (!rp.Skin.Same(m.Skin)) CtLog.Info($"[Hands] {rp.Name} hand cosmetics: {m.Skin.Label()}");
            rp.Skin.CopyFrom(m.Skin);
        }

        public static void OnAnim(HandAnimMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.State == null || m.Hand > 1) return;
            var rp = RemotePlayers.GetOrAdd(ctx.Sender);
            if (rp == null) return;
            m.State.Stamp = ctx.SentTime;
            rp.Anim[m.Hand].CopyFrom(m.State);
        }

        // ---------------- join sync (appended to the "players" blob after HeldItems) ----------------

        public static void WriteJoin(BitWriter w)
        {
            int n = Mathf.Min(1 + RemotePlayers.All.Count, NetConst.MaxPlayers);
            w.WriteBits((uint)n, 3);
            w.WriteByte(Net.LocalPeer);
            LocalSkin.Write(w); LocalAnim[0].Write(w); LocalAnim[1].Write(w);
            int written = 1;
            foreach (var rp in RemotePlayers.All.Values)
            {
                if (written >= n) break;
                w.WriteByte(rp.Peer);
                rp.Skin.Write(w); rp.Anim[0].Write(w); rp.Anim[1].Write(w);
                written++;
            }
        }

        public static void ReadJoin(BitReader r)
        {
            if (r.Overflow) return;
            int n = (int)r.ReadBits(3);
            if (n > NetConst.MaxPlayers) n = NetConst.MaxPlayers;
            var log = new System.Text.StringBuilder();
            for (int k = 0; k < n && !r.Overflow; k++)
            {
                byte peer = r.ReadByte();
                var skin = new HandSkin(); skin.Read(r);
                var a0 = new HandAnimState(); a0.Read(r);
                var a1 = new HandAnimState(); a1.Read(r);
                if (r.Overflow || peer == Net.LocalPeer) continue;
                var rp = RemotePlayers.GetOrAdd(peer);
                if (rp == null) continue;
                rp.Skin.CopyFrom(skin);
                a0.Stamp = a1.Stamp = Net.Time;
                rp.Anim[0].CopyFrom(a0); rp.Anim[1].CopyFrom(a1);
                log.Append(" #").Append(peer).Append(' ').Append(skin.Label()).Append(" items=").Append(a0.Prefab.Length > 0 ? a0.Prefab : "-").Append('|').Append(a1.Prefab.Length > 0 ? a1.Prefab : "-");
            }
            CtLog.Info("[Hands] join sync: hand looks" + (log.Length > 0 ? log.ToString() : " (none)"));
        }
    }
}
