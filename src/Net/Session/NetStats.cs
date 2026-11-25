using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking.Session
{
    /// <summary>Traffic counters for one remote peer (as seen by this machine).</summary>
    public sealed class PeerTraffic
    {
        public byte Peer;
        public string Name;
        /// <summary>Smoothed round-trip time to this peer in ms (client: via host).</summary>
        public float RttMs;
        public float Loss;
        public float BytesInPerSec, BytesOutPerSec, PacketsInPerSec, PacketsOutPerSec;
        public long BytesIn, BytesOut, PacketsIn, PacketsOut;
        internal long WinBytesIn, WinBytesOut, WinPacketsIn, WinPacketsOut;
    }

    /// <summary>Counters for one message type.</summary>
    public sealed class MessageTypeStats
    {
        public ushort Id;
        public string Name;
        public long CountIn, CountOut, BytesIn, BytesOut;
        public float CountInPerSec, CountOutPerSec, BytesInPerSec, BytesOutPerSec;
        internal long WinCountIn, WinCountOut, WinBytesIn, WinBytesOut;
    }

    /// <summary>Per-session statistics. Rates are recomputed once per second.</summary>
    public sealed class NetStatsCollector
    {
        private readonly List<PeerTraffic> _peers = new List<PeerTraffic>();
        private readonly List<MessageTypeStats> _types = new List<MessageTypeStats>();
        private readonly Dictionary<ushort, MessageTypeStats> _typeById = new Dictionary<ushort, MessageTypeStats>();
        private double _windowStart = double.NaN;

        public IReadOnlyList<PeerTraffic> Peers => _peers;
        /// <summary>Sorted by id.</summary>
        public IReadOnlyList<MessageTypeStats> Types => _types;

        public long DroppedUnknown, DroppedHostOnly, DroppedRateLimited, DroppedSpoofed, DroppedNotInTarget, Malformed, Kicks;
        public float BytesInPerSec, BytesOutPerSec;

        public PeerTraffic GetPeer(byte peer)
        {
            for (int i = 0; i < _peers.Count; i++) if (_peers[i].Peer == peer) return _peers[i];
            return null;
        }

        internal PeerTraffic Peer(byte peer)
        {
            var p = GetPeer(peer);
            if (p == null) { p = new PeerTraffic { Peer = peer }; _peers.Add(p); _peers.Sort((a, b) => a.Peer.CompareTo(b.Peer)); }
            return p;
        }

        internal void RemovePeer(byte peer) { var p = GetPeer(peer); if (p != null) _peers.Remove(p); }

        public MessageTypeStats GetMessageType(ushort id) => _typeById.TryGetValue(id, out var t) ? t : null;

        private MessageTypeStats Type(ushort id)
        {
            if (_typeById.TryGetValue(id, out var t)) return t;
            t = new MessageTypeStats { Id = id, Name = MessageRegistry.NameOf(id) };
            _typeById[id] = t;
            int i = 0;
            while (i < _types.Count && _types[i].Id < id) i++;
            _types.Insert(i, t);
            return t;
        }

        internal void PacketIn(byte peer, int bytes) { var p = Peer(peer); p.BytesIn += bytes; p.PacketsIn++; p.WinBytesIn += bytes; p.WinPacketsIn++; }
        internal void PacketOut(byte peer, int bytes, int packets) { var p = Peer(peer); p.BytesOut += bytes; p.PacketsOut += packets; p.WinBytesOut += bytes; p.WinPacketsOut += packets; }
        internal void MessageIn(ushort id, int bytes) { var t = Type(id); t.CountIn++; t.BytesIn += bytes; t.WinCountIn++; t.WinBytesIn += bytes; }
        internal void MessageOut(ushort id, int bytes) { var t = Type(id); t.CountOut++; t.BytesOut += bytes; t.WinCountOut++; t.WinBytesOut += bytes; }

        internal void Tick(double now)
        {
            if (double.IsNaN(_windowStart)) { _windowStart = now; return; }
            double dt = now - _windowStart;
            if (dt < 1.0) return;
            _windowStart = now;
            float inv = (float)(1.0 / dt);
            float tin = 0, tout = 0;
            foreach (var p in _peers)
            {
                p.BytesInPerSec = p.WinBytesIn * inv; p.BytesOutPerSec = p.WinBytesOut * inv;
                p.PacketsInPerSec = p.WinPacketsIn * inv; p.PacketsOutPerSec = p.WinPacketsOut * inv;
                tin += p.BytesInPerSec; tout += p.BytesOutPerSec;
                p.WinBytesIn = p.WinBytesOut = p.WinPacketsIn = p.WinPacketsOut = 0;
            }
            foreach (var t in _types)
            {
                t.CountInPerSec = t.WinCountIn * inv; t.CountOutPerSec = t.WinCountOut * inv;
                t.BytesInPerSec = t.WinBytesIn * inv; t.BytesOutPerSec = t.WinBytesOut * inv;
                t.WinCountIn = t.WinCountOut = t.WinBytesIn = t.WinBytesOut = 0;
            }
            BytesInPerSec = tin; BytesOutPerSec = tout;
        }

        public string Summary()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($"in {BytesInPerSec / 1024f:F1} KB/s out {BytesOutPerSec / 1024f:F1} KB/s");
            foreach (var p in _peers) sb.Append($" | #{p.Peer} {p.Name} {p.RttMs:F0}ms {p.Loss * 100f:F0}% in {p.BytesInPerSec / 1024f:F1} out {p.BytesOutPerSec / 1024f:F1}");
            if (DroppedUnknown + DroppedHostOnly + DroppedRateLimited + DroppedSpoofed + Malformed > 0)
                sb.Append($" | drops unk {DroppedUnknown} hostonly {DroppedHostOnly} rate {DroppedRateLimited} spoof {DroppedSpoofed} malformed {Malformed}");
            return sb.ToString();
        }
    }

    /// <summary>
    /// Static access to the active session's statistics (read by the UI overlay). Pure: no Unity types.
    /// <see cref="Current"/> is replaced by the session when it starts; between sessions it keeps the last values.
    /// </summary>
    public static class NetStats
    {
        public static NetStatsCollector Current { get; set; } = new NetStatsCollector();

        public static IReadOnlyList<PeerTraffic> Peers => Current.Peers;
        public static IReadOnlyList<MessageTypeStats> Types => Current.Types;
        public static float BytesInPerSec => Current.BytesInPerSec;
        public static float BytesOutPerSec => Current.BytesOutPerSec;
        public static PeerTraffic GetPeer(byte peer) => Current.GetPeer(peer);
        public static string Summary() => Current.Summary();
    }
}
