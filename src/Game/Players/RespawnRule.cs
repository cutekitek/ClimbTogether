using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Host: when may a dead player respawn automatically, and where (called by <see cref="DeathFlow.TickHost"/> for every
    /// unassigned dead peer, only with <c>[Rules] RespawnMethod = WhenTeammateReachesBreakroom</c> or <c>NextBreakroom</c>;
    /// the default <c>ComputerButtonOnly</c> never assigns automatically).
    /// <list type="bullet">
    /// <item><b>Default</b> (<c>[Rules] RespawnRule = WhenTeammateReachesBreakroom</c>): the breakroom is the next one
    ///   above the death point (<see cref="Breakrooms.TryFindAbove"/>: a loaded <c>M_Level.safeArea</c> level after the
    ///   death level whose spawn spot is above the death point and above the mass). The player respawns there once a
    ///   living teammate has reached it: the teammate is inside that level's bounds and no lower than
    ///   <see cref="BelowFloorMargin"/> under the spot (so the lift shaft below, whose bounds overlap the room, does not
    ///   count), or is in a later level and higher than the spot (passed it). Never before <see cref="MinSpectateSeconds"/> after
    ///   the death, so a teammate who was already in that room gives a short spectate, not an instant respawn.</item>
    /// <item><b>Instant</b> (<c>NextBreakroom</c>, <c>-ct-respawn-instant</c>): respawn at that breakroom as soon as it
    ///   is loaded on the host (the killcam still plays first).</item>
    /// </list>
    /// Positions are the host's own (local player, interpolated proxies, death point converted from level-local
    /// coordinates), so the rule reads the same for host and client deaths.
    /// </summary>
    internal static class RespawnRule
    {
        public const float MinSpectateSeconds = 5f;
        public const float BelowFloorMargin = 4f;

        private static readonly Dictionary<byte, string> _lastWhy = new Dictionary<byte, string>();

        public static bool Instant => CtConfig.EffectiveRespawnMethod == RespawnMethod.NextBreakroom;

        public static bool TryAssign(byte deadPeer, ushort deathLevel, Vector3 deathLocal, float deadSince,
                                     out ushort level, out Vector3 localPos, out float yaw)
        {
            localPos = Vector3.zero; yaw = 0f;
            if (!Breakrooms.TryFindAbove(deathLevel, deathLocal, out level, out localPos, out yaw))
            {
                Note(deadPeer, $"waiting: no breakroom above the death point (level {deathLevel}) is loaded yet");
                return false;
            }
            if (Instant) { _lastWhy.Remove(deadPeer); return true; }

            if (!LevelSpace.TryToWorld(level, localPos, out var spot)) { Note(deadPeer, $"waiting: breakroom {level} not placed"); return false; }
            string room = LevelName(level);
            var who = Reached(deadPeer, level, spot.y);
            if (who == null)
            {
                Note(deadPeer, $"spectating until a living teammate reaches breakroom level {level} {room} (died in level {deathLevel})");
                return false;
            }
            float dead = Time.unscaledTime - deadSince;
            if (dead < MinSpectateSeconds)
            {
                Note(deadPeer, $"{who} is in breakroom level {level} {room}; respawn after {MinSpectateSeconds:0} s of spectating");
                return false;
            }
            CtLog.Info($"[Players] peer {deadPeer}: {who} reached breakroom level {level} {room} (dead {dead:0.0} s)");
            _lastWhy.Remove(deadPeer);
            return true;
        }

        /// <summary>The living teammate who has reached the breakroom (in it, or past and above it), else null.</summary>
        private static NetPlayer Reached(byte deadPeer, ushort room, float spotY)
        {
            var roomLevel = LevelSpace.TryGetLevel(room, out var rt) && rt != null ? rt.GetComponent<M_Level>() : null;
            if (roomLevel == null) return null;
            foreach (var p in PlayerRegistry.All)
            {
                if (p == null || !p.Alive || p.Peer == deadPeer || p.Level == LevelSpace.NoLevel) continue;
                if (!p.IsLocal && (p.TargetObject == null || !LevelSpace.TryGetLevel(p.Level, out _))) continue; // stale position
                // in the room: inside its bounds, not under its floor. Not p.Level: LevelSpace.Locate keeps the last
                // level whose bounds still contain the point, and a lift interlude's bounds reach up into the breakroom
                // above it (seen: a client standing on the Shaft_Intro respawn spot is "in" the Pipeworks->Habitation
                // interlude), while a player in the shaft under the room can be "in" the room.
                if (InBounds(roomLevel, p.Position) && p.Position.y >= spotY - BelowFloorMargin) return p;
                if (p.Level > room && p.Position.y > spotY + 1f) return p;
            }
            return null;
        }

        private static bool InBounds(M_Level l, Vector3 world)
        {
            try { return l.GetLocalBounds().Contains(l.transform.worldToLocalMatrix.MultiplyPoint3x4(world)); }
            catch { return false; }
        }

        private static void Note(byte peer, string why)
        {
            if (_lastWhy.TryGetValue(peer, out var last) && last == why) return;
            _lastWhy[peer] = why;
            CtLog.Info($"[Players] peer {peer}: {why}");
        }

        internal static void Forget(byte peer) => _lastWhy.Remove(peer);
        internal static void Clear() => _lastWhy.Clear();

        private static string LevelName(ushort id)
        {
            var ml = LevelSpace.TryGetLevel(id, out var t) && t != null ? t.GetComponent<M_Level>() : null;
            return ml != null ? "(" + ml.name + ")" : "";
        }

        /// <summary>Dev: teleport to the respawn spot of the first loaded breakroom whose name contains the fragment.</summary>
        public static string DevTeleport(ENT_Player player, string frag)
        {
            foreach (var kv in LevelSpace.Levels)
            {
                var ml = kv.Value != null ? kv.Value.GetComponent<M_Level>() : null;
                if (ml == null || ml.name.IndexOf(frag, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                var spot = Breakrooms.SpawnPoint(ml, out _);
                player.Teleport(spot);
                return $"teleported to the respawn spot of level {kv.Key} {ml.name} (safeArea {ml.safeArea}) at {spot}";
            }
            return $"no loaded level matching '{frag}'";
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append("method ").Append(CtConfig.EffectiveRespawnMethod).Append(" | dead ").Append(DeathFlow.HostDeadCount);
            foreach (var kv in _lastWhy) sb.Append(" | #").Append(kv.Key).Append(": ").Append(kv.Value);
            sb.Append(" | local ").Append(Spectator.Active ? "spectating " + (Spectator.TargetName ?? "-") : "alive")
              .Append(DeathFlow.HasPendingRespawn ? " (respawn pending)" : "")
              .Append(" | next breakroom above me ").Append(Breakrooms.NextAboveLocal());
            return sb.ToString();
        }
    }
}
