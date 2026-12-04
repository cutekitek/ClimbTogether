using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ClimbTogether.Game.Entities;
using ClimbTogether.Game.Interact;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions of the item pickup / thrown-object fixes (-ct-do). Returns null for an action it does not know.
    /// <list type="bullet">
    /// <item><c>ipick [ent] [far] [pocket]</c>: pick up the nearest synchronised world item within 11 m (<c>ent</c>: a denizen
    /// item replicated as an entity, e.g. a slug grub, within 16 m) exactly like ENT_Player.Interact (CL_Prop.Pickup,
    /// AddItemToHand into an empty hand, hide the world object); <c>far</c>: the nearest one more than 13 m away (the host
    /// refuses it: out of range); <c>pocket</c>: put it into the bag in the same frame (vanilla pocket key,
    /// Inventory.TryPocketItemInHand), i.e. before the host answered. The pickup spot is remembered for <c>itemtrace</c>.</item>
    /// <item><c>pocket [hand]</c>: the vanilla pocket key for that hand (default: the first hand holding an item).</item>
    /// <item><c>invshow</c> / <c>invhide</c>: open / close the inventory (bag) screen.</item>
    /// <item><c>itemtrace S [dt]</c>: log every dt s (0.5) for S s the picked items: in inventory / bag, net state, active,
    /// parent, layer, distance to the camera and to the pickup spot, local position (1.6 = on the bag sphere).</item>
    /// <item><c>refusenext [N]</c> (host): refuse the next N client pickups (NotAllowed, like out of range / reserved).</item>
    /// <item><c>spawnentitem [Fragment] [peer]</c> (host): a denizen item (default the slug grub) 3 m in front of a player,
    /// replicated as an entity like the level-placed ones.</item>
    /// <item><c>itemfix on|off</c>: the 0.3.9 item / thrown-object fixes (off = 0.3.8 behaviour, for before/after runs).</item>
    /// <item><c>throwscan</c>: every projectile an item shoots or throws: type, hit type, destroy-on-hit, item as hit
    /// effect, whether its hit mask contains the player layer / the grab-body layer.</item>
    /// <item><c>throwat [ItemOrProjectile] [high]</c>: aim at the nearest remote player's body centre and fire that
    /// projectile (default Item_Rebar's Projectile_Rebar) like its hand item (Projectile.CreateAndShootProjectile).</item>
    /// <item><c>stuckscan [clear]</c>: thrown things attached to a player (UT_SoftParent parent / transform parent under the
    /// local player, a proxy or a grab body; <c>clear</c> destroys them), projectiles near players, bounce counters.</item>
    /// </list>
    /// </summary>
    internal static class ItemsDev
    {
        private static readonly List<(GameObject go, Vector3 spot, string name)> _tracked = new List<(GameObject, Vector3, string)>();

        private static float F(string[] parts, int i, float def) =>
            parts.Length > i && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "ipick":
                    foreach (var a in parts) if (a.StartsWith("match=", StringComparison.Ordinal)) _match = a.Substring(6);
                    _copy = Array.IndexOf(parts, "copy") > 0; _newest = Array.IndexOf(parts, "newest") > 0;
                    return Pick(p, Array.IndexOf(parts, "ent") > 0, Array.IndexOf(parts, "far") > 0, Array.IndexOf(parts, "pocket") > 0, Array.IndexOf(parts, "dyn") > 0, Array.IndexOf(parts, "static") > 0);
                case "idrop":
                    foreach (var a in parts) if (a.StartsWith("match=", StringComparison.Ordinal)) _match = a.Substring(6);
                    return Drop(p, Array.IndexOf(parts, "bag") > 0);
                case "worlditems": return WorldItems(p, F(parts, 1, 25f));
                case "invlist": return InvList();
                case "tpmatch":
                {
                    // tpmatch Fragment: stand next to the nearest active, synchronised world item whose prefab / name matches
                    string frag = parts.Length > 1 ? parts[1] : "Beans";
                    Item_Object best = null; float bd = float.MaxValue;
                    foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (io == null || io.itemData == null || io.itemData.inventory != null || io.GetComponent<NetObject>() == null) continue;
                        if ((io.itemData.prefabName ?? "").IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0 && io.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        float d = (io.transform.position - p.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = io; }
                    }
                    if (best == null) return "no world item matching " + frag;
                    p.Teleport(best.transform.position + Vector3.up * 0.8f);
                    var bno = best.GetComponent<NetObject>();
                    return $"teleported to {best.name} {(bno.IsRegistered ? bno.Id.ToString() : "unreg")} ({Mathf.Sqrt(bd):0.0} m away)";
                }
                case "resync":
                {
                    // the console command ct_resync (host): the full join sync again to every client
                    if (!Net.IsHost) return "host only";
                    int n = 0;
                    foreach (var pi in Net.Peers) if (!pi.IsLocal && !pi.IsHost) { JoinSync.SendTo(pi.Id); n++; }
                    return $"resync sent to {n} player(s)";
                }
                case "pocket":
                {
                    var inv = Inventory.instance;
                    int h = parts.Length > 1 && int.TryParse(parts[1], out int hh) ? hh : FirstHeldHand(inv);
                    if (inv == null || h < 0) return "nothing to pocket";
                    inv.TryPocketItemInHand(h);
                    return $"pocketed hand {h}: bag {inv.bagItems.Count} | {Items.Describe()}";
                }
                case "invshow": return Toggle(true);
                case "invhide": return Toggle(false);
                case "itemtrace":
                    Plugin.Instance.StartCoroutine(Trace(F(parts, 1, 6f), F(parts, 2, 0.5f)));
                    return $"tracing {_tracked.Count} item(s)";
                case "throwscan": return ThrowScan();
                case "throwat": return ThrowAt(p, parts.Length > 1 && parts[1] != "high" ? parts[1] : "", Array.IndexOf(parts, "high") > 0);
                case "stuckscan": return StuckScan(p, Array.IndexOf(parts, "clear") > 0);
                case "itemfix":
                    Items.FixesOn = !(parts.Length > 1 && parts[1] == "off");
                    return "item / thrown-object fixes " + (Items.FixesOn ? "ON" : "OFF (0.3.8 behaviour)");
                case "refusenext":
                    Items.DevRefuseNext = parts.Length > 1 && int.TryParse(parts[1], out int rn) ? rn : 1;
                    return $"the host refuses the next {Items.DevRefuseNext} client pickup(s)";
                case "spawnentitem": return SpawnEntityItem(p, parts.Length > 1 ? parts[1] : "SlugGrub", parts.Length > 2 && byte.TryParse(parts[2], out byte peer) ? peer : NetConst.InvalidPeer);
            }
            return null;
        }

        private static int FirstHeldHand(Inventory inv)
        {
            if (inv?.itemHands == null) return -1;
            for (int i = 0; i < inv.itemHands.Length; i++) if (inv.itemHands[i]?.currentItem != null) return i;
            return -1;
        }

        // ------------------------------------------------------------------ pickup

        /// <summary>The vanilla drop key (hand item) or, with <c>bag</c>, a bag item dropped into the world.</summary>
        private static string Drop(ENT_Player p, bool bag)
        {
            var inv = Inventory.instance;
            if (p == null || inv == null) return "no player";
            var cam = Camera.main.transform;
            Vector3 pos = cam.position + cam.forward * 0.8f;
            if (bag)
            {
                Item it = null;
                string want = _match; _match = null;
                foreach (var b in inv.bagItems)
                    if (b != null && (b.prefabName ?? "").IndexOf("Trinket", StringComparison.OrdinalIgnoreCase) < 0 && (b.prefabName ?? "").IndexOf("Hammer", StringComparison.OrdinalIgnoreCase) < 0
                        && (want == null || (b.prefabName ?? "").IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0)) { it = b; break; }
                if (it == null) return "no droppable bag item";
                inv.DropItemIntoWorld(it, pos, true);
                var d = Items.DropObject(it);
                var no = d != null ? d.GetComponent<NetObject>() : null;
                if (d != null) _tracked.Add((d.gameObject, d.transform.position, d.name));
                return $"dropped bag item {it.prefabName} -> {(no != null && no.IsRegistered ? no.Id.ToString() : "unregistered")} at {pos} | {Items.Describe()}";
            }
            int h = FirstHeldHand(inv);
            if (h < 0) return "hands are empty";
            var item = inv.itemHands[h].currentItem;
            bool ok = inv.DropItemFromHand(pos, h);
            var drop = Items.DropObject(item);
            var n = drop != null ? drop.GetComponent<NetObject>() : null;
            if (drop != null) _tracked.Add((drop.gameObject, drop.transform.position, drop.name));
            return $"dropped hand {h} {item.prefabName} ok={ok} -> {(n != null && n.IsRegistered ? n.Id.ToString() : "unregistered")} level {(drop != null ? LevelSpace.LevelOf(drop.transform) : LevelSpace.NoLevel)} | {Items.Describe()}";
        }

        /// <summary>Every world item (active or not) within R m: id, active, in-inventory flag, level.</summary>
        private static string WorldItems(ENT_Player p, float r)
        {
            var sb = new StringBuilder();
            int n = 0, inactive = 0;
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (io == null || !io.gameObject.scene.IsValid() || io.itemData == null) continue;
                var root = Inventory.instance != null ? Inventory.instance.itemRoot : null;
                if (root != null && io.transform.IsChildOf(root)) continue;   // a bag visual
                float d = Vector3.Distance(io.transform.position, p.transform.position);
                if (d > r) continue;
                var no = io.GetComponent<NetObject>();
                bool act = io.gameObject.activeInHierarchy;
                if (!act) inactive++;
                n++;
                sb.Append($"\n  {io.name} {(no == null ? "no-net" : no.IsRegistered ? no.Id.ToString() + " auth=" + no.Authority : "unreg")} active={io.gameObject.activeSelf}/{act} inv={(io.itemData.inventory != null)} hand={(io.itemData.GetHandItem() != null)} level={LevelSpace.LevelOf(io.transform)} d={d:0.0}");
            }
            return $"{n} world item(s) within {r:0} m ({inactive} inactive) | {Items.Describe()}{sb}";
        }

        private static string InvList()
        {
            var inv = Inventory.instance;
            if (inv == null) return "no inventory";
            var sb = new StringBuilder();
            for (int i = 0; i < inv.itemHands.Length; i++) sb.Append($" hand{i}={inv.itemHands[i]?.currentItem?.prefabName ?? "-"}");
            sb.Append($" | bag {inv.bagItems.Count}:");
            foreach (var b in inv.bagItems)
            {
                var d = b != null ? Items.DropObject(b) : null;
                sb.Append($" {b?.prefabName}({(d == null ? "no object" : d.gameObject.activeSelf ? "on" : "off")})");
            }
            return sb.ToString();
        }

        // ipick filters (parsed by Run): match=Fragment (prefab / name), copy (host: a per-player copy), newest (highest id)
        private static string _match;
        private static bool _copy, _newest;

        private static string Pick(ENT_Player p, bool ent, bool far, bool pocket, bool dyn = false, bool stat = false)
        {
            string match = _match; bool copy = _copy, newest = _newest;
            _match = null; _copy = false; _newest = false;
            var inv = Inventory.instance;
            if (p == null || inv == null) return "no player";
            int hand = -1;
            for (int i = 0; i < p.hands.Length && i < inv.itemHands.Length; i++)
                if (inv.itemHands[i]?.currentItem == null && p.hands[i].GetHandItem() == null) { hand = i; break; }
            if (hand < 0) return "both hands are busy";
            Item_Object best = null; float bd = float.MaxValue;
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (io == null || io.itemData == null || io.itemData.inventory != null || !io.CanPickup()) continue;
                if ((io.itemData.prefabName ?? io.name).IndexOf("Trinket", StringComparison.OrdinalIgnoreCase) >= 0) continue;   // pouches are used up on pocketing
                bool isEnt = EntityNet.Of(io.GetComponent<GameEntity>()) != null;   // a denizen replicated as an entity (CL_Prop items are GameEntities too)
                if (ent != isEnt) continue;
                var no = io.GetComponent<NetObject>();
                if (no == null || !no.IsRegistered) continue;
                if (dyn && !(no.Id.IsDynamic && no.Id.DynamicOwner != Net.LocalPeer)) continue;   // an item another peer dropped
                if (stat && !no.Id.IsStatic) continue;   // a level-placed item
                if (match != null && (io.itemData.prefabName ?? "").IndexOf(match, StringComparison.OrdinalIgnoreCase) < 0 && io.name.IndexOf(match, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (copy && io.name.IndexOf("per-player", StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = Vector3.Distance(io.transform.position, p.transform.position);
                if (far ? d < 13f : d > (ent ? 16f : 11f)) continue;
                float score = newest ? -(float)no.Id.Value : d;
                if (score < bd) { bd = score; best = io; }
            }
            if (best == null) return $"no {(ent ? "denizen " : "")}item {(far ? "beyond 13 m" : "within 11 m")}";
            var item = best.itemData;
            var netObj = best.GetComponent<NetObject>();
            Vector3 spot = best.transform.position;
            // ENT_Player.Interact: Prop → CL_Prop.Pickup, AddItemToHand, hide the hit object
            var tagger = best.GetComponent<ObjectTagger>();
            if (tagger != null && tagger.HasTag("Prop")) best.GetComponent<CL_Prop>()?.Pickup();
            inv.AddItemToHand(item, p.hands[hand]);
            best.gameObject.SetActive(false);
            _tracked.Add((best.gameObject, spot, best.name));
            var sb = new StringBuilder($"picked {best.name} {netObj.Id} ({bd:0.0} m) into hand {hand}: inHand={(inv.itemHands[hand].currentItem == item)}");
            if (pocket)
            {
                inv.TryPocketItemInHand(hand);
                sb.Append($", pocketed: inBag={item.inBag} bag={inv.bagItems.Contains(item)}");
            }
            sb.Append(" | ").Append(Items.Describe());
            return sb.ToString();
        }

        /// <summary>
        /// Host: spawn a denizen that is also an item (default the slug grub) 3 m in front of a player and replicate it as
        /// an ENTITY (EntityNet, like the level-placed ones) instead of the item route runtime spawns take.
        /// </summary>
        private static string SpawnEntityItem(ENT_Player p, string frag, byte peer)
        {
            if (!Net.IsHost) return "host only";
            NetPlayer who = peer != NetConst.InvalidPeer ? PlayerRegistry.Get(peer) : null;
            if (who == null) foreach (var np in PlayerRegistry.All) if (!np.IsLocal) { who = np; break; }
            if (who == null) who = PlayerRegistry.Local;
            GameObject prefab = null;
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            if (dbs != null)
                foreach (var holder in dbs)
                {
                    var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                    if (db?.entityPrefabs == null) continue;
                    foreach (var go in db.entityPrefabs)
                        if (go != null && go.GetComponent<Item_Object>() != null && go.GetComponent<GameEntity>() != null
                            && go.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0) { prefab = go; break; }
                    if (prefab != null) break;
                }
            if (prefab == null) return "no denizen item prefab matching " + frag;
            var tgt = who.TargetObject != null ? who.TargetObject.transform : p.transform;
            var fwd = tgt.forward; fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
            var pos = who.Position + fwd * 3f + Vector3.up * 0.3f;
            var spawned = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.LookRotation(-fwd), WorldLoader.GetCurrentLevelParentRoot());
            bool routed = EntitySpawns.Route(spawned);
            var net = EntityNet.Of(spawned.GetComponent<GameEntity>());
            return $"spawned {prefab.name} as an entity near {who.Name} at {pos}: routed={routed} {(net != null ? net.Id.ToString() : "-")}";
        }

        private static string Toggle(bool show)
        {
            var inv = Inventory.instance;
            if (inv == null) return "no inventory";
            AccessTools.Method(typeof(Inventory), show ? "ShowInventory" : "HideInventory")?.Invoke(inv, null);
            return "showing=" + Inventory.IsShowingInventory();
        }

        private static IEnumerator Trace(float seconds, float dt)
        {
            float end = Time.time + seconds;
            while (Time.time < end)
            {
                CtLog.Info("[Dev] itemtrace: " + Describe());
                yield return new WaitForSeconds(Mathf.Max(0.05f, dt));
            }
            CtLog.Info("[Dev] itemtrace end: " + Describe());
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            var cam = Camera.main != null ? Camera.main.transform : null;
            var inv = Inventory.instance;
            foreach (var (go, spot, name) in _tracked)
            {
                if (go == null) { sb.Append($"\n  {name}: destroyed"); continue; }
                var io = go.GetComponent<Item_Object>();
                var item = io != null ? io.itemData : null;
                var no = go.GetComponent<NetObject>();
                string net = no == null ? "no net" : $"{no.GetType().Name} {(no.IsRegistered ? no.Id.ToString() : "unreg")} auth={no.Authority}";
                if (no is NetItem ni) net += $" taken={ni.LocallyTaken}";
                var t = go.transform;
                float dCam = cam != null ? Vector3.Distance(cam.position, t.position) : -1f;
                sb.Append($"\n  {name}: inv={(item != null && item.inventory != null)} inBag={(item != null && item.inBag)} bagList={(item != null && inv != null && inv.bagItems.Contains(item))}")
                  .Append($" hand={(item != null && item.GetHandItem() != null)} active={go.activeSelf}/{go.activeInHierarchy} parent={(t.parent != null ? t.parent.name : "-")}")
                  .Append($" layer={LayerMask.LayerToName(go.layer)} kin={(go.GetComponent<Rigidbody>()?.isKinematic.ToString() ?? "-")} | {net}")
                  .Append($" | dCam={dCam:0.00} dSpot={Vector3.Distance(t.position, spot):0.00} local|{t.localPosition.magnitude:0.00}|");
            }
            sb.Append($"\n  inventory showing={Inventory.IsShowingInventory()} bag={(inv != null ? inv.bagItems.Count : -1)} | {Items.Describe()}");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ thrown objects

        internal static IEnumerable<Item_Object> ItemPrefabs()
        {
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            if (dbs == null) yield break;
            foreach (var holder in dbs)
            {
                var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                if (!(AccessTools.Field(typeof(WKAssetDatabase), "itemPrefabs")?.GetValue(db) is IEnumerable items)) continue;
                foreach (var o in items)
                {
                    var io = (o as GameObject)?.GetComponent<Item_Object>() ?? o as Item_Object;
                    if (io != null) yield return io;
                }
            }
        }

        private static string MaskNames(int mask)
        {
            var l = new List<string>();
            for (int i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) l.Add(LayerMask.LayerToName(i));
            return string.Join(",", l);
        }

        /// <summary>Projectiles an item's hand item creates: (kind, projectile prefab, hand item prefab).</summary>
        internal static IEnumerable<(string kind, Projectile pr, HandItem hi)> ProjectilesOf(Item_Object io)
        {
            var ha = io.itemData != null ? io.itemData.handItemAsset : null;
            if (ha is HandItem_Shoot s)
            {
                var shot = s.projectile != null ? s.projectile.GetComponent<Projectile>() : null;
                if (shot != null) yield return ("shoot", shot, ha);
                if (s.throwProjectile != null) yield return ("throw", s.throwProjectile, ha);
            }
            else if (ha is HandItem_Scissors sc && sc.throwProjectileAsset != null) yield return ("throw", sc.throwProjectileAsset, ha);
        }

        private static string ThrowScan()
        {
            var sb = new StringBuilder();
            int n = 0;
            var local = ENT_Player.playerObject;
            int localLayer = local != null ? local.gameObject.layer : LayerMask.NameToLayer("Player");
            int grabLayer = -1;
            foreach (var b in PlayerGrab.Bodies.Values) if (b != null) { grabLayer = b.gameObject.layer; break; }
            foreach (var io in ItemPrefabs())
                foreach (var (kind, pr, hi) in ProjectilesOf(io))
                {
                    n++;
                    int m = pr.hitMask.value;
                    bool self = hi is HandItem_Shoot s && s.useSelfItemAsProjectileHitEffect;
                    sb.Append($"\n  {io.name} {kind} ({hi.GetType().Name}) -> {pr.name} ({pr.GetType().Name}) hitType={pr.hitType} destroyOnHit={pr.destroyOnHit} softParent={pr.softParentProjectileOnHit}")
                      .Append($" selfItemHit={self} ricochet={pr.canRicochet}/{pr.bounceAngle} maxBounces={pr.maxBounces}")
                      .Append($" hitsPlayerLayer={(localLayer >= 0 && (m & (1 << localLayer)) != 0)} hitsGrabBody={(grabLayer >= 0 && (m & (1 << grabLayer)) != 0)} mask=[{MaskNames(m)}]");
                }
            return $"{n} projectile(s) (player layer {LayerMask.LayerToName(localLayer)}, grab body layer {(grabLayer >= 0 ? LayerMask.LayerToName(grabLayer) : "-")}, queriesHitTriggers {Physics.queriesHitTriggers}):{sb}";
        }

        private static string ThrowAt(ENT_Player p, string frag, bool high)
        {
            var inv = Inventory.instance;
            if (p == null || inv == null) return "no player";
            NetPlayer target = null; float bd = float.MaxValue;
            foreach (var np in PlayerRegistry.All)
            {
                if (np.IsLocal || np.TargetObject == null) continue;
                float d = (np.Position - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; target = np; }
            }
            if (target == null) return "nobody to throw at";
            Item_Object prefab = null; Projectile proj = null; HandItem hand = null;
            foreach (var io in ItemPrefabs())
            {
                foreach (var (kind, pr, hi) in ProjectilesOf(io))
                {
                    bool match = frag.Length == 0 ? pr.name == "Projectile_Rebar"
                        : io.name.Equals(frag, StringComparison.OrdinalIgnoreCase) || pr.name.Equals(frag, StringComparison.OrdinalIgnoreCase);
                    if (match) { prefab = io; proj = pr; hand = hi; break; }
                }
                if (proj != null) break;
            }
            if (proj == null) return "no projectile item matching '" + frag + "'";

            // aim: yaw at the target, pitch at its body centre (or its head with "high")
            var col = target.TargetObject.GetComponent<CapsuleCollider>();
            Vector3 aimAt = target.TargetObject.transform.position + (col != null ? col.center : Vector3.zero) + (high ? Vector3.up * 0.6f : Vector3.zero);
            var cam = Camera.main.transform;
            Vector3 dir = aimAt - cam.position;
            p.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y, 0f));
            float pitch = Mathf.Asin(Mathf.Clamp(dir.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
            GameAccess.SetCamY(p, -pitch);
            Plugin.Instance.StartCoroutine(ThrowNextFrame(p, prefab, proj, hand, target, aimAt));
            return $"aiming {prefab.name} ({proj.name}) at {target.Name} ({Mathf.Sqrt(bd):0.0} m, pitch {pitch:0})";
        }

        /// <summary>
        /// Like the hand item: Projectile.CreateAndShootProjectile from the camera toward the target, the local player
        /// ignored, the item as hit item / source item, fired by the local player.
        /// </summary>
        private static IEnumerator ThrowNextFrame(ENT_Player p, Item_Object prefab, Projectile proj, HandItem hand, NetPlayer target, Vector3 aimAt)
        {
            yield return null;   // the camera follows the new yaw / pitch
            yield return null;
            string result;
            try
            {
                var cam = Camera.main.transform;
                Vector3 dir = (aimAt - cam.position).normalized;
                float speed = hand is HandItem_Shoot s ? Mathf.Max(1f, s.shootSpeed) : 1f;
                var item = prefab.itemData.GetClone();
                var pr = Projectile.CreateAndShootProjectile(new Projectile.ProjectileCreateInfo
                {
                    projectileAsset = proj,
                    start = cam.position + dir * 0.6f,
                    direction = dir,
                    speedMult = speed,
                    ignore = p.gameObject,
                    damageTags = new List<string> { "player" },
                    hitItem = hand is HandItem_Shoot hs && hs.useSelfItemAsProjectileHitEffect ? item : null,   // like CreateProjectile
                });
                result = $"threw {prefab.name} -> {(pr != null ? pr.name : "null")} from {cam.position} dir {dir} speed {speed:0.0} at {target.Name} {aimAt}";
            }
            catch (Exception e) { result = "throw failed: " + e; }
            CtLog.Info("[Dev] throwat: " + result);
        }

        /// <summary>Which player a transform belongs to ("" = none).</summary>
        private static string PlayerOf(Transform t)
        {
            if (t == null) return "";
            var local = ENT_Player.playerObject;
            if (local != null && (t == local.transform || t.IsChildOf(local.transform))) return "local";
            if (local != null && local.camRoot != null && (t == local.camRoot.transform || t.IsChildOf(local.camRoot.transform))) return "local cam";
            var proxy = t.GetComponentInParent<RemotePlayerProxy>();
            if (proxy != null) return "proxy #" + proxy.OwnerPeer;
            var gb = t.GetComponentInParent<PlayerGrabBody>();
            if (gb != null) return "grab body #" + gb.Peer;
            return "";
        }

        private static string StuckScan(ENT_Player p, bool clear)
        {
            var sb = new StringBuilder();
            int stuck = 0;
            foreach (var sp in UnityEngine.Object.FindObjectsByType<UT_SoftParent>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (sp == null || sp.parent == null) continue;
                string who = PlayerOf(sp.parent);
                if (who.Length == 0) continue;
                stuck++;
                sb.Append($"\n  soft-parented {sp.name} -> {sp.parent.name} ({who}) at {sp.transform.position}");
                if (clear) UnityEngine.Object.Destroy(sp.gameObject);
            }
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (io == null || io.itemData == null || io.itemData.inventory != null) continue;
                string who = PlayerOf(io.transform.parent);
                if (who.Length == 0) continue;
                stuck++;
                sb.Append($"\n  item {io.name} parented under {io.transform.parent.name} ({who})");
            }
            int near = 0;
            foreach (var pr in UnityEngine.Object.FindObjectsByType<Projectile>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (pr == null) continue;
                foreach (var np in PlayerRegistry.All)
                    if (Vector3.Distance(np.Position, pr.transform.position) < 1.2f)
                    {
                        near++;
                        sb.Append($"\n  projectile {pr.name} {(pr.GetComponent<ProjectileReplica>() != null ? "[replica]" : "")} {Vector3.Distance(np.Position, pr.transform.position):0.00} m from {np.Name}");
                    }
            }
            return $"attached to players {stuck}, projectiles within 1.2 m of a player {near} | {ProjectilePlayerHits.Describe()}{sb}";
        }
    }
}
