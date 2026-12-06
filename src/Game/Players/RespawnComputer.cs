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
    [NetMessage(MsgIds.PlayersBase + 50, RateLimit = 4)]
    public struct ComputerRespawnRequestMsg : INetMessage
    {
        public byte Target; public ushort Level; public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteByte(Target); w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Target = r.ReadByte(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    [NetMessage(MsgIds.PlayersBase + 51, HostOnly = true, RateLimit = 10)]
    public struct ComputerRespawnResultMsg : INetMessage
    {
        public bool Ok; public byte Target; public string Text;
        public void Write(BitWriter w) { w.WriteBool(Ok); w.WriteByte(Target); w.WriteString(Text ?? "", 160); }
        public void Read(BitReader r) { Ok = r.ReadBool(); Target = r.ReadByte(); Text = r.ReadString(160); }
    }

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
        public static int Requests, Granted, Refused, Icons, Respawned;

        public static void Bind(ConfigFile cfg)
        {
            _enabled = cfg.Bind("Rules", "ComputerRespawn", true,
                "Host: living players can respawn dead teammates next to them from any computer (RESPAWN icon on its desktop).");
            _cost = cfg.Bind("Rules", "ComputerRespawnCost", 5,
                "Host: roaches taken from the shared pool for each player respawned at a computer (0 = free).");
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

        private static string LevelName(OS_Computer_Interface pc)
        {
            var ml = pc != null ? pc.GetComponentInParent<M_Level>() : null;
            return ml != null ? $"{ml.name} safe={ml.safeArea}" : "-";
        }

        internal static void AddIcon(OS_Filesystem fs, OS_Manager os)
        {
            if (!Net.Active || fs == null || os == null || fs.desktop == null || fs.filePrefab == null) return;
            if (!RespawnTerminals.ShowsButton(os.worldInterface)) return;
            RespawnTerminals.EnsureTitleBarButton(os);
            try
            {
                if (RespawnTerminals.HasIcon(fs)) return;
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
                var pc = os.worldInterface;
                CtLog.Info($"[Respawn] RESPAWN icon added to computer '{pc?.computerID}' at {info.position} (icon {icon?.name}; level {(pc != null ? LevelSpace.LevelOf(pc.transform) : 0)} {LevelName(pc)})");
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

        private static Vector2 FreeSpot(OS_Folder desktop)
        {
            var files = desktop.subFiles?.Where(f => f != null && f.fileObject != null && f.fileObject.gameObject.activeSelf)
                .Select(f => new KeyValuePair<float, float>(f.position.x, f.position.y)).ToList() ?? new List<KeyValuePair<float, float>>();
            var size = desktop.transform is RectTransform rt ? rt.rect.size : Vector2.zero;
            if (size.x < 100f || size.y < 100f) size = new Vector2(396f, 257f);
            RespawnButtonMath.IconSpot(files, size.x, size.y, out float x, out float y);
            return new Vector2(x, y);
        }

        internal static bool BeforeOpenFile(OS_File file)
        {
            if (file == null || file.fileInfo == null || file.fileInfo.data != FileTag) return true;
            try { OS_Manager.soundPlayer?.PlaySound("os:click"); } catch { }
            ShowMenu();
            return false;
        }

        private static List<NetPlayer> DeadTeammates()
            => PlayerRegistry.All.Where(p => p != null && !p.IsLocal && !p.Alive && Net.GetPeer(p.Peer) != null).OrderBy(p => p.Peer).ToList();

        private static string NameOf(byte peer) => AdminMoves.NameOf(peer);
        private static string DisplayName(NetPlayer p) => p == null ? "?" : p.Name ?? NameOf(p.Peer);

        internal static void OpenMenu()
        {
            try { OS_Manager.soundPlayer?.PlaySound("os:click"); } catch { }
            ShowMenu();
        }

        private static void ShowMenu()
        {
            var os = OS_Manager.activeComputer;
            if (os == null || os.messageManager == null) return;
            var dead = DeadTeammates();
            var packet = new Message_Manager.Message_Packet { type = "default", screenPos = Vector2.zero, closeText = "Close" };
            var sb = new StringBuilder("RESPAWN TERMINAL\n\n");
            if (!Enabled) sb.Append("Respawning from computers is turned off by the host.");
            else if (dead.Count == 0) sb.Append("No dead teammates.");
            else
            {
                int cost = Cost, pool = CL_GameManager.runRoaches;
                sb.Append("Dead: ").Append(string.Join(", ", dead.Select(DisplayName))).Append("\n\n");
                sb.Append(dead.Count > 1 ? "Respawn them next to you?\n" : $"Respawn <b>{DisplayName(dead[0])}</b> next to you?\n");
                sb.Append(RespawnButtonMath.CostLine(dead.Count, pool, cost).Replace("\nNot enough roaches", "\n<color=red>Not enough roaches</color>"));
                packet.aText = dead.Count > 1 ? "Respawn all" : "Respawn";
                packet.optionAFunction = () => Defer(() => Request(RespawnButtonMath.AllTargets));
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

        private static void Defer(Action a) => Plugin.Instance.StartCoroutine(NextFrame(a));
        private static IEnumerator NextFrame(Action a) { yield return null; try { a(); } catch (Exception e) { CtLog.Warn("[Respawn] " + e.Message); } }

        internal static string Request(byte target)
        {
            var os = OS_Manager.activeComputer;
            var pc = os != null ? os.worldInterface : NearestComputer(ENT_Player.playerObject != null ? ENT_Player.playerObject.transform.position : Vector3.zero, 8f);
            if (pc == null) return "not at a computer";
            ushort level = LevelSpace.LevelOf(pc.transform);
            if (level == LevelSpace.NoLevel) level = LevelSpace.ToLocal(pc.transform.position, out _);
            var msg = new ComputerRespawnRequestMsg { Target = target, Level = level, LocalPos = LevelSpace.ToLocal(level, pc.transform.position) };
            Requests++;
            string whom = target == RespawnButtonMath.AllTargets ? "every dead teammate" : NameOf(target);
            CtLog.Info($"[Respawn] asking the host to respawn {whom} at computer '{pc.computerID}' (level {level})");
            if (Net.IsHost) HandleRequest(msg, Net.LocalPeer);
            else
            {
                Net.Send(msg, Target.Host);
                ShowText($"Request sent: respawning {whom}...");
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
            Vector3 spot = m.LocalPos;
            if (m.Level == LevelSpace.NoLevel || LevelSpace.TryToWorld(m.Level, m.LocalPos, out spot))
            {
                pc = NearestComputer(spot, 2f);
                if (pc != null && requester != null) dist = Vector3.Distance(requester.Position, pc.transform.position);
            }
            bool terminal = pc != null && RespawnTerminals.ShowsButton(pc);
            var dead = new List<RespawnButtonMath.DeadMate>();
            foreach (var peer in Net.Peers)
            {
                if (peer.Id == sender || !DeathFlow.IsHostDead(peer.Id)) continue;
                bool busy = _busy.TryGetValue(peer.Id, out float since) && Time.unscaledTime - since < BusySeconds;
                dead.Add(new RespawnButtonMath.DeadMate(peer.Id, DeathFlow.HostDeadSeconds(peer.Id), busy));
            }
            int cost = Cost, pool = CL_GameManager.runRoaches;
            byte only = m.Target;
            var plan = RespawnButtonMath.PlanPress(Enabled, DeathFlow.GameOverRan, alive, dist, MaxDistance, terminal, dead, pool, cost, only);
            string who = NameOf(sender);
            string whom = m.Target == RespawnButtonMath.AllTargets ? "every dead teammate" : NameOf(m.Target);
            if (!plan.Ok)
            {
                Refused++;
                string text = $"Cannot respawn: {RespawnButtonMath.Describe(plan.Refusal, cost)}."
                            + (plan.Refusal == RespawnButtonMath.Refusal.CannotAfford ? $" The team has {pool}." : "");
                CtLog.Info($"[Respawn] {who} pressed RESPAWN for {whom} at level {m.Level} (computer '{pc?.computerID}'): refused ({plan.Refusal}, distance {dist:0.0} m, dead {dead.Count}, pool {pool}, cost {cost})");
                Reply(sender, false, m.Target, text);
                return;
            }

            if (plan.TotalCost > 0) CL_GameManager.AddRoaches(-plan.TotalCost);
            foreach (var peer in plan.Respawn) _busy[peer] = Time.unscaledTime;
            Granted++;
            Respawned += plan.Respawn.Count;
            string moved = AdminMoves.HostMove(AdminMoves.KRespawn, plan.Respawn, sender);
            string names = string.Join(", ", plan.Respawn.Select(p => PlayerRegistry.Get(p)?.Name ?? NameOf(p)));
            string unpaid = plan.Unpaid.Count > 0 ? $" Not enough roaches for {string.Join(", ", plan.Unpaid.Select(p => PlayerRegistry.Get(p)?.Name ?? NameOf(p)))}." : "";
            CtLog.Info($"[Respawn] {who} pressed RESPAWN at computer '{pc.computerID}' (level {LevelSpace.LevelOf(pc.transform)} {LevelName(pc)}, {dist:0.0} m): {moved}; "
                     + $"cost {plan.TotalCost} ({cost} each), pool {pool} -> {CL_GameManager.runRoaches}"
                     + (plan.Unpaid.Count > 0 ? $"; not paid for: {string.Join(", ", plan.Unpaid.Select(NameOf))}" : ""));
            ChatFeed.BroadcastSystem($"{requester?.Name ?? who} respawned {names} at a computer" + (plan.TotalCost > 0 ? $" ({plan.TotalCost} roaches)" : ""));
            Reply(sender, true, m.Target, $"Respawning {names} next to you." + (plan.TotalCost > 0 ? $" {plan.TotalCost} roaches paid." : "") + unpaid);
        }

        private static void Reply(byte peer, bool ok, byte target, string text)
        {
            var r = new ComputerRespawnResultMsg { Ok = ok, Target = target, Text = text };
            if (peer == Net.LocalPeer) OnResult(r, new MessageContext(NetConst.HostPeer, Net.Time, Delivery.Reliable));
            else Net.Send(in r, Target.ToPeer(peer));
        }

        internal static void OnRespawned(byte peer) => _busy.Remove(peer);
        internal static void OnPeerLeft(byte peer) => _busy.Remove(peer);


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


        internal static string DevList()
        {
            var me = ENT_Player.playerObject;
            var pc = me != null ? NearestComputer(me.transform.position, 30f) : null;
            return $"enabled={Enabled} cost={Cost} pool={CL_GameManager.runRoaches} dead=[{string.Join(",", DeadTeammates().Select(p => p.ToString()))}] "
                 + $"nearest computer={(pc != null ? $"'{pc.computerID}' {Vector3.Distance(pc.transform.position, me.transform.position):0.0} m terminal={RespawnTerminals.ShowsButton(pc)} breakroom={IsBreakroomComputer(pc)} level={LevelSpace.LevelOf(pc.transform)}" : "none")} "
                 + $"active={(OS_Manager.activeComputer != null)}";
        }

        internal static string DevRequest(byte peer) => Request(peer);

        internal static string DevUseNearestComputer(ENT_Player p, bool anyKind = false, string id = null)
        {
            if (p == null) return "no player";
            OS_Computer_Interface best = null; float bd = float.MaxValue;
            foreach (var pc in UnityEngine.Object.FindObjectsByType<OS_Computer_Interface>(FindObjectsSortMode.None))
            {
                if (pc == null || !pc.isActiveAndEnabled || !(anyKind ? RespawnTerminals.ShowsButton(pc) : IsBreakroomComputer(pc))) continue;
                if (id != null && (pc.computerID == null || pc.computerID.IndexOf(id, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                float d = (pc.transform.position - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = pc; }
            }
            if (best == null) return anyKind ? "no terminal loaded" : "no break-room computer loaded";
            var stand = best.playerPosition != null ? best.playerPosition.position : best.transform.position + best.transform.forward;
            p.Teleport(stand + Vector3.up * 0.1f);
            Plugin.Instance.StartCoroutine(ActivateLater(best));
            return $"teleported to computer '{best.computerID}' (level {LevelSpace.LevelOf(best.transform)} {LevelName(best)}), activating";
        }

        private static IEnumerator ActivateLater(OS_Computer_Interface pc)
        {
            yield return new WaitForSecondsRealtime(1f);
            try { pc.ActivateComputer(); CtLog.Info("[Respawn] dev: computer activated: " + (OS_Manager.activeComputer != null)); }
            catch (Exception e) { CtLog.Warn("[Respawn] dev: activate: " + e.Message); }
        }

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

        public static string Describe() => $"respawn button {(Enabled ? "on" : "off")} cost={Cost} icons={Icons} (+{RespawnTerminals.Ensured} on activation) titleButtons={RespawnTerminals.TitleButtons} req={Requests} granted={Granted} respawned={Respawned} refused={Refused} method={CtConfig.EffectiveRespawnMethod}";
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
