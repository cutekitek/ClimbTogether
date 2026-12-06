using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public static class RideMath
    {
        public struct Rider
        {
            public string Name;
            public bool Alive;
            public bool Known;
            public bool Inside;
            public Rider(string name, bool alive, bool known, bool inside) { Name = name; Alive = alive; Known = known; Inside = inside; }
        }

        public static List<string> Missing(IEnumerable<Rider> players)
        {
            var list = new List<string>();
            if (players == null) return list;
            foreach (var p in players)
                if (p.Alive && (!p.Known || !p.Inside)) list.Add(string.IsNullOrEmpty(p.Name) ? "?" : p.Name);
            return list;
        }

        public static string WaitText(string what, IList<string> missing) => WaitText(what, missing, "move", "get in");

        public static string WaitText(string what, IList<string> missing, string verb, string goal) =>
            $"The {what} won't {verb} yet: waiting for {string.Join(", ", missing)} to {goal}";

        public static bool IsPast(float along, float nearFace, float margin) => !float.IsNaN(along) && along >= nearFace - margin;

        public static float HostElapsedNow(float reported, float secondsSinceReport, bool hostFinished)
        {
            if (float.IsNaN(reported) || reported < 0f) reported = 0f;
            if (hostFinished || float.IsNaN(secondsSinceReport) || secondsSinceReport < 0f) return reported;
            return reported + Math.Min(secondsSinceReport, 5f);
        }

        public const float Deadband = 0.25f;
        public const float FastForwardLag = 2f;
        public const float FastForwardSpeed = 10f;
        public const float FinishedFastForwardSpeed = 40f;
        public const float MaxCatchUpSpeed = 2f;
        public const float MinSlowSpeed = 0.5f;

        public static float CatchUpSpeed(float hostElapsed, float localElapsed, bool hostFinished, bool localFinished)
        {
            if (localFinished) return 1f;
            float lag = hostElapsed - localElapsed;
            if (float.IsNaN(lag)) return 1f;
            if (lag > FastForwardLag) return hostFinished ? FinishedFastForwardSpeed : FastForwardSpeed;
            if (lag > Deadband) return Math.Min(MaxCatchUpSpeed, 1f + lag);
            if (hostFinished && lag > 0f) return 1f + Math.Max(lag, 0.1f);
            if (lag < -Deadband) return Math.Max(MinSlowSpeed, 1f + lag * 0.5f);
            return 1f;
        }
    }
}
