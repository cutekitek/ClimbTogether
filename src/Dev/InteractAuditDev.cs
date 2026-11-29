using System;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>Dev actions for the interactables audit live checks: <c>insertuse</c>, <c>recharge</c>, <c>objpos</c>, <c>objstate</c>.</summary>
    internal static class InteractAuditDev
    {
        private static T Nearest<T>(ENT_Player player, string frag, bool includeInactive = false) where T : Component
        {
            T best = null; float bd = float.MaxValue;
            foreach (var c in UnityEngine.Object.FindObjectsByType<T>(includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (c == null || !c.gameObject.scene.IsValid()) continue;
                if (!string.IsNullOrEmpty(frag) && Path(c.transform).IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = player != null ? (c.transform.position - player.transform.position).sqrMagnitude : 0f;
                if (d < bd) { bd = d; best = c; }
            }
            return best;
        }

        /// <summary>
        /// insertuse [frag]: the local player uses the held item (hand 0, else 1) on the nearest UT_ItemInteractor /
        /// UT_InsertableItem whose path contains frag, through the same entry points as vanilla.
        /// </summary>
        public static string InsertUse(ENT_Player player, string frag)
        {
            var ii = Nearest<UT_ItemInteractor>(player, frag);
            var ins = Nearest<UT_InsertableItem>(player, frag);
            float di = ii != null ? (ii.transform.position - player.transform.position).sqrMagnitude : float.MaxValue;
            float dn = ins != null ? (ins.transform.position - player.transform.position).sqrMagnitude : float.MaxValue;
            if (ii == null && ins == null) return "no insert matching " + frag;
            if (ins != null && dn <= di)
            {
                bool was = ins.active;
                ins.Interact();   // what Item_InteractionModule_Floppy does after destroying the held item
                return $"InsertableItem '{Path(ins.transform)}' active {was}->{ins.active} hasBeenPressed={ins.hasBeenPressed}";
            }
            var hand = player.hands[0].GetHandItem() != null ? player.hands[0] : player.hands[1];
            if (hand.GetHandItem() == null) return $"ItemInteractor '{Path(ii.transform)}': nothing in hand (spawnitem + pickup first)";
            ii.Interact(Clickable.InteractionInfo.CreateNewInfo(player, hand));
            return $"ItemInteractor '{Path(ii.transform)}' used with {hand.GetHandItem()?.item?.itemName ?? "(item consumed)"}";
        }

        private static readonly System.Reflection.MethodInfo Recharge = AccessTools.Method(typeof(UT_ItemRecharger), "Recharge");
        private static readonly AccessTools.FieldRef<UT_ItemRecharger, int> Uses = AccessTools.FieldRefAccess<UT_ItemRecharger, int>("currentUses");

        /// <summary>recharge: recharge the held item at the nearest UT_ItemRecharger (as the item module does).</summary>
        public static string RechargeHeld(ENT_Player player)
        {
            var rc = Nearest<UT_ItemRecharger>(player, "");
            if (rc == null) return "no recharger";
            var hi = player.hands[0].GetHandItem() ?? player.hands[1].GetHandItem();
            if (hi == null || hi.item == null) return "nothing in hand";
            int before = Uses(rc);
            Recharge.Invoke(rc, new object[] { hi.item, "charge", "maxcharge" });
            return $"recharger '{Path(rc.transform)}' uses {before}->{Uses(rc)} (max {rc.maxUses})";
        }

        /// <summary>objpos Frag: level-local position of every active object whose path contains Frag (max 6).</summary>
        public static string ObjPos(string frag)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (var t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (t == null || t.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                ushort lvl = LevelSpace.ToLocal(t.position, out var local);
                sb.Append($" [{t.name} L{lvl} ({local.x:F2},{local.y:F2},{local.z:F2})]");
                if (++n >= 6) break;
            }
            return $"net {Net.Time:F2}{sb}";
        }

        /// <summary>objstate Frag: active flags of objects (including inactive) whose path contains Frag, plus insert/lever/door state.</summary>
        public static string ObjState(string frag)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t == null || !t.gameObject.scene.IsValid() || Path(t).IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                sb.Append($" [{t.name} active={t.gameObject.activeInHierarchy}");
                var ins = t.GetComponent<UT_InsertableItem>(); if (ins != null) sb.Append($" insertable={ins.active}");
                var door = t.GetComponent<UT_Door>(); if (door != null) sb.Append($" doorOpen={door.IsOpen()}");
                var lever = t.GetComponent<CL_HoldLever>(); if (lever != null) sb.Append($" leverLocked={lever.locked}");
                var rc = t.GetComponent<UT_ItemRecharger>(); if (rc != null) sb.Append($" rechargerUses={Uses(rc)}");
                var ii = t.GetComponent<UT_ItemInteractor>(); if (ii != null) sb.Append(" interactor");
                var dmg = t.GetComponent<UT_Damage>(); if (dmg != null) sb.Append($" health={dmg.health:0.##} dead={Game.Interact.Breakables.Dead(dmg)}");
                var tg = t.GetComponent<UT_Toggle>(); if (tg != null) sb.Append($" toggle={tg.active}{(tg.locked ? "(locked)" : "")}");
                var bt = t.GetComponent<CL_Button>(); if (bt != null) sb.Append($" button={bt.active}");
                sb.Append(']');
                if (++n >= 40) break;
            }
            return sb.ToString();
        }

        /// <summary>objenable PathFrag: activate the first inactive scene object whose path contains PathFrag (e.g. a
        /// card reader that UT_SpawnChance switched off in this seed), on this machine.</summary>
        public static string ObjEnable(string frag)
        {
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t == null || !t.gameObject.scene.IsValid() || t.gameObject.activeSelf || Path(t).IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                t.gameObject.SetActive(true);
                return $"activated '{Path(t)}' (now activeInHierarchy={t.gameObject.activeInHierarchy})";
            }
            return "no inactive object matching " + frag;
        }

        /// <summary>moverkick Frag: put this machine's looping UT_PathMover(s) matching Frag out of phase (next segment,
        /// half way) to check that the host's phase broadcast brings them back.</summary>
        public static string MoverKick(string frag)
        {
            var sb = new StringBuilder();
            foreach (var m in UnityEngine.Object.FindObjectsByType<UT_PathMover>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (m == null || m.pathPoints == null || m.pathPoints.Count < 2 || m.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                int idx = (Game.Interact.Lifts.PointIndex(m) + 1) % m.pathPoints.Count;
                Game.Interact.Lifts.Snap(m, idx, Game.Interact.Lifts.Forward(m), true, 0.5f, 0f);
                sb.Append($" [{m.name} -> segment {idx} lerp 0.5]");
            }
            return sb.Length > 0 ? sb.ToString() : "no mover matching " + frag;
        }

        private static string Path(Transform t)
        {
            var s = t.name;
            for (var x = t.parent; x != null && x.GetComponent<M_Level>() == null; x = x.parent) s = x.name + "/" + s;
            return s;
        }
    }
}
