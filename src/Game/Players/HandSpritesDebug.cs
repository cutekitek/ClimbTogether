using System;
using System.Collections;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Debug surface of the sprite hands (dev actions <c>handsinfo</c>, <c>handskins</c>, <c>handskin</c>, <c>hands</c>).
    /// <see cref="Describe"/> is picked up by the self-test status line.
    /// </summary>
    public static class HandSpritesDebug
    {
        public static string Describe() => RemoteHands.Describe();

        private static RemoteHand NearestRemoteHand(int hand)
        {
            var p = ENT_Player.playerObject;
            RemotePlayer best = null; float bd = float.MaxValue;
            foreach (var rp in RemotePlayers.All.Values)
            {
                if (rp.Avatar?.Hands == null) continue;
                float d = p != null ? (rp.WorldPos - p.transform.position).sqrMagnitude : 0f;
                if (d < bd) { bd = d; best = rp; }
            }
            return best?.Avatar.Hands[Mathf.Clamp(hand, 0, 1)];
        }

        /// <summary>Dev: draw item <paramref name="prefab"/> in the nearest remote player's hand (null/"off" = their real one).</summary>
        public static string ForceItem(string prefab, int hand)
        {
            var h = NearestRemoteHand(hand);
            if (h == null) return "no remote player";
            h.DebugPrefab = string.IsNullOrEmpty(prefab) || prefab == "off" ? null : prefab;
            return $"peer {h.Peer} hand {h.Id} item override {(h.DebugPrefab ?? "off")}";
        }

        /// <summary>Live height of a remote hand's current rig (item or bare) in metres, along the rig's up axis.</summary>
        internal static float LiveHeight(RemoteHand h, out string what)
        {
            what = "-";
            if (h?.Root == null || !h.Shown) return 0f;
            var rig = h.ItemRigForDebug;
            float scale = Mathf.Abs(h.Root.transform.lossyScale.y);
            if (rig?.Root != null && rig.Root.activeSelf) { what = rig.Prefab; return HandScan.LocalHeight(rig.Root, h.Root.transform) * scale; }
            var bare = h.BareRigForDebug;
            if (bare?.Root != null) { what = "bare"; return HandScan.LocalHeight(bare.Root, h.Root.transform) * scale; }
            return 0f;
        }

        /// <summary>Dev: put every item view model in turn into the nearest remote player's hand and log the rig sizes.</summary>
        public static string CycleItems(float interval, int hand)
        {
            var h = NearestRemoteHand(hand);
            if (h == null) return "no remote player";
            Plugin.Instance.StartCoroutine(Cycle(h, interval));
            return $"cycling item view models on peer {h.Peer} hand {h.Id} every {interval:F2} s";
        }

        private static IEnumerator Cycle(RemoteHand h, float interval)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"remote hand peer {h.Peer} hand {h.Id}; RemoteHandSize {HandConfig.HandSize:F2} m");
            h.DebugPrefab = null;
            yield return new WaitForSeconds(interval);
            float bareH = LiveHeight(h, out _);
            sb.AppendLine($"bare hand {bareH:F3} m");
            var names = new System.Collections.Generic.List<string>();
            foreach (var io in HandScan.AllItemPrefabs()) names.Add(io.name);
            int outliers = 0;
            foreach (var n in names)
            {
                if (h.Root == null) break;
                h.DebugPrefab = n;
                yield return new WaitForSeconds(interval);
                float ih = LiveHeight(h, out string what);
                float ratio = bareH > 1e-3f ? ih / bareH : 0f;
                bool odd = ratio > 3.5f || (ratio > 0f && ratio < 0.4f);
                if (odd) outliers++;
                sb.AppendLine($"{(odd ? "CHECK " : "")}{n}: rig {what} {ih:F3} m = x{ratio:F2} hand");
            }
            if (h.Root != null) h.DebugPrefab = null;
            yield return new WaitForSeconds(interval);
            float bareAfter = LiveHeight(h, out string after);
            sb.AppendLine($"after: {after} {bareAfter:F3} m (before {bareH:F3} m)");
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "handcycle.txt"), sb.ToString());
            CtLog.Info($"[Hands] handcycle: {names.Count} items, {outliers} outside x0.4..x3.5 of the hand, bare hand {bareH:F3} m before / {bareAfter:F3} m after -> ct-logs/handcycle.txt");
        }

        /// <summary>Dev: use the item in local hand <paramref name="hand"/> (fire button down, up after <paramref name="hold"/> s).</summary>
        public static string UseItem(int hand, float hold)
        {
            var inv = Inventory.instance;
            if (inv == null || hand < 0 || hand > 1) return "no inventory";
            var item = inv.itemHands[hand].currentItem;
            if (item == null) return "hand " + hand + " is empty";
            item.Use();
            Plugin.Instance.StartCoroutine(StopLater(item, hold));
            return $"using {item.prefabName} in hand {hand} for {hold:F2} s";
        }

        private static IEnumerator StopLater(Item item, float hold)
        {
            yield return new WaitForSeconds(hold);
            try { if (item != null && !item.hasBeenDestroyed) item.StopUse(); } catch { }
        }

        /// <summary>Dev: grab the climbable surface / handhold the camera looks at (else the nearest one) with hand 0, 1 or both (-1).</summary>
        public static string GrabHold(int which)
        {
            var p = ENT_Player.playerObject;
            if (p == null) return "no local player";
            var cam = p.cam.transform;
            CL_Handhold best = null; Vector3 bestPt = Vector3.zero; float dist = 0f;
            if (Physics.Raycast(cam.position, cam.forward, out var hit, 3.5f, ~0, QueryTriggerInteraction.Ignore))
            {
                var hh = hit.collider.GetComponentInParent<CL_Handhold>();
                if (RealHold(hh)) { best = hh; bestPt = hit.point; dist = hit.distance; }
            }
            if (best == null)
            {
                float bd = 3.5f;
                foreach (var hh in UnityEngine.Object.FindObjectsByType<CL_Handhold>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                {
                    if (!RealHold(hh)) continue;
                    var col = hh.GetComponent<Collider>();
                    if (col == null) continue;
                    Vector3 c = col.bounds.ClosestPoint(cam.position);
                    var dir = c - cam.position;
                    if (dir.sqrMagnitude < 1e-4f) dir = hh.transform.position - cam.position;
                    if (!col.Raycast(new Ray(cam.position, dir.normalized), out var h2, bd)) continue;
                    bd = h2.distance; best = hh; bestPt = h2.point; dist = h2.distance;
                }
            }
            if (best == null) return "no handhold within 3.5 m";
            var right = cam.right;
            for (int i = 0; i < 2; i++)
            {
                if (which >= 0 && which != i) continue;
                var h = p.hands[i];
                if (h.GetHandItem() != null) continue;
                var info = Clickable.InteractionInfo.CreateNewInfo(p, h, "dev");
                Vector3 pt = bestPt + right * (which < 0 ? (i == 0 ? -0.14f : 0.14f) : 0f);
                info.interactionPoint = pt;
                h.GrabHold(best.transform, pt, info);
            }
            return $"grabbed '{best.name}' at {bestPt} ({dist:F2} m)";
        }

        /// <summary>A level handhold or climbable surface (not a rope, not the player's grab-anywhere fake holds).</summary>
        private static bool RealHold(CL_Handhold hh) =>
            hh != null && hh.enabled && !(hh is CL_Handhold_Rope) && hh.name.IndexOf("Fake", StringComparison.OrdinalIgnoreCase) < 0
            && ClimbTogether.Networking.LevelSpace.LevelOf(hh.transform) != 0;

        /// <summary>
        /// Dev: hang in front of the nearest climbable wall: horizontal rays around the player at <paramref name="up"/> m
        /// (then 1 and 2 m higher) up to <paramref name="radius"/> m; the nearest hit on a handhold collider is the spot.
        /// The player is put in front of it facing the wall, looking slightly up (then "grabhold").
        /// </summary>
        public static string TpHold(float radius, float up)
        {
            var p = ENT_Player.playerObject;
            if (p == null) return "no local player";
            for (int lift = 0; lift < 3; lift++)
            {
                Vector3 origin = p.transform.position + Vector3.up * (up + lift);
                RaycastHit best = default; bool found = false;
                for (int k = 0; k < 32; k++)
                {
                    var dir = Quaternion.Euler(0f, k * 11.25f, 0f) * Vector3.forward;
                    if (!Physics.Raycast(origin, dir, out var hit, radius, ~0, QueryTriggerInteraction.Ignore)) continue;
                    if (!RealHold(hit.collider.GetComponentInParent<CL_Handhold>())) continue;
                    if (!found || hit.distance < best.distance) { best = hit; found = true; }
                }
                if (!found) continue;
                var n = best.normal; n.y = 0f;
                n = n.sqrMagnitude > 1e-4f ? n.normalized : (origin - best.point).normalized;
                var body = best.point + n * 0.55f + Vector3.down * 1.0f;
                p.Teleport(body);
                p.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(-n).eulerAngles.y, 0f));
                GameAccess.SetCamY(p, -30f);
                // grab in the same frame (otherwise the player falls before the next action): both hands on the wall
                var hh = best.collider.GetComponentInParent<CL_Handhold>();
                var side = Vector3.Cross(Vector3.up, -n);
                for (int i = 0; i < 2; i++)
                {
                    var h = p.hands[i];
                    if (h.GetHandItem() != null) continue;
                    Vector3 pt = best.point + Vector3.up * 0.25f + side * (i == 0 ? -0.18f : 0.18f);
                    var info = Clickable.InteractionInfo.CreateNewInfo(p, h, "dev");
                    info.interactionPoint = pt;
                    h.GrabHold(hh.transform, pt, info);
                }
                return $"hanging on climbable '{best.collider.name}' at {best.point} (level {ClimbTogether.Networking.LevelSpace.LevelOf(best.collider.transform)})";
            }
            return $"no climbable wall within {radius} m";
        }

        /// <summary>Dev: stand <paramref name="dist"/> m behind the nearest remote player (their back side), facing their way.</summary>
        public static string TpBehind(float dist, float side)
        {
            var p = ENT_Player.playerObject;
            if (p == null) return "no local player";
            RemotePlayer best = null; float bd = float.MaxValue;
            foreach (var rp in RemotePlayers.All.Values)
            {
                if (!rp.Resolved || rp.Avatar == null) continue;
                float d = (rp.WorldPos - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = rp; }
            }
            if (best == null) return "no remote player";
            var fwd = best.Avatar.Forward; fwd.y = 0f; fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
            var right = Vector3.Cross(Vector3.up, fwd);
            var pos = best.WorldPos - fwd * dist + right * side;
            p.Teleport(pos);
            p.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(fwd).eulerAngles.y, 0f));
            return $"behind {best.Name} at {pos}";
        }

        /// <summary>Dev: aim the local camera (yaw + pitch) at the nearest remote player's hands (or head).</summary>
        public static string LookAtRemote(bool head)
        {
            var p = ENT_Player.playerObject;
            if (p == null) return "no local player";
            RemotePlayer best = null; float bd = float.MaxValue;
            foreach (var rp in RemotePlayers.All.Values)
            {
                if (rp.Avatar == null || !rp.Avatar.Visible) continue;
                float d = (rp.WorldPos - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = rp; }
            }
            if (best == null) return "no visible remote player";
            Vector3 target = best.Avatar.HeadPosition;
            if (!head && best.Avatar.Hands != null)
            {
                int n = 0; Vector3 sum = Vector3.zero;
                foreach (var h in best.Avatar.Hands) if (h.Shown && h.Root != null) { sum += h.Root.transform.position; n++; }
                if (n > 0) target = sum / n;
            }
            Vector3 dir = target - p.cam.transform.position;
            float yaw = Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y;
            float pitch = -Mathf.Atan2(dir.y, new Vector2(dir.x, dir.z).magnitude) * Mathf.Rad2Deg;
            p.SetPlayerRotation(new Vector3(0f, yaw, 0f));
            GameAccess.SetCamY(p, pitch);
            return $"looking at {best.Name}'s {(head ? "head" : "hands")} ({dir.magnitude:F1} m, pitch {pitch:F0})";
        }

        /// <summary>Dev: remote hand rigs in detail (renderers, sprites, materials) -> ct-logs/remotehands[suffix].txt.</summary>
        public static string DumpRemote(string suffix)
        {
            var sb = new StringBuilder();
            sb.AppendLine(RemoteHands.Describe());
            foreach (var h in RemoteHand.Live)
            {
                if (h.Root == null) continue;
                sb.AppendLine($"=== peer {h.Peer} hand {h.Id} shown={h.Shown} pos={h.Root.transform.position} scale={h.Root.transform.lossyScale} skin={h.SkinLabel} unknown={h.UnknownSkin}");
                var cam = Camera.main != null ? Camera.main.transform : null;
                if (cam != null) sb.AppendLine($"  dist to camera {Vector3.Distance(cam.position, h.Root.transform.position):F2}");
                Tree(sb, h.Root.transform, 1, cam);
            }
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "remotehands" + suffix + ".txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return "written " + file;
        }

        /// <summary>Dumps the local hand rig (renderers, materials, layers, cameras, animator, cosmetics) to ct-logs/handsinfo.txt.</summary>
        public static string DumpLocalRig(string suffix = "")
        {
            var p = ENT_Player.playerObject;
            if (p == null || p.hands == null) return "no local player";
            var sb = new StringBuilder();
            var cam = p.cam != null ? p.cam.transform : Camera.main?.transform;
            sb.AppendLine("=== cameras");
            foreach (var c in Camera.allCameras)
                sb.AppendLine($"{Path(c.transform)} depth={c.depth} enabled={c.enabled} mask={MaskNames(c.cullingMask)} clear={c.clearFlags} near={c.nearClipPlane}");
            foreach (var h in p.hands)
            {
                if (h == null) continue;
                sb.AppendLine($"=== hand {h.id} state={h.interactState} pose={GameAccess.PoseId(h)} grip={h.gripStrength:F2}");
                sb.AppendLine($"handModel={Path(h.handModel)} lossy={h.handModel.lossyScale} local={h.handModel.localScale} dist={(cam != null ? Vector3.Distance(cam.position, h.handModel.position) : -1f):F2}");
                sb.AppendLine($"handSprite={Path(h.handSprite?.transform)} fg={Path(h.handForegroundSprite?.transform)} handBase={Path(h.handBase?.transform)} accessoryBase={Path(h.accessoryBase?.transform)}");
                if (h.handPoses != null) foreach (var hp in h.handPoses) sb.AppendLine($"  pose {hp.id} = {hp.sprite?.name}");
                if (h.currentCosmetics != null)
                    foreach (var cos in h.currentCosmetics)
                        sb.AppendLine($"  cosmetic {cos?.cosmeticData?.id} palette={cos?.currentPaletteId}/{cos?.cosmeticData?.palettes?.Count} hsv={cos?.cosmeticData?.hsv} swaps={cos?.cosmeticData?.swapSprites?.Count} globalMat={cos?.cosmeticData?.globalMaterialBase}");
                var mat = h.handSprite != null ? h.handSprite.sharedMaterial : null;
                if (mat != null && mat.shader != null)
                {
                    sb.Append("  material ").Append(mat.name).Append(" queue=").Append(mat.renderQueue).Append(" props: ");
                    for (int k = 0; k < mat.shader.GetPropertyCount(); k++) sb.Append(mat.shader.GetPropertyName(k)).Append(' ');
                    sb.AppendLine();
                }
                Tree(sb, h.handModel, 1, cam);
                var hi = h.GetHandItem();
                if (hi != null)
                {
                    sb.AppendLine($"--- held item {hi.item?.prefabName} handItemAsset={hi.item?.handItemAsset?.name} type={hi.GetType().Name}");
                    Tree(sb, hi.transform, 1, cam);
                    if (hi.anim != null)
                    {
                        var a = hi.anim;
                        sb.Append($"  animator layers={a.layerCount} params=");
                        foreach (var par in a.parameters) sb.Append(par.name).Append(':').Append(par.type).Append(' ');
                        sb.AppendLine();
                        for (int l = 0; l < a.layerCount; l++)
                        {
                            var st = a.GetCurrentAnimatorStateInfo(l);
                            sb.AppendLine($"  layer {l} {a.GetLayerName(l)} w={a.GetLayerWeight(l):F2} state={st.fullPathHash} t={st.normalizedTime:F2} len={st.length:F2}");
                        }
                    }
                }
            }
            sb.AppendLine("=== hand cosmetics");
            if (AccessTools.Field(typeof(CL_CosmeticManager), "cosmeticHands")?.GetValue(null) is IEnumerable list)
                foreach (Cosmetic_HandItem c in list)
                    sb.AppendLine($"{c?.cosmeticData?.id} '{c?.cosmeticInfo?.cosmeticName}' palettes={c?.cosmeticData?.palettes?.Count} unity={(c != null && c.GetInstanceID() > 0)}");
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "handsinfo" + suffix + ".txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return "written " + file;
        }

        private static void Tree(StringBuilder sb, Transform t, int depth, Transform cam)
        {
            if (t == null || depth > 8) return;
            sb.Append(new string(' ', depth * 2)).Append(t.name).Append(" [").Append(LayerMask.LayerToName(t.gameObject.layer)).Append(t.gameObject.activeSelf ? "" : " INACTIVE").Append("] lp=").Append(t.localPosition).Append(" ls=").Append(t.localScale);
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue;
                sb.Append(' ').Append(c.GetType().Name);
                if (c is SpriteRenderer sr)
                    sb.Append($"(sprite={sr.sprite?.name} tex={sr.sprite?.texture?.name} mat={sr.sharedMaterial?.name} shader={sr.sharedMaterial?.shader?.name} sl={sr.sortingLayerName}/{sr.sortingOrder} col={sr.color} flip={sr.flipX} en={sr.enabled} size={sr.bounds.size.magnitude:F3} ppu={sr.sprite?.pixelsPerUnit})");
                else if (c is Hand_SpriteController hsc) sb.Append($"(name={hsc.spriteName} globalMat={hsc.allowGlobalMaterialAssignments})");
                else if (c is Renderer r) sb.Append($"(mat={r.sharedMaterial?.name} shader={r.sharedMaterial?.shader?.name})");
            }
            sb.AppendLine();
            for (int i = 0; i < t.childCount; i++) Tree(sb, t.GetChild(i), depth + 1, cam);
        }

        private static string Path(Transform t)
        {
            if (t == null) return "null";
            string s = t.name;
            for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        private static string MaskNames(int mask)
        {
            if (mask == -1) return "Everything";
            var sb = new StringBuilder();
            for (int i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) sb.Append(LayerMask.LayerToName(i)).Append(',');
            return sb.ToString();
        }

        /// <summary>Lists the hand cosmetics this machine knows (id, name, palette count).</summary>
        public static string ListSkins()
        {
            var sb = new StringBuilder();
            if (AccessTools.Field(typeof(CL_CosmeticManager), "cosmeticHands")?.GetValue(null) is IEnumerable list)
                foreach (Cosmetic_HandItem c in list)
                    if (c != null) sb.Append(c.cosmeticData?.id).Append('(').Append(c.cosmeticData?.palettes?.Count ?? 0).Append(") ");
            return sb.ToString();
        }

        /// <summary>Dev: put a hand cosmetic on the local hands (both, or hand 0/1) without touching the saved settings.</summary>
        public static string SetLocalSkin(string id, int palette, int hand)
        {
            var p = ENT_Player.playerObject;
            if (p == null) return "no local player";
            Cosmetic_HandItem found = null;
            if (AccessTools.Field(typeof(CL_CosmeticManager), "cosmeticHands")?.GetValue(null) is IEnumerable list)
                foreach (Cosmetic_HandItem c in list)
                    if (c?.cosmeticData != null && string.Equals(c.cosmeticData.id, id, StringComparison.OrdinalIgnoreCase)) { found = c; break; }
            if (found == null && id != "none") return "unknown hand cosmetic " + id + "; known: " + ListSkins();
            for (int i = 0; i < p.hands.Length; i++)
            {
                if (hand >= 0 && hand != i) continue;
                var h = p.hands[i];
                if (h.currentCosmetics == null) h.currentCosmetics = new System.Collections.Generic.List<Cosmetic_HandItem>();
                foreach (var c in h.currentCosmetics) c?.ClearCosmetic();
                h.currentCosmetics.Clear();
                if (found != null) h.currentCosmetics.Add(found);
            }
            if (found != null)
            {
                AccessTools.Method(typeof(Cosmetic_HandItem), "Initialize")?.Invoke(found, null);
                if (palette >= 0 && found.cosmeticData.palettes != null && found.cosmeticData.palettes.Count > 0)
                    found.currentPaletteId = Mathf.Clamp(palette, 0, found.cosmeticData.palettes.Count - 1);
            }
            return $"local hands now {(found != null ? found.cosmeticData.id : "default")} palette {found?.currentPaletteId}";
        }
    }
}
