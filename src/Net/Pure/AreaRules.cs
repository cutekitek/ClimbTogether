namespace ClimbTogether.Networking
{
    public static class AreaRules
    {
        public const ushort World = 0;
        public const ushort ChamberMin = 0xFF80;
        public const ushort PrivateChamberMin = 0xFF80;
        public const ushort BazaarChamberMin = 0xFFC0;

        public static bool IsChamberLevel(ushort level) => level >= ChamberMin;
        public static bool IsPrivateChamberLevel(ushort level) => level >= PrivateChamberMin && level < BazaarChamberMin;

        public static ushort AreaOf(ushort level) => IsChamberLevel(level) ? level : World;

        public static ushort PrivateChamberLevel(uint loaderId)
        {
            uint h = loaderId * 2654435761u;
            return (ushort)(PrivateChamberMin | (int)(h >> 26));
        }

        public static bool SameArea(ushort localLevel, ushort remoteLevel) => AreaOf(localLevel) == AreaOf(remoteLevel);

        public static string AreaName(ushort level)
        {
            if (!IsChamberLevel(level)) return "the world";
            return IsPrivateChamberLevel(level) ? "a Rho chamber" : "the bazaar";
        }

        public static string Notice(string name, ushort fromLevel, ushort toLevel)
        {
            ushort a = AreaOf(fromLevel), b = AreaOf(toLevel);
            if (a == b) return null;
            if (b != World) return $"{name} went into {AreaName(b)} (another area)";
            return $"{name} came back from {AreaName(a)}";
        }
    }
}
