using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>Dev helpers for the interactable-entity audit (play-test 5): prefab/scene scan, moth riding, gantry aim.</summary>
    public static partial class EntitiesDebug
    {
        private static string Physical(GameObject go)
        {
            var sb = new StringBuilder();
            var props = go.GetComponentsInChildren<CL_Prop>(true);
            if (props.Length > 0) sb.Append($" CL_Prop×{props.Length}{(go.GetComponent<CL_Prop>() != null ? "(root)" : "")}");
            var holds = go.GetComponentsInChildren<CL_Handhold>(true);
            if (holds.Length > 0)
            {
                var mods = new HashSet<string>();
                foreach (var h in holds) if (h.modules != null) foreach (var m in h.modules) if (m != null) mods.Add(m.GetType().Name.Replace("HandholdModule_", ""));
                sb.Append($" CL_Handhold×{holds.Length}{(mods.Count > 0 ? "[" + string.Join(",", mods) + "]" : "")}");
            }
            if (go.GetComponentInChildren<Item_Object>(true) != null) sb.Append(" Item_Object");
            if (go.GetComponentInChildren<VEH_Driveable>(true) != null) sb.Append(" VEH_Driveable");
            if (go.GetComponentInChildren<UT_SoftParent>(true) != null) sb.Append(" UT_SoftParent");
            if (go.GetComponentInChildren<CL_ClickableRetargeter>(true) != null) sb.Append(" ClickRetarget");
            var clicks = go.GetComponentsInChildren<MonoBehaviour>(true).Where(c => c is Clickable && !(c is CL_Handhold) && !(c is CL_Prop)).Select(c => c.GetType().Name).Distinct().ToList();
            if (clicks.Count > 0) sb.Append(" Clickable[" + string.Join(",", clicks) + "]");
            var ge = go.GetComponent<GameEntity>();
            if (ge is DEN_BasicDenizen b && b.movementModule != null) sb.Append(" move=" + b.movementModule.GetType().Name.Replace("DenizenMovementModule_", "").Replace("DenizenMovement_", ""));
            if (go.GetComponent<Rigidbody>() != null) sb.Append(" rb");
            return sb.ToString();
        }

        /// <summary>
        /// Every entity prefab in the asset databases (and every AI entity type placed in the loaded levels) with the
        /// physical interaction surfaces a player can use: props, handholds (+modules), items, vehicles, clickables.
        /// </summary>
        public static string InteractScan()
        {
            var sb = new StringBuilder();
            var seen = new HashSet<string>();
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            int n = 0;
            if (dbs != null)
                foreach (var holder in dbs)
                {
                    var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                    if (db?.entityPrefabs == null) continue;
                    foreach (var go in db.entityPrefabs)
                    {
                        var ge = go != null ? go.GetComponent<GameEntity>() : null;
                        if (ge == null || go.GetComponent<Item_Object>() != null && !(ge is AIGameEntity)) continue;
                        string phys = Physical(go);
                        if (!(ge is AIGameEntity) && phys.Length == 0) continue;
                        if (!seen.Add(go.name)) continue;
                        n++;
                        sb.Append('\n').Append("prefab ").Append(go.name).Append(" : ").Append(ge.GetType().Name)
                          .Append(" family=").Append(EntityFamilies.Of(ge)).Append(phys);
                    }
                }
            var types = new Dictionary<string, (int count, string phys)>();
            foreach (var ge in UnityEngine.Object.FindObjectsByType<AIGameEntity>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (ge == null || !ge.gameObject.scene.IsValid()) continue;
                string key = ge.GetType().Name + " '" + ProjectileSync.PrefabName(ge.gameObject) + "'";
                types[key] = types.TryGetValue(key, out var v) ? (v.count + 1, v.phys) : (1, Physical(ge.gameObject));
            }
            foreach (var kv in types.OrderBy(k => k.Key))
                sb.Append('\n').Append("scene ").Append(kv.Key).Append(" ×").Append(kv.Value.count).Append(kv.Value.phys);
            return $"{n} entity prefabs, {types.Count} placed AI types:{sb}";
        }

        /// <summary>Persistent UnityEvent wiring inside an entity prefab (component.field → target.method).</summary>
        public static string EventScan(string fragment)
        {
            GameObject prefab = null;
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            if (dbs != null)
                foreach (var holder in dbs)
                {
                    var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                    if (db?.entityPrefabs == null) continue;
                    foreach (var go in db.entityPrefabs)
                        if (prefab == null && go != null && go.name.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0) prefab = go;
                }
            if (prefab == null) return "no prefab " + fragment;
            var sb = new StringBuilder(prefab.name);
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            foreach (var c in prefab.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null) continue;
                for (var t = c.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                    foreach (var f in t.GetFields(F | System.Reflection.BindingFlags.DeclaredOnly))
                    {
                        if (!typeof(UnityEngine.Events.UnityEventBase).IsAssignableFrom(f.FieldType)) continue;
                        if (!(f.GetValue(c) is UnityEngine.Events.UnityEventBase ev)) continue;
                        for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                        {
                            var target = ev.GetPersistentTarget(i);
                            sb.Append($"\n  {c.name}/{c.GetType().Name}.{f.Name} -> {(target != null ? target.name + "/" + target.GetType().Name : "null")}.{ev.GetPersistentMethodName(i)}");
                        }
                    }
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ carriable denizens

        private static EntityNet NearestCarriable(Vector3 pos)
        {
            EntityNet best = null; float bd = float.MaxValue;
            foreach (var n in EntityNet.All)
            {
                if (n == null || n.CarryProp == null || !n.isActiveAndEnabled) continue;
                float d = (n.transform.position - pos).sqrMagnitude;
                if (d < bd) { bd = d; best = n; }
            }
            return best;
        }

        /// <summary>Hand 0 grabs the nearest carriable denizen's prop (ENT_Player.Interact "Pickupable" path).</summary>
        public static string GrabEntityProp(ENT_Player player)
        {
            var n = NearestCarriable(player.transform.position);
            if (n == null) return "no carriable denizen";
            var prop = n.CarryProp;
            if (Vector3.Distance(player.transform.position, prop.transform.position) > 2.5f)
                player.Teleport(prop.transform.position - Vector3.ProjectOnPlane(prop.transform.position - player.transform.position, Vector3.up).normalized * 1.8f);
            var dir = prop.transform.position - player.transform.position;
            player.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y, 0f));
            var hand = player.hands[0];
            hand.grabTarget = prop;
            hand.holdTarget = prop.transform;
            hand.holdPosition = Vector3.zero;
            hand.currentInteract = prop;
            prop.Interact(new Clickable.InteractionInfo { player = player, hand = hand, interactionPoint = prop.transform.position, interactionDirection = player.camTransform.forward });
            HoldDistanceF(player) = prop.holdDistance;
            hand.interactState = ENT_Player.InteractType.grab;
            prop.anchorPoint = Vector3.zero;
            return $"grabbing {n.name} ({n.GetType().Name}) at {Vector3.Distance(player.transform.position, n.transform.position):0.0} m";
        }

        public static string Carriables(Vector3 near, float radius)
        {
            var sb = new StringBuilder();
            foreach (var n in EntityNet.All)
            {
                if (n == null || n.CarryProp == null || Vector3.Distance(n.transform.position, near) > radius) continue;
                sb.Append('\n').Append(n.name).Append(n.HasAuthority ? " [auth] " : " [puppet] ").Append(n.DescribePose()).Append(' ').Append(n.DescribeCarry());
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }

        /// <summary>Replicated entities whose type or name contains <paramref name="frag"/>, with active / authority state.</summary>
        public static string Ents(string frag, Vector3 near)
        {
            var sb = new StringBuilder();
            foreach (var n in EntityNet.All)
            {
                if (n == null || n.Entity == null) continue;
                if (n.Entity.GetType().Name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0 && n.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = Vector3.Distance(near, n.transform.position);
                if (d > 120f) continue;
                sb.Append($"\n{n.name} {n.Id} {(n.HasAuthority ? "[auth]" : "[puppet]")} activeSelf={n.gameObject.activeSelf} inHierarchy={n.gameObject.activeInHierarchy} dead={n.Entity.dead} {d:0.0} m");
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }

        /// <summary>"pickupent frag [tp]": teleport onto (tp) or pick up (vanilla AddItemToHand) the nearest denizen-item.</summary>
        public static string PickupEntity(ENT_Player player, string frag, bool teleport)
        {
            EntityNet best = null; float bd = float.MaxValue;
            foreach (var n in EntityNet.All)
            {
                if (n == null || n.Entity == null || !n.gameObject.activeInHierarchy || n.GetComponent<Item_Object>() == null) continue;
                if (n.Entity.GetType().Name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0 && n.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = (n.transform.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = n; }
            }
            if (best == null) return "no denizen item matching " + frag;
            if (teleport)
            {
                player.Teleport(best.transform.position + Vector3.up * 0.6f);
                return $"teleported onto {best.name} {best.Id}";
            }
            var io = best.GetComponent<Item_Object>();
            Inventory.instance.AddItemToHand(io.itemData, player.hands[0]);
            return $"picked up {best.name} {best.Id} ({Mathf.Sqrt(bd):0.0} m)";
        }

        /// <summary>The nearest gantry's powercell counter (the end of the vanilla battery chain) on this machine.</summary>
        public static string PullBattery(ENT_Player player)
        {
            DEN_GantryTurret best = null; float bd = float.MaxValue;
            foreach (var g in UnityEngine.Object.FindObjectsByType<DEN_GantryTurret>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                float d = (g.transform.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = g; }
            }
            if (best == null) return "no gantry";
            foreach (var c in best.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null || c.GetType().Name != "UT_Counter") continue;
                var m = AccessTools.Method(c.GetType(), "AddCount", Type.EmptyTypes);
                if (m == null) continue;
                m.Invoke(c, null);
                return $"UT_Counter '{c.name}'.AddCount on {best.name} ({Mathf.Sqrt(bd):0.0} m)";
            }
            best.OnRemoveBattery();
            return $"OnRemoveBattery on {best.name}";
        }

        // ------------------------------------------------------------------ moths

        private static RideAuthority NearestRide(Vector3 pos, out CL_Handhold hold)
        {
            hold = null;
            RideAuthority best = null; float bd = float.MaxValue;
            foreach (var r in UnityEngine.Object.FindObjectsByType<RideAuthority>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                foreach (var h in r.GetComponentsInChildren<CL_Handhold>())
                {
                    if (h == null || h.modules == null || !h.modules.Any(m => m is HandholdModule_FlierSteering)) continue;
                    float d = (h.transform.position - pos).sqrMagnitude;
                    if (d < bd) { bd = d; best = r; hold = h; }
                }
            }
            return best;
        }

        /// <summary>Teleport under the nearest rideable flier and hang from its steering handhold with both hands.</summary>
        public static string GrabMoth(ENT_Player player)
        {
            var r = NearestRide(player.transform.position, out var h);
            if (r == null) return "no rideable flier";
            player.Teleport(h.transform.position + Vector3.down * 1.6f);
            for (int i = 0; i < player.hands.Length; i++) player.hands[i].GrabHold(h.transform, h.transform.position);
            return $"hanging on {r.name} ({h.name}) at {h.transform.position}";
        }

        public static string Moths(Vector3 near)
        {
            var sb = new StringBuilder();
            foreach (var r in UnityEngine.Object.FindObjectsByType<RideAuthority>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                var net = r.GetComponent<EntityNet>();
                ushort lvl = LevelSpace.ToLocal(r.transform.position, out var local);
                bool held = r.GetComponentsInChildren<CL_Handhold>().Any(h => h.GetHolding());
                sb.Append('\n').Append(r.name).Append(net == null ? "" : net.HasAuthority ? " [auth]" : " [puppet]")
                  .Append(net != null ? $" auth=#{net.Authority}" : "")
                  .Append($" lvl {lvl} local ({local.x:0.0},{local.y:0.0},{local.z:0.0}) {Vector3.Distance(near, r.transform.position):0.0} m heldHere={held}");
            }
            foreach (var p in PlayerRegistry.All)
            {
                ushort lvl = LevelSpace.ToLocal(p.Position, out var lp);
                sb.Append($"\n  player #{p.Peer} lvl {lvl} ({lp.x:0.0},{lp.y:0.0},{lp.z:0.0})");
            }
            return (sb.Length == 0 ? " none" : sb.ToString()) + " | " + RideAuthority.Describe();
        }

        /// <summary>Gantry / turret-module aim segments near the player.</summary>
        public static string Aims(Vector3 near, float radius)
        {
            var sb = new StringBuilder();
            foreach (var n in EntityNet.All)
            {
                if (n == null || n.Aim.Count == 0 || Vector3.Distance(n.transform.position, near) > radius) continue;
                sb.Append('\n').Append(n.name).Append(n.HasAuthority ? " [auth] " : " [puppet] ").Append(n.Aim.Describe())
                  .Append(n.AI != null && n.AI.target != null ? " target " + n.AI.target.name : " no target");
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }
    }
}
