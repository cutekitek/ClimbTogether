using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions for buttons pressed by hits (<see cref="ImpactPresses"/>), reached from DevModule's default branch:
    /// <list type="bullet">
    /// <item><c>hitbuttonscan [levelFilter]</c>: every level prefab: each CL_Button that a projectile / hammer / grapple can
    /// press (tag "Button" on its own collider, no Damageable, projectilesCanPress / hammerCanPress), plus every
    /// event-firing damage receiver (UT_Damage DamageEvent / KillEvent / tiers / sources, CL_Prop onDamage) →
    /// ct-logs/hitbuttons.txt.</item>
    /// <item><c>hitbuttons [frag]</c>: the same for the loaded scene (log), with ids and press counts.</item>
    /// <item><c>throwbutton NameFrag [ItemOrProjectile]</c>: aim at the nearest active CL_Button whose name / path contains
    /// NameFrag and throw a projectile at it (default Projectile_Rebar) as the local player.</item>
    /// <item><c>hammerbutton NameFrag</c>: hit the nearest matching button with the melee item in hand
    /// (HandItem_Melee.ApplyHit, like a swing that connects).</item>
    /// <item><c>buttoninfo NameFrag</c>: presses / pressed / active / cooldown of the nearest match; <c>impactstats</c>.</item>
    /// </list>
    /// </summary>
    internal static class ImpactDev
    {
        public static string Run(string[] parts, ENT_Player p)
        {
            if (parts == null || parts.Length == 0) return null;
            string arg = parts.Length > 1 ? parts[1] : "";
            switch (parts[0])
            {
                case "hitbuttonscan": return Scan(arg);
                case "hitbuttons": return LiveList(arg);
                case "throwbutton": return p == null ? "no player" : ThrowAt(p, arg, parts.Length > 2 ? parts[2] : "");
                case "hammerbutton": return p == null ? "no player" : Hammer(p, arg);
                case "buttoninfo": return Info(Nearest(p, arg));
                case "tpbutton":
                {
                    var b = Nearest(p, arg);
                    if (p == null || b == null) return "no player / no active button matching '" + arg + "'";
                    float dist = parts.Length > 2 && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float d) ? d : 4f;
                    var dest = b.transform.position + b.transform.forward * dist;
                    p.Teleport(dest);
                    return $"teleported {dist:0.#} m in front of '{b.name}' ({b.transform.position}) -> {dest}";
                }
                case "impactstats": return ImpactPresses.Describe() + " | " + Clickables.Describe() + " | last: " + ImpactPresses.Last;
                default: return null;
            }
        }

        // ------------------------------------------------------------------ scans

        private static bool HasTag(Component c, string tag)
        {
            var t = c != null ? c.GetComponent<ObjectTagger>() : null;
            try { return t != null && t.HasTag(tag); } catch { return false; }
        }

        private static string Tags(Component c)
        {
            var t = c != null ? c.GetComponent<ObjectTagger>() : null;
            if (t == null) return "-";
            try { return t.tags != null ? string.Join(",", t.tags) : "-"; } catch { return "?"; }
        }

        /// <summary>How a button can be pressed by a hit: "P" projectile, "M" melee, "G" grapple ("" = none).</summary>
        internal static string HitWays(CL_Button b)
        {
            var col = b.GetComponent<Collider>();
            bool tag = HasTag(b, "Button");
            bool dmg = b.GetComponent<Damageable>() != null;
            var s = new StringBuilder();
            if (col != null && tag && !dmg && b.projectilesCanPress) s.Append('P');
            if (tag && b.hammerCanPress) s.Append('M');
            if (col != null && b.projectilesCanPress) s.Append('G');
            return s.ToString();
        }

        private static string Calls(UnityEventBase e, int max = 4)
        {
            if (e == null) return "";
            var l = new List<string>();
            int n = e.GetPersistentEventCount();
            for (int i = 0; i < n && l.Count < max; i++)
            {
                var t = e.GetPersistentTarget(i);
                l.Add((t != null ? t.GetType().Name + "(" + t.name + ")" : "null") + "." + e.GetPersistentMethodName(i));
            }
            if (n > max) l.Add("+" + (n - max));
            return string.Join("; ", l);
        }

        private static string Path(Transform t, Transform root)
        {
            var l = new List<string>();
            for (var c = t; c != null && c != root; c = c.parent) l.Add(c.name);
            l.Reverse();
            return string.Join("/", l);
        }

        private static void Describe(StringBuilder sb, string level, Transform root, Transform scope, ref int buttons, ref int receivers)
        {
            foreach (var b in scope.GetComponentsInChildren<CL_Button>(true))
            {
                string ways = HitWays(b);
                if (ways.Length == 0) continue;
                buttons++;
                bool entity = b.GetComponentInParent<GameEntity>() != null;
                sb.Append($"BUTTON {level} | {Path(b.transform, root)} | {b.GetType().Name} | hit={ways} | tags={Tags(b)} | max={b.maxPresses} active={b.active}{(entity ? " | in GameEntity" : "")} | {Calls(b.activeEvent)}");
                if (b is CL_ToggleButton tb) sb.Append($" | on: {Calls(tb.onEvent)} | off: {Calls(tb.offEvent)}");
                sb.Append('\n');
            }
            foreach (var d in scope.GetComponentsInChildren<UT_Damage>(true))
            {
                string ev = Calls(d.DamageEvent) + (d.KillEvent != null && d.KillEvent.GetPersistentEventCount() > 0 ? " | kill: " + Calls(d.KillEvent) : "");
                try
                {
                    if (d.damageTiers != null) foreach (var t in d.damageTiers) if (t?.onEnterTier != null && t.onEnterTier.GetPersistentEventCount() > 0) ev += " | tier: " + Calls(t.onEnterTier);
                    if (d.damageSources != null) foreach (var s in d.damageSources) if (s?.DamageEvent != null && s.DamageEvent.GetPersistentEventCount() > 0) ev += $" | source [{string.Join(",", s.sourceTypes ?? new List<string>())}]: " + Calls(s.DamageEvent);
                }
                catch { }
                if (ev.Trim(' ', '|').Length == 0) continue;
                receivers++;
                bool entity = d.GetComponentInParent<GameEntity>() != null;
                sb.Append($"DAMAGE {level} | {Path(d.transform, root)} | UT_Damage hp={d.health:0.#}{(entity ? " | in GameEntity (Entities)" : " | static: Breakables")} | {ev}\n");
            }
            foreach (var pr in scope.GetComponentsInChildren<CL_Prop>(true))
            {
                if (pr.onDamage == null || pr.onDamage.GetPersistentEventCount() == 0) continue;
                receivers++;
                sb.Append($"PROP {level} | {Path(pr.transform, root)} | CL_Prop.onDamage | {Calls(pr.onDamage)}\n");
            }
        }

        private static string Scan(string filter)
        {
            var levels = DoorCloserScan.CollectLevels(out string info);
            var sb = new StringBuilder();
            int buttons = 0, receivers = 0, scanned = 0;
            foreach (var kv in levels.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (filter.Length > 0 && kv.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                scanned++;
                Describe(sb, kv.Key, kv.Value.transform, kv.Value.transform, ref buttons, ref receivers);
            }
            sb.Insert(0, $"hitbuttonscan '{filter}': {scanned} prefabs ({info}); {buttons} hit-pressable buttons (P projectile, M melee, G grapple), {receivers} event-firing damage receivers\n");
            string file = LevelProbe.OutFile("hitbuttons.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{scanned} prefabs, {buttons} buttons, {receivers} damage receivers -> {file}";
        }

        private static string LiveList(string frag)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (var b in UnityEngine.Object.FindObjectsByType<CL_Button>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (b == null || !b.gameObject.scene.IsValid()) continue;
                string ways = HitWays(b);
                if (ways.Length == 0) continue;
                if (frag.Length > 0 && b.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                InteractScope.TryGetId(b, out var id);
                sb.Append($"\n  '{b.name}' {id} lvl {LevelSpace.LevelOf(b.transform)} hit={ways} {Info(b)} at {b.transform.position}");
                if (++n >= 40) { sb.Append("\n  ..."); break; }
            }
            return $"{n} hit-pressable buttons in the scene:" + sb;
        }

        private static readonly AccessTools.FieldRef<CL_Button, int> Presses = AccessTools.FieldRefAccess<CL_Button, int>("presses");

        private static string Info(CL_Button b)
        {
            if (b == null) return "no such button";
            return $"'{b.name}' presses={Presses(b)} pressed={b.hasBeenPressed} active={b.active} cooldown={Clickables.Cooldown(b)}" +
                   (b is CL_ToggleButton t ? " state=" + t.state : "") + $" activeInHierarchy={b.gameObject.activeInHierarchy}";
        }

        private static CL_Button Nearest(ENT_Player p, string frag)
        {
            CL_Button best = null; float bd = float.MaxValue;
            Vector3 from = p != null ? p.transform.position : Vector3.zero;
            bool exact = frag.StartsWith("=");
            if (exact) frag = frag.Substring(1);
            foreach (var b in UnityEngine.Object.FindObjectsByType<CL_Button>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (b == null) continue;
                if (exact) { if (!string.Equals(b.name, frag, StringComparison.OrdinalIgnoreCase)) continue; }
                else if (frag.Length > 0 && b.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0
                    && (b.transform.parent == null || b.transform.parent.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                float d = (b.transform.position - from).sqrMagnitude;
                if (d < bd) { bd = d; best = b; }
            }
            return best;
        }

        // ------------------------------------------------------------------ throw / hammer

        private static Vector3 AimPoint(CL_Button b)
        {
            var col = b.GetComponent<Collider>();
            return col != null ? col.bounds.center : b.transform.position;
        }

        private static string ThrowAt(ENT_Player p, string frag, string item)
        {
            var b = Nearest(p, frag);
            if (b == null) return "no active button matching '" + frag + "'";
            Item_Object prefab = null; Projectile proj = null; HandItem hand = null;
            foreach (var io in ItemsDev.ItemPrefabs())
            {
                foreach (var (kind, pr, hi) in ItemsDev.ProjectilesOf(io))
                {
                    bool match = item.Length == 0 ? pr.name == "Projectile_Rebar"
                        : io.name.Equals(item, StringComparison.OrdinalIgnoreCase) || pr.name.Equals(item, StringComparison.OrdinalIgnoreCase);
                    if (match) { prefab = io; proj = pr; hand = hi; break; }
                }
                if (proj != null) break;
            }
            if (proj == null) return "no projectile item matching '" + item + "'";
            Vector3 aimAt = AimPoint(b);
            var cam = Camera.main.transform;
            Vector3 dir = aimAt - cam.position;
            p.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y, 0f));
            float pitch = Mathf.Asin(Mathf.Clamp(dir.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
            Game.Players.GameAccess.SetCamY(p, -pitch);
            Plugin.Instance.StartCoroutine(ThrowNextFrame(p, prefab, proj, hand, b, aimAt));
            return $"aiming {prefab.name} ({proj.name}) at '{b.name}' ({dir.magnitude:0.0} m, pitch {pitch:0}, hit ways {HitWays(b)}) {Info(b)}";
        }

        private static IEnumerator ThrowNextFrame(ENT_Player p, Item_Object prefab, Projectile proj, HandItem hand, CL_Button b, Vector3 aimAt)
        {
            yield return null;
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
                    hitItem = hand is HandItem_Shoot hs && hs.useSelfItemAsProjectileHitEffect ? item : null,
                });
                result = $"threw {prefab.name} -> {(pr != null ? pr.name : "null")} at '{b.name}' {aimAt} speed {speed:0.0}";
            }
            catch (Exception e) { result = "throw failed: " + e.Message; }
            CtLog.Info("[Dev] throwbutton: " + result);
            float until = Time.time + 3f;
            while (Time.time < until) yield return null;
            CtLog.Info("[Dev] throwbutton after 3 s: " + Info(b) + " | " + ImpactPresses.Describe());
        }

        private static readonly MethodInfo ApplyHit = AccessTools.Method(typeof(HandItem_Melee), "ApplyHit");

        private static HandItem_Melee HeldMelee()
        {
            foreach (var m in UnityEngine.Object.FindObjectsByType<HandItem_Melee>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (m != null) return m;
            return null;
        }

        /// <summary>Puts a hammer (the first item whose hand item is a HandItem_Melee) into hand 0, like MotherDev's drops.</summary>
        private static string EquipHammer(ENT_Player p)
        {
            Item_Object asset = null;
            try { asset = CL_AssetManager.GetItemObjectPrefab("Item_Hammer"); } catch { }
            if (asset == null)
                foreach (var io in ItemsDev.ItemPrefabs())
                    if (io.itemData != null && io.itemData.handItemAsset is HandItem_Melee) { asset = io; break; }
            if (asset == null) return "no melee item prefab";
            var obj = UnityEngine.Object.Instantiate(asset, p.transform.position + Vector3.up, Quaternion.identity, WorldLoader.GetCurrentLevelParentRoot());
            var item = obj.itemData;
            Inventory.instance.AddItemToHand(item, p.hands[0]);
            if (item.GetDropObject() != obj) UnityEngine.Object.Destroy(obj.gameObject);
            return "equipped " + asset.name;
        }

        private static IEnumerator HammerLater(ENT_Player p, string frag)
        {
            yield return new WaitForSecondsRealtime(1.5f);
            CtLog.Info("[Dev] hammerbutton (after equipping): " + Hammer(p, frag, false));
        }

        private static string Hammer(ENT_Player p, string frag, bool mayEquip = true)
        {
            var b = Nearest(p, frag);
            if (b == null) return "no active button matching '" + frag + "'";
            HandItem_Melee melee = HeldMelee();
            if (melee == null && mayEquip)
            {
                string eq = EquipHammer(p);
                Plugin.Instance.StartCoroutine(HammerLater(p, frag));
                return eq + "; hitting in 1.5 s";
            }
            if (melee == null || ApplyHit == null) return "no melee item in hand (HandItem_Melee) / no ApplyHit";
            var cam = Camera.main.transform;
            Vector3 aim = AimPoint(b);
            var col = b.GetComponent<Collider>();
            var hit = default(RaycastHit);
            bool got = false;
            if (col != null && col.Raycast(new Ray(cam.position, (aim - cam.position).normalized), out var h, 500f)) { hit = h; got = true; }
            if (!got) return $"no ray hit on '{b.name}' collider";
            var tagger = b.GetComponent<ObjectTagger>();
            if (tagger == null) return $"'{b.name}' has no ObjectTagger";
            var args = new object[] { 1f, tagger, hit, false };
            try { ApplyHit.Invoke(melee, args); }
            catch (Exception e) { return "ApplyHit threw: " + (e.InnerException ?? e).Message; }
            return $"hammered '{b.name}' with {melee.name} ({Vector3.Distance(cam.position, aim):0.0} m): {Info(b)} | {ImpactPresses.Describe()}";
        }
    }
}
