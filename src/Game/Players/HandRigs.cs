using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class HandRigs
    {
        public static bool LegacySizing;


        public static uint NameHash(Sprite s) => s == null ? 0u : NameHash(s.name);

        public static uint NameHash(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0u;
            uint h = 2166136261u;
            foreach (char c in s) { h ^= c; h *= 16777619u; }
            return h == 0 ? 1u : h;
        }

        private static Dictionary<uint, Sprite> _spritesByHash;
        private static readonly Dictionary<uint, int> _missingSprites = new Dictionary<uint, int>();
        private static float _nextSpriteScan;

        public static Sprite SpriteByHash(uint hash)
        {
            if (hash == 0) return null;
            if (_spritesByHash != null && _spritesByHash.TryGetValue(hash, out var s) && s != null) return s;
            if (_spritesByHash != null && Time.unscaledTime < _nextSpriteScan) return null;
            if (_missingSprites.TryGetValue(hash, out int misses) && misses >= 3) return null;
            _nextSpriteScan = Time.unscaledTime + 5f;
            _spritesByHash = new Dictionary<uint, Sprite>();
            foreach (var sp in Resources.FindObjectsOfTypeAll<Sprite>())
            {
                if (sp == null) continue;
                uint h = NameHash(sp.name);
                if (!_spritesByHash.TryGetValue(h, out var old) || old == null || (!old.name.StartsWith("HND_") && sp.name.StartsWith("HND_")))
                    _spritesByHash[h] = sp;
            }
            CtLog.Debug($"[Hands] sprite table: {_spritesByHash.Count} sprites");
            if (_spritesByHash.TryGetValue(hash, out s)) return s;
            _missingSprites[hash] = misses + 1;
            return null;
        }


        private static readonly AccessTools.FieldRef<Dictionary<string, Cosmetic_HandItem>> _handDict =
            GameReflection.StaticRef<Dictionary<string, Cosmetic_HandItem>>(typeof(CL_CosmeticManager), "cosmeticHandDict");
        private static readonly AccessTools.FieldRef<Dictionary<string, Cosmetic_Item>> _itemDict =
            GameReflection.StaticRef<Dictionary<string, Cosmetic_Item>>(typeof(CL_CosmeticManager), "cosmeticItemDict");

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


        private static readonly Type _sortingGroup = AccessTools.TypeByName("UnityEngine.Rendering.SortingGroup");

        private static bool Keep(Component c)
        {
            if (c is Transform || c is SpriteRenderer || c is Animator || c is Hand_SpriteController || c is SpriteMask) return true;
            return _sortingGroup != null && _sortingGroup.IsInstanceOfType(c);
        }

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
            public Sprite[] Poses = new Sprite[PlayerAccess.PoseNames.Length];
            public Hand_SpriteController[] Controllers;
            public SpriteRenderer[] Renderers;
            public float SpriteHeight = 1f;
            public readonly List<Material> Owned = new List<Material>();
        }

        public sealed class ItemRig
        {
            public string Prefab;
            public GameObject Root;
            public Animator Anim;
            public SpriteRenderer[] Renderers;
            public Hand_SpriteController[] Controllers;
            public float ScaleVsHand = 1f;
            public float SwayScale = 1f;
            public float AssetScale = 1f;
            public Item FakeItem;
            public readonly List<Material> Owned = new List<Material>();
            public AnimatorControllerParameter[] Params;
        }

        public static BareRig BuildBare(int id, Transform parent)
        {
            var p = ENT_Player.playerObject;
            if (p == null || p.hands == null || id >= p.hands.Length) return null;
            var hand = p.hands[id];
            if (hand?.handSprite == null) return null;
            var holder = new GameObject("CT_Hand" + (id == 0 ? "L" : "R") + "_Bare");
            holder.SetActive(false);
            holder.transform.SetParent(parent, false);
            BareRig rig = null;
            try
            {
                var src = hand.handSprite.gameObject;
                var inst = UnityEngine.Object.Instantiate(src, holder.transform, false);
                inst.name = src.name;
                inst.transform.localPosition = Vector3.zero;
                inst.transform.localRotation = Quaternion.identity;
                inst.transform.localScale = src.transform.localScale;
                Strip(holder);
                rig = new BareRig { Root = holder };
                Prepare(holder, rig.Owned);
                rig.Bg = inst.GetComponent<SpriteRenderer>();
                if (hand.handForegroundSprite != null && hand.handForegroundSprite.transform.IsChildOf(src.transform))
                {
                    string path = RelPath(src.transform, hand.handForegroundSprite.transform);
                    var fgT = path.Length == 0 ? null : inst.transform.Find(path);
                    rig.Fg = fgT != null ? fgT.GetComponent<SpriteRenderer>() : null;
                }
                if (hand.handPoses != null)
                    for (int i = 0; i < PlayerAccess.PoseNames.Length; i++)
                        rig.Poses[i] = hand.GetPoseSprite(PlayerAccess.PoseNames[i]);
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
                if (rig != null) Destroy(rig); else UnityEngine.Object.Destroy(holder);
                return null;
            }
        }

        private static readonly HashSet<string> _noRig = new HashSet<string>();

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
            ItemRig rig = null;
            try
            {
                var inst = UnityEngine.Object.Instantiate(asset.gameObject, holder.transform, false);
                inst.name = asset.name;
                inst.transform.localPosition = Vector3.zero;
                inst.transform.localRotation = Quaternion.identity;
                var ls = asset.transform.localScale;
                var sway = asset.GetComponent<ViewSway>();
                float swayScale = sway != null && sway.changeInitialScale && !LegacySizing ? sway.scale : 1f;
                inst.transform.localScale = new Vector3(hand == 0 ? -ls.x : ls.x, ls.y, ls.z) * swayScale;
                Strip(holder);
                rig = new ItemRig { Prefab = prefab, Root = holder, SwayScale = swayScale, AssetScale = ls.x };
                Prepare(holder, rig.Owned);
                rig.Anim = inst.GetComponent<Animator>();
                if (rig.Anim != null)
                {
                    rig.Anim.fireEvents = false;
                    rig.Anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    rig.Anim.applyRootMotion = false;
                    rig.Anim.keepAnimatorStateOnDisable = true;
                }
                rig.Renderers = holder.GetComponentsInChildren<SpriteRenderer>(true);
                rig.Controllers = holder.GetComponentsInChildren<Hand_SpriteController>(true);

                var p = ENT_Player.playerObject;
                float handLossy = p != null && p.hands != null && p.hands.Length > hand ? Mathf.Abs(p.hands[hand].handModel.lossyScale.x) : 1f;
                float invLossy = Inventory.instance != null && Inventory.instance.playerInventoryRoot != null ? Mathf.Abs(Inventory.instance.playerInventoryRoot.lossyScale.x) : handLossy;
                rig.ScaleVsHand = handLossy > 1e-4f ? invLossy / handLossy : 1f;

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
                if (rig != null) Destroy(rig); else UnityEngine.Object.Destroy(holder);
                return null;
            }
        }

        public static void Destroy(BareRig r)
        {
            if (r == null) return;
            if (r.Root != null) UnityEngine.Object.Destroy(r.Root);
            foreach (var m in r.Owned) if (m != null) UnityEngine.Object.Destroy(m);
            r.Owned.Clear();
        }

        public static void Destroy(ItemRig r)
        {
            if (r == null) return;
            if (r.Root != null) UnityEngine.Object.Destroy(r.Root);
            foreach (var m in r.Owned) if (m != null) UnityEngine.Object.Destroy(m);
            r.Owned.Clear();
        }

        private static string RelPath(Transform root, Transform t)
        {
            string s = "";
            for (var c = t; c != null && c != root; c = c.parent) s = s.Length == 0 ? c.name : c.name + "/" + s;
            return s;
        }
    }
}
