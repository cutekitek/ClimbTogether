using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{

    [NetMessage(MsgIds.PlayersBase + 44, RateLimit = 120)]
    public struct PlayerStateChunkMsg : INetMessage
    {
        public byte Kind; public uint Transfer; public ushort Index, Count; public byte[] Data;
        public void Write(BitWriter w) { w.WriteByte(Kind); w.WriteVarUInt(Transfer); w.WriteVarUInt(Index); w.WriteVarUInt(Count); w.WriteBlob(Data); }
        public void Read(BitReader r) { Kind = r.ReadByte(); Transfer = r.ReadVarUInt(); Index = (ushort)r.ReadVarUInt(); Count = (ushort)r.ReadVarUInt(); Data = r.ReadBlob(Chunker.DefaultChunkSize); }
    }

    [NetMessage(MsgIds.PlayersBase + 45, RateLimit = 10)]
    public struct PlayerRestoredMsg : INetMessage
    {
        public uint RunId; public byte Mode; public bool Applied; public string Note;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); w.WriteByte(Mode); w.WriteBool(Applied); w.WriteString(Note ?? "", 200); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Mode = r.ReadByte(); Applied = r.ReadBool(); Note = r.ReadString(200); }
    }


    public sealed class RejoinModule : CtModule
    {
        public override string Name => "Rejoin";
        public override int Order => 12;

        public override void Init()
        {
            Rejoin.Bind();
            Net.On<PlayerStateChunkMsg>(Rejoin.OnChunk);
            Net.On<PlayerRestoredMsg>(Rejoin.OnRestored);
            Net.On<WorldReadyMsg>(Rejoin.OnWorldReady);
            Net.On<DiedMsg>(Rejoin.OnDied);
            Net.On<RespawnedMsg>(Rejoin.OnRespawned);
        }

        public override void Update() => Rejoin.Tick();
        public override void OnSceneLoaded(string sceneName) => Rejoin.OnSceneLoaded(sceneName);
        public override void OnSessionStarted() => Rejoin.ResetAll();
        public override void OnSessionEnded(string reason) => Rejoin.ResetAll();
        public override void OnPeerLeft(NetPeerInfo peer) => Rejoin.OnPeerLeft(peer);
    }

    public static class Rejoin
    {
        public const byte KindReport = 0, KindRestore = 1;
        private const float MaxStepDown = 2f;
        public const byte ModeFresh = 0, ModeRejoin = 1, ModeContinue = 2;
        private const int ChunkBytes = 12 * 1024;

        private static ConfigEntry<bool> _enabled, _newcomersJoinTeam, _pauseOnDisconnect;
        public static bool Enabled => _enabled == null || _enabled.Value;
        public static bool PauseOnDisconnect => _pauseOnDisconnect == null || _pauseOnDisconnect.Value;
        internal static bool Settled;

        public static readonly PlayerRecordBook Book = new PlayerRecordBook();
        private static uint _bookRun = uint.MaxValue;
        private static readonly Dictionary<byte, ChunkAssembler> _hostAsm = new Dictionary<byte, ChunkAssembler>();
        internal static List<PlayerRecord> PendingContinueRecords;
        private static float _pendingTravel;
        public static int RestoresSent, ReportsAccepted, ReportsFrozen;

        private static uint _transfer, _reportSeq;
        private static bool _reporting;
        private static string _lastSig = "";
        private static float _nextCheck, _lastFullAt = -100f, _lastHeaderAt = -100f, _dirtySince = -1f;

        private static readonly ChunkAssembler _clientAsm = new ChunkAssembler { MaxChunkSize = Chunker.DefaultChunkSize };
        private static PlayerRecord _pending;
        private static byte _pendingMode;
        private static bool _flagsRestored;
        private static uint _pendingRun;
        private static float _pendingSince;
        public static string LastRestore = "-";

        private static float _guardUntil, _guardOffset;
        private static Vector3 _guardPos, _guardLast;
        private static Quaternion _guardRot;
        private static int _guardFixes;
        internal const string DeathType = "rejoin";
        internal static bool Restoring, Capturing;
        private const float GuardSeconds = 4f, GuardRadius = 6f;

        internal static void Bind()
        {
            _enabled = ConfigKeys.Bind(ConfigKeys.Rules, "RestorePlayers", true,
                "Host: remember every player's state (items, perks, health, place, alive/dead) for the whole run and give it back when they rejoin after a crash or disconnect.");
            _pauseOnDisconnect = ConfigKeys.Bind(ConfigKeys.Rules, "PauseOnDisconnect", true,
                "Host: when a player disconnects from a running run, pause the game for everyone until they reconnect. The host can press P to continue without them; they then rejoin as dead and spectate until the normal respawn rules bring them back.");
            _newcomersJoinTeam = ConfigKeys.Bind(ConfigKeys.Rules, "NewcomersJoinTeam", true,
                "Host: a player joining a running run for the first time starts next to a living teammate instead of the start pad.");
        }

        internal static string KeyOf(NetPeerInfo p) => p == null ? "" : PlayerIdentity.KeyFor(p.SteamId, p.Name);
        internal static string KeyOf(byte peer) => KeyOf(Net.GetPeer(peer));

        internal static void ResetAll()
        {
            Book.Clear(); _bookRun = uint.MaxValue; _hostAsm.Clear();
            ResetLocal();
        }

        private static void ResetLocal()
        {
            _reporting = false; _lastSig = ""; _dirtySince = -1f; _lastFullAt = -100f; _lastHeaderAt = -100f;
            _pending = null; _clientAsm.Reset(); _guardUntil = 0f; Restoring = false; Settled = false;
        }

        internal static void OnSceneLoaded(string sceneName)
        {
            ResetLocal();
            _shieldWaiting = Net.IsClient && RunLifecycle.ClientConfig != null && sceneName != NetScene.Menu;
            _shieldSince = Time.unscaledTime; _shieldUntil = 0f; _shieldBlocks = 0;
        }

        private static bool _shieldWaiting;
        private static float _shieldSince, _shieldUntil;
        private static int _shieldBlocks;
        private const float ShieldMax = 90f;

        internal static bool Shielded =>
            (_shieldWaiting && Time.unscaledTime - _shieldSince < ShieldMax) || Time.unscaledTime < _shieldUntil;

        private static void EndShield(float grace)
        {
            if (!_shieldWaiting && _shieldUntil <= 0f) return;
            _shieldWaiting = false;
            _shieldUntil = grace > 0f ? Time.unscaledTime + grace : 0f;
            CtLog.Info($"[Rejoin] join shield ends in {grace:0.#} s ({_shieldBlocks} deaths blocked while the player was being placed)");
        }

        internal static bool AllowKill(string type)
        {
            if (!Shielded) return true;
            if (_shieldBlocks++ < 5) CtLog.Info($"[Rejoin] death '{type}' blocked: the player is still being placed (join shield)");
            return false;
        }


        private static uint HostRun => RunLifecycle.RunId;

        private static void HostCheckRun()
        {
            if (_bookRun == HostRun) return;
            _bookRun = HostRun;
            Book.Clear();
            _hostAsm.Clear();
            if (PendingContinueRecords != null)
            {
                foreach (var r in PendingContinueRecords) { var c = r.Clone(); c.RunId = 0; c.Level = 0; Book.Put(c); }
                CtLog.Info($"[Rejoin] continued run {HostRun}: {PendingContinueRecords.Count} player records from the co-op save");
                PendingContinueRecords = null;
            }
        }

        internal static void OnWorldReady(WorldReadyMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || !RunLifecycle.HostRunActive || m.RunId != HostRun) return;
            HostCheckRun();
            var info = Net.GetPeer(ctx.Sender);
            if (info == null) return;
            string key = KeyOf(info);
            Book.BeginRestore(key);
            byte mode = ModeFresh;
            PlayerRecord rec = null;
            if (Enabled && Book.TryGet(key, out rec) && rec != null) mode = rec.RunId == HostRun ? ModeRejoin : ModeContinue;
            else rec = null;
            var w = new BitWriter(1024);
            w.WriteVarUInt(HostRun);
            w.WriteByte(mode);
            w.WriteBool(StartGate.Holding);
            w.WriteBool(rec != null);
            if (rec != null)
            {
                rec.Write(w);
                w.WriteFloat(mode != ModeContinue ? -1f : CoopSaves.ContinueLoading ? CoopSaves.Travel() : CL_GameManager.GetPlayerLastTravelDistance());
            }
            SendChunks(KindRestore, w.ToArray(), Target.ToPeer(ctx.Sender));
            RestoresSent++;
            CtLog.Info(rec != null
                ? $"[Rejoin] {(mode == ModeRejoin ? "rejoin" : "continue")}: sending {info.Name} [{key}] its record: {rec}"
                : $"[Rejoin] {info.Name} [{key}] has no record in run {HostRun}: fresh start");
        }

        internal static void OnRestored(PlayerRestoredMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var info = Net.GetPeer(ctx.Sender);
            string key = KeyOf(info);
            Book.EndRestore(key);
            _hostAsm.Remove(ctx.Sender);
            CtLog.Info($"[Rejoin] {info?.Name ?? "#" + ctx.Sender} [{key}] {(m.Applied ? "applied its restore" : "started fresh")} (mode {m.Mode}): {m.Note}");
            SessionPause.HostReconnected(key);
            ResendMass();
            if (m.Mode == ModeFresh && !m.Applied && m.RunId == HostRun && (_newcomersJoinTeam == null || _newcomersJoinTeam.Value)
                && m.Note != null && m.Note.StartsWith("running"))
            {
                byte anchor = AdminMoves.DefaultAnchor();
                if (anchor != NetConst.InvalidPeer && anchor != ctx.Sender)
                    CtLog.Info("[Rejoin] newcomer joins the team: " + AdminMoves.HostMove(AdminMoves.KTeleport, new[] { ctx.Sender }, anchor));
            }
        }

        internal static void ResendMass()
        {
            try { if (Game.Entities.MassNet.Instance != null) Replicator.MarkDirty(Game.Entities.MassNet.Instance); }
            catch (Exception e) { CtLog.Warn("[Rejoin] mass resend: " + e.Message); }
        }

        internal static void OnDied(DiedMsg m, MessageContext ctx)
        {
            if (!Net.IsHost) return;
            if (!ctx.IsLocal && Net.GetPeer(ctx.Sender) is NetPeerInfo info && !info.InGame) return;
            HostCheckRun();
            string key = KeyOf(ctx.Sender);
            if (!Book.TryGet(key, out var rec))
            {
                if (string.IsNullOrEmpty(key) || !RunLifecycle.HostRunActive) return;
                rec = new PlayerRecord { Key = key, Name = Net.GetPeer(ctx.Sender)?.Name ?? "", RunId = HostRun };
                Book.Put(rec);
                CtLog.Info($"[Rejoin] {rec.Name} [{key}] died before its first report: record created");
            }
            if (Book.IsAwaitingRestore(key)) { CtLog.Info($"[Rejoin] {rec.Name} died before its restore was applied: the record keeps {rec.Level} {rec.LevelName}"); return; }
            rec.Alive = false; rec.Level = m.Level; rec.LevelName = LevelName(m.Level);
            rec.X = m.LocalPos.x; rec.Y = m.LocalPos.y; rec.Z = m.LocalPos.z; rec.Seq++;
        }

        internal static void OnRespawned(RespawnedMsg m, MessageContext ctx)
        {
            if (!Net.IsHost) return;
            if (!ctx.IsLocal && Net.GetPeer(ctx.Sender) is NetPeerInfo info && !info.InGame) return;
            HostCheckRun();
            string key = KeyOf(ctx.Sender);
            if (!Book.TryGet(key, out var rec) || Book.IsAwaitingRestore(key)) return;
            rec.Alive = true; rec.Level = m.Level; rec.LevelName = LevelName(m.Level);
            rec.X = m.LocalPos.x; rec.Y = m.LocalPos.y; rec.Z = m.LocalPos.z; rec.Seq++;
        }

        internal static void OnPeerLeft(NetPeerInfo p)
        {
            if (p == null) return;
            _hostAsm.Remove(p.Id);
            if (!Net.IsHost) return;
            string key = KeyOf(p);
            Book.EndRestore(key);
            if (Book.TryGet(key, out var rec)) CtLog.Info($"[Rejoin] {p.Name} left; kept the record for a rejoin: {rec}");
            if (PauseOnDisconnect && p.InGame && RunLifecycle.HostRunActive && !CL_GameManager.runHasEnded && !string.IsNullOrEmpty(key))
                SessionPause.HostAwait(key, p.Name);
        }

        internal static void ReviveAbsent()
        {
            if (!Net.IsHost) return;
            HostCheckRun();
            var present = new HashSet<string>();
            foreach (var p in Net.Peers) if (p.IsLocal || p.InGame) present.Add(KeyOf(p));
            foreach (var rec in Book.All)
            {
                if (present.Contains(rec.Key)) continue;
                rec.ReviveByDisk();
                CtLog.Info($"[Rejoin] {rec.Name} [{rec.Key}] is away during the team revive: it rejoins alive next to the team with a wiped inventory");
            }
        }

        internal static void MarkLeftDead(string key, string name)
        {
            if (!Net.IsHost || string.IsNullOrEmpty(key) || !RunLifecycle.HostRunActive) return;
            HostCheckRun();
            if (!Book.TryGet(key, out var rec))
            {
                rec = new PlayerRecord { Key = key, Name = name ?? "", RunId = HostRun };
                Book.Put(rec);
            }
            if (!rec.Alive) return;
            rec.Alive = false; rec.Seq++;
            CtLog.Info($"[Rejoin] {name} [{key}]: the host continued without it; counted as dead at level {rec.Level} {rec.LevelName}, it rejoins spectating");
        }

        private static void HostOnReport(byte peer, byte[] blob)
        {
            var r = new BitReader(blob);
            uint seq = r.ReadVarUInt();
            var rec = PlayerRecord.Read(r);
            if (rec == null || r.Overflow) { CtLog.Warn($"[Rejoin] bad state report from #{peer}"); return; }
            var info = Net.GetPeer(peer);
            if (info == null) return;
            HostCheckRun();
            if (rec.RunId != HostRun) { CtLog.Debug($"[Rejoin] report of #{peer} for run {rec.RunId} ignored (run {HostRun})"); return; }
            rec.Key = KeyOf(info);
            rec.Name = info.Name;
            rec.RunId = HostRun;
            var res = Book.Accept(rec, seq);
            if (res == PlayerRecordBook.Outcome.Accepted) ReportsAccepted++;
            else if (res == PlayerRecordBook.Outcome.Frozen) ReportsFrozen++;
            if (!string.IsNullOrEmpty(rec.StateJson)) CtLog.Debug($"[Rejoin] report #{peer} seq {seq}: {res} {rec.Summary}");
        }


        internal static void Tick()
        {
            if (!Net.Active) return;
            if (Net.IsHost)
            {
                if (!Enabled) return;
                if (RunLifecycle.HostRunActive) HostCheckRun();
                if (RunLifecycle.HostRunActive && !_reporting && WorldLoader.isLoaded && ENT_Player.playerObject != null && !CoopSaves.ContinueLoading) _reporting = true;
            }
            else TickClientRestore();
            TickGuard();
            if (_reporting) TickReport();
        }

        private static void TickReport()
        {
            var p = ENT_Player.playerObject;
            if (p == null || CL_GameManager.gMan == null || !WorldLoader.isLoaded || Restoring) return;
            if (Net.IsHost ? !RunLifecycle.HostRunActive : !RunLifecycle.ClientFollowing) return;
            float now = Time.unscaledTime;
            if (now < _nextCheck) return;
            _nextCheck = now + 0.25f;
            string sig = Signature(p);
            if (sig != _lastSig) { if (_dirtySince < 0f) _dirtySince = now; }
            bool full = (_dirtySince >= 0f && now - _dirtySince >= 0.5f && now - _lastFullAt >= 1f) || now - _lastFullAt >= 20f;
            bool header = now - _lastHeaderAt >= 3f;
            if (!full && !header) return;
            var rec = Capture(p, full);
            if (rec == null) return;
            if (full) { _lastSig = sig; _dirtySince = -1f; _lastFullAt = now; }
            _lastHeaderAt = now;
            SendReport(rec);
        }

        internal static void ReportNow()
        {
            var p = ENT_Player.playerObject;
            if (p == null || !_reporting) return;
            var rec = Capture(p, true);
            if (rec == null) return;
            _lastSig = Signature(p); _dirtySince = -1f; _lastFullAt = _lastHeaderAt = Time.unscaledTime;
            SendReport(rec);
        }

        private static void SendReport(PlayerRecord rec)
        {
            uint seq = ++_reportSeq;
            if (Net.IsHost)
            {
                rec.Key = KeyOf(Net.LocalPeer); rec.RunId = HostRun;
                Book.Accept(rec, seq);
                return;
            }
            rec.RunId = RunLifecycle.FollowedRunId;
            var w = new BitWriter(1024);
            w.WriteVarUInt(seq);
            rec.Write(w);
            SendChunks(KindReport, w.ToArray(), Target.Host);
        }

        private static void SendChunks(byte kind, byte[] blob, Target to)
        {
            uint t = ++_transfer;
            var parts = Chunker.Split(blob, ChunkBytes);
            for (int i = 0; i < parts.Count; i++)
                Net.Send(new PlayerStateChunkMsg { Kind = kind, Transfer = t, Index = (ushort)i, Count = (ushort)parts.Count, Data = parts[i] }, to, Delivery.Reliable);
        }

        internal static void OnChunk(PlayerStateChunkMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (m.Kind == KindReport && Net.IsHost)
            {
                if (!_hostAsm.TryGetValue(ctx.Sender, out var asm)) _hostAsm[ctx.Sender] = asm = new ChunkAssembler { MaxChunks = 256, MaxTotalBytes = 4 * 1024 * 1024 };
                if (asm.Add(m.Transfer, m.Index, m.Count, m.Data, out var blob) == ChunkAssembler.Result.Complete) HostOnReport(ctx.Sender, blob);
            }
            else if (m.Kind == KindRestore && Net.IsClient && ctx.FromHost)
            {
                if (_clientAsm.Add(m.Transfer, m.Index, m.Count, m.Data, out var blob) == ChunkAssembler.Result.Complete) ClientOnRestore(blob);
            }
        }

        internal static PlayerRecord Capture(ENT_Player p, bool withState)
        {
            if (p == null) return null;
            var me = Net.GetPeer(Net.LocalPeer);
            var rec = new PlayerRecord { Key = KeyOf(me), Name = me?.Name ?? "" };
            rec.Alive = !Spectator.IsOutOfPlay(p);
            ushort lvl = LevelSpace.ToLocal(p.transform.position, out var local);
            rec.Level = lvl; rec.LevelName = LevelName(lvl);
            rec.X = local.x; rec.Y = local.y; rec.Z = local.z;
            rec.Yaw = p.transform.eulerAngles.y;
            float pitch = PlayerAccess.CamY(p); if (pitch > 180f) pitch -= 360f; rec.Pitch = pitch;
            rec.Health = p.health; rec.MaxHealth = p.maxHealth;
            if (withState)
            {
                Capturing = true;
                try
                {
                    var sd = new ENT_Player.SaveData();
                    sd.SaveDataIntoClass(p);
                    rec.StateJson = JsonUtility.ToJson(sd);
                    rec.Summary = Summarize(p);
                    rec.Flags = PersonalFlags.Capture();
                }
                catch (Exception e) { CtLog.Warn("[Rejoin] capture: " + e.Message); rec.StateJson = ""; }
                finally { Capturing = false; }
            }
            return rec;
        }

        internal static string Signature(ENT_Player p)
        {
            var sb = new StringBuilder(256);
            var inv = Inventory.instance;
            try
            {
                if (inv != null)
                {
                    if (inv.itemHands != null) foreach (var h in inv.itemHands) sb.Append(h?.currentItem != null ? h.currentItem.prefabName + DataSig(h.currentItem) : "-").Append('|');
                    if (inv.bagItems != null) foreach (var it in inv.bagItems) if (it != null) sb.Append(it.prefabName).Append(DataSig(it)).Append(',');
                    sb.Append("|p").Append(inv.extraPouches != null ? inv.extraPouches.Count : 0);
                }
                if (p.perks != null) foreach (var k in p.perks) if (k != null) sb.Append('|').Append(k.id).Append('x').Append(k.stackAmount);
                PersonalFlags.AppendSignature(sb);
            }
            catch (Exception e) { sb.Append("err ").Append(e.GetType().Name); }
            sb.Append(Spectator.IsOutOfPlay(p) ? "|dead" : "|alive");
            return sb.ToString();
        }

        private static string DataSig(Item it)
        {
            if (it == null || it.data == null || it.data.Count == 0) return it != null && it.used ? "(u)" : "";
            var sb = new StringBuilder("(");
            foreach (var d in it.data) sb.Append(StableData(it.prefabName, d)).Append(';');
            return sb.Append(it.used ? "u)" : ")").ToString();
        }

        private static readonly HashSet<string> _drifting = new HashSet<string>();

        private static string StableData(string prefab, string data)
        {
            int colon = data != null ? data.IndexOf(':') : -1;
            if (colon < 0) return data;
            string name = data.Substring(0, colon), key = prefab + "|" + name;
            if (_drifting.Contains(key)) return name;
            if (!IsFraction(data, colon + 1)) return data;
            _drifting.Add(key);
            return name;
        }

        private static bool IsFraction(string s, int from)
        {
            bool digit = false, fraction = false;
            for (int i = from; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= '0' && c <= '9') digit = true;
                else if (c == '.' || c == ',' || c == 'E') fraction = true;
                else if (c != '-' && c != '+') return false;
            }
            return digit && fraction;
        }

        internal static string Summarize(ENT_Player p)
        {
            var sb = new StringBuilder();
            var inv = Inventory.instance;
            try
            {
                if (inv?.itemHands != null)
                    for (int i = 0; i < inv.itemHands.Length; i++) sb.Append("hand").Append(i).Append('=').Append(inv.itemHands[i]?.currentItem?.prefabName ?? "-").Append(' ');
                var bag = new List<string>();
                if (inv?.bagItems != null) foreach (var it in inv.bagItems) if (it != null) bag.Add(it.prefabName);
                bag.Sort();
                sb.Append("| bag ").Append(bag.Count).Append(": ").Append(string.Join(",", bag));
                sb.Append(" | pouches ").Append(inv?.extraPouches?.Count ?? 0);
                var perks = new List<string>();
                if (p.perks != null) foreach (var k in p.perks) if (k != null) perks.Add(k.id + "x" + k.stackAmount);
                sb.Append(" | perks ").Append(string.Join(",", perks));
            }
            catch (Exception e) { sb.Append(" (summary failed: ").Append(e.Message).Append(')'); }
            string s = sb.ToString();
            return s.Length > 500 ? s.Substring(0, 500) : s;
        }

        internal static string LevelName(ushort level)
        {
            if (!LevelSpace.TryGetLevel(level, out var t) || t == null) return "";
            var ml = t.GetComponent<M_Level>();
            string n = ml != null ? ml.name : t.name;
            return n.Replace("(Clone)", "");
        }


        private static void ClientOnRestore(byte[] blob)
        {
            var r = new BitReader(blob);
            uint run = r.ReadVarUInt();
            byte mode = r.ReadByte();
            bool starting = r.ReadBool();
            bool has = r.ReadBool();
            var rec = has ? PlayerRecord.Read(r) : null;
            float travel = has ? r.ReadFloat() : -1f;
            if (r.Overflow || (has && rec == null)) { CtLog.Warn("[Rejoin] bad restore from the host"); return; }
            if (RunLifecycle.ClientConfig == null || run != RunLifecycle.ClientConfig.RunId) { CtLog.Info($"[Rejoin] restore for run {run} ignored (following {RunLifecycle.ClientConfig?.RunId.ToString() ?? "none"})"); return; }
            if (rec == null)
            {
                LastRestore = $"fresh (run {run})";
                CtLog.Info($"[Rejoin] the host has no record of this player in run {run}: fresh start");
                Net.Send(new PlayerRestoredMsg { RunId = run, Mode = ModeFresh, Applied = false, Note = starting ? "starting" : "running" }, Target.Host);
                Settled = true;
                EndShield(starting ? 0f : 8f);
                _reporting = true; _nextCheck = Time.unscaledTime + 1f;
                return;
            }
            _flagsRestored = false;
            _pending = rec; _pendingMode = mode; _pendingRun = run; _pendingSince = Time.unscaledTime;
            _pendingTravel = Finite.Ok(travel) ? travel : -1f;
            CtLog.Info($"[Rejoin] host record received ({(mode == ModeRejoin ? "rejoin" : "continue")}): {rec}");
        }

        private static void TickClientRestore()
        {
            if (_pending == null) return;
            if (RunLifecycle.ClientConfig == null || RunLifecycle.ClientConfig.RunId != _pendingRun) { _pending = null; return; }
            var p = ENT_Player.playerObject;
            if (p == null || CL_GameManager.gMan == null || !RunLifecycle.ClientWorldBuilt || !RunLifecycle.ClientStarted || !JoinSync.IsSynced || !WorldLoader.isLoaded) return;
            float waited = Time.unscaledTime - _pendingSince;
            var rec = _pending;
            if (!_flagsRestored) { _flagsRestored = true; PersonalFlags.Restore(rec.Flags); }
            if (!rec.Alive)
            {
                _pending = null;
                ApplyDead(p, rec);
                return;
            }
            Vector3? spot = null;
            string where = "";
            ushort branchLevel = LevelSpace.NoLevel;
            if (rec.Level != 0 && LevelSpace.TryGetLevel(rec.Level, out var t) && t != null && t.gameObject.activeInHierarchy
                && LevelSpace.TryToWorld(rec.Level, new Vector3(rec.X, rec.Y, rec.Z), out var w))
            {
                spot = w; branchLevel = rec.Level; where = $"its place in level {rec.Level} {rec.LevelName}";
            }
            else if (rec.Level == 0 || rec.Level >= AreaRules.ChamberMin || waited > 20f)
            {
                var anchor = AnchorPlayer();
                if (anchor != null)
                {
                    branchLevel = PlayerRegistry.Get(anchor.Peer)?.Level ?? LevelSpace.NoLevel;
                    spot = SpawnPlacement.TryStandNear(anchor.WorldPos + Quaternion.Euler(0f, anchor.Current.Yaw, 0f) * Vector3.forward * 1.2f, out var pivot, out _, below: MaxStepDown) ? pivot : anchor.WorldPos + Vector3.up * 0.3f;
                    where = rec.Level == 0 ? $"next to {anchor.Name} (continued run: levels were rebuilt)" : rec.Level >= AreaRules.ChamberMin ? $"next to {anchor.Name} (left from a chamber)" : $"next to {anchor.Name} (level {rec.Level} never became active here)";
                }
                else if (waited > 40f) { spot = p.transform.position; where = "where it stands (no teammate placed)"; }
            }
            if (spot == null) return;
            _pending = null;
            AdminMoves.SwitchBranchTo(branchLevel);
            Apply(p, rec, spot.Value, where);
        }

        private static RemotePlayer AnchorPlayer()
        {
            RemotePlayer best = null;
            int bestRank = -1;
            foreach (var rp in RemotePlayers.All.Values)
            {
                if (rp == null || !rp.Resolved) continue;
                var e = PlayerRegistry.Get(rp.Peer);
                bool alive = (e == null || e.Alive) && !rp.PoseDead;
                int rank = alive ? (rp.Peer == NetConst.HostPeer ? 2 : 1) : 0;
                if (rank > bestRank) { best = rp; bestRank = rank; }
            }
            return best;
        }

        private static void Apply(ENT_Player p, PlayerRecord rec, Vector3 world, string where)
        {
            string before = Summarize(p);
            bool applied = false;
            Restoring = true;
            try
            {
                if (!string.IsNullOrEmpty(rec.StateJson))
                {
                    var sd = JsonUtility.FromJson<ENT_Player.SaveData>(rec.StateJson);
                    if (sd != null) { sd.LoadDataIntoPlayer(p, true, true, true); applied = true; }
                }
                if (rec.Health > 0f && p.maxHealth > 0f) p.health = Mathf.Min(rec.Health, p.maxHealth);
                var rot = Quaternion.Euler(0f, rec.Yaw, 0f);
                p.Teleport(world, rot);
                p.SetPlayerRotation(new Vector3(0f, rec.Yaw, 0f));
                PlayerAccess.SetCamY(p, rec.Pitch < 0f ? rec.Pitch + 360f : rec.Pitch);
                _guardPos = _guardLast = world; _guardRot = rot; _guardUntil = Time.unscaledTime + GuardSeconds; _guardFixes = 0; _guardOffset = LevelSpace.WorldOffset().y;
            }
            catch (Exception e) { CtLog.Error("[Rejoin] applying the host's record", e); }
            finally { Restoring = false; }
            PersonalFlags.ReloadLockers();
            if (rec.WipePending) TeamRevive.WipeLikeDiskRevive(p);
            if (_pendingTravel >= 0f) DeathFlow.SetTravel(p, _pendingTravel);
            LocalPlayerSync.ForceResend();
            string after = Summarize(p);
            LastRestore = $"{(_pendingMode == ModeRejoin ? "rejoin" : "continue")}: {after}";
            CtLog.Info($"[Rejoin] restored from the host's record ({(_pendingMode == ModeRejoin ? "rejoin" : "continue")}) at {where} {world}: hp {p.health:0.#}/{p.maxHealth:0.#} | before: {before} | after: {after}");
            if (!rec.Alive && !Spectator.IsOutOfPlay(p))
            {
                CtLog.Info("[Rejoin] the record says dead: back to spectating");
                _guardUntil = 0f;
                EndShield(0f);
                try { p.Kill(DeathType, null); } catch (Exception e) { CtLog.Warn("[Rejoin] kill: " + e.Message); }
            }
            EndShield(3f);
            Settled = true;
            Net.Send(new PlayerRestoredMsg { RunId = _pendingRun, Mode = _pendingMode, Applied = applied, Note = where }, Target.Host);
            _reporting = true; _nextCheck = Time.unscaledTime + 1f; _lastSig = ""; _dirtySince = Time.unscaledTime;
        }

        private static void ApplyDead(ENT_Player p, PlayerRecord rec)
        {
            string before = Summarize(p);
            bool applied = false;
            Restoring = true;
            try
            {
                if (!string.IsNullOrEmpty(rec.StateJson))
                {
                    var sd = JsonUtility.FromJson<ENT_Player.SaveData>(rec.StateJson);
                    if (sd != null) { sd.LoadDataIntoPlayer(p, true, true, true); applied = true; }
                }
            }
            catch (Exception e) { CtLog.Error("[Rejoin] applying the host's record", e); }
            finally { Restoring = false; }
            PersonalFlags.ReloadLockers();
            if (rec.WipePending) TeamRevive.WipeLikeDiskRevive(p);
            string after = Summarize(p);
            string mode = _pendingMode == ModeRejoin ? "rejoin" : "continue";
            bool known = rec.Level != 0 && rec.Level < AreaRules.ChamberMin;
            string where = known ? $"dead (left in level {rec.Level} {rec.LevelName})" : "dead";
            LastRestore = $"{mode} {where}: {after}";
            CtLog.Info($"[Rejoin] restored from the host's record ({mode}) as {where}, not placed back | before: {before} | after: {after}");
            _guardUntil = 0f;
            EndShield(0f);
            if (!Spectator.IsOutOfPlay(p))
            {
                if (known) DeathFlow.SetNextDeathSpot(rec.Level, new Vector3(rec.X, rec.Y, rec.Z));
                try { p.Kill(DeathType, null); } catch (Exception e) { CtLog.Warn("[Rejoin] kill: " + e.Message); }
                DeathFlow.SetNextDeathSpot(LevelSpace.NoLevel, Vector3.zero);
            }
            Settled = true;
            Net.Send(new PlayerRestoredMsg { RunId = _pendingRun, Mode = _pendingMode, Applied = applied, Note = where }, Target.Host);
            _reporting = true; _nextCheck = Time.unscaledTime + 1f; _lastSig = ""; _dirtySince = Time.unscaledTime;
        }

        private static void TickGuard()
        {
            if (_guardUntil <= 0f) return;
            if (Time.unscaledTime > _guardUntil) { _guardUntil = 0f; CtLog.Info($"[Rejoin] position guard ended ({_guardFixes} corrections)"); return; }
            var p = ENT_Player.playerObject;
            if (Spectator.IsOutOfPlay(p)) { _guardUntil = 0f; return; }
            FollowOrigin();
            var pos = p.transform.position;
            float step = (pos - _guardLast).magnitude;
            float d = (pos - _guardPos).magnitude;
            _guardLast = pos;
            if (d <= GuardRadius) return;
            if (step <= 3f + 40f * Time.deltaTime) { EndGuard(); return; }
            if (_guardFixes < 3)
            {
                _guardFixes++;
                CtLog.Warn($"[Rejoin] the player was moved {d:F1} m away from the restored place right after the restore ({p.transform.position}); putting it back");
                p.Teleport(_guardPos, _guardRot);
                _guardLast = _guardPos;
            }
        }

        internal static void EndGuard()
        {
            if (_guardUntil <= 0f) return;
            _guardUntil = 0f;
            CtLog.Info($"[Rejoin] position guard released ({_guardFixes} corrections)");
        }

        private static void FollowOrigin()
        {
            float off = LevelSpace.WorldOffset().y;
            if (off == _guardOffset) return;
            _guardPos.y += off - _guardOffset;
            _guardLast.y += off - _guardOffset;
            _guardOffset = off;
        }

        internal static void OnTeleport(Vector3 to)
        {
            if (_guardUntil <= 0f || Restoring) return;
            FollowOrigin();
            if ((to - _guardPos).sqrMagnitude < 1f) return;
            var st = new System.Diagnostics.StackTrace(2, false).ToString();
            if (st.Length > 900) st = st.Substring(0, 900);
            CtLog.Warn($"[Rejoin] teleport to {to} during the post-restore guard, from:\n{st}");
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append(Enabled ? "on" : "off").Append(_reporting ? " reporting" : " not-reporting").Append(" seq=").Append(_reportSeq);
            if (_pending != null) sb.Append(" pending-restore(").Append(_pending.LevelName).Append(')');
            sb.Append(" last=").Append(LastRestore);
            if (Net.IsHost)
            {
                sb.Append(" | book ").Append(Book.Count).Append(" sent=").Append(RestoresSent).Append(" acc=").Append(ReportsAccepted).Append(" frozen=").Append(ReportsFrozen);
                foreach (var r in Book.All) sb.Append(" [").Append(r.Name).Append(Book.IsAwaitingRestore(r.Key) ? " (restoring)" : "").Append(r.Alive ? " alive" : " dead").Append(" L").Append(r.Level).Append(']');
            }
            return sb.ToString();
        }
    }

    public static class RejoinDebug { public static string Describe() => Rejoin.Describe(); }

    [HarmonyPatch(typeof(Item), nameof(Item.GetClone))]
    internal static class Patch_Item_GetClone_RejoinCapture
    {
        private static void Prefix(ref bool copyNonDataFromItemAsset)
        {
            if (Rejoin.Capturing) copyNonDataFromItemAsset = false;
        }
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
    internal static class Patch_ENT_Player_Kill_JoinShield
    {
        private static bool Prefix(ENT_Player __instance, string __0)
        {
            if (!Net.IsClient || __instance == null || __instance != ENT_Player.playerObject || __instance.dead) return true;
            return Rejoin.AllowKill(__0);
        }
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.Teleport), new[] { typeof(Vector3) })]
    internal static class Patch_ENT_Player_Teleport_RejoinGuard
    {
        private static void Prefix(ENT_Player __instance, Vector3 __0)
        {
            if (Net.Active && __instance != null && __instance == ENT_Player.playerObject) Rejoin.OnTeleport(__0);
        }
    }
}
