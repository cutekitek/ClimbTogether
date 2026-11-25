using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// One entry per player in the session (local + remotes). Maintained by the Players module; read by
    /// AI targeting, level streaming, the death mass, spawners, relevance filtering, UI.
    /// In single player the registry holds just the local player (or is empty before the player spawns).
    /// </summary>
    public sealed class NetPlayer
    {
        public byte Peer;
        public string Name;
        public bool IsLocal;
        /// <summary>Alive and in the world (not dead/spectating/respawning).</summary>
        public bool Alive;
        /// <summary>Current world position on THIS machine (local player: real; remote: interpolated puppet).</summary>
        public Vector3 Position;
        /// <summary>Level instance id the player is in (LevelSpace), NoLevel if unknown.</summary>
        public ushort Level;
        /// <summary>Highest climb height reached this run (world-offset-free), used for "lowest player" logic and stats.</summary>
        public float Ascent;
        /// <summary>
        /// The GameObject AI should target for this player: local = ENT_Player's GameObject,
        /// remote = the RemotePlayerProxy (a GameEntity with the player's layer/tags). May be null briefly.
        /// </summary>
        public GameObject TargetObject;
        /// <summary>The GameEntity component on <see cref="TargetObject"/> (ENT_Player or RemotePlayerProxy).</summary>
        public GameEntity Entity;
        public override string ToString() => $"{Name}#{Peer}{(IsLocal ? "(local)" : "")}{(Alive ? "" : "(dead)")}";
    }

    public static class PlayerRegistry
    {
        private static readonly List<NetPlayer> _players = new List<NetPlayer>();

        public static IReadOnlyList<NetPlayer> All => _players;
        public static NetPlayer Local { get; private set; }

        public static NetPlayer Get(byte peer)
        {
            for (int i = 0; i < _players.Count; i++) if (_players[i].Peer == peer) return _players[i];
            return null;
        }

        public static NetPlayer GetOrAdd(byte peer, bool isLocal)
        {
            var p = Get(peer);
            if (p == null) { p = new NetPlayer { Peer = peer, IsLocal = isLocal }; _players.Add(p); }
            p.IsLocal = isLocal;
            if (isLocal) Local = p;
            return p;
        }

        public static void Remove(byte peer)
        {
            var p = Get(peer);
            if (p == null) return;
            _players.Remove(p);
            if (Local == p) Local = null;
        }

        /// <summary>Removes all remote players (session ended). Keeps the local entry.</summary>
        public static void ClearRemotes()
        {
            _players.RemoveAll(p => !p.IsLocal);
        }

        public static int AliveCount
        {
            get { int n = 0; for (int i = 0; i < _players.Count; i++) if (_players[i].Alive) n++; return n; }
        }

        /// <summary>Nearest living player to <paramref name="pos"/> (null if none alive).</summary>
        public static NetPlayer NearestAlive(Vector3 pos)
        {
            NetPlayer best = null; float bestD = float.MaxValue;
            for (int i = 0; i < _players.Count; i++)
            {
                var p = _players[i];
                if (!p.Alive || p.TargetObject == null) continue;
                float d = (p.Position - pos).sqrMagnitude;
                if (d < bestD) { bestD = d; best = p; }
            }
            return best;
        }

        /// <summary>Living player with the lowest world Y (the death mass chases this one). Null if none alive.</summary>
        public static NetPlayer LowestAlive()
        {
            NetPlayer best = null;
            for (int i = 0; i < _players.Count; i++)
            {
                var p = _players[i];
                if (!p.Alive) continue;
                if (best == null || p.Position.y < best.Position.y) best = p;
            }
            return best;
        }

        /// <summary>Distance from <paramref name="pos"/> to the nearest player (alive or not). +inf if none.</summary>
        public static float DistanceToNearest(Vector3 pos)
        {
            float best = float.PositiveInfinity;
            for (int i = 0; i < _players.Count; i++)
            {
                float d = (_players[i].Position - pos).sqrMagnitude;
                if (d < best) best = d;
            }
            return Mathf.Sqrt(best);
        }
    }
}
