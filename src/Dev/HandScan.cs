using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using UnityEngine;

using ClimbTogether.Game.Players;

namespace ClimbTogether.Dev
{
    internal static class HandScan
    {
        public static IEnumerable<Item_Object> AllItemPrefabs()
        {
            var seen = new HashSet<string>();
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            if (dbs == null) yield break;
            foreach (var holder in dbs)
            {
                var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                if (db == null || !(AccessTools.Field(typeof(WKAssetDatabase), "itemPrefabs")?.GetValue(db) is IEnumerable items)) continue;
                foreach (var o in items)
                {
                    var io = (o as GameObject)?.GetComponent<Item_Object>() ?? o as Item_Object;
                    if (io == null || io.itemData == null || io.itemData.handItemAsset == null || !seen.Add(io.name)) continue;
                    yield return io;
                }
            }
        }

        public static bool Counts(SpriteRenderer r)
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || r.sprite == null || r.color.a < 0.05f) return false;
            var sh = r.sharedMaterial != null && r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : "";
            return sh.IndexOf("Additive", StringComparison.OrdinalIgnoreCase) < 0;
        }

        private static Camera OwnerCamera()
        {
            foreach (var c in Camera.allCameras) if (c != null && c.name == "Inventory Camera") return c;
            return Camera.main;
        }

        private static IEnumerable<Vector3> Corners(SpriteRenderer r)
        {
            var b = r.sprite.bounds;
            float fx = r.flipX ? -1f : 1f, fy = r.flipY ? -1f : 1f;
            var t = r.transform;
            yield return t.TransformPoint(new Vector3(b.min.x * fx, b.min.y * fy, 0f));
            yield return t.TransformPoint(new Vector3(b.max.x * fx, b.min.y * fy, 0f));
            yield return t.TransformPoint(new Vector3(b.min.x * fx, b.max.y * fy, 0f));
            yield return t.TransformPoint(new Vector3(b.max.x * fx, b.max.y * fy, 0f));
        }

        private static float Projected(GameObject root, Camera cam)
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (var r in root.GetComponentsInChildren<SpriteRenderer>(false))
            {
                if (!Counts(r)) continue;
                foreach (var c in Corners(r))
                {
                    var v = cam.WorldToViewportPoint(c);
                    if (v.z <= 0.01f) continue;
                    min = Mathf.Min(min, v.y); max = Mathf.Max(max, v.y);
                }
            }
            return max > min ? max - min : 0f;
        }

        public static float LocalHeight(GameObject root, Transform frame)
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (var r in root.GetComponentsInChildren<SpriteRenderer>(false))
            {
                if (!Counts(r)) continue;
                foreach (var c in Corners(r))
                {
                    float y = frame != null ? frame.InverseTransformPoint(c).y : c.y;
                    min = Mathf.Min(min, y); max = Mathf.Max(max, y);
                }
            }
            return max > min ? max - min : 0f;
        }

        public static bool OwnerRatio(HandRigs.ItemRig rig, HandRigs.BareRig bare, int hand, out float ratio)
        {
            ratio = 0f;
            var p = ENT_Player.playerObject;
            var inv = Inventory.instance;
            var cam = OwnerCamera();
            if (p == null || inv == null || inv.playerInventoryRoot == null || cam == null || bare == null || rig?.Root == null) return false;
            var ph = p.hands[hand];
            var itemT = rig.Root.transform;
            var bareT = bare.Root.transform;
            Transform itemParent = itemT.parent, bareParent = bareT.parent;
            Vector3 itemLs = itemT.localScale, bareLs = bareT.localScale;
            bool bareActive = bare.Root.activeSelf, itemActive = rig.Root.activeSelf;
            try
            {
                if (!itemActive) rig.Root.SetActive(true);
                if (!bareActive) bare.Root.SetActive(true);
                if (rig.Anim != null && rig.Anim.isActiveAndEnabled) rig.Anim.Update(0f);
                itemT.SetParent(inv.playerInventoryRoot, false);
                itemT.localScale = Vector3.one;
                var at = ph.inventoryHand?.handInventoryRoot != null ? ph.inventoryHand.handInventoryRoot.TransformPoint(Vector3.up * -0.22f) : inv.playerInventoryRoot.position;
                itemT.SetPositionAndRotation(at, inv.playerInventoryRoot.rotation);
                bareT.SetParent(ph.handModel, false);
                bareT.localPosition = Vector3.zero; bareT.localRotation = Quaternion.identity; bareT.localScale = Vector3.one;
                if (bare.Bg != null) bare.Bg.sprite = bare.Poses[0];
                float pi = Projected(rig.Root, cam), pb = Projected(bare.Root, cam);
                ratio = pb > 1e-4f && pi > 1e-4f ? pi / pb : 0f;
            }
            catch (Exception e) { CtLog.Debug("[Hands] owner ratio " + rig.Prefab + ": " + e.Message); ratio = 0f; }
            finally
            {
                itemT.SetParent(itemParent, false); itemT.localPosition = Vector3.zero; itemT.localRotation = Quaternion.identity; itemT.localScale = itemLs;
                bareT.SetParent(bareParent, false); bareT.localPosition = Vector3.zero; bareT.localRotation = Quaternion.identity; bareT.localScale = bareLs;
                if (!itemActive) rig.Root.SetActive(false);
                if (!bareActive) bare.Root.SetActive(false);
            }
            return ratio > 0f;
        }

        private static float HandSpriteHeight(GameObject root, Transform frame)
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (var r in root.GetComponentsInChildren<SpriteRenderer>(false))
            {
                if (!Counts(r) || r.GetComponent<Hand_SpriteController>() == null) continue;
                foreach (var c in Corners(r)) { float y = frame.InverseTransformPoint(c).y; min = Mathf.Min(min, y); max = Mathf.Max(max, y); }
            }
            return max > min ? max - min : 0f;
        }

        public static string ScanAll(float tolerance)
        {
            var p = ENT_Player.playerObject;
            if (p == null) return "no local player";
            var root = new GameObject("CT_HandScan");
            var cam = Camera.main;
            var sb = new StringBuilder();
            int n = 0, badOld = 0, badNew = 0;
            bool legacy = HandRigs.LegacySizing;
            try
            {
                if (cam != null) root.transform.SetPositionAndRotation(cam.transform.position + cam.transform.forward * 3f, cam.transform.rotation);
                var bare = HandRigs.BuildBare(1, root.transform);
                if (bare == null) return "no bare rig";
                float s = HandConfig.HandSize / Mathf.Max(0.05f, bare.SpriteHeight);
                root.transform.localScale = Vector3.one * s;
                sb.AppendLine($"bare sprite {bare.SpriteHeight:F3} rig units -> {HandConfig.HandSize:F2} m. ratio = item height / bare hand height; " +
                              $"hand = gripping-hand sprite height / bare hand; flagged when remote/owner is off by more than x{tolerance:F2} or hand outside x0.6..x1.8");
                sb.AppendLine("prefab | view model | asset scale | sway scale | owner ratio | 0.3.3 ratio (hand) | fixed ratio (hand) | fixed height m");
                var rows = new List<(float key, string line)>();
                foreach (var io in AllItemPrefabs())
                {
                    float oldR = 0f, oldHand = 0f, newR = 0f, newHand = 0f, owner = 0f, sway = 1f, assetS = 1f, newH = 0f;
                    bool built = false;
                    for (int pass = 0; pass < 2; pass++)
                    {
                        HandRigs.LegacySizing = pass == 0;
                        var rig = HandRigs.BuildItem(io.name, 1, root.transform);
                        if (rig == null) break;
                        built = true;
                        try
                        {
                            if (rig.Anim != null && rig.Anim.isActiveAndEnabled) rig.Anim.Update(0f);
                            rig.Root.transform.localScale = Vector3.one * rig.ScaleVsHand;
                            float h = LocalHeight(rig.Root, root.transform), hh = HandSpriteHeight(rig.Root, root.transform);
                            float r = h / bare.SpriteHeight, rh = hh / bare.SpriteHeight;
                            if (pass == 0) { oldR = r; oldHand = rh; }
                            else
                            {
                                newR = r; newHand = rh; newH = h * s; sway = rig.SwayScale; assetS = rig.AssetScale;
                                OwnerRatio(rig, bare, 1, out owner);
                            }
                        }
                        finally { HandRigs.Destroy(rig); }
                    }
                    HandRigs.LegacySizing = legacy;
                    if (!built) { rows.Add((-1f, $"{io.name} | (no view model rig)")); continue; }
                    n++;
                    bool Off(float r, float hand) => (owner > 0f && (r / owner > tolerance || r / owner < 1f / tolerance)) || (hand > 0f && (hand > 1.8f || hand < 0.6f));
                    bool oldBad = Off(oldR, oldHand), newBad = Off(newR, newHand);
                    if (oldBad) badOld++;
                    if (newBad) badNew++;
                    rows.Add((oldR / Mathf.Max(newR, 1e-3f) + (newBad ? 100f : 0f),
                        $"{(newBad ? "OUTLIER " : oldBad ? "fixed " : "")}{io.name} | {io.itemData.handItemAsset.name} | {assetS:F2} | {sway:F2} | {owner:F2} | {oldR:F2} ({oldHand:F2}) | {newR:F2} ({newHand:F2}) | {newH:F2}"));
                }
                rows.Sort((a, b) => b.key.CompareTo(a.key));
                foreach (var r in rows) sb.AppendLine(r.line);
                HandRigs.Destroy(bare);
            }
            finally { HandRigs.LegacySizing = legacy; UnityEngine.Object.Destroy(root); }
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "handscan.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{n} view models: {badOld} off with the 0.3.3 sizing, {badNew} off now -> {file}";
        }
    }
}
