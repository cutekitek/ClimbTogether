using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BepInEx.Configuration;
using ClimbTogether.Game.Economy;
using ClimbTogether.Networking;
using ClimbTogether.UI;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>Requester → host: respawn <see cref="Target"/> at the break-room computer the requester is using.</summary>
    [NetMessage(MsgIds.EconomyBase + 9, RateLimit = 4)]
    public struct ComputerRespawnRequestMsg : INetMessage
    {
        public byte Target; public ushort Level; public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteByte(Target); w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Target = r.ReadByte(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    /// <summary>Host → requester: the outcome of a <see cref="ComputerRespawnRequestMsg"/>.</summary>
    [NetMessage(MsgIds.EconomyBase + 10, HostOnly = true, RateLimit = 10)]
    public struct ComputerRespawnResultMsg : INetMessage
    {
        public bool Ok; public byte Target; public string Text;
        public void Write(BitWriter w) { w.WriteBool(Ok); w.WriteByte(Target); w.WriteString(Text ?? "", 160); }
        public void Read(BitReader r) { Ok = r.ReadBool(); Target = r.ReadByte(); Text = r.ReadString(160); }
    }

    /// <summary>
    /// Respawning dead teammates from a break-room computer.
    /// <list type="bullet">
    /// <item>UI: in a session every computer (OS_Computer_Interface) that stands in a break room (<c>M_Level.safeArea</c>)
    ///   gets a "RESPAWN" desktop icon when its OS starts (OS_Filesystem.Initialize postfix). Opening it shows the
    ///   game's own OS message box: the dead teammates, the cost and the shared roach pool, with RESPAWN / NEXT / CLOSE.</item>
    /// <item>Request: <see cref="ComputerRespawnRequestMsg"/> (target, computer level + level-local position) to the host.</item>
    /// <item>Host rule (<see cref="EconomyMath.CheckRespawn"/>): computer respawns enabled (<c>[Rules] ComputerRespawn</c>);
    ///   no game over; the requester is alive and within <see cref="MaxDistance"/> m of a computer that the host finds at
    ///   that spot in a break-room level; the target is connected, dead in the host's dead set and not already being
    ///   respawned from a computer; the shared pool holds the cost (<c>[Rules] ComputerRespawnCost</c>, default 5 roaches,
    ///   0 = free). No other limit: every dead teammate can be brought back at every break-room computer as long as the
    ///   team can pay.</item>
    /// <item>Effect: the host takes the cost from the shared pool, marks the target as assigned (no automatic
    ///   assignment meanwhile) and sends the normal <see cref="RespawnAssignMsg"/> with the computer's level: the target's
    ///   machine waits for its killcam and for that room to be active, then respawns in front of one of the room's
    ///   machines on the floor (<see cref="Breakrooms.SpawnPoint"/>), exactly as the automatic break-room respawn does.</item>
    /// </list>
    /// The automatic respawn on reaching a break room (RespawnRule / DeathFlow) is unchanged.
    /// </summary>
    internal static class RespawnComputer
    {
        public const float MaxDistance = 6f;
        public const float BusySeconds = 30f;
        internal const string FileTag = "ct-respawn";

        private static ConfigEntry<bool> _enabled;
        private static ConfigEntry<int> _cost;
        private static bool _clientEnabled = true;
        private static int _clientCost = 5;
        private static readonly Dictionary<byte, float> _busy = new Dictionary<byte, float>();
        public static int Requests, Granted, Refused, Icons;

        public static void Bind(ConfigFile cfg)
        {
            _enabled = cfg.Bind("Rules", "ComputerRespawn", true,
                "Host: living players can respawn dead teammates from a break-room computer (RESPAWN icon on its desktop).");
            _cost = cfg.Bind("Rules", "ComputerRespawnCost", 5,
                "Host: roaches taken from the shared pool for each computer respawn (0 = free).");
        }

        public static void Init()
        {
            Net.On<ComputerRespawnRequestMsg>(OnRequest);
            Net.On<ComputerRespawnResultMsg>(OnResult);
        }

        public static bool Enabled => !Net.Active ? false : Net.IsHost ? (_enabled == null || _enabled.Value) : _clientEnabled;
        public static int Cost => Net.IsHost || !Net.Active ? Mathf.Clamp(_cost != null ? _cost.Value : 5, 0, 999) : _clientCost;
        internal static void OnState(bool enabled, int cost) { _clientEnabled = enabled; _clientCost = cost; }
        internal static void Reset() { _busy.Clear(); _clientEnabled = true; _clientCost = 5; }

        // ================================================================== computers

        internal static bool IsBreakroomComputer(OS_Computer_Interface pc)
        {
            if (pc == null) return false;
            var ml = pc.GetComponentInParent<M_Level>();
            if (ml == null)
            {
                ushort id = LevelSpace.LevelOf(pc.transform);
                if (LevelSpace.TryGetLevel(id, out var root)) ml = root.GetComponent<M_Level>();
            }
            return ml != null && ml.safeArea;
        }

        /// <summary>OS_Filesystem.Initialize postfix: add the RESPAWN icon to a break-room computer's desktop.</summary>
        internal static void AddIcon(OS_Filesystem fs, OS_Manager os)
        {
            if (!Net.Active || fs == null || os == null || fs.desktop == null || fs.filePrefab == null) return;
            if (!IsBreakroomComputer(os.worldInterface)) return;
            try
            {
                if (fs.desktop.subFiles != null && fs.desktop.subFiles.Any(f => f != null && f.data == FileTag)) return;
                var icon = PickIcon(fs);
                var info = new OS_Filesystem.FileInfo
                {
                    name = "RESPAWN",
                    type = OS_Filesystem.FileInfo.fileType.program,
                    data = FileTag,
                    useCustomFiletype = true,
                    canMove = true,
                    icon = icon?.icon,
                    openIcon = icon?.openIcon ?? icon?.icon,
                    position = FreeSpot(fs.desktop),
                };
                fs.CreateFile(info, fs.desktop);
                Icons++;
                CtLog.Info($"[Respawn] RESPAWN icon added to computer '{os.worldInterface?.computerID}' at {info.position} (icon {icon?.name})");
            }
            catch (Exception e) { CtLog.Warn("[Respawn] adding the desktop icon: " + e.Message); }
        }

        private static OS_Filesystem.IconType PickIcon(OS_Filesystem fs)
        {
            if (fs.icons == null || fs.icons.Count == 0) return null;
            foreach (var want in new[] { "program", "app", "exe", "application", "disk" })
                foreach (var i in fs.icons) if (i != null && i.icon != null && string.Equals(i.name, want, StringComparison.OrdinalIgnoreCase)) return i;
            return fs.icons.FirstOrDefault(i => i != null && i.icon != null);
        }

        /// <summary>
        /// Desktop icons are placed absolutely by FileInfo.position (anchored from the top: y is negative downward). The
        /// icon goes under the shortest column (the one whose lowest icon is highest), one icon spacing lower, so it
        /// stays on screen (the main column of the break-room desktop already reaches the bottom edge).
        /// </summary>
        private static Vector2 FreeSpot(OS_Folder desktop)
        {
            var files = desktop.subFiles?.Where(f => f != null && f.fileObject != null).Select(f => f.position).ToList() ?? new List<Vector2>();
            if (files.Count == 0) return new Vector2(-64f, -64f);
            var columns = files.GroupBy(p => Mathf.Round(p.x / 20f)).Select(g => g.ToList()).ToList();
            float step = 50f;
            foreach (var c in columns)
            {
                var ys = c.Select(p => p.y).OrderBy(y => y).ToList();
                for (int i = 1; i < ys.Count; i++) { float g = ys[i] - ys[i - 1]; if (g > 10f && g < step) step = g; }
            }
            var best = columns.OrderByDescending(c => c.Min(p => p.y)).First();
            return new Vector2(best[0].x, best.Min(p => p.y) - step);
        }

        /// <summary>OS_File.OpenFile prefix: the RESPAWN icon opens the respawn dialog instead of a window.</summary>
        internal static bool BeforeOpenFile(OS_File file)
        {
            if (file == null || file.fileInfo == null || file.fileInfo.data != FileTag) return true;
            try { OS_Manager.soundPlayer?.PlaySound("os:click"); } catch { }
            ShowMenu(0);
            return false;
        }

        private static List<NetPlayer> DeadTeammates()
            => PlayerRegistry.All.Where(p => p != null && !p.IsLocal && !p.Alive && Net.GetPeer(p.Peer) != null).OrderBy(p => p.Peer).ToList();

        private static string NameOf(byte peer) => AdminMoves.NameOf(peer);

        private static void ShowMenu(int index)
        {
            var os = OS_Manager.activeComputer;
            if (os == null || os.messageManager == null) return;
            var dead = DeadTeammates();
            var packet = new Message_Manager.Message_Packet { type = "default", screenPos = Vector2.zero };
            var sb = new StringBuilder("RESPAWN TERMINAL\n\n");
            if (!Enabled)
            {
                sb.Append("Respawning from computers is turned off by the host.");
                packet.closeText = "Close";
            }
            else if (dead.Count == 0)
            {
                sb.Append("All teammates are alive.");
                packet.closeText = "Close";
            }
            else
            {
                index = ((index % dead.Count) + dead.Count) % dead.Count;
                var target = dead[index];
                int cost = Cost, pool = CL_GameManager.runRoaches;
                sb.Append("Dead: ").Append(string.Join(", ", dead.Select(d => d.Name ?? NameOf(d.Peer)))).Append("\n\n");
                sb.Append("Respawn <b>").Append(target.Name ?? NameOf(target.Peer)).Append("</b> in this break room?\n");
                sb.Append(cost > 0 ? $"Cost: {cost} roaches (team has {pool})" : "Free");
                if (cost > pool) sb.Append("\n<color=red>Not enough roaches</color>");
                byte peer = target.Peer;
                packet.aText = "Respawn";
                packet.optionAFunction = () => Defer(() => Request(peer));
                if (dead.Count > 1) { packet.closeText = "Next"; int next = index + 1; packet.closeFunction = () => Defer(() => ShowMenu(next)); }
                else packet.closeText = "Close";
            }
            sb.Append($"\n\n<size=80%>Roach income x{RoachIncome.CurrentMultiplierText} ({RoachIncome.Players} players)</size>");
            packet.message = sb.ToString();
            os.messageManager.CreateMessage(packet);
        }

        private static void ShowText(string text)
        {
            var os = OS_Manager.activeComputer;
            if (os == null || os.messageManager == null || os.messageManager.showingMessage) return;
            os.messageManager.CreateMessage(new Message_Manager.Message_Packet { type = "default", screenPos = Vector2.zero, closeText = "OK", message = "RESPAWN TERMINAL\n\n" + text });
        }

        /// <summary>A message's callback runs before the message closes its blocker: open the next one a frame later.</summary>
        private static void Defer(Action a) => Plugin.Instance.StartCoroutine(NextFrame(a));
        private static IEnumerator NextFrame(Action a) { yield return null; try { a(); } catch (Exception e) { CtLog.Warn("[Respawn] " + e.Message); } }

        /// <summary>Local: ask the host to respawn <paramref name="target"/> at the computer in use.</summary>
        internal static string Request(byte target)
        {
            var os = OS_Manager.activeComputer;
            var pc = os != null ? os.worldInterface : NearestComputer(ENT_Player.playerObject != null ? ENT_Player.playerObject.transform.position : Vector3.zero, 8f);
            if (pc == null) return "not at a computer";
            ushort level = LevelSpace.LevelOf(pc.transform);
            if (level == LevelSpace.NoLevel) level = LevelSpace.ToLocal(pc.transform.position, out _);
            var msg = new ComputerRespawnRequestMsg { Target = target, Level = level, LocalPos = LevelSpace.ToLocal(level, pc.transform.position) };
            Requests++;
            CtLog.Info($"[Respawn] asking the host to respawn {NameOf(target)} at computer '{pc.computerID}' (level {level})");
            if (Net.IsHost) HandleRequest(msg, Net.LocalPeer);
            else
            {
                Net.Send(msg, Target.Host);
                ShowText($"Request sent: respawning {NameOf(target)}...");
            }
            return "requested";
        }

        internal static OS_Computer_Interface NearestComputer(Vector3 pos, float radius)
        {
            OS_Computer_Interface best = null; float bd = radius * radius;
            foreach (var pc in UnityEngine.Object.FindObjectsByType<OS_Computer_Interface>(FindObjectsSortMode.None))
            {
                if (pc == null || !pc.isActiveAndEnabled) continue;
                float d = (pc.transform.position - pos).sqrMagnitude;
                if (d < bd) { bd = d; best = pc; }
            }
            return best;
        }

        // ================================================================== host

        private static void OnRequest(ComputerRespawnRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || ctx.Sender >= NetConst.MaxPlayers) return;
            HandleRequest(m, ctx.Sender);
        }

        private static void HandleRequest(ComputerRespawnRequestMsg m, byte sender)
        {
            var requester = PlayerRegistry.Get(sender);
            bool alive = requester != null && requester.Alive && !DeathFlow.IsHostDead(sender);
            OS_Computer_Interface pc = null;
            float dist = float.PositiveInfinity;
            if (LevelSpace.TryToWorld(m.Level, m.LocalPos, out var spot))
            {
                pc = NearestComputer(spot, 2f);
                if (pc != null && requester != null) dist = Vector3.Distance(requester.Position, pc.transform.position);
            }
            bool inBreakroom = pc != null && IsBreakroomComputer(pc);
            var target = PlayerRegistry.Get(m.Target);
            bool known = target != null && Net.GetPeer(m.Target) != null;
            bool dead = known && DeathFlow.IsHostDead(m.Target);
            bool busy = _busy.TryGetValue(m.Target, out float since) && Time.unscaledTime - since < BusySeconds;
            int cost = Cost, pool = CL_GameManager.runRoaches;
            var why = EconomyMath.CheckRespawn(Enabled, alive, dist, MaxDistance, inBreakroom, known, dead, m.Target == sender,
                                               pool, cost, DeathFlow.GameOverRan, busy);
            string who = NameOf(sender), whom = NameOf(m.Target);
            if (why != EconomyMath.RespawnRefusal.None)
            {
                Refused++;
                string text = $"Cannot respawn {whom}: {EconomyMath.Describe(why, cost)}.";
                CtLog.Info($"[Respawn] {who} asked to respawn {whom} at level {m.Level}: refused ({why}, distance {dist:0.0} m, pool {pool}, cost {cost})");
                Reply(sender, false, m.Target, text);
                return;
            }

            // the spot: the computer's break room, picked like the automatic break-room respawn
            ushort level = LevelSpace.LevelOf(pc.transform);
            if (level == LevelSpace.NoLevel) level = m.Level;
            var ml = LevelSpace.TryGetLevel(level, out var root) ? root.GetComponent<M_Level>() : pc.GetComponentInParent<M_Level>();
            Vector3 world = pc.transform.position; float yaw = 0f;
            if (ml != null) { world = Breakrooms.SpawnPoint(ml, out var anchor); if (anchor != null) yaw = anchor.eulerAngles.y + 180f; }
            if (cost > 0) CL_GameManager.AddRoaches(-cost);
            _busy[m.Target] = Time.unscaledTime;
            Granted++;
            DeathFlow.MarkAdminRespawn(m.Target);
            var assign = new RespawnAssignMsg { Level = level, LocalPos = LevelSpace.ToLocal(level, world), Yaw = yaw };
            if (m.Target == Net.LocalPeer) DeathFlow.OnRespawnAssign(assign, new MessageContext(NetConst.HostPeer, Net.Time, Delivery.Reliable));
            else Net.Send(in assign, Target.ToPeer(m.Target), Delivery.Reliable);
            CtLog.Info($"[Respawn] {who} respawns {whom} at the computer '{pc.computerID}' in breakroom level {level} ({(ml != null ? ml.name : "?")}), spot {world}, cost {cost}, pool {pool} -> {CL_GameManager.runRoaches}");
            ChatFeed.BroadcastSystem($"{requester?.Name ?? who} respawned {target?.Name ?? whom} at a break-room computer" + (cost > 0 ? $" ({cost} roaches)" : ""));
            Reply(sender, true, m.Target, $"Respawning {whom} in this break room." + (cost > 0 ? $" {cost} roaches paid." : ""));
        }

        private static void Reply(byte peer, bool ok, byte target, string text)
        {
            var r = new ComputerRespawnResultMsg { Ok = ok, Target = target, Text = text };
            if (peer == Net.LocalPeer) OnResult(r, new MessageContext(NetConst.HostPeer, Net.Time, Delivery.Reliable));
            else Net.Send(in r, Target.ToPeer(peer));
        }

        internal static void OnRespawned(byte peer) => _busy.Remove(peer);
        internal static void OnPeerLeft(byte peer) => _busy.Remove(peer);

        // ================================================================== requester

        private static void OnResult(ComputerRespawnResultMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            CtLog.Info($"[Respawn] host: {(m.Ok ? "granted" : "refused")}: {m.Text}");
            if (OS_Manager.activeComputer != null) Plugin.Instance.StartCoroutine(ShowWhenFree(m.Text));
            else if (m.Ok) Toasts.Show(m.Text); else Toasts.Error(m.Text);
        }

        private static IEnumerator ShowWhenFree(string text)
        {
            for (int i = 0; i < 300; i++)
            {
                var os = OS_Manager.activeComputer;
                if (os == null) { Toasts.Show(text); yield break; }
                if (os.messageManager != null && !os.messageManager.showingMessage) { ShowText(text); yield break; }
                yield return null;
            }
        }

        // ================================================================== dev

        internal static string DevList()
        {
            var me = ENT_Player.playerObject;
            var pc = me != null ? NearestComputer(me.transform.position, 30f) : null;
            return $"enabled={Enabled} cost={Cost} pool={CL_GameManager.runRoaches} dead=[{string.Join(",", DeadTeammates().Select(p => p.ToString()))}] "
                 + $"nearest computer={(pc != null ? $"'{pc.computerID}' {Vector3.Distance(pc.transform.position, me.transform.position):0.0} m breakroom={IsBreakroomComputer(pc)} level={LevelSpace.LevelOf(pc.transform)}" : "none")} "
                 + $"active={(OS_Manager.activeComputer != null)}";
        }

        internal static string DevRequest(byte peer) => Request(peer);

        internal static string DevUseNearestComputer(ENT_Player p)
        {
            if (p == null) return "no player";
            OS_Computer_Interface best = null; float bd = float.MaxValue;
            foreach (var pc in UnityEngine.Object.FindObjectsByType<OS_Computer_Interface>(FindObjectsSortMode.None))
            {
                if (pc == null || !pc.isActiveAndEnabled || !IsBreakroomComputer(pc)) continue;
                float d = (pc.transform.position - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = pc; }
            }
            if (best == null) return "no break-room computer loaded";
            var stand = best.playerPosition != null ? best.playerPosition.position : best.transform.position + best.transform.forward;
            p.Teleport(stand + Vector3.up * 0.1f);
            Plugin.Instance.StartCoroutine(ActivateLater(best));
            return $"teleported to computer '{best.computerID}' (level {LevelSpace.LevelOf(best.transform)}), activating";
        }

        private static IEnumerator ActivateLater(OS_Computer_Interface pc)
        {
            yield return new WaitForSecondsRealtime(1f);
            try { pc.ActivateComputer(); CtLog.Info("[Respawn] dev: computer activated: " + (OS_Manager.activeComputer != null)); }
            catch (Exception e) { CtLog.Warn("[Respawn] dev: activate: " + e.Message); }
        }

        /// <summary>Dev: open the RESPAWN icon of the active computer (or press a button of the open message).</summary>
        internal static string DevOpenApp(string button = null)
        {
            var os = OS_Manager.activeComputer;
            if (os == null) return "no active computer";
            if (button != null)
            {
                var msg = os.messageManager != null ? os.messageManager.GetComponentsInChildren<Message>(false).LastOrDefault() : null;
                if (msg == null) return "no message open";
                string text = msg.textObject != null ? msg.textObject.text : "";
                if (button == "a") msg.OptionA(""); else msg.CloseMessage("");
                return $"pressed {(button == "a" ? "option A" : "close")} on: {text.Replace("\n", " | ")}";
            }
            var fs = os.GetFilesystem();
            var file = fs?.desktop?.subFiles?.FirstOrDefault(f => f != null && f.data == FileTag);
            if (file == null || file.fileObject == null)
                return "no RESPAWN icon; desktop: " + string.Join(", ", fs?.desktop?.subFiles?.Where(f => f != null).Select(f => $"{f.name}@{f.position}") ?? new string[0]);
            file.fileObject.OpenFile();
            var shown = os.messageManager != null ? os.messageManager.GetComponentsInChildren<Message>(false).LastOrDefault() : null;
            return "opened RESPAWN; message: " + (shown != null && shown.textObject != null ? shown.textObject.text.Replace("\n", " | ") : "(none yet)")
                 + "; icons: " + string.Join(", ", fs.desktop.subFiles.Where(f => f != null).Select(f => $"{f.name}@{f.position}"));
        }

        public static string Describe() => $"computer respawn {(Enabled ? "on" : "off")} cost={Cost} icons={Icons} req={Requests} granted={Granted} refused={Refused}";
    }

    [HarmonyPatch(typeof(OS_Filesystem), nameof(OS_Filesystem.Initialize))]
    internal static class Patch_OS_Filesystem_Initialize_RespawnIcon
    {
        private static void Postfix(OS_Filesystem __instance, OS_Manager o) => RespawnComputer.AddIcon(__instance, o);
    }

    [HarmonyPatch(typeof(OS_File), nameof(OS_File.OpenFile))]
    internal static class Patch_OS_File_OpenFile_Respawn
    {
        private static bool Prefix(OS_File __instance) => !Net.Active || RespawnComputer.BeforeOpenFile(__instance);
    }

}
