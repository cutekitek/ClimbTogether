namespace ClimbTogether.Networking
{
    /// <summary>
    /// Which "area" a player is in, from the level id their position is expressed in (LevelSpace). Pure rules, unit-tested.
    /// <para>Chambers are places outside the level stack: vanilla instantiates them at their loader, teleports the local
    /// player in and hides the whole world (WorldLoader.HideWorld). Each chamber a player is in has a level id of its own
    /// in the top range of the ushort space, so a position inside it is chamber-local on the wire:</para>
    /// <list type="bullet">
    /// <item>0xFF80..0xFFBF: per-player chambers (the Rho artifact chambers behind the monolith portals of the Endless
    /// break rooms). Only the machines whose own player went in have one (PrivateChambers).</item>
    /// <item>0xFFC0..0xFFFF: networked bazaar chambers (Chambers; the host keeps a live copy).</item>
    /// </list>
    /// <para>Area 0 is the shared world. A remote player is drawn only when they are in the same area as the local player.</para>
    /// </summary>
    public static class AreaRules
    {
        public const ushort World = 0;
        public const ushort ChamberMin = 0xFF80;
        public const ushort PrivateChamberMin = 0xFF80;
        public const ushort BazaarChamberMin = 0xFFC0;

        public static bool IsChamberLevel(ushort level) => level >= ChamberMin;
        public static bool IsPrivateChamberLevel(ushort level) => level >= PrivateChamberMin && level < BazaarChamberMin;

        /// <summary>The area of a level id: the chamber level itself, or <see cref="World"/>.</summary>
        public static ushort AreaOf(ushort level) => IsChamberLevel(level) ? level : World;

        /// <summary>Level id of a per-player chamber, from its loader's static id (same on every machine).</summary>
        public static ushort PrivateChamberLevel(uint loaderId)
        {
            uint h = loaderId * 2654435761u;
            return (ushort)(PrivateChamberMin | (int)(h >> 26));
        }

        /// <summary>Is a player at <paramref name="remoteLevel"/> in the same area as a local player at
        /// <paramref name="localLevel"/>? Inside a chamber only that chamber's players; in the world only world players.</summary>
        public static bool SameArea(ushort localLevel, ushort remoteLevel) => AreaOf(localLevel) == AreaOf(remoteLevel);

        /// <summary>Short name for notices and the overlay.</summary>
        public static string AreaName(ushort level)
        {
            if (!IsChamberLevel(level)) return "the world";
            return IsPrivateChamberLevel(level) ? "a Rho chamber" : "the bazaar";
        }

        /// <summary>Chat notice when a remote player's area changes (null: nothing to say).</summary>
        public static string Notice(string name, ushort fromLevel, ushort toLevel)
        {
            ushort a = AreaOf(fromLevel), b = AreaOf(toLevel);
            if (a == b) return null;
            if (b != World) return $"{name} went into {AreaName(b)} (another area)";
            return $"{name} came back from {AreaName(a)}";
        }
    }
}
