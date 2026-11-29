using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>One active ping: owner peer, host-assigned sequence, payload (position etc.), born / expiry time.</summary>
    public sealed class PingEntry<T>
    {
        public byte Owner;
        public ushort Seq;
        public T Payload;
        public double Born;
        public double Expires;
    }

    /// <summary>
    /// The list of active pings every peer keeps (Unity-free, unit-tested). Each owner has at most
    /// <see cref="MaxPerOwner"/> pings: a new one replaces that owner's oldest. Pings expire after their lifetime.
    /// </summary>
    public sealed class PingBoard<T>
    {
        private readonly List<PingEntry<T>> _items = new List<PingEntry<T>>();

        public int MaxPerOwner = 3;
        public IReadOnlyList<PingEntry<T>> Items => _items;
        public int Count => _items.Count;

        /// <summary>Adds a ping (a duplicate owner+seq refreshes the existing one). Returns the stored entry.</summary>
        public PingEntry<T> Add(byte owner, ushort seq, T payload, double now, double lifetime)
        {
            if (lifetime <= 0) lifetime = 0.1;
            int max = Math.Max(1, MaxPerOwner);
            foreach (var e in _items)
                if (e.Owner == owner && e.Seq == seq) { e.Payload = payload; e.Born = now; e.Expires = now + lifetime; return e; }
            // replace the owner's oldest ping(s) when at the cap (list order = arrival order)
            while (CountOf(owner) >= max)
            {
                int idx = _items.FindIndex(x => x.Owner == owner);
                if (idx < 0) break;
                _items.RemoveAt(idx);
            }
            var n = new PingEntry<T> { Owner = owner, Seq = seq, Payload = payload, Born = now, Expires = now + lifetime };
            _items.Add(n);
            return n;
        }

        public int CountOf(byte owner)
        {
            int c = 0;
            foreach (var e in _items) if (e.Owner == owner) c++;
            return c;
        }

        /// <summary>Drops expired pings. Returns how many were removed.</summary>
        public int Prune(double now) => _items.RemoveAll(e => now >= e.Expires);

        public int RemoveOwner(byte owner) => _items.RemoveAll(e => e.Owner == owner);

        public void Clear() => _items.Clear();
    }

    /// <summary>
    /// Host-side request gate: per peer, a token bucket (burst <see cref="Burst"/>, refill one token every
    /// <see cref="Interval"/> seconds) so a spamming client can't flood the others with pings.
    /// </summary>
    public sealed class PingRateGate
    {
        public double Interval = 0.35;
        public int Burst = 3;
        private readonly Dictionary<byte, (double tokens, double at)> _state = new Dictionary<byte, (double, double)>();

        public bool Allow(byte peer, double now)
        {
            double tokens = Burst;
            if (_state.TryGetValue(peer, out var s))
            {
                tokens = Math.Min(Burst, s.tokens + Math.Max(0, now - s.at) / Math.Max(1e-3, Interval));
            }
            if (tokens < 1.0) { _state[peer] = (tokens, now); return false; }
            _state[peer] = (tokens - 1.0, now);
            return true;
        }

        public void Forget(byte peer) => _state.Remove(peer);
        public void Clear() => _state.Clear();
    }

    /// <summary>
    /// Screen math for ping markers (Unity-free). Screen coordinates are GUI-style: origin top-left, y down.
    /// </summary>
    public static class PingScreen
    {
        /// <summary>
        /// Where to draw a ping marker. Input: the projected point (x, y in GUI space, y down) and whether the target
        /// is behind the camera (Unity's WorldToScreenPoint z &lt; 0: x/y are then mirrored through the centre).
        /// Returns true when the point is on screen inside the margin (draw the icon at x, y); false when an edge
        /// arrow is needed: (ex, ey) is the clamped point on the inset rectangle and <paramref name="angleDeg"/> the
        /// arrow direction (0 = right, 90 = down, clockwise as in GUI space).
        /// </summary>
        public static bool Place(float x, float y, bool behind, float width, float height, float margin,
                                 out float ex, out float ey, out float angleDeg)
        {
            float cx = width * 0.5f, cy = height * 0.5f;
            float dx = x - cx, dy = y - cy;
            if (behind)
            {
                // Behind the camera the projection is mirrored: flip it so the arrow points the way to turn.
                dx = -dx; dy = -dy;
                // Straight behind (projection near the centre): push it to the bottom edge.
                if (Math.Abs(dx) < 1e-3f && Math.Abs(dy) < 1e-3f) dy = 1f;
            }
            float hw = Math.Max(1f, cx - margin), hh = Math.Max(1f, cy - margin);
            if (!behind && Math.Abs(dx) <= hw && Math.Abs(dy) <= hh)
            {
                ex = x; ey = y; angleDeg = 0f;
                return true;
            }
            if (Math.Abs(dx) < 1e-6f && Math.Abs(dy) < 1e-6f) dy = 1f;
            // Scale the direction so it touches the inset rectangle.
            float sx = Math.Abs(dx) > 1e-6f ? hw / Math.Abs(dx) : float.MaxValue;
            float sy = Math.Abs(dy) > 1e-6f ? hh / Math.Abs(dy) : float.MaxValue;
            float s = Math.Min(sx, sy);
            ex = cx + dx * s;
            ey = cy + dy * s;
            angleDeg = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
            return false;
        }

        /// <summary>"7 m", "142 m", "1.2 km".</summary>
        public static string Distance(float metres)
        {
            if (float.IsNaN(metres) || float.IsInfinity(metres) || metres < 0f) return "? m";
            if (metres >= 999.5f) return (metres / 1000f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km";
            return ((int)Math.Round(metres)).ToString(System.Globalization.CultureInfo.InvariantCulture) + " m";
        }

        /// <summary>Alpha of a ping: a quick fade-in, full, then a fade-out over the last <paramref name="fadeOut"/> seconds.</summary>
        public static float Alpha(double now, double born, double expires, double fadeIn = 0.12, double fadeOut = 1.0)
        {
            if (now >= expires) return 0f;
            double a = 1.0;
            if (fadeIn > 0) a = Math.Min(a, Math.Max(0.0, (now - born) / fadeIn));
            if (fadeOut > 0) a = Math.Min(a, Math.Max(0.0, (expires - now) / fadeOut));
            return (float)a;
        }
    }

    /// <summary>
    /// Readable one-line death notice from the game's death type (lowercase, e.g. "falling", "deathfloor") and an
    /// optional killer name (the dying peer's killcam). Unity-free so the wording is unit-tested.
    /// </summary>
    public static class DeathText
    {
        private static readonly Dictionary<string, string> Phrases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "falling", "fell to their death" },
            { "deathfloor", "was consumed by the Mass" },
            { "drowned", "drowned" },
            { "poison", "was poisoned" },
            { "radiation", "died of radiation" },
            { "radioactive-water", "fell into radioactive water" },
            { "water", "drowned" },
            { "acid", "dissolved in acid" },
            { "steam", "was scalded by steam" },
            { "heat", "burned to death" },
            { "fire", "burned to death" },
            { "shock", "was electrocuted" },
            { "fan", "was shredded by a fan" },
            { "crushed", "was crushed" },
            { "crush", "was crushed" },
            { "explosion", "was blown up" },
            { "explosive", "was blown up" },
            { "rebarexplosion", "was blown up" },
            { "engraveddoor", "was crushed by a door" },
        };

        private static readonly Dictionary<string, string> Enemies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "teeth", "Teeth" }, { "phage", "a Phage" }, { "gasbag", "a Gasbag" }, { "bloodbug", "a Bloodbug" },
            { "barnacle", "a Barnacle" }, { "ventthing", "the Vent Thing" }, { "mother", "the Mother" },
            { "face", "the Face" }, { "flier", "a Flier" }, { "laddernightmare", "the Ladder Nightmare" }, { "roach", "a Roach" },
        };

        private const string YouMarker = "#YOU#";

        /// <summary>"Alex fell to their death", "Alex was killed by Spitter", "Alex died"; who = null gives "You ...".</summary>
        public static string Compose(string who, string type, string killer)
        {
            if (who == null)
            {
                string t = Compose(YouMarker, type, killer);
                return t.Replace(YouMarker + " was ", "You were ").Replace(YouMarker, "You").Replace(" their ", " your ");
            }
            who = who.Trim();
            if (who.Length == 0) who = "Someone";
            type = (type ?? "").Trim();
            killer = (killer ?? "").Trim();
            if (type.Length > 0 && Phrases.TryGetValue(type, out var p)) return who + " " + p;
            if (killer.Length > 0) return who + " was killed by " + killer;
            if (type.Length > 0 && Enemies.TryGetValue(type, out var en)) return who + " was killed by " + en;
            return who + " died";
        }
    }
}
