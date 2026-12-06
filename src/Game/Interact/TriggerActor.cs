using System;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    internal static class TriggerActor
    {
        public const byte None = byte.MaxValue;
        public const float RecentSeconds = 2f;

        [ThreadStatic] private static int _depth;
        [ThreadStatic] private static byte _peer;
        private static byte _lastPeer = None;
        private static float _lastTime = -100f;
        private static Transform _lastSource;

        public static byte PeerOf(Collider other)
        {
            if (other == null || !Net.Active) return None;
            if (other.GetComponentInParent<ENT_Player>() != null) return Net.LocalPeer;
            var proxy = other.GetComponentInParent<RemotePlayerProxy>();
            return proxy != null ? proxy.OwnerPeer : None;
        }

        public static bool Push(byte peer, Transform source, bool remember = true)
        {
            if (!Net.Active || peer == None) return false;
            _depth++;
            _peer = peer;
            if (remember) { _lastPeer = peer; _lastTime = Time.time; _lastSource = source; }
            return true;
        }

        public static void Pop() { if (_depth > 0) _depth--; }

        public static bool TryGet(Transform near, out byte peer)
        {
            peer = None;
            if (_depth > 0) { peer = _peer; return true; }
            if (_lastPeer == None || Time.time - _lastTime > RecentSeconds || _lastSource == null || near == null) return false;
            if (LevelSpace.LevelOf(_lastSource) != LevelSpace.LevelOf(near)) return false;
            peer = _lastPeer;
            return true;
        }

        public static void Reset() { _depth = 0; _lastPeer = None; _lastSource = null; }
    }
}
