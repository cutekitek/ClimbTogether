using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Unity-free rules of the animator rides (Nest elevator drop, Habitation→Abyss tram; Game/Interact/Rides.cs),
    /// unit-tested: who a ride still waits for, and how fast a client plays its copy of the ride to stay on the host's
    /// timeline.
    /// </summary>
    public static class RideMath
    {
        /// <summary>A player as the departure gate sees them.</summary>
        public struct Rider
        {
            public string Name;
            public bool Alive;
            /// <summary>The host knows where the player is (local player, or a remote puppet that exists).</summary>
            public bool Known;
            public bool Inside;
            public Rider(string name, bool alive, bool known, bool inside) { Name = name; Alive = alive; Known = known; Inside = inside; }
        }

        /// <summary>
        /// Names of the players the ride waits for: every living player who is not inside (a player the host cannot
        /// place counts as outside). Dead and spectating players are never waited for.
        /// </summary>
        public static List<string> Missing(IEnumerable<Rider> players)
        {
            var list = new List<string>();
            if (players == null) return list;
            foreach (var p in players)
                if (p.Alive && (!p.Known || !p.Inside)) list.Add(string.IsNullOrEmpty(p.Name) ? "?" : p.Name);
            return list;
        }

        public static string WaitText(string what, IList<string> missing) => WaitText(what, missing, "move", "get in");

        /// <summary>"The {what} won't {verb} yet: waiting for A, B to {goal}".</summary>
        public static string WaitText(string what, IList<string> missing, string verb, string goal) =>
            $"The {what} won't {verb} yet: waiting for {string.Join(", ", missing)} to {goal}";

        /// <summary>
        /// "Past" rule of a ride that leaves once everybody went through (the Shaft→Pier service elevator falls after the
        /// players left it): is <paramref name="along"/> (the player's distance from the ride along the ride → zone
        /// direction) at or beyond the zone's near face (<paramref name="nearFace"/>, same axis), with a margin?
        /// </summary>
        public static bool IsPast(float along, float nearFace, float margin) => !float.IsNaN(along) && along >= nearFace - margin;

        /// <summary>Ride seconds the host has played now: its last report plus the time since, frozen once it finished.</summary>
        public static float HostElapsedNow(float reported, float secondsSinceReport, bool hostFinished)
        {
            if (float.IsNaN(reported) || reported < 0f) reported = 0f;
            if (hostFinished || float.IsNaN(secondsSinceReport) || secondsSinceReport < 0f) return reported;
            return reported + Math.Min(secondsSinceReport, 5f);   // a lost report: do not extrapolate forever
        }

        /// <summary>Lag (s) under which a client plays its ride at normal speed (10 fps test instances: one frame).</summary>
        public const float Deadband = 0.25f;
        /// <summary>Lag (s) above which the client fast-forwards (late joiner, level loaded late).</summary>
        public const float FastForwardLag = 2f;
        public const float FastForwardSpeed = 10f;
        /// <summary>Fast-forward of a ride the host already finished (late joiner): the 25 s tram clip in under a second,
        /// before the joiner is placed next to the host at the ride's end.</summary>
        public const float FinishedFastForwardSpeed = 40f;
        public const float MaxCatchUpSpeed = 2f;
        public const float MinSlowSpeed = 0.5f;

        /// <summary>
        /// Animator speed multiplier for a client's copy of a ride: 1 inside the dead band, a little faster when behind
        /// (at most <see cref="MaxCatchUpSpeed"/>), fast-forward when far behind, a little slower when ahead. Once both
        /// copies finished the ride plays at normal speed. Speeding up the animator instead of jumping keeps every
        /// animation event (doors, collision walls, sounds) in its order.
        /// </summary>
        public static float CatchUpSpeed(float hostElapsed, float localElapsed, bool hostFinished, bool localFinished)
        {
            if (localFinished) return 1f;
            float lag = hostElapsed - localElapsed;
            if (float.IsNaN(lag)) return 1f;
            if (lag > FastForwardLag) return hostFinished ? FinishedFastForwardSpeed : FastForwardSpeed;
            if (lag > Deadband) return Math.Min(MaxCatchUpSpeed, 1f + lag);
            if (hostFinished && lag > 0f) return 1f + Math.Max(lag, 0.1f);   // host done: never stall short of the end
            if (lag < -Deadband) return Math.Max(MinSlowSpeed, 1f + lag * 0.5f);
            return 1f;
        }
    }
}
