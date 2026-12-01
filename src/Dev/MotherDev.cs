using System;
using System.Collections;
using System.Globalization;
using System.Text;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions for the Nest mother (DEN_Mother in Campaign_Interlude_Abyss_To_Nest_01_Prison). See <see cref="CreatureDev"/>.
    /// <list type="bullet">
    /// <item><c>mother</c>: state (focus, trade, anger, hits, trades) + field counter, doors and sequence objects.</item>
    /// <item><c>tpmother [dist]</c>: stand dist m (default 2) from her trade spot, facing her.</item>
    /// <item><c>hitmother [n]</c>: the local player hits her n times (default 1), like a hammer.</item>
    /// <item><c>grubkill</c>: the local player kills the nearest slug grub (like a hammer).</item>
    /// <item><c>givemother [prefabFrag]</c>: put an item (default a slug grub, spawned in hand) into her hand.</item>
    /// <item><c>motherready</c>: end of the greeting sequence on this machine (EndFocus, SetCanAnger, SetCanTrade).</item>
    /// <item><c>fieldbuttons [n] [dist] [skip]</c>: press n (default 3) psychic field buttons (Prop_Button_03*) as the local
    /// player, from dist m (default 1.2), after skipping the first skip buttons.</item>
    /// </list>
    /// </summary>
    internal static class MotherDev
    {
        private static readonly AccessTools.FieldRef<DEN_Mother, int> Hits = AccessTools.FieldRefAccess<DEN_Mother, int>("hits");
        private static readonly AccessTools.FieldRef<DEN_Mother, bool> Trading = AccessTools.FieldRefAccess<DEN_Mother, bool>("trading");

        private static float F(string[] parts, int i, float def) =>
            parts.Length > i && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        public static string State(ENT_Player p)
        {
            var m = DEN_Mother.instance;
            if (m == null) return "no mother";
            var sb = new StringBuilder();
            sb.Append($"mother {Vector3.Distance(m.transform.position, p.transform.position):0.0} m focused={m.focused} canTrade={m.canTrade} canAnger={m.canAnger} angry={m.angry} trading={Trading(m)} hits={Hits(m)}");
            if (m.trades != null) foreach (var t in m.trades) sb.Append($" trade[{t.name} {t.tradeCount}/{t.tradeTarget} locked={t.locked}]");
            sb.Append($" | {Game.Entities.MotherSync.Describe()}");
            var root = m.transform.root;
            foreach (var c in root.GetComponentsInChildren<UT_Counter>(true))
                if (c.name.Contains("Field")) sb.Append($" | {c.name} count={c.count}");
            foreach (var d in root.GetComponentsInChildren<UT_Door>(true))
                if (d.name.StartsWith("L_")) sb.Append($" | {d.name} open={d.IsOpen()}");
            foreach (var tg in root.GetComponentsInChildren<UT_Toggle>(true))
                if (tg.name.StartsWith("ENV_HabBlueDoor")) sb.Append($" | {tg.name} toggle={tg.active}");
            foreach (var z in root.GetComponentsInChildren<UT_TriggerZone>(true))
                if (z.name == "Infested Labs Generator") sb.Append($" | InfestedGen hasRun={Doors_ZoneHasRun(z)}");
            foreach (var n in new[] { "Psychic Supressor", "Sequence_Greetings", "Hot Zone Generator", "UT_PsychicLookat", "Creature Kill Zone", "Tendrils" })
            {
                var t = Find(root, n);
                if (t != null) sb.Append($" | {n}={t.gameObject.activeSelf}");
            }
            sb.Append($" | local alive={!p.IsDead()} flags sacrificed={CL_GameManager.HasActiveFlag("session_sacrificed_grub")}");
            return sb.ToString();
        }

        private static bool Doors_ZoneHasRun(UT_TriggerZone z) => Game.Interact.Doors.ZoneHasRun(z);

        private static Transform Find(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
            return null;
        }

        public static string Run(string[] parts, ENT_Player p)
        {
            var m = DEN_Mother.instance;
            switch (parts[0])
            {
                case "tpmother":
                {
                    if (m == null) return "no mother";
                    var spot = m.tradeSpot != null ? m.tradeSpot.position : m.transform.position;
                    var away = p.transform.position - spot; away.y = 0f;
                    if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
                    var pos = spot + away.normalized * F(parts, 1, 2f);
                    if (Physics.Raycast(pos + Vector3.up * 1.5f, Vector3.down, out var hit, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) pos = hit.point + Vector3.up * 1.1f;
                    p.Teleport(pos);
                    return $"at {pos.ToString("F2")}, {Vector3.Distance(pos, spot):0.0} m from her trade spot";
                }
                case "motherready":
                    // what the greeting sequence ends with (UT_GreetingsDialogueSequence_*: SetCanAnger / SetCanTrade), on this machine
                    if (m == null) return "no mother";
                    m.EndFocus(); m.SetCanAnger(true); m.SetCanTrade(true);
                    return State(p);
                case "hitmother":
                {
                    if (m == null) return "no mother";
                    int n = (int)F(parts, 1, 1f);
                    for (int i = 0; i < n; i++)
                    {
                        var info = Damageable.DamageInfo.CreateDamageInfo(1f, "hammer");
                        info.sourceEntity = p;
                        info.position = m.transform.position;
                        m.Damage(info);
                    }
                    return $"hit her {n}x: hits={Hits(m)} angry={m.angry}";
                }
                case "grubkill":
                {
                    // grubkill [kill] [oN] [nK]: oN = only grubs whose world item was announced by peer N; nK = the K-th of
                    // those by id (default: the nearest grub)
                    DEN_SlugGrub best = null; float bd = 60f * 60f;
                    int origin = -1, nth = -1;
                    foreach (var a in parts)
                    {
                        if (a.Length > 1 && a[0] == 'o' && int.TryParse(a.Substring(1), out var o)) origin = o;
                        if (a.Length > 1 && a[0] == 'n' && int.TryParse(a.Substring(1), out var k)) nth = k;
                    }
                    var cands = new System.Collections.Generic.List<(uint id, DEN_SlugGrub g, float d)>();
                    foreach (var g in UnityEngine.Object.FindObjectsByType<DEN_SlugGrub>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (g == null || g.dead) continue;
                        float d = (g.transform.position - p.transform.position).sqrMagnitude;
                        if (d > bd) continue;
                        var en = Game.Entities.EntityNet.Of(g);
                        var wid = en != null && en.IsWired ? en.WireId : NetId.None;
                        if (origin >= 0 && (!wid.IsDynamic || wid.DynamicOwner != origin)) continue;
                        cands.Add((wid.Value, g, d));
                    }
                    if (nth >= 0) { cands.Sort((x, y) => x.id.CompareTo(y.id)); if (nth < cands.Count) { best = cands[nth].g; bd = cands[nth].d; } }
                    else foreach (var c in cands) if (best == null || c.d < bd) { best = c.g; bd = c.d; }
                    if (best == null) return "no slug grub within 60 m";
                    var info = Damageable.DamageInfo.CreateDamageInfo(10f, "player", new System.Collections.Generic.List<string> { "player" });
                    info.sourceEntity = p;
                    info.position = best.transform.position;
                    string role = Role(best);
                    float hp = best.health;
                    bool res = parts.Length > 1 && parts[1] == "kill" ? KillGrub(best, info) : best.Damage(info);
                    return $"hit grub {best.name} [{role}] ({Mathf.Sqrt(bd):0.0} m, {(m != null ? Vector3.Distance(best.transform.position, m.transform.position).ToString("0.0") + " m from her" : "no mother")}): {res} health {hp} -> {best.health} dead={best.dead}";
                }
                case "grubs":
                {
                    var sb = new StringBuilder();
                    int n = 0;
                    foreach (var g in UnityEngine.Object.FindObjectsByType<DEN_SlugGrub>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    {
                        if (g == null || !g.gameObject.scene.IsValid()) continue;
                        float d = Vector3.Distance(g.transform.position, p.transform.position);
                        if (d > F(parts, 1, 80f)) continue;
                        n++;
                        sb.Append($"\n  {g.name} {d:0.0} m go={g.gameObject.activeInHierarchy} dead={g.dead} health={g.health} [{Role(g)}]");
                    }
                    return $"{n} grubs | hits sent {Game.Entities.EntityKills.RequestsSent} applied {Game.Entities.EntityKills.RequestsApplied} rejected {Game.Entities.EntityKills.RequestsRejected} kills sent {Game.Entities.EntityKills.KillsSent} applied {Game.Entities.EntityKills.KillsApplied} | bindings {Game.Entities.EntityNet.ItemBindings} regDropped {Game.Entities.EntityNet.ItemRegistrationsDropped}{sb}";
                }
                case "dropdenizen":
                {
                    // dropdenizen [prefabFrag] [dist]: a denizen item (default a slug grub) spawned in hand and dropped dist m ahead (vanilla drop)
                    Plugin.Instance.StartCoroutine(Drop(p, parts.Length > 1 ? parts[1] : "SlugGrub", F(parts, 2, 1.5f)));
                    return "dropping";
                }
                case "dropheld":
                {
                    // drop what the local player holds (hand 0, else 1) 1.5 m ahead, through the vanilla hand drop
                    int h = p.hands[0].GetHandItem() != null ? 0 : p.hands[1].GetHandItem() != null ? 1 : -1;
                    if (h < 0) return "hands empty";
                    var fwd = p.transform.forward; fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
                    string what = p.hands[h].GetHandItem().name;
                    p.hands[h].DropItem(p.transform.position + fwd * F(parts, 1, 1.5f));
                    return $"dropped {what} from hand {h}";
                }
                case "givemother":
                {
                    if (m == null) return "no mother";
                    Plugin.Instance.StartCoroutine(Give(p, m, parts.Length > 1 ? parts[1] : "SlugGrub"));
                    return "giving";
                }
                case "fieldbuttons":
                {
                    if (m == null) return "no mother";
                    Plugin.Instance.StartCoroutine(Press(p, m, (int)F(parts, 1, 3f), F(parts, 2, 1.2f), (int)F(parts, 3, 0f)));
                    return "pressing";
                }
            }
            return null;
        }

        internal static string Role(GameEntity g)
        {
            var en = Game.Entities.EntityNet.Of(g);
            var ni = g.GetComponent<Game.Interact.NetItem>();
            string s = en != null ? $"entity {(en.IsRegistered ? en.Id.ToString() : "unreg")} wire {(en.IsWired ? en.WireId.ToString() : "none")} {(en.HasAuthority ? "auth" : "puppet")}#{en.Authority}" : "no entity";
            if (ni != null) s += $" item {(ni.IsRegistered ? ni.Id.ToString() : "unreg")} auth#{ni.Authority}";
            return s;
        }

        private static IEnumerator Drop(ENT_Player p, string frag, float dist)
        {
            Item_Object asset = null;
            try { asset = CL_AssetManager.GetItemObjectPrefab("Denizen_" + frag) ?? CL_AssetManager.GetItemObjectPrefab(frag); } catch { }
            if (asset == null) { CtLog.Warn("[Dev] dropdenizen: no item prefab " + frag); yield break; }
            var io = UnityEngine.Object.Instantiate(asset, p.transform.position + Vector3.up, Quaternion.identity, WorldLoader.GetCurrentLevelParentRoot());
            var item = io.itemData;
            Inventory.instance.AddItemToHand(item, p.hands[0]);   // same frame: never announced as a world item
            if (item.GetDropObject() != io) UnityEngine.Object.Destroy(io.gameObject);
            yield return new WaitForSecondsRealtime(1f);
            int hand = Inventory.instance.itemHands[0].currentItem == item ? 0 : 1;
            var fwd = p.transform.forward; fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
            p.hands[hand].DropItem(p.transform.position + fwd * dist);
            yield return new WaitForSecondsRealtime(0.5f);
            var drop = item.GetDropObject();
            CtLog.Info($"[Dev] dropdenizen: dropped {asset.name} at {(drop != null ? drop.transform.position.ToString("F2") : "-")} [{(drop != null && drop.GetComponent<GameEntity>() != null ? Role(drop.GetComponent<GameEntity>()) : "-")}]");
        }

        private static bool KillGrub(DEN_SlugGrub g, Damageable.DamageInfo info) { g.Kill("player", info); return true; }

        /// <summary>Walk up to each field button (the host checks the presser's range on its proxy), then press it.</summary>
        private static IEnumerator Press(ENT_Player p, DEN_Mother m, int n, float dist, int skip)
        {
            int done = 0;
            foreach (var b in m.transform.root.GetComponentsInChildren<CL_Button>(true))
            {
                if (done >= n || b == null || !b.name.StartsWith("Prop_Button_03")) continue;
                if (skip-- > 0) continue;
                p.Teleport(b.transform.position + b.transform.forward * dist);
                yield return new WaitForSecondsRealtime(1.5f);
                b.Interact(Clickable.InteractionInfo.CreateNewInfo(p, p.hands[0], "dev"));
                StaticIds.TryGet(b.transform, out var id);
                CtLog.Info($"[Dev] fieldbuttons: pressed {b.name} {id}");
                done++;
                yield return new WaitForSecondsRealtime(0.5f);
            }
        }

        private static IEnumerator Give(ENT_Player p, DEN_Mother m, string frag)
        {
            Item_Object asset = null;
            try { asset = CL_AssetManager.GetItemObjectPrefab("Denizen_" + frag) ?? CL_AssetManager.GetItemObjectPrefab(frag); } catch { }
            if (asset == null) { CtLog.Warn("[Dev] givemother: no item prefab " + frag); yield break; }
            var spot = m.tradeSpot != null ? m.tradeSpot.position : m.transform.position;
            var away = p.transform.position - spot; away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
            p.Teleport(spot + away.normalized * 2f + Vector3.up * 0.5f);
            var io = UnityEngine.Object.Instantiate(asset, p.transform.position + Vector3.up, Quaternion.identity, WorldLoader.GetCurrentLevelParentRoot());
            Inventory.instance.AddItemToHand(io.itemData, p.hands[0]);
            yield return new WaitForSecondsRealtime(1.5f);
            var ii = m.itemInteractor;
            if (ii == null) { CtLog.Warn("[Dev] givemother: no interactor"); yield break; }
            if (ii.transform.parent != null) ii.transform.parent.gameObject.SetActive(true);
            ii.gameObject.SetActive(true);
            int hand = p.hands[0].GetHandItem() != null ? 0 : 1;
            ii.Interact(Clickable.InteractionInfo.CreateNewInfo(p, p.hands[hand], "dev"));
            CtLog.Info($"[Dev] givemother: gave {asset.name} (focused={m.focused} canTrade={m.canTrade}); now trading={Trading(m)} | {State(p)}");
        }
    }
}
