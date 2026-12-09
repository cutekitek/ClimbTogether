using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Networking;

namespace ClimbTogether.UI.Lobby
{
    internal static class Loadouts
    {
        internal static List<string> Saved(M_Gamemode mode)
        {
            var save = StatManager.saveData;
            if (save == null || mode == null) return new List<string>();
            var list = save.GetGamemodeTrinkets(mode.GetGamemodeName());
            return list != null ? new List<string>(list) : new List<string>();
        }

        internal static bool IsHostOnly(string name) => LoadoutRules.IsHostOnly(GmScreen.FindTrinket(name));

        internal static List<string> HostOnlyOf(IEnumerable<string> names, M_Gamemode mode)
        {
            var r = new List<string>();
            foreach (var n in names)
            {
                var t = GmScreen.FindTrinket(n);
                if (t == null || !t.isBinding || !LoadoutRules.IsHostOnly(t) || r.Contains(t.name)) continue;
                if (mode != null && !GmScreen.Offered(mode, t)) continue;
                r.Add(t.name);
            }
            return r;
        }

        internal static List<Trinket> Resolve(IEnumerable<string> names)
        {
            var r = new List<Trinket>();
            foreach (var n in names) { var t = GmScreen.FindTrinket(n); if (t != null && !r.Contains(t)) r.Add(t); }
            return r;
        }

        internal static bool Validate(M_Gamemode mode, List<string> names, List<string> hostOnly, bool ironKnuckle,
            out List<string> clean, out float mult, out string why)
        {
            clean = new List<string>(); mult = 1f; why = null;
            if (mode == null) { why = "unknown gamemode"; return false; }
            if (names == null) names = new List<string>();
            if (names.Count > 32) { why = "too many entries"; return false; }
            var picks = new List<Trinket>();
            foreach (var n in names)
            {
                var t = GmScreen.FindTrinket(n);
                if (t == null) { why = $"unknown trinket '{n}'"; return false; }
                why = Problem(mode, t, ironKnuckle, mode.HasActiveSetting);
                if (why != null) return false;
                if (picks.Contains(t)) continue;
                picks.Add(t);
                clean.Add(t.name);
            }
            var all = new List<Trinket>(picks);
            foreach (var h in Resolve(hostOnly)) if (!all.Contains(h)) all.Add(h);
            if (!LobbyRules.BudgetOk(all.Select(t => (t.isBinding, t.cost)), out int used, out int avail))
            { why = $"too expensive ({used}/{avail})"; return false; }
            mult = GmScreen.Multiplier(all);
            return true;
        }

        private static string Problem(M_Gamemode mode, Trinket t, bool ironKnuckle, System.Func<string, bool> active)
        {
            if (!GmScreen.Offered(mode, t)) return $"{t.name} is not offered by {mode.name}";
            if (LoadoutRules.IsHostOnly(t)) return $"{t.name} is host-only";
            if (!t.isBinding && ironKnuckle) return "no trinkets in Iron Knuckle";
            if (t.settingBlacklist != null && t.settingBlacklist.Any(active)) return $"{t.name} is not available with the current settings";
            return null;
        }

        internal static List<string> Sanitize(M_Gamemode mode, List<string> names, List<string> hostOnly, List<string> settings)
        {
            var kept = new List<Trinket>();
            if (mode == null || names == null) return new List<string>();
            settings = settings ?? new List<string>();
            bool iron = settings.Contains("ironknuckle");
            foreach (var n in names)
            {
                var t = GmScreen.FindTrinket(n);
                if (t == null || kept.Contains(t)) continue;
                string why = Problem(mode, t, iron, settings.Contains);
                if (why != null) { CtLog.Info($"[Lobby] run start loadout: {t.name} dropped ({why})"); continue; }
                kept.Add(t);
            }
            var host = Resolve(hostOnly ?? new List<string>());
            while (kept.Count > 0)
            {
                var all = new List<Trinket>(kept);
                foreach (var h in host) if (!all.Contains(h)) all.Add(h);
                if (LobbyRules.BudgetOk(all.Select(t => (t.isBinding, t.cost)), out int used, out int avail)) break;
                CtLog.Info($"[Lobby] run start loadout: {kept[kept.Count - 1].name} dropped (too expensive, {used}/{avail})");
                kept.RemoveAt(kept.Count - 1);
            }
            return kept.Select(t => t.name).ToList();
        }
    }
}
