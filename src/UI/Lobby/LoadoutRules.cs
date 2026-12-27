using System.Collections.Generic;
using System.Linq;

namespace ClimbTogether.UI.Lobby
{
    internal static class LoadoutRules
    {
        internal struct Rule { public bool HostOnly; public string Reason; }

        private static readonly Dictionary<string, Rule> _cache = new Dictionary<string, Rule>();

        internal static bool IsHostOnly(Trinket t) => t != null && Classify(t).HostOnly;

        internal static Rule Classify(Trinket t)
        {
            if (t == null) return new Rule { Reason = "null" };
            if (_cache.TryGetValue(t.name, out var r)) return r;
            r = Compute(t);
            _cache[t.name] = r;
            return r;
        }

        private static Rule Compute(Trinket t)
        {
            if (t.name == Game.Economy.CoopPerks.CoopPerkIds.EntangledPouchTrinket) return new Rule { Reason = "per player: each carrier gets a pouch shared with the other carriers" };
            if (!t.isBinding) return new Rule { Reason = "trinket: own items/perks" };
            var why = new List<string>();
            if (t.perksToGrant != null)
                foreach (var p in t.perksToGrant)
                {
                    if (p == null) continue;
                    if (p.flags != null)
                        foreach (var f in p.flags)
                            if (!string.IsNullOrEmpty(f)) why.Add(FlagReason(f));
                    if (p.modules != null)
                        foreach (var m in p.modules)
                        {
                            if (m is PerkModule_WorldEntityReplacer) why.Add("replaces or removes world items for everyone (entity replacer runs on the host)");
                            else if (m is PerkModule_MassController || m is PerkModule_MassProximityEffect) why.Add("changes the shared death-mass speed");
                        }
                }
            if (why.Count > 0) return new Rule { HostOnly = true, Reason = string.Join("; ", why.Distinct()) };
            return new Rule { Reason = "only affects the player who picks it" };
        }

        private static string FlagReason(string flag)
        {
            switch (flag)
            {
                case "masshuntplayer": return "the shared death mass is pulled up to 40 m below the players (flag masshuntplayer)";
                case "blockperks": return "perk computers refuse everyone (flag blockperks)";
                case "blockshops": return "vending machines and disk vendors are blocked for everyone (flag blockshops)";
                case "pitonandbeans_only": return "session flag pitonandbeans_only";
                case Game.Economy.CoopPerks.CoopPerkIds.ChainedFlag: return "all players are tied to one rope";
                case "roachmode": return "roach trader prices drop 20% for everyone (flag roachmode)";
                case "pacifyroaches": return "roaches, hoppers and tick egg sacks ignore every player (flag pacifyroaches)";
                default: return $"session flag {flag} (read by level generation, spawns and machines)";
            }
        }
    }
}
