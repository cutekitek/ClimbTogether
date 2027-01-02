using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal sealed class HeldItemVisual
    {
        private static readonly HashSet<string> _unknown = new HashSet<string>();

        public string Prefab { get; }
        public string Skin { get; }
        public bool Enthusiast { get; }
        public GameObject Root { get; private set; }

        private readonly Transform _model;
        private static readonly Quaternion BagToHand = Quaternion.LookRotation(Vector3.right, Vector3.forward);
        private static readonly string[] UpsideDown = { "Item_Flaregun" };

        private readonly Quaternion _modelRot = Quaternion.identity;
        private readonly Renderer[] _renderers;
        private readonly FadeMaterials _fade;
        private readonly List<CL_Lamp> _lamps = new List<CL_Lamp>();
        private readonly CL_Lamp _primary;
        private bool _renderersOn = true;
        private bool _sized;

        private HeldItemVisual(string prefab, string skin, bool enthusiast, GameObject root, Transform model, Quaternion modelRot, CL_Lamp primary)
        {
            Prefab = prefab;
            Skin = skin;
            Enthusiast = enthusiast;
            Root = root;
            _model = model;
            _modelRot = modelRot;
            _primary = primary;
            _renderers = root.GetComponentsInChildren<Renderer>(true);
            _fade = new FadeMaterials(_renderers);
            root.GetComponentsInChildren(true, _lamps);
        }

        public static HeldItemVisual Create(string prefab, Transform parent, bool withModel, bool left = false, string skin = "", bool enthusiast = false)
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

            var cosmetic = withModel ? ItemSkins.Find(skin, prefab) : null;
            string modelName = ItemSkins.PoseName(cosmetic, prefab);
            if (cosmetic != null && cosmetic.swapItem != null) asset = cosmetic.swapItem;

            var root = new GameObject("CT_HeldItem_" + prefab);
            root.SetActive(false);
            root.transform.SetParent(parent, false);
            try
            {
                var inst = Object.Instantiate(asset.gameObject, root.transform, false);
                inst.name = prefab;
                inst.transform.localPosition = Vector3.zero;
                KeepOneMesh(inst, enthusiast);
                ItemSkins.SwapModel(inst, cosmetic);
                var pose = default(HeldItemPoses.Pose);
                bool posed = withModel && HeldItemPoses.TryGet(modelName, left, out pose);
                var modelRot = posed ? pose.Rotation : withModel ? ModelRotation(modelName, asset, left) : Quaternion.identity;
                inst.transform.localRotation = modelRot;
                if (posed)
                {
                    inst.transform.localPosition = -GripPoint(inst, modelRot, pose.Grip) * pose.Scale;
                    inst.transform.localScale = Vector3.one * pose.Scale;
                }

                CL_Lamp primary = null;
                var fl = inst.GetComponent<Item_Object_Flashlight>();
                if (fl != null && fl.lamp != null)
                {
                    primary = fl.lamp;
                    fl.lamp = null;
                    primary.transform.SetParent(root.transform, true);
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

                var v = new HeldItemVisual(prefab, skin ?? "", enthusiast, root, withModel ? inst.transform : null, modelRot, primary);
                v._sized = posed;
                foreach (var l in v._lamps) if (l != null) l.enabled = false;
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

        internal static Quaternion ModelRotation(string prefab, Item_Object asset, bool left = false)
        {
            if (HeldItemPoses.TryGet(prefab, left, out var pose)) return pose.Rotation;
            try { if (asset.itemData != null && asset.itemData.upDirection.sqrMagnitude > 1e-4f) return HandRoll(prefab) * BagToHand * Quaternion.LookRotation(asset.itemData.upDirection); } catch { }
            return Quaternion.identity;
        }

        private static Vector3 GripPoint(GameObject model, Quaternion rot, Vector3 grip)
        {
            var toModel = model.transform.worldToLocalMatrix;
            bool has = false;
            var b = new Bounds();
            foreach (var r in model.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                Mesh mesh = r is SkinnedMeshRenderer sr ? sr.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;
                var m = toModel * r.transform.localToWorldMatrix;
                var mb = mesh.bounds;
                for (int c = 0; c < 8; c++)
                {
                    var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                    var p = rot * m.MultiplyPoint3x4(corner);
                    if (!has) { b = new Bounds(p, Vector3.zero); has = true; } else b.Encapsulate(p);
                }
            }
            return has ? b.center + Vector3.Scale(b.extents, grip) : Vector3.zero;
        }

        private static Quaternion HandRoll(string prefab)
        {
            foreach (var p in UpsideDown)
                if (prefab.StartsWith(p, System.StringComparison.Ordinal)) return Quaternion.AngleAxis(180f, Vector3.forward);
            return Quaternion.identity;
        }

        private static void KeepOneMesh(GameObject model, bool enthusiast)
        {
            Transform standard = null, big = null;
            foreach (var t in model.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.EndsWith("_Mesh_Standard", System.StringComparison.Ordinal)) standard = t;
                else if (t.name.EndsWith("_Mesh_Enthusiast", System.StringComparison.Ordinal)) big = t;
            }
            if (standard == null || big == null) return;
            Object.DestroyImmediate((enthusiast ? standard : big).gameObject);
            (enthusiast ? big : standard).gameObject.SetActive(true);
        }

        private static bool Keep(Component c, bool withModel)
        {
            if (c is Transform || c is CL_Lamp || c is Light) return true;
            if (!withModel) return false;
            if (c is ParticleSystemRenderer) return false;
            return c is MeshFilter || c is Renderer || c is LODGroup;
        }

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
                    if (RequiredByOther(c)) continue;
                    try { Object.DestroyImmediate(c); } catch { }
                }
                if (!any) break;
            }
        }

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

        public void SetFade(int level) => _fade.SetLevel(level);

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
            if (size > 1.4f)
            {
                _model.localScale *= 1.4f / size;
                _model.localPosition *= 1.4f / size;
            }
        }

        public void Destroy()
        {
            if (Root != null) Object.Destroy(Root);
            Root = null;
            _fade.Destroy();
        }
    }
}
