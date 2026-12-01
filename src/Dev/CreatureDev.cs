using System;
using System.Collections;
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
    /// Dev actions of the creatures pass (-ct-do): explosive roaches ("beetles"), roaches on the bazaar counter and the
    /// Nest mother. Returns null for an action it does not know.
    /// <list type="bullet">
    /// <item><c>beetles [R]</c>: every DEN_Roach within R m (default 40): state, net role, counter distance.</item>
    /// <item><c>beetleinfo</c>: the nearest roach's death effect (UT_Explosion settings) and the roach item prefabs.</item>
    /// <item><c>beetlespawn [prefabFrag] [peer] [dist]</c> (host): spawn a roach prefab (default Roach_Explosive) dist m ("still": speed and run speed 0, so it stays where it was put)
    /// (default 1.5) in front of that player's feet (default: the first remote player).</item>
    /// <item><c>beetlepress [root]</c>: the local player presses the nearest explosive roach (its "Explode Sphere" button,
    /// or the root button), like a click.</item>
    /// <item><c>beetlehit</c>: the local player hits the nearest roach (like a hammer: Damage with the player as source).</item>
    /// <item><c>tpbeetle [up]</c>: teleport onto the nearest roach (squish test).</item>
    /// <item><c>veltrace S</c>: sample the local player's position / velocity every physics step for S s and log the peak.</item>
    /// <item><c>beetleput [prefabFrag]</c>: take a roach item (spawned in hand; default the first roach item prefab) to the
    /// nearest bazaar counter and drop it there through the vanilla hand drop.</item>
    /// <item><c>beetletrack S [R]</c>: every 3 s for S s, the roaches within R m (default 6) of the counter.</item>
    /// <item><c>mother</c>: DEN_Mother state (focus, trade, anger, hits, held item) and the I4 sequence objects.</item>
    /// </list>
    /// </summary>
    internal static class CreatureDev
    {
        private static float F(string[] parts, int i, float def) =>
            parts.Length > i && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "beetles": return List(p, F(parts, 1, 40f));
                case "beetleinfo": return Info(p);
                case "beetlespawn": return Spawn(parts.Length > 1 ? parts[1] : "Roach_Explosive", parts.Length > 2 && byte.TryParse(parts[2], out var pe) ? pe : NetConst.InvalidPeer, F(parts, 3, 1.5f), p, System.Array.IndexOf(parts, "still") > 0);
                case "beetlepress": return Press(p, parts.Length > 1 && parts[1] == "root");
                case "beetlehit": return Hit(p);
                case "tpbeetle":
                {
                    var r = Nearest(p.transform.position, 60f, null);
                    if (r == null) return "no roach";
                    p.Teleport(r.transform.position + Vector3.up * F(parts, 1, 0.3f));
                    return $"teleported onto {r.name} at {r.transform.position}";
                }
                case "veltrace":
                    Plugin.Instance.StartCoroutine(VelTrace(p, F(parts, 1, 3f)));
                    return "tracing " + F(parts, 1, 3f) + " s from " + State(p);
                case "beetleput": return Put(p, parts.Length > 1 ? parts[1] : "");
                case "beetletrack":
                    Plugin.Instance.StartCoroutine(Track(p, F(parts, 1, 30f), F(parts, 2, 6f)));
                    return "tracking";
                case "mother": return MotherDev.State(p);
                default: return MotherDev.Run(parts, p);
            }
        }

        internal static string State(ENT_Player p)
        {
            var v = GameAccess.Velocity(p);
            return $"pos {p.transform.position.ToString("F2")} vel {v.ToString("F2")} grounded {p.IsGrounded()}";
        }

        private static DEN_Roach Nearest(Vector3 pos, float max, Func<DEN_Roach, bool> filter)
        {
            DEN_Roach best = null; float bd = max * max;
            foreach (var r in UnityEngine.Object.FindObjectsByType<DEN_Roach>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (r == null || r.dead || (filter != null && !filter(r))) continue;
                float d = (r.transform.position - pos).sqrMagnitude;
                if (d < bd) { bd = d; best = r; }
            }
            return best;
        }

        private static bool IsExplosive(DEN_Roach r) => r != null && r.name.IndexOf("Explosive", StringComparison.OrdinalIgnoreCase) >= 0;

        private static string Role(Component c)
        {
            var ge = c.GetComponent<GameEntity>();
            var en = EntityNet.Of(ge);
            if (en != null) return $"entity {en.Id} {(en.HasAuthority ? "auth" : "puppet")}";
            var no = c.GetComponent<NetObject>();
            if (no != null) return $"{no.GetType().Name} {no.Id} auth#{no.Authority}";
            return "local";
        }

        private static readonly AccessTools.FieldRef<DEN_Roach, float> RoachSpeed = AccessTools.FieldRefAccess<DEN_Roach, float>("speed");

        private static readonly System.Reflection.FieldInfo FarF = AccessTools.Field(typeof(DEN_Roach), "tooFarFromPlayer") ?? AccessTools.Field(typeof(GameEntity), "tooFarFromPlayer");
        private static string Far(DEN_Roach r) { try { return FarF != null ? FarF.GetValue(r).ToString() : "?"; } catch { return "?"; } }

        private static string List(ENT_Player p, float r)
        {
            var sb = new StringBuilder();
            int n = 0;
            var counter = NearestCounter(p.transform.position, 200f);
            foreach (var roach in UnityEngine.Object.FindObjectsByType<DEN_Roach>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (roach == null || !roach.gameObject.scene.IsValid()) continue;
                float d = Vector3.Distance(roach.transform.position, p.transform.position);
                if (d > r) continue;
                n++;
                sb.Append($"\n  {roach.name} {d:0.0} m at {roach.transform.position.ToString("F2")} go={roach.gameObject.activeInHierarchy} comp={roach.enabled} active={roach.active} speed={RoachSpeed(roach):0.##} dead={roach.dead} {Role(roach)}");
                var io = roach.GetComponent<Item_Object>();
                if (io != null) sb.Append($" item(inv={io.itemData?.inventory != null} pickup={io.canPickup})");
                if (counter != null) sb.Append($" counter {CounterDistance(counter, roach.transform.position):0.00} m in={InZone(counter, roach.transform.position)}");
            }
            return n + " roaches | " + RoachSync.Describe() + sb;
        }

        private static string Info(ENT_Player p)
        {
            var sb = new StringBuilder();
            var r = Nearest(p.transform.position, 200f, null);
            if (r != null)
            {
                sb.Append($"{r.name}: deathEffect {(r.deathEffect != null ? r.deathEffect.name : "none")} deathTime {r.deathTime}");
                var ex = r.deathEffect != null ? r.deathEffect.GetComponentInChildren<UT_Explosion>(true) : null;
                if (ex != null)
                {
                    sb.Append($" | UT_Explosion maxDistance {ex.maxDistance} mask {ex.hitMask.value} dmgMult {ex.damageMult} runOnStart {ex.runOnStart}");
                    if (ex.effects != null)
                        foreach (var e in ex.effects)
                            sb.Append($" | effect tags=[{string.Join(",", e.hitTags ?? new System.Collections.Generic.List<string>())}] dist {e.distance} dmg {e.damage} force {e.force} up {e.upwardsForce} curve0 {e.forceCurve?.Evaluate(0f):0.##} curve.5 {e.forceCurve?.Evaluate(0.5f):0.##}");
                }
            }
            else sb.Append("no roach near");
            sb.Append(" | roach items:");
            foreach (var io in RoachItemPrefabs()) sb.Append(' ').Append(io.name).Append("(worth ").Append(io.itemData?.worth).Append(')');
            return sb.ToString();
        }

        private static System.Collections.Generic.List<Item_Object> RoachItemPrefabs()
        {
            var list = new System.Collections.Generic.List<Item_Object>();
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            if (dbs == null) return list;
            foreach (var holder in dbs)
            {
                var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                if (db == null) continue;
                foreach (var fname in new[] { "itemPrefabs", "entityPrefabs" })
                {
                    if (!(AccessTools.Field(typeof(WKAssetDatabase), fname)?.GetValue(db) is IEnumerable items)) continue;
                    foreach (var o in items)
                    {
                        var go = o as GameObject ?? (o as Component)?.gameObject;
                        if (go == null || go.GetComponent<DEN_Roach>() == null) continue;
                        var io = go.GetComponent<Item_Object>();
                        if (io != null && !list.Contains(io)) list.Add(io);
                    }
                }
            }
            return list;
        }

        private static string Spawn(string frag, byte peer, float dist, ENT_Player local, bool still)
        {
            if (Net.Active && !Net.IsHost) return "host only";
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
                        if (prefab == null && go != null && go.GetComponent<DEN_Roach>() != null && go.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0) prefab = go;
                }
            if (prefab == null) return "no roach prefab matching " + frag;
            Vector3 feet; Vector3 fwd;
            if (who != null && who.TargetObject != null) { feet = who.Position - Vector3.up * 0.9f; fwd = who.TargetObject.transform.forward; }
            else { feet = local.transform.position - Vector3.up * 0.9f; fwd = local.transform.forward; }
            fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
            // onto the floor in front of the player
            var pos = feet + fwd * dist + Vector3.up * 0.5f;
            if (Physics.Raycast(pos, Vector3.down, out var hit, 3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) pos = hit.point + Vector3.up * 0.02f;
            var spawned = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.LookRotation(-fwd));
            if (still && spawned.TryGetComponent<DEN_Roach>(out var sr)) { RoachSpeed(sr) = 0f; sr.runSpeed = 0f; }
            bool routed = Net.Active && SpawnRouting.Announce(spawned);
            return $"spawned {prefab.name} at {pos.ToString("F2")} near {(who != null ? who.Name : "local")} replicated={routed}";
        }

        private static string Press(ENT_Player p, bool root)
        {
            var r = Nearest(p.transform.position, 30f, IsExplosive);
            if (r == null) return "no explosive roach within 30 m";
            CL_Button b = null;
            foreach (var c in r.GetComponentsInChildren<CL_Button>(true))
                if ((c.gameObject == r.gameObject) == root) { b = c; break; }
            if (b == null) return "no button on " + r.name;
            b.Interact(Clickable.InteractionInfo.CreateNewInfo(p, p.hands[0], "dev"));
            return $"pressed {b.name} of {r.name} ({Vector3.Distance(r.transform.position, p.transform.position):0.0} m, {Role(r)})";
        }

        private static string Hit(ENT_Player p)
        {
            var r = Nearest(p.transform.position, 30f, null);
            if (r == null) return "no roach within 30 m";
            var info = Damageable.DamageInfo.CreateDamageInfo(1f, "hammer");
            info.sourceEntity = p;
            info.position = r.transform.position;
            bool res = r.Damage(info);
            return $"hit {r.name} ({Role(r)}): {res}";
        }

        private static IEnumerator VelTrace(ENT_Player p, float seconds)
        {
            float until = Time.time + seconds;
            var start = p.transform.position;
            float maxSpeed = 0f, maxUp = 0f, maxRise = 0f, nextLog = 0f;
            Vector3 maxVel = Vector3.zero;
            var samples = new StringBuilder();
            while (Time.time < until && p != null)
            {
                yield return new WaitForFixedUpdate();
                var v = GameAccess.Velocity(p);
                if (v.magnitude > maxSpeed) { maxSpeed = v.magnitude; maxVel = v; }
                if (v.y > maxUp) maxUp = v.y;
                float rise = p.transform.position.y - start.y;
                if (rise > maxRise) maxRise = rise;
                if (Time.time >= nextLog && (v.sqrMagnitude > 0.0004f || nextLog == 0f))
                {
                    nextLog = Time.time + 0.25f;
                    samples.Append($" [{Time.time:0.00} vel {v.ToString("F2")} y {p.transform.position.y:0.00}]");
                }
            }
            CtLog.Info($"[Dev] veltrace: peak speed {maxSpeed:0.00} ({maxVel.ToString("F2")}) peak vel.y {maxUp:0.00} max rise {maxRise:0.00} m from {start.ToString("F2")}; end {(p != null ? State(p) : "-")}; samples{samples}");
        }

        // ---------------------------------------------------------------- bazaar counter

        internal static ENV_Barterer NearestCounter(Vector3 pos, float max)
        {
            ENV_Barterer best = null; float bd = max * max;
            foreach (var b in UnityEngine.Object.FindObjectsByType<ENV_Barterer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (b == null || b.inputZone == null) continue;
                float d = (Zone(b) - pos).sqrMagnitude;
                if (d < bd) { bd = d; best = b; }
            }
            return best;
        }

        internal static Vector3 Zone(ENV_Barterer b) => b.inputZone.transform.TransformPoint(b.inputZone.center);

        internal static float CounterDistance(ENV_Barterer b, Vector3 p) => Vector3.Distance(Zone(b), p);

        internal static bool InZone(ENV_Barterer b, Vector3 p)
        {
            var local = b.inputZone.transform.InverseTransformPoint(p) - b.inputZone.center;
            var h = b.inputZone.size * 0.5f;
            return Mathf.Abs(local.x) <= h.x && Mathf.Abs(local.y) <= h.y && Mathf.Abs(local.z) <= h.z;
        }

        private static string Put(ENT_Player p, string frag)
        {
            var counter = NearestCounter(p.transform.position, 80f);
            if (counter == null) return "no bazaar counter near the player";
            Item_Object asset = null;
            foreach (var io in RoachItemPrefabs())
                if (asset == null && (frag.Length == 0 || io.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0)) asset = io;
            if (asset == null) return "no roach item prefab matching '" + frag + "'";
            var zone = Zone(counter);
            var away = p.transform.position - zone; away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
            p.Teleport(zone + away.normalized * 1.5f + Vector3.up * 0.2f);
            var inst = UnityEngine.Object.Instantiate(asset, p.transform.position + Vector3.up * 0.5f, Quaternion.identity, WorldLoader.GetCurrentLevelParentRoot());
            Plugin.Instance.StartCoroutine(PutLater(p, inst, counter));
            return $"spawned {asset.name}; picking it up and putting it on the counter at {zone.ToString("F2")}";
        }

        private static IEnumerator PutLater(ENT_Player p, Item_Object io, ENV_Barterer counter)
        {
            if (io == null) { CtLog.Warn("[Dev] beetleput: item gone"); yield break; }
            var item = io.itemData;
            Inventory.instance.AddItemToHand(item, p.hands[0]);   // same frame as the spawn: never announced as a world item
            if (item.GetDropObject() != io) UnityEngine.Object.Destroy(io.gameObject);   // the hand made its own drop object
            yield return new WaitForSecondsRealtime(1.5f);
            if (item.inventory == null) { CtLog.Warn("[Dev] beetleput: pickup refused"); yield break; }
            int hand = Inventory.instance.itemHands[0].currentItem == item ? 0 : 1;
            var zone = Zone(counter);
            p.hands[hand].DropItem(zone + Vector3.up * 0.1f);
            var drop = item.GetDropObject();
            CtLog.Info($"[Dev] beetleput: dropped {io.name} ({(drop != null ? Role(drop) : "-")}) on the counter at {zone.ToString("F2")}, now {(drop != null ? drop.transform.position.ToString("F2") : "-")}");
        }

        private static IEnumerator Track(ENT_Player p, float seconds, float r)
        {
            float start = Time.realtimeSinceStartup, until = start + seconds;
            while (Time.realtimeSinceStartup < until)
            {
                var counter = NearestCounter(p.transform.position, 100000f);
                var sb = new StringBuilder();
                if (counter == null) sb.Append("no counter");
                else
                    foreach (var roach in UnityEngine.Object.FindObjectsByType<DEN_Roach>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    {
                        if (roach == null || !roach.gameObject.scene.IsValid() || roach.GetComponent<Item_Object>() == null) continue;
                        float d = CounterDistance(counter, roach.transform.position);
                        if (d > r) continue;
                        var rb = roach.GetComponent<Rigidbody>();
                        var tagger = roach.GetComponent<ObjectTagger>();
                        int layer = roach.gameObject.layer;
                        sb.Append($" [{roach.name} {d:0.00} m in={InZone(counter, roach.transform.position)} at {roach.transform.position.ToString("F2")} lvl {LevelSpace.LevelOf(roach.transform)}" +
                                  $" go={roach.gameObject.activeInHierarchy} comp={roach.enabled} active={roach.active} speed={RoachSpeed(roach):0.##} far={Far(roach)}" +
                                  $" layer {LayerMask.LayerToName(layer)} inMask={((counter.mask.value >> layer) & 1) == 1} itemTag={(tagger != null && tagger.HasTag("Item"))}" +
                                  $" kin={(rb != null ? rb.isKinematic.ToString() : "-")} counted={counter.itemsInZone.Contains(roach.GetComponent<Item_Object>())} {Role(roach)}]");
                    }
                CtLog.Info($"[Dev] beetletrack +{Time.realtimeSinceStartup - start:0}s:" + (sb.Length == 0 ? " none near the counter" : sb.ToString()) + " | " + RoachCounter.Describe());
                yield return new WaitForSecondsRealtime(Time.realtimeSinceStartup - start < 12f ? 1f : 4f);
            }
        }
    }
}
