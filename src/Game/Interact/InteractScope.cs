using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Effect-scoping rules for interactions (see the report / InteractDebug):
    /// <list type="bullet">
    /// <item><b>Local-player effects</b> (seat takes the player, perk granted, item put in hand) run only on the peer
    /// that physically interacted: they are skipped whenever <see cref="Net.Suppressed"/> is set (remote apply).</item>
    /// <item><b>World-authoritative effects</b> (roach spending, shop spawns, recycler, vendor stock) run only on the host.
    /// On a client they are skipped while <see cref="ClientWorldEffectsBlocked"/> is true: during a remote apply OR while
    /// the client mirrors its own interaction locally (<see cref="Mirror"/>), because the host re-runs that interaction
    /// authoritatively.</item>
    /// <item>Visual effects run everywhere.</item>
    /// </list>
    /// </summary>
    public static class InteractScope
    {
        [ThreadStatic] private static int _mirror;

        /// <summary>Client is running its own interaction locally while the host runs it authoritatively.</summary>
        public static bool Mirroring => _mirror > 0;
        public static int MirrorDepth => _mirror;

        public static void EnterMirror() => _mirror++;
        public static void ExitMirror() { if (_mirror > 0) _mirror--; }

        /// <summary>True on a client while world effects must not happen locally (host does them).</summary>
        public static bool ClientWorldEffectsBlocked => Net.IsClient && (Net.Suppressed || _mirror > 0);

        [ThreadStatic] private static int _apply;

        /// <summary>
        /// True while this module re-runs another player's interaction (button / hold chain) on this machine: effects
        /// on the LOCAL player (perk grants, items put into the hand, being seated) must not happen. Narrower than
        /// Net.Suppressed on purpose: other workstreams apply host events under Suppress that legitimately affect
        /// every player (e.g. session events granting perks).
        /// </summary>
        public static bool LocalEffectsBlocked => _apply > 0;

        /// <summary><code>using (InteractScope.Apply()) { re-run a remote interaction }</code> = Net.Suppress + LocalEffectsBlocked.</summary>
        public static ApplyScope Apply() { _apply++; Net.Suppress(); return default; }

        public readonly struct ApplyScope : IDisposable
        {
            public void Dispose() { if (_apply > 0) _apply--; default(Net.SuppressScope).Dispose(); }
        }

        /// <summary>Frame of the last StaticIds.LevelForgotten (generic OnDestroy despawns are skipped around it).</summary>
        public static int LastLevelForgetFrame = -100;

        /// <summary>Resolves a network id for a scene component: registered NetObject first, then the static index.</summary>
        public static bool TryGetId(Component c, out NetId id)
        {
            id = NetId.None;
            if (c == null) return false;
            var no = c.GetComponent<NetObject>();
            if (no != null && no.IsRegistered) { id = no.Id; return true; }
            return StaticIds.TryGet(c.transform, out id) && !id.IsNone;
        }

        /// <summary>Resolves a component from an id (dynamic: replicator registry; static: StaticIds).</summary>
        public static T Resolve<T>(NetId id) where T : Component
        {
            if (id.IsNone) return null;
            if (Replicator.TryGet(id, out var no) && no != null)
            {
                var c = no.GetComponent<T>();
                if (c != null) return c;
            }
            if (id.IsStatic && StaticIds.TryResolve(id, out var t) && t != null) return t.GetComponent<T>();
            return null;
        }

        /// <summary>World position of a peer's player on this machine (null if unknown).</summary>
        public static Vector3? PlayerPos(byte peer)
        {
            var p = PlayerRegistry.Get(peer);
            if (p == null || p.TargetObject == null) return null;
            return p.Position;
        }

        /// <summary>Host validation: is <paramref name="peer"/>'s player within <paramref name="max"/> m of <paramref name="pos"/>?
        /// Unknown positions pass (registry not populated yet).</summary>
        public static bool InRange(byte peer, Vector3 pos, float max)
        {
            var pp = PlayerPos(peer);
            if (!pp.HasValue) return true;
            return (pp.Value - pos).sqrMagnitude <= max * max;
        }

        /// <summary>Parent transform for a runtime object in a level (the level's parent root, like vanilla drops).</summary>
        public static Transform LevelParent(ushort level)
        {
            if (level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(level, out var t) && t != null)
            {
                var ml = t.GetComponent<M_Level>();
                return ml != null ? ml.GetParentRoot() : t;
            }
            try { return WorldLoader.GetCurrentLevelParentRoot(); } catch { return null; }
        }

        /// <summary>Level of an object: registered parent level, else located by position.</summary>
        public static ushort LevelFor(Transform t)
        {
            ushort l = LevelSpace.LevelOf(t);
            if (l != LevelSpace.NoLevel) return l;
            return LevelSpace.Locate(t.position);
        }
    }
}
