using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    public sealed class NetPlayer
    {
        public byte Peer;
        public string Name;
        public bool IsLocal;
        public bool InRun { get; internal set; }
        public bool Alive;
        public Vector3 Position;
        public ushort Level;
        public ushort DeathLevel;
        public float Ascent;
        public GameObject TargetObject;
        public GameEntity Entity;
        public bool InWorld;
        public bool Targetable => Alive && InWorld && TargetObject != null;
        public override string ToString() => $"{Name}#{Peer}{(IsLocal ? "(local)" : "")}{(Alive ? "" : "(dead)")}";
    }

    public static class PlayerRegistry
    {
        private static readonly List<NetPlayer> _players = new List<NetPlayer>();
        private static readonly List<NetPlayer> _inRun = new List<NetPlayer>();

        public static IReadOnlyList<NetPlayer> All => _players;
        public static IReadOnlyList<NetPlayer> InRun => _inRun;
        public static NetPlayer Local { get; private set; }

        public static NetPlayer Get(byte peer)
        {
            for (int i = 0; i < _players.Count; i++) if (_players[i].Peer == peer) return _players[i];
            return null;
        }

        public static NetPlayer GetOrAdd(byte peer, bool isLocal)
        {
            var p = Get(peer);
            if (p != null && p.IsLocal == isLocal) return p;
            if (p == null) { p = new NetPlayer { Peer = peer }; _players.Add(p); }
            p.IsLocal = isLocal;
            if (isLocal) Local = p;
            RefreshRun();
            return p;
        }

        public static void RefreshRun()
        {
            _inRun.Clear();
            for (int i = 0; i < _players.Count; i++)
            {
                var p = _players[i];
                p.InRun = p.IsLocal || Net.GetPeer(p.Peer) is NetPeerInfo info && info.InRun;
                if (p.InRun) _inRun.Add(p);
            }
        }

        public static void Remove(byte peer)
        {
            var p = Get(peer);
            if (p == null) return;
            _players.Remove(p);
            if (Local == p) Local = null;
            RefreshRun();
        }

        public static void ClearRemotes()
        {
            _players.RemoveAll(p => !p.IsLocal);
            RefreshRun();
        }

        public static int AliveCount
        {
            get { int n = 0; for (int i = 0; i < _inRun.Count; i++) if (_inRun[i].Alive) n++; return n; }
        }

        public static NetPlayer NearestTargetable(Vector3 pos)
        {
            NetPlayer best = null; float bestD = float.MaxValue;
            for (int i = 0; i < _inRun.Count; i++)
            {
                var p = _inRun[i];
                if (!p.Targetable) continue;
                float d = (p.Position - pos).sqrMagnitude;
                if (d < bestD) { bestD = d; best = p; }
            }
            return best;
        }

        public static NetPlayer LowestAlive() => Lowest(p => p.Alive);

        public static NetPlayer Lowest(Func<NetPlayer, bool> eligible)
        {
            NetPlayer best = null;
            for (int i = 0; i < _inRun.Count; i++)
            {
                var p = _inRun[i];
                if (p == null || !eligible(p)) continue;
                if (best == null || p.Position.y < best.Position.y) best = p;
            }
            return best;
        }

        public static float DistanceToNearest(Vector3 pos)
        {
            float best = float.PositiveInfinity;
            for (int i = 0; i < _inRun.Count; i++)
            {
                float d = (_inRun[i].Position - pos).sqrMagnitude;
                if (d < best) best = d;
            }
            return Mathf.Sqrt(best);
        }
    }
}
