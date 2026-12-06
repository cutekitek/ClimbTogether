using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace ClimbTogether
{
    internal static class ConfigMigration
    {
        private static readonly (string Section, string Key, string NewSection, string NewKey)[] Moves =
        {
            ("General", "MenuKey", ConfigKeys.Keys, "MenuKey"),
            ("UI", "ChatKey", ConfigKeys.Keys, "ChatKey"),
            ("UI", "OverlayKey", ConfigKeys.Keys, "OverlayKey"),
            ("UI", "PingKey", ConfigKeys.Keys, "PingKey"),
            ("Voice", "PushToTalkKey", ConfigKeys.Keys, "PushToTalkKey"),
            ("Spectator", "NextPlayerKey", ConfigKeys.Keys, "SpectateNextKey"),
            ("Spectator", "NextPlayerKeyAlt", ConfigKeys.Keys, "SpectateNextKeyAlt"),
            ("Spectator", "NextPlayerKeyAlt2", ConfigKeys.Keys, "SpectateNextKeyAlt2"),
            ("Spectator", "PreviousPlayerKey", ConfigKeys.Keys, "SpectatePreviousKey"),
            ("Spectator", "PreviousPlayerKeyAlt", ConfigKeys.Keys, "SpectatePreviousKeyAlt"),
            ("Spectator", "PreviousPlayerKeyAlt2", ConfigKeys.Keys, "SpectatePreviousKeyAlt2"),
            ("Spectator", "SkipKillcamKey", ConfigKeys.Keys, "SkipKillcamKey"),
            ("Rules", "RespawnMethod", ConfigKeys.Respawn, "RespawnMethod"),
            ("Rules", "ComputerRespawn", ConfigKeys.Respawn, "ComputerRespawn"),
            ("Rules", "ComputerRespawnCost", ConfigKeys.Respawn, "ComputerRespawnCost"),
            ("Events", "AllowClientCheats", ConfigKeys.Rules, "AllowClientCheats"),
            ("Rejoin", "RestorePlayers", ConfigKeys.Rules, "RestorePlayers"),
            ("Rejoin", "NewcomersJoinTeam", ConfigKeys.Rules, "NewcomersJoinTeam"),
            ("Replication", "BudgetBytesPerSec", ConfigKeys.Network, "ReplicationBudgetBytesPerSec"),
            ("Replication", "TickRate", ConfigKeys.Network, "ReplicationTickRate"),
            ("Items", "PerPlayerItems_Enabled", ConfigKeys.Items, "PerPlayerItemsEnabled"),
            ("Items", "PerPlayerItems_Reserve", ConfigKeys.Items, "PerPlayerItemsReserve"),
        };

        private static readonly PropertyInfo P_orphans = AccessTools.Property(typeof(ConfigFile), "OrphanedEntries");

        private static Dictionary<ConfigDefinition, string> Orphans(ConfigFile cfg) =>
            P_orphans?.GetValue(cfg) as Dictionary<ConfigDefinition, string>;

        internal static bool IsStored(ConfigFile cfg, ConfigDefinition definition)
        {
            var orphans = Orphans(cfg);
            return orphans != null && orphans.ContainsKey(definition);
        }

        internal static void CarryOver(ConfigFile cfg, ConfigEntryBase entry, bool newKeyStored)
        {
            var now = entry.Definition;
            foreach (var m in Moves)
            {
                if (m.NewSection != now.Section || m.NewKey != now.Key) continue;
                var orphans = Orphans(cfg);
                var old = new ConfigDefinition(m.Section, m.Key);
                if (orphans == null || !orphans.TryGetValue(old, out string value)) continue;
                orphans.Remove(old);
                if (newKeyStored)
                    CtLog.Info($"[Config] [{m.Section}] {m.Key} dropped: [{now.Section}] {now.Key} is already set");
                else
                {
                    entry.SetSerializedValue(value);
                    CtLog.Info($"[Config] [{m.Section}] {m.Key} = {value} migrated to [{now.Section}] {now.Key}");
                }
                cfg.Save();
            }
        }
    }
}
