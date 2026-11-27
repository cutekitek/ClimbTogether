using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Dev actions for the bazaar (scripted tests, see DevModule):
    /// <c>bazaarput</c> takes the cheapest sale item near the local player, drops it on the counter and drops a payment
    /// of the same value next to it, like a player would; <c>bazaarpress</c> presses the counter's buy button.
    /// </summary>
    internal static class BazaarDev
    {
        internal static string Run(string what, ENT_Player player)
        {
            if (player == null) return "no player";
            var barterer = Nearest<ENV_Barterer>(player.transform.position, 60f);
            if (barterer == null || barterer.inputZone == null) return "no bazaar counter near the player";
            var zone = barterer.inputZone.transform.TransformPoint(barterer.inputZone.center);
            if (what == "bazaarput")
            {
                // walk up to the counter like a player (host range checks: buttons 10 m, pickups 12 m)
                var away = player.transform.position - zone; away.y = 0f;
                if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
                player.Teleport(zone + away.normalized * 1.5f + Vector3.up * 0.2f);
            }
            if (what == "counter")
            {
                var sb = new StringBuilder($"counter mask {barterer.mask.value} inZone {barterer.itemsInZone.Count} value {AccessTools_Value(barterer)}; near: ");
                foreach (var io in Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    if (io != null && (io.transform.position - zone).sqrMagnitude < 2.5f * 2.5f)
                        sb.Append($"{io.itemData?.prefabName}[layer {LayerMask.LayerToName(io.gameObject.layer)} inMask {((barterer.mask.value >> io.gameObject.layer) & 1) == 1} drop '{io.itemData?.customDropLayer}'] ");
                foreach (var b in barterer.transform.root.GetComponentsInChildren<CL_Button>(true))
                    if (b.name.StartsWith("DEN_Soach")) sb.Append($"| trader button active={b.active} canInteract={b.CanInteract()}");
                return sb.ToString();
            }
            if (what == "bazaarpress")
            {
                // which components call ENV_Barterer.TryPurchase (persistent UnityEvent listeners)?
                var wired = new StringBuilder();
                CL_Button wiredButton = null;
                foreach (var mb in barterer.transform.root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null) continue;
                    foreach (var f in mb.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                    {
                        if (!typeof(UnityEngine.Events.UnityEventBase).IsAssignableFrom(f.FieldType)) continue;
                        if (!(f.GetValue(mb) is UnityEngine.Events.UnityEventBase ev)) continue;
                        for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                            if (ev.GetPersistentMethodName(i) == "TryPurchase")
                            {
                                wired.Append($"{mb.GetType().Name}.{f.Name} on {mb.name}; ");
                                if (mb is CL_Button cb && wiredButton == null) wiredButton = cb;
                            }
                    }
                }
                if (wiredButton != null)
                {
                    StaticIds.TryGet(wiredButton.transform, out var wid);
                    wiredButton.Interact(Clickable.InteractionInfo.CreateNewInfo(player, player.hands[0], "dev"));   // the player path (replicated)
                    return $"pressed {wiredButton.name} {wid} (TryPurchase callers: {wired})";
                }
                CL_Button best = null; float bd = float.MaxValue; var sb = new StringBuilder("TryPurchase callers: " + wired + " | buttons: ");
                foreach (var b in barterer.transform.root.GetComponentsInChildren<CL_Button>(false))
                {
                    sb.Append(b.name).Append(' ');
                    if (!b.name.StartsWith("Prop_Button")) continue;          // the counter's buy button
                    float d = (b.transform.position - zone).sqrMagnitude;
                    if (d < bd) { bd = d; best = b; }
                }
                if (best == null) return "no button (" + sb + ")";
                StaticIds.TryGet(best.transform, out var id);
                best.Interact(Clickable.InteractionInfo.CreateNewInfo(player, player.hands[0], "dev"));
                return $"pressed {best.name} {id} ({Mathf.Sqrt(bd):F1} m from the counter; buttons: {sb})";
            }
            // bazaarput
            Item_Object sale = null;
            foreach (var io in Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (io == null || io.itemData == null || !io.itemData.HasTag("unpurchased") || io.itemData.inventory != null) continue;
                if ((io.transform.position - zone).sqrMagnitude > 40f * 40f) continue;
                if (sale == null || io.itemData.worth < sale.itemData.worth) sale = io;
            }
            if (sale == null) return "no item for sale near the counter";
            var item = sale.itemData;
            var ni = sale.GetComponent<NetItem>();
            string saleDesc = $"{item.prefabName} worth {item.worth} id {(ni != null ? ni.Id.ToString() : "-")}";
            Inventory.instance.AddItemToHand(item, player.hands[0]);
            if (item.inventory == null) return "pickup of " + saleDesc + " refused";
            sale.gameObject.SetActive(false);
            // carry it for a moment (the host grants the pickup), then put it on the counter with the payment
            CL_GameManager.gMan.StartCoroutine(PutLater(player, item, barterer, zone, saleDesc));
            return $"took {saleDesc}; putting it on the counter at {zone} in 1.5 s";
        }

        private static System.Collections.IEnumerator PutLater(ENT_Player player, Item item, ENV_Barterer barterer, Vector3 zone, string saleDesc)
        {
            yield return new WaitForSecondsRealtime(1.5f);
            int hand = Inventory.instance.itemHands[0].currentItem == item ? 0 : 1;
            player.hands[hand].DropItem(zone + Vector3.up * 0.15f);           // like the player's drop key
            if (item.inventory != null) { CtLog.Warn($"[Dev] bazaarput: could not drop {saleDesc} on the counter"); yield break; }
            var rb = item.GetDropObject()?.GetComponent<Rigidbody>();
            if (rb != null) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; rb.isKinematic = true; }   // stays on the counter
            item.GetDropObject().transform.position = zone;
            // payment: a plain copy of the same item (worth == price), dropped on the counter
            var asset = CL_AssetManager.GetItemObjectPrefab(item.prefabName);
            string pay = "none";
            if (asset != null)
            {
                var p = Object.Instantiate(asset, zone + Vector3.up * 0.35f + barterer.inputZone.transform.right * 0.2f, Quaternion.identity, barterer.transform.root);
                p.itemData.worth = Mathf.Max(p.itemData.worth, item.worth);
                p.itemData.itemTags?.Remove("unpurchased");
                pay = $"{p.itemData.prefabName} worth {p.itemData.worth}";
            }
            CtLog.Info($"[Dev] bazaarput: {saleDesc} on the counter, payment {pay}");
        }

        private static readonly HarmonyLib.AccessTools.FieldRef<ENV_Barterer, int> BarterValue = HarmonyLib.AccessTools.FieldRefAccess<ENV_Barterer, int>("currentValue");
        private static int AccessTools_Value(ENV_Barterer b) => BarterValue(b);

        private static T Nearest<T>(Vector3 p, float max) where T : Component
        {
            T best = null; float bd = max * max;
            foreach (var c in Object.FindObjectsByType<T>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                float d = (c.transform.position - p).sqrMagnitude;
                if (d < bd) { bd = d; best = c; }
            }
            return best;
        }
    }
}
