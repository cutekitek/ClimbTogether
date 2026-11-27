using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClimbTogether.Game.Events;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Host admin moves (console <c>ct_respawn</c>, <c>ct_tp</c>, <c>ct_tpto</c>, <c>ct_players</c>; buttons in the
    /// multiplayer menu's player list).
    /// <list type="bullet">
    /// <item>The host decides who moves where (<see cref="AdminMoveMsg"/>: kind, anchor player, slot). The moved player's
    /// own machine executes it for its own ENT_Player: it finds a free floor spot next to the anchor as IT sees the
    /// anchor (its puppet, levels around every player are kept active everywhere), on solid ground, not inside geometry,
    /// in line of sight of the anchor and above the death mass; slots spread several movers around the anchor.</item>
    /// <item>Respawn uses DeathFlow's own respawn (Revive keeps the inventory, spectator/killcam end, RespawnedMsg updates
    /// the host's dead set, the roster and the mass chase).</item>
    /// <item>The anchor can be in another branch (side branch, Hadal Diver branch): the mover's machine switches its
    /// current branch to the anchor level's branch, as the group transit does.</item>
    /// <item><c>ct_tpto</c>: the host always; a client only when the host allows client cheats
    /// (<c>[Events] AllowClientCheats</c> and a cheat-enabled gamemode), validated on the host.</item>
    /// </list>
    /// </summary>
    internal static class AdminMoves
    {
        internal const byte KRespawn = 1, KTeleport = 2;
        public static int Sent, Applied;

        public static void Init()
        {
            Net.On<AdminMoveMsg>(OnMove);
            Net.On<AdminRequestMsg>(OnRequest);
        }

        // ================================================================== host

        /// <summary>The living player new arrivals stand next to: the host, or (host dead) the first living player.</summary>
        internal static byte DefaultAnchor()
        {
            var me = PlayerRegistry.Local;
            if (me != null && me.Alive) return me.Peer;
            foreach (var p in PlayerRegistry.All.OrderBy(x => x.Peer)) if (p != null && p.Alive) return p.Peer;
            return NetConst.InvalidPeer;
        }

        /// <summary>Host: move <paramref name="peers"/> next to <paramref name="anchor"/>. Returns a summary for the console/menu.</summary>
        internal static string HostMove(byte kind, IEnumerable<byte> peers, byte anchor)
        {
            if (!Net.IsHost) return "only the host can do that";
            var a = PlayerRegistry.Get(anchor);
            if (a == null || !a.Alive) return $"#{anchor} is not a living player to move next to";
            ushort level = LevelSpace.ToLocal(a.Position, out var local);
            int slot = 0;
            var done = new List<string>();
            var skipped = new List<string>();
            foreach (var peer in peers.Distinct().OrderBy(x => x))
            {
                if (peer == anchor) continue;
                var p = PlayerRegistry.Get(peer);
                string name = NameOf(peer);
                if (p == null) { skipped.Add(name + " (not in game)"); continue; }
                if (kind == KRespawn && p.Alive) { skipped.Add(name + " (alive)"); continue; }
                if (kind == KTeleport && !p.Alive) { skipped.Add(name + " (dead: use ct_respawn)"); continue; }
                var msg = new AdminMoveMsg { Kind = kind, Anchor = anchor, Slot = (byte)Mathf.Min(slot++, 7), Level = level, LocalPos = local };
                if (kind == KRespawn) DeathFlow.MarkAdminRespawn(peer);
                if (peer == Net.LocalPeer) Apply(msg);
                else Net.Send(msg, Target.ToPeer(peer));
                Sent++;
                done.Add(name);
            }
            string what = kind == KRespawn ? "respawning" : "teleporting";
            string s = done.Count > 0 ? $"{what} {string.Join(", ", done)} next to {NameOf(anchor)}" : $"nobody to move next to {NameOf(anchor)}";
            if (skipped.Count > 0) s += " (skipped " + string.Join(", ", skipped) + ")";
            CtLog.Info("[Admin] " + s);
            return s;
        }

        private static void OnRequest(AdminRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            string reply;
            if (m.Kind != KTeleport) return;
            if (!EventsConsole.HostPolicyAllows) reply = "ct_tpto: the host does not allow client cheats";
            else if (Net.GetPeer(m.Target) == null) reply = "ct_tpto: no such player";
            else reply = HostMove(KTeleport, new[] { ctx.Sender }, m.Target);
            Net.Send(new EvConsoleReplyMsg { Text = reply, Error = false }, Target.ToPeer(ctx.Sender));
        }

        // ================================================================== mover's machine

        private static void OnMove(AdminMoveMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal) return;
            Apply(m);
        }

        private static void Apply(AdminMoveMsg m)
        {
            Applied++;
            var me = ENT_Player.GetPlayer();
            if (me == null) return;
            float since = Time.unscaledTime;
            Func<Vector3?> spot = () => FindSpot(m, since);
            if (m.Kind == KRespawn)
            {
                if (!DeathFlow.ForceRespawn(() => { var s = spot(); if (s.HasValue) SwitchBranchTo(AnchorLevel(m)); return s; }, 0f))
                    CtLog.Info("[Admin] respawn ignored: the local player is not dead");
                else CtLog.Info($"[Admin] host respawns the local player next to {NameOf(m.Anchor)} (slot {m.Slot})");
            }
            else if (m.Kind == KTeleport) GroupTransit.StartRoutine(TeleportRoutine(m, spot));
        }

        private static IEnumerator TeleportRoutine(AdminMoveMsg m, Func<Vector3?> spot)
        {
            var wl = WorldLoader.instance;
            if (wl != null && !wl.gameObject.activeInHierarchy) { CtLog.Warn("[Admin] teleport refused: this player is inside a chamber (world hidden)"); yield break; }
            Vector3? s = null;
            while (!(s = spot()).HasValue) yield return null;
            var me = ENT_Player.GetPlayer();
            if (me == null || me.dead) yield break;
            SwitchBranchTo(AnchorLevel(m));
            float yaw = YawTowards(s.Value, AnchorWorld(m) ?? s.Value + Vector3.forward);
            me.Teleport(s.Value, Quaternion.Euler(0f, yaw, 0f));
            me.SetPlayerRotation(new Vector3(0f, yaw, 0f));
            LocalPlayerSync.ForceResend();
            CtLog.Info($"[Admin] host teleported the local player next to {NameOf(m.Anchor)} at {s.Value} (level {LevelSpace.ToLocal(s.Value, out _)})");
        }

        private static Vector3? AnchorWorld(AdminMoveMsg m)
        {
            var a = PlayerRegistry.Get(m.Anchor);
            if (a != null && a.Alive && (a.IsLocal || a.Level != LevelSpace.NoLevel)) return a.Position;
            return LevelSpace.TryToWorld(m.Level, m.LocalPos, out var w) ? w : (Vector3?)null;
        }

        private static ushort AnchorLevel(AdminMoveMsg m)
        {
            var a = PlayerRegistry.Get(m.Anchor);
            return a != null && a.Level != LevelSpace.NoLevel ? a.Level : m.Level;
        }

        private static float YawTowards(Vector3 from, Vector3 to)
        {
            var d = to - from; d.y = 0f;
            return d.sqrMagnitude < 0.01f ? 0f : Quaternion.LookRotation(d).eulerAngles.y;
        }

        /// <summary>Free floor spot next to the anchor (as seen here), null while the anchor's level is not active here.</summary>
        internal static Vector3? FindSpot(AdminMoveMsg m, float since)
        {
            var anchor = AnchorWorld(m);
            if (!anchor.HasValue) return null;
            ushort lvl = AnchorLevel(m);
            if (LevelSpace.TryGetLevel(lvl, out var root) && root != null && !root.gameObject.activeInHierarchy && Time.unscaledTime - since < 5f) return null;
            var a = anchor.Value;
            var me = ENT_Player.GetPlayer();
            int mask = Physics.DefaultRaycastLayers;
            if (me != null) mask &= ~(1 << me.gameObject.layer);
            float massY = float.NegativeInfinity;
            var mass = DEN_DeathFloor.instance;
            if (mass != null && mass.gameObject.activeInHierarchy) massY = mass.transform.position.y;
            float[] radii = { 1.2f, 2f, 2.8f };
            for (int ri = 0; ri < radii.Length; ri++)
                for (int k = 0; k < 8; k++)
                {
                    int dirIndex = (m.Slot * 3 + k) % 8;
                    var dir = Quaternion.Euler(0f, dirIndex * 45f, 0f) * Vector3.forward;
                    var c = a + dir * radii[ri];
                    if (!Physics.Raycast(c + Vector3.up * 1.5f, Vector3.down, out var hit, 4.5f, mask, QueryTriggerInteraction.Ignore)) continue;
                    var g = hit.point;
                    if (Mathf.Abs(g.y - a.y) > 2.5f || hit.normal.y < 0.6f) continue;
                    if (g.y < massY + 3f) continue;
                    if (Physics.CheckCapsule(g + Vector3.up * 0.45f, g + Vector3.up * 1.6f, 0.3f, mask, QueryTriggerInteraction.Ignore)) continue;
                    if (Physics.Linecast(a + Vector3.up * 0.8f, g + Vector3.up * 0.8f, mask, QueryTriggerInteraction.Ignore)) continue;
                    return g + Vector3.up * 0.1f;
                }
            // No free floor around (narrow shaft, the anchor hangs on a wall...): the anchor's own floor, else the anchor.
            if (Physics.Raycast(a + Vector3.up * 0.5f, Vector3.down, out var under, 3f, mask, QueryTriggerInteraction.Ignore) && under.point.y >= massY + 3f)
                return under.point + Vector3.up * 0.1f;
            return a + Vector3.up * 0.3f;
        }

        /// <summary>The anchor stands in another branch (side branch, group transit branch): this machine follows it there.</summary>
        private static void SwitchBranchTo(ushort level)
        {
            var wl = WorldLoader.instance;
            if (wl == null || level == LevelSpace.NoLevel || !LevelChain.TryGetLevel(level, out var ml) || ml == null) return;
            var li = LevelChain.FindLevelInfo(wl, ml);
            if (li?.branch == null || li.branch == wl.currentBranch) return;
            CtLog.Info($"[Admin] switching to branch {li.branch.id} (the target is in level {level})");
            wl.ChangeBranch(li.branch);
            ml.SetAsCurrentLevel();
        }

        // ================================================================== console

        internal static string NameOf(byte peer)
        {
            var p = Net.GetPeer(peer);
            string n = p != null ? EventsConsole.Sanitize(p.Name) : "";
            return (n.Length > 0 ? n : "Player") + "#" + peer;
        }

        /// <summary>"all", "#1" / "1" (peer id) or a name prefix (case-insensitive).</summary>
        internal static List<byte> Match(string arg, out string error)
        {
            error = null;
            var list = new List<byte>();
            if (string.IsNullOrWhiteSpace(arg)) { error = "no player given (name prefix, peer number or all)"; return list; }
            arg = arg.Trim();
            if (arg.Equals("all", StringComparison.OrdinalIgnoreCase)) { foreach (var p in Net.Peers) list.Add(p.Id); return list; }
            if (byte.TryParse(arg.TrimStart('#'), out var id) && Net.GetPeer(id) != null) { list.Add(id); return list; }
            var hits = Net.Peers.Where(p => p.Name != null && p.Name.Equals(arg, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) hits = Net.Peers.Where(p => p.Name != null && p.Name.StartsWith(arg, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 1) list.Add(hits[0].Id);
            else error = hits.Count == 0 ? $"no player matches '{EventsConsole.Sanitize(arg)}' (ct_players)" : $"'{EventsConsole.Sanitize(arg)}' matches several players; use the peer number";
            return list;
        }

        /// <summary>Splits "who [to target]" (or "who target").</summary>
        private static void SplitTo(string[] args, out string who, out string to)
        {
            who = null; to = null;
            if (args == null || args.Length == 0) return;
            int ti = Array.FindIndex(args, a => a.Equals("to", StringComparison.OrdinalIgnoreCase));
            if (ti > 0) { who = string.Join(" ", args.Take(ti)); to = string.Join(" ", args.Skip(ti + 1)); }
            else if (args.Length >= 2) { who = args[0]; to = string.Join(" ", args.Skip(1)); }
            else who = args[0];
        }

        private static bool HostOnly(string cmd)
        {
            if (!Net.Active) { CommandConsole.LogError($"{cmd}: not in a multiplayer session."); return false; }
            if (!Net.IsHost) { CommandConsole.LogError($"{cmd}: only the host can do this."); return false; }
            return true;
        }

        private static bool ResolveAnchor(string cmd, string to, out byte anchor)
        {
            anchor = NetConst.InvalidPeer;
            if (string.IsNullOrWhiteSpace(to))
            {
                anchor = DefaultAnchor();
                if (anchor == NetConst.InvalidPeer) { CommandConsole.LogError($"{cmd}: nobody is alive."); return false; }
                return true;
            }
            var t = Match(to, out var err);
            if (err != null || t.Count != 1) { CommandConsole.LogError($"{cmd}: {err ?? "give one target player"}"); return false; }
            anchor = t[0];
            return true;
        }

        internal static void CmdRespawn(string[] args)
        {
            if (!HostOnly("ct_respawn")) return;
            SplitTo(args, out var who, out var to);
            var peers = Match(who, out var err);
            if (err != null) { CommandConsole.LogError("ct_respawn: " + err); return; }
            if (!ResolveAnchor("ct_respawn", to, out var anchor)) return;
            CommandConsole.Log("ct_respawn: " + HostMove(KRespawn, peers, anchor));
        }

        internal static void CmdTp(string[] args)
        {
            if (!HostOnly("ct_tp")) return;
            SplitTo(args, out var who, out var to);
            var peers = Match(who, out var err);
            if (err != null) { CommandConsole.LogError("ct_tp: " + err); return; }
            if (!ResolveAnchor("ct_tp", to, out var anchor)) return;
            CommandConsole.Log("ct_tp: " + HostMove(KTeleport, peers, anchor));
        }

        internal static void CmdTpTo(string[] args)
        {
            if (!Net.Active) { CommandConsole.LogError("ct_tpto: not in a multiplayer session."); return; }
            var t = Match(args != null ? string.Join(" ", args) : null, out var err);
            if (err != null || t.Count != 1) { CommandConsole.LogError("ct_tpto: " + (err ?? "give one player")); return; }
            if (t[0] == Net.LocalPeer) { CommandConsole.LogError("ct_tpto: that is you."); return; }
            if (Net.IsHost) { CommandConsole.Log("ct_tpto: " + HostMove(KTeleport, new[] { Net.LocalPeer }, t[0])); return; }
            Net.Send(new AdminRequestMsg { Kind = KTeleport, Target = t[0] }, Target.Host);
            CommandConsole.Log($"ct_tpto: asked the host to move you next to {NameOf(t[0])}.");
        }

        internal static void CmdPlayers(string[] args)
        {
            if (!Net.Active) { CommandConsole.Log("ct_players: not in a multiplayer session."); return; }
            var wl = WorldLoader.instance;
            foreach (var peer in Net.Peers)
            {
                var p = PlayerRegistry.Get(peer.Id);
                string branch = "-";
                if (p != null && wl != null && p.Level != LevelSpace.NoLevel && LevelChain.TryGetLevel(p.Level, out var ml) && ml != null)
                    branch = LevelChain.FindLevelInfo(wl, ml)?.branch?.id ?? "-";
                var sb = new StringBuilder();
                sb.Append($"#{peer.Id} {EventsConsole.Sanitize(peer.Name)}{(peer.IsHost ? " [host]" : "")}{(peer.IsLocal ? " [you]" : "")}: ");
                sb.Append(p == null ? (peer.InGame ? "in game" : "loading") : (p.Alive ? "alive" : "dead"));
                if (p != null) sb.Append($", level {p.Level}, branch {branch}, height {p.Position.y:F0} m");
                CommandConsole.Log(sb.ToString());
            }
        }

        public static string Describe() => $"admin sent={Sent} applied={Applied}";
    }

    public sealed class AdminMovesModule : CtModule
    {
        public override string Name => "AdminMoves";
        public override int Order => 16;
        public override void Init() => AdminMoves.Init();
    }

    /// <summary>Registers the admin console commands (once per CommandConsole instance).</summary>
    [HarmonyPatch(typeof(CommandConsole), "Awake")]
    internal static class Patch_CommandConsole_Awake_AdminMoves
    {
        private static object _registeredOn;

        private static void Postfix()
        {
            var inst = CommandConsole.instance;
            if (inst == null || ReferenceEquals(inst, _registeredOn)) return;
            _registeredOn = inst;
            try
            {
                CommandConsole.BuildCommand("ct_players", AdminMoves.CmdPlayers).NotCheat().Description("ClimbTogether: players with peer number, alive/dead, level, branch");
                CommandConsole.BuildCommand("ct_respawn", AdminMoves.CmdRespawn).NotCheat().Description("[player|all] (to [player]): ClimbTogether host: respawn dead players now next to you (or a player)");
                CommandConsole.BuildCommand("ct_tp", AdminMoves.CmdTp).NotCheat().Description("[player|all] (to [player]): ClimbTogether host: teleport living players next to you (or a player)");
                CommandConsole.BuildCommand("ct_tpto", AdminMoves.CmdTpTo).NotCheat().Description("[player]: ClimbTogether: teleport yourself next to a player (clients: only if the host allows client cheats)");
            }
            catch (Exception e) { CtLog.Error("[Admin] registering console commands", e); }
        }
    }

    /// <summary>Host → the moved player: respawn (dead) / teleport (alive) next to the anchor player.</summary>
    [NetMessage(MsgIds.PlayersBase + 36, HostOnly = true)]
    public struct AdminMoveMsg : INetMessage
    {
        public byte Kind, Anchor, Slot; public ushort Level; public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteByte(Kind); w.WriteByte(Anchor); w.WriteByte(Slot); w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Kind = r.ReadByte(); Anchor = r.ReadByte(); Slot = r.ReadByte(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    /// <summary>Client → host: ct_tpto (move me next to Target), validated against the host's cheat policy.</summary>
    [NetMessage(MsgIds.PlayersBase + 37, RateLimit = 2)]
    public struct AdminRequestMsg : INetMessage
    {
        public byte Kind, Target;
        public void Write(BitWriter w) { w.WriteByte(Kind); w.WriteByte(Target); }
        public void Read(BitReader r) { Kind = r.ReadByte(); Target = r.ReadByte(); }
    }
}
