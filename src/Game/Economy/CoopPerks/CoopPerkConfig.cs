using ClimbTogether.Game.World;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    public static class CoopPerkConfig
    {
        public static readonly RunSetting Setting = new RunSetting("ct_coop_perks", "Multiplayer perks",
            "Team perks at perk computers and the Entangled Pouch trinket.",
            ConfigKeys.Economy, "CoopPerks",
            "Multiplayer-only perks and the Entangled Pouch trinket. The host's setting decides for the run; it can also be switched in the run settings before a run starts.");

        public static bool Enabled => Setting.Enabled;
    }
}
