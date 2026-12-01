using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Visual-only copy of an item held by a remote player.
    ///
    /// Model choice: the local player's held item is a HandItem — a first-person view model made of sprites on the
    /// player's inventory/overlay camera (Item.InitializeInHand instantiates Item.handItemAsset under
    /// Inventory.playerInventoryRoot), which cannot be seen from a third-person view. The item's world model is the
    /// Item_Object prefab (CL_AssetManager.GetItemObjectPrefab(prefabName), the same lookup the item spawner uses), so
    /// that is what is shown in the remote avatar's hand, oriented like a vanilla drop (aim * LookRotation(upDirection)).
    ///
    /// The copy is instantiated under an inactive holder (no Awake/OnEnable/Start runs), then stripped down to
    /// Transform, MeshFilter, renderers, LODGroup, Unity Light and CL_Lamp: colliders, rigidbodies, joints, audio, the
    /// Item_Object and every other gameplay script are removed before it is activated, so it can't be picked up, hit,
    /// pushed, adopted by the item replication, or run game logic. Lights: the game lights the world with CL_Lamp
    /// (FXManager), not Unity lights. A flashlight's lamp is Item_Object_Flashlight.lamp — the copy keeps it, aims it
    /// along the remote player's view every frame and drives its on/off and intensity from the replicated state, so
    /// the beam really lights the world here. Items without a lamp on their world model borrow the lamps of their
    /// HandItem asset (fields copied with JsonUtility).
    /// </summary>
    internal sealed class HeldItemVisual
    {
        private static readonly HashSet<string> _unknown = new HashSet<string>();

        public string Prefab { get; }
        public GameObject Root { get; private set; }

        private readonly Transform _model;
        private readonly Quaternion _modelRot = Quaternion.identity;
        private readonly Renderer[] _renderers;
        private readonly List<CL_Lamp> _lamps = new List<CL_Lamp>();
        private readonly CL_Lamp _primary;   // the lamp driven by the replicated intensity and aimed (flashlight beam)
        private bool _renderersOn = true;
        private bool _sized;

        private HeldItemVisual(string prefab, GameObject root, Transform model, Quaternion modelRot, CL_Lamp primary)
        {
            Prefab = prefab;
            Root = root;
            _model = model;
            _modelRot = modelRot;
            _primary = primary;
            _renderers = root.GetComponentsInChildren<Renderer>(true);
            root.GetComponentsInChildren(true, _lamps);
        }

        /// <summary>Builds the copy (null if the prefab is unknown here). <paramref name="withModel"/> false = lamp only.</summary>
        public static HeldItemVisual Create(string prefab, Transform parent, bool withModel)
        {
            if (string.IsNullOrEmpty(prefab) || _unknown.Contains(prefab)) return null;
            Item_Object asset = null;
            try { asset = CL_AssetManager.GetItemObjectPrefab(prefab); } catch { }
            if (asset == null)
            {
                _unknown.Add(prefab);
                CtLog.Warn("[Players] held item: unknown item prefab " + prefab);
                return null;
            }

            var root = new GameObject("CT_HeldItem_" + prefab);
            root.SetActive(false); // children instantiated below stay inactive: none of their scripts wake up
            root.transform.SetParent(parent, false);
            try
            {
                var inst = Object.Instantiate(asset.gameObject, root.transform, false);
                inst.name = prefab;
                inst.transform.localPosition = Vector3.zero;
                var modelRot = Quaternion.identity;
                try { if (asset.itemData != null && asset.itemData.upDirection.sqrMagnitude > 1e-4f) modelRot = Quaternion.LookRotation(asset.itemData.upDirection); } catch { }
                inst.transform.localRotation = modelRot;

                CL_Lamp primary = null;
                var fl = inst.GetComponent<Item_Object_Flashlight>();
                if (fl != null && fl.lamp != null)
                {
                    primary = fl.lamp;
                    fl.lamp = null; // its OnDestroy destroys the lamp
                    primary.transform.SetParent(root.transform, true); // like the game: the beam is driven in world space
                    primary.gameObject.SetActive(true);
                }

                Strip(root, withModel);

                int inventoryLayer = LayerMask.NameToLayer("Inventory");
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    if (inventoryLayer >= 0 && t.gameObject.layer == inventoryLayer) t.gameObject.layer = 0;

                if (primary == null)
                {
                    primary = inst.GetComponentInChildren<CL_Lamp>(true);
                    if (primary == null) primary = BorrowHandLamp(asset, root.transform);
                }

                var v = new HeldItemVisual(prefab, root, withModel ? inst.transform : null, modelRot, primary);
                foreach (var l in v._lamps) if (l != null) l.enabled = false; // off until the owner says it is on
                root.SetActive(true);
                return v;
            }
            catch (System.Exception e)
            {
                CtLog.Warn("[Players] held item visual for " + prefab + " failed: " + e.Message);
                _unknown.Add(prefab);
                Object.Destroy(root);
                return null;
            }
        }

        private static bool Keep(Component c, bool withModel)
        {
            if (c is Transform || c is CL_Lamp || c is Light) return true;
            if (!withModel) return false;
            if (c is ParticleSystemRenderer) return false;
            return c is MeshFilter || c is Renderer || c is LODGroup;
        }

        /// <summary>Removes every non-visual component (dependents first; a few passes for RequireComponent chains).</summary>
        private static void Strip(GameObject go, bool withModel)
        {
            for (int pass = 0; pass < 4; pass++)
            {
                bool any = false;
                var comps = go.GetComponentsInChildren<Component>(true);
                for (int i = comps.Length - 1; i >= 0; i--)
                {
                    var c = comps[i];
                    if (c == null || Keep(c, withModel)) continue;
                    any = true;
                    if (RequiredByOther(c)) continue; // a later pass, once its dependent is gone (no Unity "depends on it" error)
                    try { Object.DestroyImmediate(c); } catch { }
                }
                if (!any) break;
            }
        }

        /// <summary>True when another component on the same GameObject has a [RequireComponent] for c's type.</summary>
        private static bool RequiredByOther(Component c)
        {
            var t = c.GetType();
            foreach (var other in c.GetComponents<Component>())
            {
                if (other == null || ReferenceEquals(other, c)) continue;
                foreach (RequireComponent rc in other.GetType().GetCustomAttributes(typeof(RequireComponent), true))
                {
                    if ((rc.m_Type0 != null && rc.m_Type0.IsAssignableFrom(t)) || (rc.m_Type1 != null && rc.m_Type1.IsAssignableFrom(t))
                        || (rc.m_Type2 != null && rc.m_Type2.IsAssignableFrom(t))) return true;
                }
            }
            return false;
        }

        private static CL_Lamp BorrowHandLamp(Item_Object asset, Transform root)
        {
            try
            {
                var hand = asset.itemData?.handItemAsset;
                var src = hand != null ? hand.GetComponentInChildren<CL_Lamp>(true) : null;
                if (src == null) return null;
                var go = new GameObject("Lamp");
                go.transform.SetParent(root, false);
                var l = go.AddComponent<CL_Lamp>();
                JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(src), l);
                return l;
            }
            catch (System.Exception e) { CtLog.Debug("[Players] borrow hand lamp: " + e.Message); return null; }
        }

        /// <summary>Per frame: place at <paramref name="pos"/> facing <paramref name="aim"/>, apply the lamp state.</summary>
        public void Place(Vector3 pos, Quaternion aim, bool lampOn, float intensity, bool hideModel)
        {
            if (Root == null) return;
            Root.transform.SetPositionAndRotation(pos, aim);
            if (_model != null) _model.localRotation = _modelRot;

            bool show = !hideModel;
            if (show != _renderersOn)
            {
                _renderersOn = show;
                foreach (var r in _renderers) if (r != null) r.enabled = show;
            }
            if (!_sized && _model != null) FitSize();

            foreach (var l in _lamps)
            {
                if (l == null) continue;
                if (l.enabled != lampOn) l.enabled = lampOn;
            }
            if (_primary != null)
            {
                if (_primary.enabled != lampOn) _primary.enabled = lampOn;
                if (lampOn)
                {
                    _primary.transform.SetPositionAndRotation(pos + aim * new Vector3(0f, 0.02f, 0.18f), aim);
                    if (intensity > 0f) _primary.intensity = intensity;
                    try { if (FXManager.fxMan != null) _primary.MoveToFrontOfQueue(); } catch { }
                }
            }
        }

        /// <summary>Very large world models (e.g. long tools) are scaled down to hand size once.</summary>
        private void FitSize()
        {
            _sized = true;
            bool has = false;
            var b = new Bounds();
            foreach (var r in _renderers)
            {
                if (r == null || r is ParticleSystemRenderer) continue;
                if (!has) { b = r.bounds; has = true; } else b.Encapsulate(r.bounds);
            }
            if (!has) return;
            float size = b.size.magnitude;
            if (size > 1.4f) _model.localScale *= 1.4f / size;
        }

        public void Destroy()
        {
            if (Root != null) Object.Destroy(Root);
            Root = null;
        }
    }
}
