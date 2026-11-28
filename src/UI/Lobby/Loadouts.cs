using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Networking;

namespace ClimbTogether.UI.Lobby
{
    /// <summary>
    /// Trinket/binding loadouts. Vanilla keeps them in the save, per gamemode variant
    /// (<c>StatManager.saveData.GetGamemodeTrinkets(mode.GetGamemodeName())</c>, e.g. "Campaign-HM"), as asset names;
    /// <c>M_Gamemode.StartFreshGamemode</c> reads that list at run start and activates every trinket on the local player.
    /// </summary>
    internal static class Loadouts
    {
        /// <summary>The local save's loadout for the mode's current variant (a copy).</summary>
        internal static List<string> Saved(M_Gamemode mode)
        {
            var save = StatManager.saveData;
            if (save == null || mode == null) return new List<string>();
            var list = save.GetGamemodeTrinkets(mode.GetGamemodeName());
            return list != null ? new List<string>(list) : new List<string>();
        }

        internal static bool IsHostOnly(string name) => LoadoutRules.IsHostOnly(GmScreen.FindTrinket(name));

        /// <summary>Host-only bindings in a loadout (unlocked, known assets), in order, without duplicates.</summary>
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

        /// <summary>
        /// Host check of a client's READY loadout: known assets offered by the mode, unlocked as far as the host can
        /// tell is not checked (progression is per player), no host-only binding, no trinket in Iron Knuckle, settings
        /// blacklist respected, within the vanilla budget (host-only bindings count for the client too).
        /// </summary>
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
                if (!GmScreen.Offered(mode, t)) { why = $"{t.name} is not offered by {mode.name}"; return false; }
                if (LoadoutRules.IsHostOnly(t)) { why = $"{t.name} is host-only"; return false; }
                if (!t.isBinding && ironKnuckle) { why = "no trinkets in Iron Knuckle"; return false; }
                if (t.settingBlacklist != null && t.settingBlacklist.Any(s => mode.HasActiveSetting(s))) { why = $"{t.name} is not available with the current settings"; return false; }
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
    }
}
