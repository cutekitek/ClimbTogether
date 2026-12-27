using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public sealed class PingEntry<T>
    {
        public byte Owner;
        public ushort Seq;
        public T Payload;
        public double Born;
        public double Expires;
    }

    public sealed class PingBoard<T>
    {
        private readonly List<PingEntry<T>> _items = new List<PingEntry<T>>();

        public int MaxPerOwner = 3;
        public IReadOnlyList<PingEntry<T>> Items => _items;
        public int Count => _items.Count;

        public PingEntry<T> Add(byte owner, ushort seq, T payload, double now, double lifetime)
        {
            if (lifetime <= 0) lifetime = 0.1;
            int max = Math.Max(1, MaxPerOwner);
            foreach (var e in _items)
                if (e.Owner == owner && e.Seq == seq) { e.Payload = payload; e.Born = now; e.Expires = now + lifetime; return e; }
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

        public int Prune(double now) => _items.RemoveAll(e => now >= e.Expires);

        public int RemoveOwner(byte owner) => _items.RemoveAll(e => e.Owner == owner);

        public void Clear() => _items.Clear();
    }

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

    public static class PingScreen
    {
        public static bool Place(float x, float y, bool behind, float width, float height, float margin,
                                 out float ex, out float ey, out float angleDeg)
        {
            float cx = width * 0.5f, cy = height * 0.5f;
            float dx = x - cx, dy = y - cy;
            if (behind)
            {
                dx = -dx; dy = -dy;
                if (Math.Abs(dx) < 1e-3f && Math.Abs(dy) < 1e-3f) dy = 1f;
            }
            float hw = Math.Max(1f, cx - margin), hh = Math.Max(1f, cy - margin);
            if (!behind && Math.Abs(dx) <= hw && Math.Abs(dy) <= hh)
            {
                ex = x; ey = y; angleDeg = 0f;
                return true;
            }
            if (Math.Abs(dx) < 1e-6f && Math.Abs(dy) < 1e-6f) dy = 1f;
            float sx = Math.Abs(dx) > 1e-6f ? hw / Math.Abs(dx) : float.MaxValue;
            float sy = Math.Abs(dy) > 1e-6f ? hh / Math.Abs(dy) : float.MaxValue;
            float s = Math.Min(sx, sy);
            ex = cx + dx * s;
            ey = cy + dy * s;
            angleDeg = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
            return false;
        }

        public static string Distance(float metres)
        {
            if (float.IsNaN(metres) || float.IsInfinity(metres) || metres < 0f) return "? m";
            if (metres >= 999.5f) return (metres / 1000f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km";
            return ((int)Math.Round(metres)).ToString(System.Globalization.CultureInfo.InvariantCulture) + " m";
        }

        public static float Alpha(double now, double born, double expires, double fadeIn = 0.12, double fadeOut = 1.0)
        {
            if (now >= expires) return 0f;
            double a = 1.0;
            if (fadeIn > 0) a = Math.Min(a, Math.Max(0.0, (now - born) / fadeIn));
            if (fadeOut > 0) a = Math.Min(a, Math.Max(0.0, (expires - now) / fadeOut));
            return (float)a;
        }
    }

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
            { "ropebreak", "was cut loose from the rope" },
        };

        private static readonly Dictionary<string, string> Enemies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "teeth", "Teeth" }, { "phage", "a Phage" }, { "gasbag", "a Gasbag" }, { "bloodbug", "a Bloodbug" },
            { "barnacle", "a Barnacle" }, { "ventthing", "the Vent Thing" }, { "mother", "the Mother" },
            { "face", "the Face" }, { "flier", "a Flier" }, { "laddernightmare", "the Ladder Nightmare" }, { "roach", "a Roach" },
        };

        private const string YouMarker = "#YOU#";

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
