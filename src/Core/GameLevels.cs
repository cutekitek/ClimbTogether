using ClimbTogether.Networking;

namespace ClimbTogether
{
    public static class GameLevels
    {
        public static M_Level ById(ushort id)
            => id != LevelSpace.NoLevel && LevelSpace.TryGetLevel(id, out var t) && t != null ? t.GetComponent<M_Level>() : null;

        public static ushort IdOf(M_Level level)
            => level != null && LevelSpace.TryGetId(level.transform, out var id) ? id : LevelSpace.NoLevel;
    }
}
