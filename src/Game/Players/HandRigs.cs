using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Builds the visual-only sprite rigs remote hands are drawn with, and resolves what the wire refers to.
    ///
    /// How the game draws the local hands (Assembly-CSharp, verified in game with the <c>handsinfo</c> dev action):
    /// <list type="bullet">
    /// <item>Each ENT_Player.Hand has a <c>handModel</c> (ViewSway) under the "Inventory Camera" (layer Player, depth-cleared
    /// overlay over the main camera) with a background SpriteRenderer (<c>handSprite</c>, Hand_Base + Hand_SpriteController)
    /// and a foreground child. The right hand's background is mirrored (localScale.x = -1). Material
    /// "Item_Hand_Material", shader "Dark Machine/SHDR_Base_Inventory" (palette, stamina fill, outline, HSV).</item>
    /// <item>ENT_Player.HandAnimation picks the background sprite each frame from <c>handPoses</c> (normal, open, grab,
    /// sprint, crouch; HND_B1A1..) by state (hanging/grab/hold = grab, fire held = open, crouch, sprint, else normal)
    /// and tints it with buff colours. Handhold modules, computers, perks and Hand_Takeover set other sprites.</item>
    /// <item>A held item replaces the bare hand: <c>Item.InitializeInHand</c> instantiates <c>Item.handItemAsset</c> (a HandItem
    /// view model: sprites incl. the gripping hand, an Animator driven by the item script's parameters/triggers) under
    /// <c>Inventory.playerInventoryRoot</c>, mirrored on x for the left hand, and drops the bare hand off screen.</item>
    /// <item>Hand cosmetics (Cosmetic_HandItem, from the asset database or imported at runtime from
    /// White Knuckle_Data/Mods/Cosmetics/Hands/*: cosmetic-handitem-settings.json + Sprites/Palettes/Interacts PNGs via
    /// RuntimeSpriteImporter) are a post-process: every LateUpdate Hand_Base.ProcessCosmetics calls
    /// <c>SpriteSwap(root, hand)</c>, which swaps each SpriteRenderer's sprite by name (swapSprites, animated by
    /// framerate), puts a pooled material copy on it with the palette texture (_PaletteBase), _HSV, secondary textures and
    /// material overrides; FXManager returns the sprites/materials at the end of the frame. The choice is saved in
    /// SettingsManager.settings.cosmeticSaveData (left/right id + per-cosmetic "palette:", "hue:"... data).
    /// Item skins (Cosmetic_Item.handItemCosmetic) swap the item's sprites the same way.</item>
    /// </list>
    /// Remote rigs are copies of these objects (stripped to Transform, SpriteRenderer, Animator, Hand_SpriteController,
    /// SpriteMask, SortingGroup) on the Default layer, so the game's own frame selection (pose sprites, Animator
    /// controller, SpriteSwap with the remote player's cosmetic) runs on them.
    /// </summary>
    internal static class HandRigs
    {
        // ---------------- sprite name hashes ----------------

        public static uint NameHash(Sprite s) => s == null ? 0u : NameHash(s.name);

        public static uint NameHash(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0u;
            uint h = 2166136261u;
            foreach (char c in s) { h ^= c; h *= 16777619u; }
            return h == 0 ? 1u : h;
        }

        private static Dictionary<uint, Sprite> _spritesByHash;
        private static float _nextSpriteScan;

        public static Sprite SpriteByHash(uint hash)
        {
            if (hash == 0) return null;
            if (_spritesByHash != null && _spritesByHash.TryGetValue(hash, out var s) && s != null) return s;
            if (_spritesByHash != null && Time.unscaledTime < _nextSpriteScan) return null;
            _nextSpriteScan = Time.unscaledTime + 5f;
            _spritesByHash = new Dictionary<uint, Sprite>();
            foreach (var sp in Resources.FindObjectsOfTypeAll<Sprite>())
            {
                if (sp == null) continue;
                uint h = NameHash(sp.name);
                // prefer hand sprites on (unlikely) name collisions
                if (!_spritesByHash.TryGetValue(h, out var old) || old == null || (!old.name.StartsWith("HND_") && sp.name.StartsWith("HND_")))
                    _spritesByHash[h] = sp;
            }
            CtLog.Debug($"[Hands] sprite table: {_spritesByHash.Count} sprites");
            return _spritesByHash.TryGetValue(hash, out s) ? s : null;
        }

        // ---------------- cosmetics ----------------

        private static readonly AccessTools.FieldRef<Dictionary<string, Cosmetic_HandItem>> _handDict =
            TryStaticRef<Dictionary<string, Cosmetic_HandItem>>(typeof(CL_CosmeticManager), "cosmeticHandDict");
        private static readonly AccessTools.FieldRef<Dictionary<string, Cosmetic_Item>> _itemDict =
            TryStaticRef<Dictionary<string, Cosmetic_Item>>(typeof(CL_CosmeticManager), "cosmeticItemDict");

        private static AccessTools.FieldRef<T> TryStaticRef<T>(Type type, string name)
        {
            try { return AccessTools.StaticFieldRefAccess<T>(AccessTools.Field(type, name)); }
            catch (Exception e) { CtLog.Warn($"[Hands] {type.Name}.{name} not found: {e.Message}"); return null; }
        }

        public static Cosmetic_HandItem HandCosmetic(string id)
        {
            if (string.IsNullOrEmpty(id) || _handDict == null) return null;
            try { var d = _handDict(); return d != null && d.TryGetValue(id, out var c) ? c : null; } catch { return null; }
        }

        public static Cosmetic_Item ItemCosmetic(string id)
        {
            if (string.IsNullOrEmpty(id) || _itemDict == null) return null;
            try { var d = _itemDict(); return d != null && d.TryGetValue(id, out var c) ? c : null; } catch { return null; }
        }

        // ---------------- rig construction ----------------

        private static readonly Type _sortingGroup = AccessTools.TypeByName("UnityEngine.Rendering.SortingGroup");

        private static bool Keep(Component c)
        {
            if (c is Transform || c is SpriteRenderer || c is Animator || c is Hand_SpriteController || c is SpriteMask) return true;
            return _sortingGroup != null && _sortingGroup.IsInstanceOfType(c);
        }

        /// <summary>
        /// Removes every non-visual component (dependents first; a few passes for RequireComponent chains). Behaviours are
        /// disabled first, so a component that cannot be destroyed immediately (Unity refuses DestroyImmediate inside
        /// physics / animation-event / render callbacks) never runs; leftovers are destroyed at the end of the frame.
        /// </summary>
        private static void Strip(GameObject go)
        {
            for (int pass = 0; pass < 4; pass++)
            {
                bool any = false;
                var comps = go.GetComponentsInChildren<Component>(true);
                for (int i = comps.Length - 1; i >= 0; i--)
                {
                    var c = comps[i];
                    if (c == null || Keep(c)) continue;
                    any = true;
                    try
                    {
                        if (c is Behaviour b) b.enabled = false;
                        else if (c is Renderer r) r.enabled = false;
                        UnityEngine.Object.DestroyImmediate(c);
                    }
                    catch { }
                }
                if (!any) break;
            }
            int left = 0;
            foreach (var c in go.GetComponentsInChildren<Component>(true))
            {
                if (c == null || Keep(c)) continue;
                left++;
                if (c is ParticleSystem ps) { try { ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); } catch { } }
                UnityEngine.Object.Destroy(c);
            }
            if (left > 0 && !_warnedStrip)
            {
                _warnedStrip = true;
                CtLog.Warn($"[Hands] {left} components of a rig copy could not be removed at once (disabled, destroyed at the end of the frame)");
            }
        }

        private static bool _warnedStrip;

        /// <summary>Default layer + an own material instance per renderer (Hand_SpriteController writes stamina into sharedMaterial).</summary>
        private static void Prepare(GameObject go, List<Material> owned)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 0;
            foreach (var r in go.GetComponentsInChildren<SpriteRenderer>(true))
            {
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                if (r.sharedMaterial == null) continue;
                var m = new Material(r.sharedMaterial) { name = r.sharedMaterial.name + " (CT remote hand)" };
                owned.Add(m);
                r.sharedMaterial = m;
            }
        }

        public sealed class BareRig
        {
            public GameObject Root;
            public SpriteRenderer Bg, Fg;
            public Sprite[] Poses = new Sprite[GameAccess.PoseNames.Length];
            public Hand_SpriteController[] Controllers;
            public SpriteRenderer[] Renderers;
            public float SpriteHeight = 1f;   // height of the "normal" pose sprite in rig units
            public readonly List<Material> Owned = new List<Material>();
        }

        public sealed class ItemRig
        {
            public string Prefab;
            public GameObject Root;
            public Animator Anim;
            public SpriteRenderer[] Renderers;
            public Hand_SpriteController[] Controllers;
            public float ScaleVsHand = 1f;    // item root scale relative to the bare hand model (vanilla: inventory root vs hand model)
            public float SwayScale = 1f;      // the view model's ViewSway.scale (applied at Start in vanilla)
            public float AssetScale = 1f;     // the prefab root's localScale.x
            public Item FakeItem;
            public readonly List<Material> Owned = new List<Material>();
            public AnimatorControllerParameter[] Params;
        }

        /// <summary>Copy of the local player's bare hand <paramref name="id"/> (its sprites, mirroring and material).</summary>
        public static BareRig BuildBare(int id, Transform parent)
        {
            var p = ENT_Player.playerObject;
            if (p == null || p.hands == null || id >= p.hands.Length) return null;
            var hand = p.hands[id];
            if (hand?.handSprite == null) return null;
            var holder = new GameObject("CT_Hand" + (id == 0 ? "L" : "R") + "_Bare");
            holder.SetActive(false);
            holder.transform.SetParent(parent, false);
            try
            {
                var src = hand.handSprite.gameObject;
                var inst = UnityEngine.Object.Instantiate(src, holder.transform, false);
                inst.name = src.name;
                inst.transform.localPosition = Vector3.zero;
                inst.transform.localRotation = Quaternion.identity;
                inst.transform.localScale = src.transform.localScale; // the right hand's background is mirrored
                Strip(holder);
                var rig = new BareRig { Root = holder };
                Prepare(holder, rig.Owned);
                rig.Bg = inst.GetComponent<SpriteRenderer>();
                if (hand.handForegroundSprite != null && hand.handForegroundSprite.transform.IsChildOf(src.transform))
                {
                    string path = RelPath(src.transform, hand.handForegroundSprite.transform);
                    var fgT = path.Length == 0 ? null : inst.transform.Find(path);
                    rig.Fg = fgT != null ? fgT.GetComponent<SpriteRenderer>() : null;
                }
                if (hand.handPoses != null)
                    for (int i = 0; i < GameAccess.PoseNames.Length; i++)
                        rig.Poses[i] = hand.GetPoseSprite(GameAccess.PoseNames[i]);
                var normal = rig.Poses[0];
                if (normal != null) rig.SpriteHeight = Mathf.Max(0.05f, normal.bounds.size.y);
                rig.Controllers = holder.GetComponentsInChildren<Hand_SpriteController>(true);
                rig.Renderers = holder.GetComponentsInChildren<SpriteRenderer>(true);
                holder.SetActive(true);
                return rig;
            }
            catch (Exception e)
            {
                CtLog.Warn("[Hands] bare hand rig failed: " + e.Message);
                UnityEngine.Object.Destroy(holder);
                return null;
            }
        }

        private static readonly HashSet<string> _noRig = new HashSet<string>();

        /// <summary>Visual copy of the HandItem view model of item prefab <paramref name="prefab"/> (null if unknown here).</summary>
        public static ItemRig BuildItem(string prefab, int hand, Transform parent)
        {
            if (string.IsNullOrEmpty(prefab) || _noRig.Contains(prefab)) return null;
            HandItem asset = null;
            Item data = null;
            try
            {
                var io = CL_AssetManager.GetItemObjectPrefab(prefab);
                data = io != null ? io.itemData : null;
                asset = data?.handItemAsset;
            }
            catch { }
            if (asset == null)
            {
                _noRig.Add(prefab);
                CtLog.Warn("[Hands] no hand item view model for " + prefab);
                return null;
            }
            var holder = new GameObject("CT_HandItem_" + prefab);
            holder.SetActive(false);
            holder.transform.SetParent(parent, false);
            try
            {
                var inst = UnityEngine.Object.Instantiate(asset.gameObject, holder.transform, false);
                inst.name = asset.name;
                inst.transform.localPosition = Vector3.zero;
                inst.transform.localRotation = Quaternion.identity;
                // like Item.InitializeInHand (x mirrored for the left hand) and then ViewSway.Start, which multiplies the
                // view model's scale by its sway scale (changeInitialScale). Many view models are authored at scale 1 with
                // a 0.32 sway scale (handgun, crossbow, roaches, slug grubs, cleaver...): without it they came out ~3x too big.
                var ls = asset.transform.localScale;
                var sway = asset.GetComponent<ViewSway>();
                float swayScale = sway != null && sway.changeInitialScale && !HandScan.LegacySizing ? sway.scale : 1f;
                inst.transform.localScale = new Vector3(hand == 0 ? -ls.x : ls.x, ls.y, ls.z) * swayScale;
                Strip(holder);
                var rig = new ItemRig { Prefab = prefab, Root = holder, SwayScale = swayScale, AssetScale = ls.x };
                Prepare(holder, rig.Owned);
                rig.Anim = inst.GetComponent<Animator>();
                if (rig.Anim != null)
                {
                    rig.Anim.fireEvents = false; // the item script that receives the events is not there
                    rig.Anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    rig.Anim.applyRootMotion = false;
                    rig.Anim.keepAnimatorStateOnDisable = true;
                }
                rig.Renderers = holder.GetComponentsInChildren<SpriteRenderer>(true);
                rig.Controllers = holder.GetComponentsInChildren<Hand_SpriteController>(true);

                // relative scale item vs bare hand as in vanilla: the item lives under Inventory.playerInventoryRoot,
                // the bare hand under its handModel
                var p = ENT_Player.playerObject;
                float handLossy = p != null && p.hands != null && p.hands.Length > hand ? Mathf.Abs(p.hands[hand].handModel.lossyScale.x) : 1f;
                float invLossy = Inventory.instance != null && Inventory.instance.playerInventoryRoot != null ? Mathf.Abs(Inventory.instance.playerInventoryRoot.lossyScale.x) : handLossy;
                rig.ScaleVsHand = handLossy > 1e-4f ? invLossy / handLossy : 1f;

                // a disabled plain HandItem + a fake Item, so cosmetic swaps that require an item name (and item skins) work
                var hi = inst.AddComponent<HandItem>();
                hi.enabled = false;
                var fake = new Item { itemName = data.itemName, prefabName = prefab, handItemAsset = asset };
                AccessTools.Field(typeof(Item), "handItem")?.SetValue(fake, hi);
                hi.item = fake;
                rig.FakeItem = fake;

                holder.SetActive(true);
                if (rig.Anim != null) rig.Params = rig.Anim.parameters;
                return rig;
            }
            catch (Exception e)
            {
                CtLog.Warn("[Hands] hand item rig for " + prefab + " failed: " + e.Message);
                _noRig.Add(prefab);
                UnityEngine.Object.Destroy(holder);
                return null;
            }
        }

        public static void Destroy(BareRig r)
        {
            if (r == null) return;
            if (r.Root != null) UnityEngine.Object.Destroy(r.Root);
            foreach (var m in r.Owned) if (m != null) UnityEngine.Object.Destroy(m);
        }

        public static void Destroy(ItemRig r)
        {
            if (r == null) return;
            if (r.Root != null) UnityEngine.Object.Destroy(r.Root);
            foreach (var m in r.Owned) if (m != null) UnityEngine.Object.Destroy(m);
        }

        private static string RelPath(Transform root, Transform t)
        {
            string s = "";
            for (var c = t; c != null && c != root; c = c.parent) s = s.Length == 0 ? c.name : c.name + "/" + s;
            return s;
        }
    }
}
