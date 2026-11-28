using System;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Who set off the player trigger whose chain is running right now (UT_TriggerZone enter / exit, UT_PlayerTriggerRadius).
    /// <para>Trigger zones also fire for teammates' proxies (they carry the "Player" tag), so code reached from a zone
    /// chain (a branch generator, a teleport) must not assume the local player walked in. Vanilla knows only one player;
    /// the Endless Abyss start fissure ("Lost Pier Trigger" → UT_BranchGenerator) moved the wrong player because the
    /// branch code guessed the actor from distances.</para>
    /// <para>The scope covers the vanilla trigger method (patch prefix → finalizer). Chains that run later (an event
    /// controller delay) use the last actor for <see cref="RecentSeconds"/>.</para>
    /// </summary>
    internal static class TriggerActor
    {
        public const byte None = byte.MaxValue;
        public const float RecentSeconds = 2f;

        [ThreadStatic] private static int _depth;
        [ThreadStatic] private static byte _peer;
        private static byte _lastPeer = None;
        private static float _lastTime = -100f;
        private static Transform _lastSource;

        /// <summary>The peer whose player (local player or remote proxy) is <paramref name="other"/>, else <see cref="None"/>.</summary>
        public static byte PeerOf(Collider other)
        {
            if (other == null || !Net.Active) return None;
            if (other.GetComponentInParent<ENT_Player>() != null) return Net.LocalPeer;
            var proxy = other.GetComponentInParent<RemotePlayerProxy>();
            return proxy != null ? proxy.OwnerPeer : None;
        }

        /// <summary>Opens a scope (always pair with <see cref="Pop"/>). Returns false if nothing was pushed.</summary>
        public static bool Push(byte peer, Transform source, bool remember = true)
        {
            if (!Net.Active || peer == None) return false;
            _depth++;
            _peer = peer;
            if (remember) { _lastPeer = peer; _lastTime = Time.time; _lastSource = source; }
            return true;
        }

        public static void Pop() { if (_depth > 0) _depth--; }

        /// <summary>The actor of the running trigger chain, or of a trigger in the same level that ran within the last
        /// <see cref="RecentSeconds"/> (delayed chains).</summary>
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
