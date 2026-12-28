using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Game.Economy;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class PersonalFlags
    {
        private static readonly Action<ENV_EquipmentLocker> ReloadLocker =
            AccessTools.MethodDelegate<Action<ENV_EquipmentLocker>>(AccessTools.Method(typeof(ENV_EquipmentLocker), "OnEnable"));

        internal static List<RecordFlag> Capture()
        {
            var kept = new List<RecordFlag>();
            if (!Net.IsClient) return kept;
            foreach (var (name, flag) in Mine())
            {
                var saved = new RecordFlag { Name = name, State = flag.state, Data = flag.data ?? "" };
                if (kept.Count < PlayerRecord.MaxFlags && saved.Fits) kept.Add(saved);
                else CtLog.Warn($"[Rejoin] flag '{name}' ({saved.Data.Length} chars) does not fit in the player record");
            }
            return kept;
        }

        internal static void AppendSignature(StringBuilder sb)
        {
            if (!Net.IsClient) return;
            foreach (var (name, flag) in Mine()) sb.Append('|').Append(name).Append(flag.state ? '+' : '-').Append((flag.data ?? "").GetHashCode());
        }

        private static IEnumerable<(string name, CL_GameManager.SessionFlag flag)> Mine()
        {
            var flags = CL_GameManager.gMan != null ? CL_GameManager.gMan.sessionFlags : null;
            if (flags == null) yield break;
            foreach (var f in flags)
            {
                if (f == null || string.IsNullOrEmpty(f.name)) continue;
                if (PerkComputers.TryPortableReceipt(f.name, out var receipt)) yield return (receipt, f);
                else if (EquipmentLockers.IsLockerFlag(f.name) && !string.IsNullOrEmpty(f.data) && !InProfile(f.name)) yield return (f.name, f);
            }
        }

        private static bool InProfile(string name)
        {
            var saved = StatManager.saveData?.flags;
            return saved != null && saved.Exists(f => f != null && f.name == name);
        }

        internal static void Restore(List<RecordFlag> flags)
        {
            if (!Net.IsClient || flags == null || flags.Count == 0) return;
            int restored = 0;
            foreach (var f in flags)
            {
                string name = PerkComputers.TryLocalReceipt(f.Name, out var receipt) ? receipt : f.Name;
                if (receipt == null && !EquipmentLockers.IsLockerFlag(name)) continue;
                using (Net.Suppress()) CL_GameManager.SetGameFlag(name, f.State, f.Data ?? "", save: false, presession: false);
                restored++;
            }
            PerkComputers.ShowReceipts();
            CtLog.Info($"[Rejoin] {restored} personal flags restored (equipment lockers, used perk terminals)");
        }

        internal static void ReloadLockers()
        {
            if (!Net.IsClient) return;
            foreach (var locker in UnityEngine.Object.FindObjectsByType<ENV_EquipmentLocker>(FindObjectsSortMode.None))
            {
                try { ReloadLocker(locker); }
                catch (Exception e) { CtLog.Warn($"[Rejoin] reloading equipment locker {locker.lockerID}: {e.Message}"); }
            }
        }
    }
}
