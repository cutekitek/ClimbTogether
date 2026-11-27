using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using DarkMachine.AI;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>Dev helpers for the scissors projectile, movable turrets and the vent thing (-ct-do actions).</summary>
    public static partial class EntitiesDebug
    {
        private static readonly AccessTools.FieldRef<Projectile, Vector3> PVelocity = AccessTools.FieldRefAccess<Projectile, Vector3>("velocity");
        private static string VentDescribe(EntityNet net) => net is VentNet v ? " " + v.Describe() : "";
        private static string TurretDescribe(EntityNet net) => net is TurretNet t ? " " + t.DescribeCarry() : "";

        private static string Arr(string[] a) => a == null ? "null" : "[" + string.Join(",", a) + "]";

        private static IEnumerable<GameObject> ItemPrefabs()
        {
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            if (dbs == null) yield break;
            foreach (var holder in dbs)
            {
                var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                if (db == null) continue;
                if (AccessTools.Field(typeof(WKAssetDatabase), "itemPrefabs")?.GetValue(db) is IEnumerable items)
                    foreach (var o in items)
                    {
                        var go = o as GameObject ?? (o as Component)?.gameObject;
                        if (go != null) yield return go;
                    }
            }
        }

        private static HandItem_Scissors ScissorsPrefab(out Item_Object itemPrefab)
        {
            itemPrefab = null;
            foreach (var go in ItemPrefabs())
            {
                var io = go.GetComponent<Item_Object>();
                if (io == null || io.itemData == null) continue;
                var hi = io.itemData.handItemAsset;
                var s = hi != null ? hi.GetComponent<HandItem_Scissors>() : null;
                if (s == null) continue;
                itemPrefab = io;
                return s;
            }
            return null;
        }

        /// <summary>The scissors item and its throw projectile (type, homing scan settings, lifetime).</summary>
        public static string ScissorsInfo()
        {
            var s = ScissorsPrefab(out var io);
            if (s == null) return "no HandItem_Scissors item prefab";
            var p = s.throwProjectileAsset;
            var sb = new StringBuilder();
            sb.Append($"item {io.name} hand {s.name} projectile {(p == null ? "null" : p.name + " (" + p.GetType().Name + ")")}");
            if (p == null) return sb.ToString();
            sb.Append($" speed {p.speed} lifetime {p.lifetime} gravity {p.gravity} destroyOnHit {p.destroyOnHit} hitType {p.hitType}");
            if (p is Projectile_Homing h)
            {
                var tc = h.targetComponent; var sc = h.sightComponent;
                sb.Append($" | homing scanTags {Arr(tc?.targetScanTags)} ignore {Arr(tc?.targetIgnoreTags)} mask {tc?.targetScanMask.value} rot {h.rotationSpeed}");
                if (sc != null) sb.Append($" sight {sc.sightDistance} mem {sc.useMemory}/{sc.memoryLength} cone {sc.useVisionCone}/{sc.visionConeAngle} sightMask {sc.sightMask.value}");
            }
            if (p is Projectile_Boomerang b) sb.Append($" | boomerang returnTimer {b.returnTimer} camFollow {b.camFollow} returnSpeed {b.returnSpeed}");
            return sb.ToString();
        }

        /// <summary>Throw the scissors projectile like HandItem_Scissors.Throw (camera forward), with a scissors item as hitItem.</summary>
        public static string ThrowScissors(ENT_Player player)
        {
            var s = ScissorsPrefab(out var io);
            if (s == null || s.throwProjectileAsset == null || player == null) return "no scissors projectile";
            var cam = Camera.main.transform;
            // the real path: scissors in hand 0, HandItem_Scissors.Throw (the animation event of a powered throw)
            try
            {
                var inv = Inventory.instance;
                Item held = inv?.itemHands != null && inv.itemHands.Length > 0 ? inv.itemHands[0]?.currentItem : null;
                if (held == null || held.GetHandItem() as HandItem_Scissors == null)
                {
                    if (held != null) return "hand 0 is busy";
                    held = io.itemData.GetClone();
                    inv.AddItemToHand(held, 0);
                }
                if (held.GetHandItem() is HandItem_Scissors hs)
                {
                    hs.Throw();
                    return $"HandItem_Scissors.Throw from {cam.position} dir {cam.forward}";
                }
            }
            catch (Exception e) { CtLog.Warn("[Dev] scissors throw via hand item failed: " + e); }
            Item item = null;
            var p = Projectile.CreateAndShootProjectile(new Projectile.ProjectileCreateInfo
            {
                projectileAsset = s.throwProjectileAsset,
                start = cam.position + cam.forward * 0.6f,
                direction = cam.forward,
                ignore = player.gameObject,
                damageTags = new List<string> { "player" },
                hitItem = item,
            });
            return $"threw {p?.name} from {cam.position} dir {cam.forward} item={(item != null)}";
        }

        /// <summary>Live projectiles: kind, replica/origin, distance to each player, homing target.</summary>
        public static string Projectiles(Vector3 near, float radius)
        {
            var sb = new StringBuilder();
            foreach (var p in UnityEngine.Object.FindObjectsByType<Projectile>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (p == null || Vector3.Distance(p.transform.position, near) > radius) continue;
                var rep = p.GetComponent<ProjectileReplica>();
                sb.Append('\n').Append(p.name).Append(rep != null ? $" [replica of #{rep.Owner}]" : p.GetComponent<ProjectileOrigin>() != null ? " [origin]" : " [local]")
                  .Append($" lifetime {p.lifetime:0.0} vel {PVelocity(p).magnitude:0.0}");
                if (p is Projectile_Homing h && h.targetComponent != null)
                    sb.Append(" target ").Append(h.targetComponent.target?.targetTransform != null ? h.targetComponent.target.targetTransform.name : "none");
                if (p is Projectile_Boomerang b) sb.Append(" returning=").Append(b.returning);
                foreach (var pl in PlayerRegistry.All)
                    sb.Append($" d({pl.Name})={Vector3.Distance(pl.Position, p.transform.position):0.0}");
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }

        // ------------------------------------------------------------------ turrets

        private static DEN_Turret NearestTurret(Vector3 pos, bool includeInactive = false)
        {
            DEN_Turret best = null; float bd = float.MaxValue;
            foreach (var t in UnityEngine.Object.FindObjectsByType<DEN_Turret>(includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (t == null || !t.gameObject.scene.IsValid() || t.dead) continue;
                float d = (t.transform.position - pos).sqrMagnitude;
                if (d < bd) { bd = d; best = t; }
            }
            return best;
        }

        public static string Turrets(Vector3 near, float radius)
        {
            var sb = new StringBuilder();
            foreach (var t in UnityEngine.Object.FindObjectsByType<DEN_Turret>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (t == null || Vector3.Distance(t.transform.position, near) > radius) continue;
                var net = EntityNet.Of(t) as TurretNet;
                var rb = t.GetComponent<Rigidbody>();
                ushort lvl = LevelSpace.ToLocal(t.transform.position, out var local);
                sb.Append('\n').Append(t.name).Append(net == null ? " (no net)" : net.HasAuthority ? " [auth]" : " [puppet]")
                  .Append(net != null && net.IsRegistered ? " " + net.Id : " unregistered")
                  .Append($" lvl {lvl} local {local.x:0.00},{local.y:0.00},{local.z:0.00} up-angle {Vector3.Angle(t.transform.up, Vector3.up):0} active {t.active} dead {t.dead}")
                  .Append($" kin {(rb != null ? rb.isKinematic.ToString() : "-")} prop {(t.prop == null ? "null" : (t.prop.gameObject == t.gameObject ? "same-go" : t.prop.name))} stuck {(t.prop != null && t.prop.stuck)}")
                  .Append(TurretDescribe(net));
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }

        private static readonly AccessTools.FieldRef<ENT_Player, float> HoldDistanceF = AccessTools.FieldRefAccess<ENT_Player, float>("holdDistance");

        /// <summary>Emulates the local player's hand 0 clicking the nearest turret (ENT_Player.Interact "Pickupable" path).</summary>
        public static string GrabTurret(ENT_Player player)
        {
            var t = NearestTurret(player.transform.position);
            if (t == null || t.prop == null) return "no turret with a prop";
            var dir = t.transform.position - player.transform.position;
            player.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y, 0f));
            var hand = player.hands[0];
            var prop = t.prop;
            hand.grabTarget = prop;
            hand.holdTarget = prop.transform;
            hand.holdPosition = Vector3.zero;
            hand.currentInteract = prop;
            prop.Interact(new Clickable.InteractionInfo { player = player, hand = hand, interactionPoint = prop.transform.position, interactionDirection = player.camTransform.forward });
            HoldDistanceF(player) = prop.holdDistance;
            hand.interactState = ENT_Player.InteractType.grab;
            prop.anchorPoint = Vector3.zero;
            return $"grabbing {t.name} at {Vector3.Distance(player.transform.position, t.transform.position):0.0} m (stuck {prop.stuck})";
        }

        public static string DropTurret(ENT_Player player)
        {
            var m = AccessTools.Method(typeof(ENT_Player), "DropGrabbedProp");
            for (int i = 0; i < player.hands.Length; i++)
                if (player.hands[i].grabTarget != null) m?.Invoke(player, new object[] { i, "" });
            return "dropped";
        }

        /// <summary>Host: switch the nearest turret off (so carry tests do not get everyone shot).</summary>
        public static string TurretOff(ENT_Player player)
        {
            var t = NearestTurret(player.transform.position);
            if (t == null) return "no turret";
            t.Deactivate();
            return $"turret {t.name} deactivated";
        }

        /// <summary>Turn the local player's yaw by <paramref name="deg"/> (a held prop swings along).</summary>
        public static string Turn(ENT_Player player, float deg)
        {
            float yaw = player.transform.eulerAngles.y + deg;
            player.SetPlayerRotation(new Vector3(0f, yaw, 0f));
            return $"turned to yaw {yaw:0}";
        }

        /// <summary>Teleport 2.5 m in front of the nearest turret, facing it.</summary>
        public static string TeleportToTurret(ENT_Player player)
        {
            var t = NearestTurret(player.transform.position, true);
            if (t == null) return "no turret";
            var dir = t.transform.forward; dir.y = 0f; if (dir.sqrMagnitude < 0.01f) dir = Vector3.forward; dir.Normalize();
            player.Teleport(t.transform.position + dir * 2.5f + Vector3.up * 0.5f);
            return $"teleported to turret {t.name} at {t.transform.position}";
        }

        // ------------------------------------------------------------------ vent thing

        public static string Vents(Vector3 near, float radius)
        {
            var sb = new StringBuilder();
            foreach (var v in UnityEngine.Object.FindObjectsByType<DEN_VentThing>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (v == null || !v.gameObject.scene.IsValid() || Vector3.Distance(v.transform.position, near) > radius) continue;
                var net = EntityNet.Of(v);
                sb.Append('\n').Append(v.name).Append(net == null ? " (no net)" : net.HasAuthority ? " [auth]" : " [puppet]")
                  .Append(net != null && net.IsRegistered ? $" {net.Id} auth=#{net.Authority}" : " unregistered")
                  .Append($" lvl {LevelSpace.LevelOf(v.transform)} {(v.gameObject.activeInHierarchy ? "active" : "inactive")} {Vector3.Distance(v.transform.position, near):0}m dead {v.dead}")
                  .Append(VentDescribe(net));
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }

        public static string TeleportToVent(ENT_Player player, float dist, float sideOffset = 0f)
        {
            DEN_VentThing best = null; float bd = float.MaxValue;
            foreach (var v in UnityEngine.Object.FindObjectsByType<DEN_VentThing>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (v == null || v.dead || !v.gameObject.scene.IsValid()) continue;
                float d = (v.transform.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = v; }
            }
            if (best == null) return "no vent thing";
            var dir = best.transform.forward; if (dir.sqrMagnitude < 0.01f) dir = Vector3.forward;
            var side = Vector3.Cross(Vector3.up, dir).normalized;
            var dest = best.transform.position + dir.normalized * dist + side * sideOffset;
            bool floor = Physics.Raycast(dest + Vector3.up * 0.5f, Vector3.down, out var hit, 25f, ~0, QueryTriggerInteraction.Ignore);
            if (floor) dest = hit.point + Vector3.up * 1.1f;
            player.Teleport(dest);
            return $"teleported {dist} m from vent thing {best.name} (lvl {LevelSpace.LevelOf(best.transform)}, fwd {best.transform.forward}) at {best.transform.position} -> {dest} floor={floor}";
        }

        private static readonly AccessTools.FieldRef<ENT_Player, float> CamYF = AccessTools.FieldRefAccess<ENT_Player, float>("camY");

        /// <summary>Turn the local view toward the nearest (active) vent arm's hand, or 180° away from it.</summary>
        public static string LookAtVent(ENT_Player player, bool away)
        {
            DEN_VentThing best = null; float bd = float.MaxValue;
            foreach (var v in UnityEngine.Object.FindObjectsByType<DEN_VentThing>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (v == null || v.dead || v.hand == null) continue;
                float d = (v.hand.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = v; }
            }
            if (best == null) return "no vent thing";
            var cam = player.camTransform != null ? player.camTransform.position : player.transform.position + Vector3.up * 1.6f;
            var dir = best.hand.position - cam;
            if (away) dir = -dir;
            float yaw = Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y;
            float pitch = -Mathf.Atan2(dir.y, new Vector2(dir.x, dir.z).magnitude) * Mathf.Rad2Deg;
            player.SetPlayerRotation(new Vector3(0f, yaw, 0f));
            CamYF(player) = away ? 0f : pitch;
            return $"{(away ? "looking away from" : "looking at")} {best.name}'s hand ({Mathf.Sqrt(bd):0.0} m) yaw {yaw:0} pitch {pitch:0}";
        }

        /// <summary>Hit the nearest vent thing's hand like a hammer blow from the local player.</summary>
        public static string HitVent(ENT_Player player, float amount, bool onlyGrabbing = false)
        {
            DEN_VentThing best = null; float bd = float.MaxValue;
            foreach (var v in UnityEngine.Object.FindObjectsByType<DEN_VentThing>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (v == null || v.dead) continue;
                float d = (v.hand.position - player.transform.position).sqrMagnitude;
                if (EntityNet.Of(v) is VentNet vn && vn.Grabbing) d -= 1e6f;   // the arm holding someone first
                if (d < bd) { bd = d; best = v; }
            }
            if (best == null) return "no vent thing";
            if (onlyGrabbing && !(EntityNet.Of(best) is VentNet g && g.Grabbing)) return "no vent arm is holding anyone";
            bd = (best.hand.position - player.transform.position).sqrMagnitude;
            var info = Damageable.DamageInfo.CreateDamageInfo(amount, "melee");
            info.sourceEntity = player;
            info.position = best.hand.position;
            var comps = new StringBuilder();
            foreach (var c in best.hand.GetComponentsInChildren<Component>(true)) if (!(c is Transform)) comps.Append(c.GetType().Name).Append(' ');
            bool r = best.Damage(info);
            var net = EntityNet.Of(best);
            return $"hit vent thing {best.name} hand ({Mathf.Sqrt(bd):0.0} m) -> {r} ({(net != null && !net.HasAuthority ? "forwarded to #" + net.Authority : "applied here")}); hand components: {comps}";
        }
    }
}
