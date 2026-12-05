using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions for the per-player trinket pouch (reached through <see cref="ReachDev.Run"/>).
    /// <list type="bullet">
    /// <item><c>pouches</c>: this player's extra bag pouches, the run flag <c>haspickedup_i4pouch</c> (the vanilla
    /// UT_SpawnChance gate of the placed pouch) and the world pouches nearby with their ids.</item>
    /// <item><c>itemdata [prefab]</c>: an item asset's pickup flag, tags and hand item.</item>
    /// <item><c>takepouch</c>: pick up the nearest world pouch into a hand, like the interact key (the pouch is used at once).</item>
    /// </list>
    /// </summary>
    internal static class PouchDev
    {
        public const string Prefab = "Item_Trinket_Pouch";
        public const string Flag = "haspickedup_i4pouch";

        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "pouches": return Describe(p);
                case "takepouch": return Take(p);
                case "itemdata": return ItemData(parts.Length > 1 ? parts[1] : Prefab);
            }
            return null;
        }

        private static string Describe(ENT_Player p)
        {
            var inv = Inventory.instance;
            string pouches = "?";
            try { pouches = inv != null ? $"{inv.pouchCount} (extra {inv.extraPouches?.Count})" : "no inventory"; } catch (Exception e) { pouches = e.Message; }
            bool flag = false;
            try { flag = CL_GameManager.HasActiveFlag(Flag); } catch { }
            var sb = new System.Text.StringBuilder();
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (io == null || io.itemData == null || io.itemData.prefabName != Prefab || io.itemData.inventory != null) continue;
                var no = io.GetComponent<NetObject>();
                float d = p != null ? Vector3.Distance(io.transform.position, p.transform.position) : -1f;
                sb.Append($" {(no != null && no.IsRegistered ? no.Id.ToString() : "unreg")}@{d:0.0}m{(io.gameObject.activeInHierarchy ? "" : "(inactive)")}");
            }
            return $"pouches={pouches} flag {Flag}={flag} world:{(sb.Length == 0 ? " none" : sb.ToString())}";
        }

        /// <summary>The asset item's pickup flag and tags (which items set the pouch's spawn gate flag?).</summary>
        private static string ItemData(string prefab)
        {
            var io = CL_AssetManager.GetItemObjectPrefab(prefab);
            if (io == null || io.itemData == null) return "itemdata: no item prefab " + prefab;
            var d = io.itemData;
            var gates = new System.Text.StringBuilder();
            foreach (var sc in io.GetComponentsInChildren<UT_SpawnChance>(true)) gates.Append(" UT_SpawnChance");
            return $"itemdata {prefab}: name={d.itemName} useFlags={d.useFlags} flagOnPickup='{d.flagOnPickup}' tags=[{(d.itemTags != null ? string.Join(",", d.itemTags) : "")}] hand={(d.handItemAsset != null ? d.handItemAsset.name : "-")}{gates}";
        }

        private static string Take(ENT_Player p)
        {
            if (p == null || Inventory.instance == null) return "no player";
            Item_Object best = null; float bd = 30f * 30f;
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (io == null || io.itemData == null || io.itemData.prefabName != Prefab || io.itemData.inventory != null || !io.CanPickup()) continue;
                float d = (io.transform.position - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = io; }
            }
            if (best == null) return "takepouch: no pickable pouch within 30 m (" + Describe(p) + ")";
            var id = best.GetComponent<NetObject>()?.Id.ToString() ?? "-";
            var hand = p.hands[0].GetHandItem() == null ? p.hands[0] : p.hands[1];
            Inventory.instance.AddItemToHand(best.itemData, hand);
            if (best.itemData.inventory != null) best.gameObject.SetActive(false);   // like ENT_Player.Interact
            return $"takepouch: {id} -> {(best.itemData.inventory != null ? "taken" : "refused")}";
        }
    }
}
