using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public enum RemoteHandStyle { Sprites, Primitives, Both }

    /// <summary>[Players] config of the remote hands.</summary>
    internal static class HandConfig
    {
        public static ConfigEntry<RemoteHandStyle> Style;
        public static ConfigEntry<float> Size;
        public static ConfigEntry<float> Reach;

        public static void Bind(ConfigFile cfg)
        {
            if (cfg == null || Style != null) return;
            Style = cfg.Bind("Players", "RemoteHandStyle", RemoteHandStyle.Sprites,
                "How other players' hands are drawn. Sprites: their own hand sprites (cosmetic, palette, poses, held item view " +
                "models and animations), like they see them. Primitives: the old spheres/cylinders and 3D item models. Both: overlaid.");
            Size = cfg.Bind("Players", "RemoteHandSize", 0.34f, new ConfigDescription(
                "Height in metres of another player's hand sprite in the world.", new AcceptableValueRange<float>(0.1f, 1f)));
            Reach = cfg.Bind("Players", "RemoteHandReach", 0.55f, new ConfigDescription(
                "Distance in metres from the eyes at which a free hand is drawn (along the direction its owner sees it).", new AcceptableValueRange<float>(0.3f, 1f)));
        }

        public static RemoteHandStyle Current => Style != null ? Style.Value : RemoteHandStyle.Sprites;
        public static bool Sprites => Current != RemoteHandStyle.Primitives;
        public static bool Primitives => Current != RemoteHandStyle.Sprites;
        public static float HandSize => Size != null ? Size.Value : 0.34f;
        public static float HandReach => Reach != null ? Reach.Value : 0.55f;
    }

    /// <summary>
    /// One hand of another player drawn as that player sees it: the bare hand sprite (pose / special sprite) or the held
    /// item's view model with its Animator, the player's hand cosmetic applied by the game's own Cosmetic_HandItem.SpriteSwap
    /// (palette, HSV, animated swaps), stamina fill, buff tint, hurt flash and a short fall on death. Billboarded toward
    /// this machine's camera at the replicated hand point, rolled so the wrist points to the owner's shoulder, and
    /// mirrored when seen from the front (the palm side of a back-of-hand sprite).
    /// Update phase: <see cref="Update"/> (placement, sprites, animator parameters/states, colours);
    /// LateUpdate phase: <see cref="Late"/> (renderer mask, cosmetic swap, stamina) after the Animator evaluated.
    /// </summary>
    internal sealed class RemoteHand
    {
        public static readonly List<RemoteHand> Live = new List<RemoteHand>();

        public readonly int Id;
        public readonly byte Peer;
        public GameObject Root { get; private set; }
        public bool Shown { get; private set; }
        public string ItemPrefab => _item?.Prefab ?? "";
        public string SkinLabel { get; private set; } = "";
        public bool UnknownSkin { get; private set; }
        public Sprite CurrentSprite => _bare?.Bg != null ? _bare.Bg.sprite : null;
        public int AnimHash { get; private set; }
        /// <summary>Animator states started from the owner's stream (debug).</summary>
        public int Plays { get; private set; }
        /// <summary>Dev: draw this item prefab in the hand instead of the replicated one (null = off).</summary>
        public string DebugPrefab;
        /// <summary>Dev: the current item rig (handcycle measures it).</summary>
        internal HandRigs.ItemRig ItemRigForDebug => _item;
        internal HandRigs.BareRig BareRigForDebug => _bare;

        private HandRigs.BareRig _bare;
        private HandRigs.ItemRig _item;
        private readonly ENT_Player.Hand _fake;
        private readonly Inventory.ItemHand _fakeInv = new Inventory.ItemHand();
        private readonly List<Cosmetic_HandItem> _cos = new List<Cosmetic_HandItem>();
        private readonly List<HandSkinEntry> _cosEntries = new List<HandSkinEntry>();
        private readonly List<Cosmetic_Item> _itemCos = new List<Cosmetic_Item>();
        private HandSkin _skin;
        private int _skinVersion = -1;
        private int _animVersion = -1;
        private readonly byte[] _entries = new byte[HandAnimState.MaxLayers];
        private HandAnimState _anim;
        private float _grip = 1f;
        private bool _itemShown, _bareShown;
        private readonly Color _peerColor;
        private bool _swapFailed;
        private string _loggedMissing;

        // death fall
        private bool _falling;
        private float _shownAt = -10f;
        private float _fallT;
        private Vector3 _fallVel, _fallSpin;

        private static readonly AccessTools.FieldRef<ENT_Player.Hand, ENT_Player> _handPlayer = TryRef();
        private static AccessTools.FieldRef<ENT_Player.Hand, ENT_Player> TryRef()
        {
            try { return AccessTools.FieldRefAccess<ENT_Player.Hand, ENT_Player>("player"); }
            catch (Exception e) { CtLog.Warn("[Hands] ENT_Player.Hand.player not found: " + e.Message); return null; }
        }

        public RemoteHand(byte peer, int id, Color peerColor)
        {
            Peer = peer;
            Id = id;
            _peerColor = peerColor;
            Root = new GameObject($"CT_RemoteHand_{peer}_{(id == 0 ? "L" : "R")}");
            _fake = new ENT_Player.Hand { id = id, currentCosmetics = new List<Cosmetic_HandItem>(), inventoryHand = _fakeInv };
            _fakeInv.hand = _fake;
            Live.Add(this);
        }

        public void Destroy()
        {
            Live.Remove(this);
            HandRigs.Destroy(_bare); _bare = null;
            HandRigs.Destroy(_item); _item = null;
            if (Root != null) UnityEngine.Object.Destroy(Root);
            Root = null;
        }

        public void Hide()
        {
            if (_falling) return;
            SetShown(false);
        }

        private void SetShown(bool v)
        {
            Shown = v;
            if (Root != null && Root.activeSelf != v) Root.SetActive(v);
        }

        // ---------------- Update phase ----------------

        /// <summary>
        /// Places and selects this frame's sprite. <paramref name="handWorld"/>: where the hand is; <paramref name="shoulder"/>
        /// and <paramref name="ownerEye"/>: the owner's body (for roll and mirroring).
        /// </summary>
        public void Update(Vector3 handWorld, Vector3 shoulder, Vector3 ownerEye, in HandPose h, string heldPrefab,
                           HandAnimState anim, HandSkin skin, Color32 tint, bool flash, bool visible)
        {
            if (Root == null) return;
            _falling = false;
            if (!visible || h.Hidden) { SetShown(false); return; }
            if (_bare == null || _bare.Root == null) { _bare = HandRigs.BuildBare(Id, Root.transform); if (_bare == null) { SetShown(false); return; } }
            SetShown(true);
            _shownAt = Time.time;

            // held item view model (rebuilt when the item changes)
            string prefab = heldPrefab ?? "";
            if (prefab.Length == 0 && anim != null) prefab = anim.Prefab ?? "";
            if (DebugPrefab != null) prefab = DebugPrefab; // dev handforce / handcycle
            if (_item != null && _item.Prefab != prefab) { HandRigs.Destroy(_item); _item = null; _animVersion = -1; }
            if (_item == null && prefab.Length > 0)
            {
                _item = HandRigs.BuildItem(prefab, Id, Root.transform);
                _animVersion = -1; _primed = false;
            }
            _itemShown = _item != null;
            _bareShown = !_itemShown;
            if (_bare.Root.activeSelf != _bareShown) _bare.Root.SetActive(_bareShown);
            if (_item != null && _item.Root.activeSelf != _itemShown) _item.Root.SetActive(_itemShown);

            Place(handWorld, shoulder, ownerEye);

            // bare sprite: the vanilla pose, or the special sprite the owner shows
            if (_bareShown)
            {
                Sprite bg = null, fg = null;
                if (h.CustomSprite) { bg = HandRigs.SpriteByHash(h.BgHash); fg = HandRigs.SpriteByHash(h.FgHash); }
                if (bg == null && fg == null) bg = _bare.Poses[Mathf.Clamp(h.Pose, 0, _bare.Poses.Length - 1)] ?? _bare.Poses[0];
                if (_bare.Bg != null && _bare.Bg.sprite != bg) _bare.Bg.sprite = bg;
                if (_bare.Fg != null && _bare.Fg.sprite != fg) _bare.Fg.sprite = fg;
            }

            if (_itemShown && anim != null && anim.Prefab == _item.Prefab && anim.Version != _animVersion) ApplyAnim(anim);
            _anim = anim;

            ResolveSkin(skin, prefab, anim);
            _grip = h.Grip;
            ApplyColors(tint, flash);
        }

        /// <summary>Billboard toward this camera; roll: wrist toward the owner's shoulder on screen; mirror from the front.</summary>
        private void Place(Vector3 pos, Vector3 shoulder, Vector3 ownerEye)
        {
            var cam = Camera.main;
            Quaternion rot;
            bool mirror = false;
            if (cam != null)
            {
                var ct = cam.transform;
                Vector3 view = pos - ct.position;
                if (view.sqrMagnitude < 1e-6f) view = ct.forward;
                Vector3 up = ct.up;
                Vector3 ph = ct.InverseTransformPoint(pos), ps = ct.InverseTransformPoint(shoulder);
                if (ph.z > 0.05f && ps.z > 0.05f)
                {
                    var d = new Vector2(ph.x / ph.z - ps.x / ps.z, ph.y / ph.z - ps.y / ps.z);
                    float w = Mathf.Clamp01(d.magnitude * 6f);
                    if (d.sqrMagnitude > 1e-8f) up = Vector3.Slerp(ct.up, (ct.right * d.x + ct.up * d.y).normalized, w * 0.85f);
                }
                rot = Quaternion.LookRotation(view, up);
                mirror = Vector3.Dot(view, pos - ownerEye) < 0f; // looking at the owner's hand from its palm side
            }
            else rot = Quaternion.LookRotation(pos - ownerEye, Vector3.up);
            float s = HandConfig.HandSize / Mathf.Max(0.05f, _bare != null ? _bare.SpriteHeight : 1f);
            Root.transform.SetPositionAndRotation(pos, rot);
            Root.transform.localScale = new Vector3(mirror ? -s : s, s, s);
            if (_item != null) _item.Root.transform.localScale = Vector3.one * _item.ScaleVsHand;
        }

        private void ApplyAnim(HandAnimState anim)
        {
            _animVersion = anim.Version;
            var a = _item.Anim;
            if (a == null || !a.isActiveAndEnabled) return;
            try
            {
                var pars = _item.Params;
                if (pars != null)
                {
                    int k = 0;
                    foreach (var par in pars)
                    {
                        if (par.type == AnimatorControllerParameterType.Trigger) continue;
                        if (k >= anim.Params.Length) break;
                        byte want = par.type == AnimatorControllerParameterType.Float ? (byte)0 : par.type == AnimatorControllerParameterType.Int ? (byte)1 : (byte)2;
                        if (anim.ParamTypes[k] == want)
                        {
                            switch (want)
                            {
                                case 0: a.SetFloat(par.nameHash, anim.Params[k]); break;
                                case 1: a.SetInteger(par.nameHash, (int)anim.Params[k]); break;
                                default: a.SetBool(par.nameHash, anim.Params[k] != 0f); break;
                            }
                        }
                        k++;
                    }
                }
                float late = Mathf.Clamp((float)(Net.Time - anim.Stamp), 0f, 0.5f);
                for (int l = 0; l < anim.Layers.Length && l < a.layerCount; l++)
                {
                    var L = anim.Layers[l];
                    if (L.Entry == _entries[l] && _primed) continue;
                    _entries[l] = L.Entry;
                    if (L.Hash == 0 || !a.HasState(l, L.Hash)) continue;
                    float t = L.Time + late / Mathf.Max(0.05f, L.Length);
                    a.Play(L.Hash, l, t);
                    Plays++;
                    if (l == 0) AnimHash = L.Hash;
                }
                _primed = true;
            }
            catch (Exception e) { CtLog.Debug("[Hands] anim apply: " + e.Message); }
        }

        private bool _primed;

        private void ResolveSkin(HandSkin skin, string prefab, HandAnimState anim)
        {
            if (skin != _skin || skin != null && skin.Version != _skinVersion)
            {
                _skin = skin;
                _skinVersion = skin != null ? skin.Version : -1;
                _cos.Clear(); _cosEntries.Clear();
                UnknownSkin = false;
                var list = skin != null ? skin.Hands[Id] : new HandSkinEntry[0];
                var label = new System.Text.StringBuilder();
                foreach (var e in list)
                {
                    var c = HandRigs.HandCosmetic(e.Id);
                    label.Append(e.Id).Append('/').Append(e.Palette).Append(c == null ? "(missing)" : "").Append(' ');
                    if (c == null) { if (e.Id != "default") UnknownSkin = true; continue; }
                    _cos.Add(c); _cosEntries.Add(e);
                }
                SkinLabel = label.ToString().Trim();
                if (UnknownSkin && SkinLabel != _loggedMissing) CtLog.Info($"[Hands] peer {Peer} hand {Id}: cosmetic not installed here ({SkinLabel}), default hand tinted with the player colour");
                _loggedMissing = UnknownSkin ? SkinLabel : null;
            }
            _itemCos.Clear();
            if (_itemShown && anim != null && anim.Prefab == prefab)
                foreach (var id in anim.ItemCosmetics) { var c = HandRigs.ItemCosmetic(id); if (c != null) _itemCos.Add(c); }
        }

        private void ApplyColors(Color32 tint32, bool flash)
        {
            Color tint = tint32.a > 0 ? (Color)tint32 : Color.white;
            tint.a = 1f;
            if (UnknownSkin) tint *= Color.Lerp(Color.white, _peerColor, 0.55f);
            if (flash) tint = Color.Lerp(tint, new Color(1f, 0.15f, 0.1f), 0.6f);
            if (_bareShown && _bare.Bg != null) _bare.Bg.color = tint; // alpha 1 (a death fall faded it)
            if (_itemShown && _item.Controllers != null)
                foreach (var hc in _item.Controllers) if (hc != null) hc.SetColor(tint);
        }

        // ---------------- death ----------------

        /// <summary>The owner died: the hands let go and drop for a moment (open pose, spinning, fading).</summary>
        public void StartFall(Vector3 bodyVel)
        {
            if (Root == null || _bare == null || Time.time - _shownAt > 0.5f) return; // drawn until just now (the avatar hid it this frame)
            _falling = true;
            _fallT = 0f;
            var rnd = new System.Random(Peer * 31 + Id);
            _fallVel = bodyVel * 0.5f + new Vector3((float)rnd.NextDouble() - 0.5f, 1.2f, (float)rnd.NextDouble() - 0.5f);
            _fallSpin = new Vector3(0f, 0f, (Id == 0 ? 1f : -1f) * (160f + (float)rnd.NextDouble() * 120f));
            if (_item != null) _item.Root.SetActive(false);
            _itemShown = false; _bareShown = true;
            _bare.Root.SetActive(true);
            if (_bare.Bg != null) _bare.Bg.sprite = _bare.Poses[1] ?? _bare.Poses[0];
            if (_bare.Fg != null) _bare.Fg.sprite = null;
            SetShown(true);
        }

        /// <summary>Per frame while the owner is dead/hidden. Returns true while the fall is still playing.</summary>
        public bool TickFall(float dt)
        {
            if (!_falling || Root == null) { if (!_falling) SetShown(false); return false; }
            _fallT += dt;
            if (_fallT > 1.6f) { _falling = false; SetShown(false); return false; }
            _fallVel += Physics.gravity * dt;
            var t = Root.transform;
            t.position += _fallVel * dt;
            t.rotation = t.rotation * Quaternion.Euler(_fallSpin * dt);
            float a = Mathf.Clamp01(1f - (_fallT - 0.8f) / 0.8f);
            if (_bare?.Bg != null) { var c = _bare.Bg.color; c.a = a; _bare.Bg.color = c; }
            return true;
        }

        public bool Falling => _falling;

        /// <summary>Static pose (killcam corpse): the open hand lying on the floor, palm up.</summary>
        public void PoseStatic(Vector3 pos, Quaternion rot, HandSkin skin)
        {
            // Deferred to the next LateUpdate: the killcam poses the corpse from the death path, which can run inside a
            // physics trigger callback, where the rig copy cannot be stripped (DestroyImmediate is refused there and the
            // copied Hand_Base would stay alive and throw every frame).
            _pendingStatic = (pos, rot, skin);
            if (!DeferStatic) ProcessPending(); // dev (handdefer off): the 0.3.3 behaviour, to reproduce the bug
        }

        /// <summary>Dev (handdefer): false = build the corpse hands immediately like 0.3.3.</summary>
        public static bool DeferStatic = true;

        private (Vector3 pos, Quaternion rot, HandSkin skin)? _pendingStatic;

        /// <summary>LateUpdate: applies a pending static pose (see <see cref="PoseStatic"/>).</summary>
        public void ProcessPending()
        {
            if (_pendingStatic == null) return;
            var (pos, rot, skin) = _pendingStatic.Value;
            _pendingStatic = null;
            ApplyStatic(pos, rot, skin);
        }

        private void ApplyStatic(Vector3 pos, Quaternion rot, HandSkin skin)
        {
            if (Root == null) return;
            _falling = false;
            if (_bare == null || _bare.Root == null) { _bare = HandRigs.BuildBare(Id, Root.transform); if (_bare == null) return; }
            SetShown(true);
            if (_item != null) { HandRigs.Destroy(_item); _item = null; }
            _itemShown = false; _bareShown = true;
            _bare.Root.SetActive(true);
            if (_bare.Bg != null) _bare.Bg.sprite = _bare.Poses[1] ?? _bare.Poses[0];
            float s = HandConfig.HandSize / Mathf.Max(0.05f, _bare.SpriteHeight);
            Root.transform.SetPositionAndRotation(pos, rot);
            Root.transform.localScale = new Vector3(s, s, s);
            ResolveSkin(skin, "", null);
            _grip = 1f;
            ApplyColors(new Color32(255, 255, 255, 255), false);
        }

        // ---------------- LateUpdate phase ----------------

        public void Late()
        {
            if (Root == null || !Shown) return;
            try
            {
                if (_itemShown && _item != null && _anim != null && _anim.Prefab == _item.Prefab && _anim.RendererCount == _item.Renderers.Length)
                {
                    for (int i = 0; i < _item.Renderers.Length; i++)
                    {
                        var r = _item.Renderers[i];
                        if (r == null) continue;
                        bool on = (_anim.Visible & (1UL << i)) != 0;
                        if (r.enabled != on) r.enabled = on;
                        if (on && !r.gameObject.activeInHierarchy) ActivateUpTo(r.transform, _item.Root.transform);
                    }
                }
                ApplyCosmetics();
                ApplyStamina();
            }
            catch (Exception e) { CtLog.Debug("[Hands] late: " + e.Message); }
        }

        private static void ActivateUpTo(Transform t, Transform root)
        {
            for (var c = t; c != null && c != root; c = c.parent) if (!c.gameObject.activeSelf) c.gameObject.SetActive(true);
        }

        private GameObject ActiveRigRoot => _itemShown && _item != null ? _item.Root : _bare?.Root;

        private void ApplyCosmetics()
        {
            if (_swapFailed) return;
            var root = ActiveRigRoot;
            if (root == null) return;
            _fakeInv.currentItem = _itemShown && _item != null ? _item.FakeItem : null;
            if (_handPlayer != null && ENT_Player.playerObject != null) _handPlayer(_fake) = ENT_Player.playerObject; // state-tag swaps
            _fake.currentCosmetics.Clear();
            _fake.currentCosmetics.AddRange(_cos);
            try
            {
                if (_itemShown) foreach (var ic in _itemCos) ic.handItemCosmetic?.SpriteSwap(root, _fake);
                for (int i = 0; i < _cos.Count; i++)
                {
                    var c = _cos[i];
                    var e = _cosEntries[i];
                    // the cosmetic asset is shared with this machine's own hands: swap in the owner's settings for the call
                    int pal = c.currentPaletteId;
                    Vector3 hsv = c.cosmeticData.hsv;
                    float acc = c.accessoryOpacity;
                    int count = c.cosmeticData.palettes != null ? c.cosmeticData.palettes.Count : 0;
                    c.currentPaletteId = count > 0 ? Mathf.Clamp(e.Palette, 0, count - 1) : 0;
                    c.cosmeticData.hsv = e.Hsv;
                    c.accessoryOpacity = e.AccessoryOpacity;
                    try { c.SpriteSwap(root, _fake); }
                    finally { c.currentPaletteId = pal; c.cosmeticData.hsv = hsv; c.accessoryOpacity = acc; }
                }
            }
            catch (Exception ex)
            {
                _swapFailed = true;
                CtLog.Warn($"[Hands] cosmetic swap failed for peer {Peer} hand {Id} ({SkinLabel}): {ex.Message}; drawing the default hand");
            }
        }

        private void ApplyStamina()
        {
            Color stamina = Color.red, outline = Color.red, mask = Color.clear;
            foreach (var c in _cos)
            {
                if (c?.cosmeticData == null || !c.cosmeticData.useCustomStaminaColor) continue;
                stamina = c.GetCustomStaminaColor(); outline = c.GetCustomStaminaOutlineColor(); mask = c.GetOutlineMaskColor();
            }
            var ctrls = _itemShown && _item != null ? _item.Controllers : _bare?.Controllers;
            if (ctrls == null) return;
            float amount = 1f - Mathf.Clamp01(_grip);
            foreach (var hc in ctrls) if (hc != null) hc.SetStaminaInfo(stamina, outline, mask, amount);
        }
    }

    /// <summary>All remote sprite hands: LateUpdate pass + debug.</summary>
    internal static class RemoteHands
    {
        public static void LateTick()
        {
            var live = RemoteHand.Live;
            for (int i = live.Count - 1; i >= 0; i--)
            {
                var h = live[i];
                if (h.Root == null) { live.RemoveAt(i); continue; }
                h.ProcessPending();
                h.Late();
            }
        }

        private static float _lastAt;
        private static int _lastPoses, _lastAnim, _lastSkin;
        private static string _rate = "";

        public static string Describe()
        {
            if (!Net.Active) return "";
            var sb = new System.Text.StringBuilder();
            sb.Append("style=").Append(HandConfig.Current).Append(" me=").Append(HandLook.LocalSkin.Label());
            float now = Time.unscaledTime, span = now - _lastAt;
            if (span > 0.5f)
            {
                _rate = $" sent/s pose={(LocalPlayerSync.PosesSent - _lastPoses) / span:F1} anim={(HandLook.AnimSent - _lastAnim) / span:F2} skin={(HandLook.SkinSent - _lastSkin) / span:F2}";
                _lastAt = now; _lastPoses = LocalPlayerSync.PosesSent; _lastAnim = HandLook.AnimSent; _lastSkin = HandLook.SkinSent;
            }
            sb.Append(_rate);
            foreach (var rp in RemotePlayers.All.Values)
            {
                sb.Append(" [").Append(rp.Name).Append(" skin=").Append(rp.Skin.Label());
                var hands = rp.Avatar?.Hands;
                if (hands != null)
                    foreach (var h in hands)
                    {
                        if (h == null) continue;
                        sb.Append(h.Id == 0 ? " L:" : " R:").Append(h.Shown ? "shown" : "hidden");
                        if (h.Shown)
                        {
                            if (h.ItemPrefab.Length > 0) sb.Append(" item=").Append(h.ItemPrefab).Append(" state=").Append(h.AnimHash).Append(" plays=").Append(h.Plays);
                            else sb.Append(" sprite=").Append(h.CurrentSprite != null ? h.CurrentSprite.name : "-");
                            if (h.UnknownSkin) sb.Append(" fallback");
                        }
                    }
                sb.Append(']');
            }
            return sb.ToString();
        }
    }
}
