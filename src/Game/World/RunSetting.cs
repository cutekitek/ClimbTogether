using System.Collections.Generic;
using BepInEx.Configuration;
using ClimbTogether.Game.Economy;
using ClimbTogether.Game.Economy.CoopPerks;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;

namespace ClimbTogether.Game.World
{
    public sealed class RunSetting
    {
        public readonly string Id, Title, Description;
        private readonly string _section, _key, _configDescription;
        private readonly bool _default;
        private ConfigEntry<bool> _entry;

        public RunSetting(string id, string title, string description, string section, string key, string configDescription, bool defaultOn = true)
        {
            Id = id; Title = title; Description = description;
            _section = section; _key = key; _configDescription = configDescription; _default = defaultOn;
        }

        public bool HostChoice => _entry != null ? _entry.Value : _default;

        public bool Enabled
        {
            get
            {
                if (!Net.Active) return false;
                if (Net.IsHost)
                {
                    var cfg = RunLifecycle.HostRunActive ? RunLifecycle.HostConfig : null;
                    return cfg != null ? cfg.HasSetting(Id) : HostChoice;
                }
                var c = RunLifecycle.ClientConfig ?? ConfigOverride.MenuOverride;
                return c != null && c.HasSetting(Id);
            }
        }

        public void Bind()
        {
            if (_entry == null) _entry = ConfigKeys.Bind(_section, _key, _default, _configDescription);
        }

        public void Choose(bool on)
        {
            if (_entry == null) return;
            _entry.Value = on;
            CtLog.Info($"[World] run setting '{Title}' {(on ? "on" : "off")} for the next run");
        }

        internal void Stamp(List<string> settings)
        {
            settings.RemoveAll(s => s == Id);
            if (HostChoice) settings.Add(Id);
        }
    }

    public static class RunSettings
    {
        public static readonly RunSetting[] All = { CoopPerkConfig.Setting, Pvp.Setting, SharedUnlocks.Setting, RoachIncome.Setting, DeathDrops.Setting };

        public static void Stamp(List<string> settings)
        {
            if (settings == null) return;
            foreach (var s in All) s.Stamp(settings);
        }
    }
}
