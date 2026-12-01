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
    /// <item><c>fieldbuttons [n]</c>: press the first n (default 3) psychic field buttons (Prop_Button_03*) as the local player.</item>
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
            foreach (var n in new[] { "Psychic Supressor", "Sequence_Greetings", "Hot Zone Generator", "UT_PsychicLookat", "Creature Kill Zone", "Tendrils" })
            {
                var t = Find(root, n);
                if (t != null) sb.Append($" | {n}={t.gameObject.activeSelf}");
            }
            sb.Append($" | local alive={!p.IsDead()} flags sacrificed={CL_GameManager.HasActiveFlag("session_sacrificed_grub")}");
            return sb.ToString();
        }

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
                    DEN_SlugGrub best = null; float bd = 60f * 60f;
                    foreach (var g in UnityEngine.Object.FindObjectsByType<DEN_SlugGrub>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (g == null || g.dead) continue;
                        float d = (g.transform.position - p.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = g; }
                    }
                    if (best == null) return "no slug grub within 60 m";
                    var info = Damageable.DamageInfo.CreateDamageInfo(10f, "player", new System.Collections.Generic.List<string> { "player" });
                    info.sourceEntity = p;
                    info.position = best.transform.position;
                    var en = Game.Entities.EntityNet.Of(best);
                    var ni = best.GetComponent<NetObject>();
                    string role = en != null ? $"entity {en.Id} {(en.HasAuthority ? "auth" : "puppet")}" : ni != null ? $"{ni.GetType().Name} {ni.Id} auth#{ni.Authority}" : "local";
                    float hp = best.health;
                    bool res = parts.Length > 1 && parts[1] == "kill" ? KillGrub(best, info) : best.Damage(info);
                    return $"hit grub {best.name} [{role}] ({Mathf.Sqrt(bd):0.0} m, {(m != null ? Vector3.Distance(best.transform.position, m.transform.position).ToString("0.0") + " m from her" : "no mother")}): {res} health {hp} -> {best.health} dead={best.dead}";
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
                    Plugin.Instance.StartCoroutine(Press(p, m, (int)F(parts, 1, 3f)));
                    return "pressing";
                }
            }
            return null;
        }

        private static bool KillGrub(DEN_SlugGrub g, Damageable.DamageInfo info) { g.Kill("player", info); return true; }

        /// <summary>Walk up to each field button (the host checks the presser's range on its proxy), then press it.</summary>
        private static IEnumerator Press(ENT_Player p, DEN_Mother m, int n)
        {
            int done = 0;
            foreach (var b in m.transform.root.GetComponentsInChildren<CL_Button>(true))
            {
                if (done >= n || b == null || !b.name.StartsWith("Prop_Button_03")) continue;
                p.Teleport(b.transform.position + b.transform.forward * 1.2f);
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
