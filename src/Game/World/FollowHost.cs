using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;
using BranchInfo = WorldLoader.BranchInfo;

namespace ClimbTogether.Game.World
{
    internal static class FollowHost
    {
        internal const byte KWarn = 1, KPrepare = 2;
        private const float RetrySeconds = 10f;

        private static ConfigEntry<float> _delay;
        private static BranchInfo _branch;
        private static bool _armed;
        private static readonly Dictionary<byte, float> _outSince = new Dictionary<byte, float>();
        private static readonly Dictionary<byte, float> _nextTry = new Dictionary<byte, float>();
        private static readonly HashSet<byte> _warned = new HashSet<byte>();
        private static readonly Dictionary<string, HashSet<string>> _prune = new Dictionary<string, HashSet<string>>();
        private static float _nextTick, _nextPrune;
        public static int Warnings, Moves, Prunes;

        public static void Init()
        {
            _delay = ConfigKeys.Bind(ConfigKeys.Rules, "FollowHostSeconds", 30f,
                "Host only. When the host takes a shortcut (a side branch) and reaches its first level, teammates still on another path " +
                "are told to follow and are brought to the host after this many seconds. 0 = off.");
            Net.On<FollowHostMsg>(OnMsg);
        }

        public static void Reset()
        {
            _branch = null; _armed = false;
            _outSince.Clear(); _nextTry.Clear(); _warned.Clear(); _prune.Clear();
        }

        public static void OnPeerLeft(byte peer)
        {
            _outSince.Remove(peer); _nextTry.Remove(peer); _warned.Remove(peer);
        }

        public static void MarkPrune(string branchId)
        {
            if (!Net.Active || string.IsNullOrEmpty(branchId) || _prune.ContainsKey(branchId)) return;
            var wl = WorldLoader.instance;
            if (wl == null) return;
            var left = new HashSet<string>();
            foreach (var x in WorldAccess.Branches(wl))
                    if (x != null && !string.IsNullOrEmpty(x.id) && x.id != branchId) left.Add(x.id);
            _prune[branchId] = left;
            CtLog.Info($"[Follow] branch {branchId} replaces the path it left ({(left.Count > 0 ? string.Join(", ", left) : "nothing else loaded")}): those are pruned once nobody is in them");
        }

        public static void Update()
        {
            if (!Net.Active) return;
            float now = Time.unscaledTime;
            if (now >= _nextPrune) { _nextPrune = now + 5f; try { PruneLeftBranches(); } catch (Exception e) { CtLog.Warn("[Follow] prune: " + e.Message); } }
            if (!Net.IsHost || now < _nextTick) return;
            _nextTick = now + 0.5f;
            try { HostTick(now); } catch (Exception e) { CtLog.Error("[Follow] host tick", e); }
        }

        private static void HostTick(float now)
        {
            var wl = WorldLoader.instance;
            if (!RunLifecycle.HostRunActive || wl == null || !wl.gameObject.activeInHierarchy) return;
            var me = PlayerRegistry.Local;
            if (me == null || !me.Alive) return;
            Streaming.RebuildMaps(wl);
            var b = Streaming.LevelInfoOf(me)?.branch;
            if (b == null) return;
            if (b != _branch)
            {
                _branch = b;
                _armed = BranchSync.HostGenerated(b);
                _outSince.Clear(); _nextTry.Clear(); _warned.Clear();
                if (_armed) CtLog.Info($"[Follow] the host reached shortcut branch {b.id}: teammates on another path follow within {_delay.Value:0} s");
            }
            float delay = _delay.Value;
            if (!_armed || delay <= 0f) return;
            bool prune = _prune.ContainsKey(b.id);
            List<byte> due = null;
            foreach (var peer in RunLifecycle.Followers)
            {
                var p = PlayerRegistry.Get(peer);
                if (p == null || !p.Alive) { OnPeerLeft(peer); continue; }
                var li = Streaming.LevelInfoOf(p);
                if (li == null) continue;
                if (li.branch == b) { OnPeerLeft(peer); continue; }
                if (!_outSince.TryGetValue(peer, out var since)) _outSince[peer] = since = now;
                if (_warned.Add(peer))
                {
                    Warnings++;
                    int left = Mathf.Max(1, Mathf.CeilToInt(delay - (now - since)));
                    CtLog.Info($"[Follow] {AdminMoves.NameOf(peer)} is on branch {li.branch?.id ?? "?"}, not on the host's {b.id}: brought over in {left} s");
                    Net.Send(new FollowHostMsg { Kind = KWarn, Seconds = (ushort)left, Prune = prune, BranchId = b.id }, Target.ToPeer(peer));
                }
                if (now - since < delay || (_nextTry.TryGetValue(peer, out var next) && now < next)) continue;
                _nextTry[peer] = now + RetrySeconds;
                Moves++;
                Net.Send(new FollowHostMsg { Kind = KPrepare, Seconds = 0, Prune = prune, BranchId = b.id }, Target.ToPeer(peer));
                (due ??= new List<byte>()).Add(peer);
            }
            if (due != null) AdminMoves.HostMove(AdminMoves.KFollow, due.ToArray(), Net.LocalPeer);
        }

        private static void OnMsg(FollowHostMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal || !Net.IsClient) return;
            if (m.Prune) MarkPrune(m.BranchId);
            if (m.Kind != KWarn) return;
            string host = AdminMoves.NameOf(ctx.Sender);
            CtLog.Info($"[Follow] {host} took shortcut branch {m.BranchId}: the local player is brought over in {m.Seconds} s unless they follow");
            Notices.Toast($"{host} took a shortcut. Follow them, or you will be brought to them in {m.Seconds} s.", NoticeKind.Alert);
        }

        public static void AfterBroughtToHost(string host)
        {
            CtLog.Info($"[Follow] the local player was brought to {host}");
            Notices.Toast($"Don't leave your friends behind! You were brought to {host}.", NoticeKind.Alert);
        }

        private static void PruneLeftBranches()
        {
            if (_prune.Count == 0) return;
            var wl = WorldLoader.instance;
            if (wl == null || !wl.gameObject.activeInHierarchy || !WorldLoader.isLoaded || CL_GameManager.IsLoading()) return;
            var cur = wl.currentBranch;
            if (cur == null || !_prune.TryGetValue(cur.id, out var left) || left.Count == 0) return;
            if (BranchSync.NeedsOldPath(wl, cur)) return;
            Streaming.RebuildMaps(wl);
            var me = PlayerRegistry.Local;
            if (me != null && me.Alive && Streaming.LevelInfoOf(me)?.branch != cur) return;
            bool any = false;
            foreach (var x in WorldAccess.Branches(wl))
                if (x != null && x != cur && left.Contains(x.id) && x.levelTracker != null && x.levelTracker.Count > 0 && !BranchSync.Occupied(wl, x)) { any = true; break; }
            if (!any) return;
            Prunes++;
            BranchSync.SafeDeleteOthers(wl, x => x == cur || !left.Contains(x.id), ignoreCurrentLevel: false);
        }

        public static string Describe() =>
            $"follow branch={_branch?.id ?? "-"} armed={_armed} out={_outSince.Count} warnings={Warnings} moves={Moves} prunes={Prunes} pruneSet={_prune.Count}";
    }

    [NetMessage(MsgIds.WorldBase + 18, HostOnly = true)]
    public struct FollowHostMsg : INetMessage
    {
        public byte Kind; public ushort Seconds; public bool Prune; public string BranchId;
        public void Write(BitWriter w) { w.WriteByte(Kind); w.WriteVarUInt(Seconds); w.WriteBool(Prune); w.WriteString(BranchId ?? "", 128); }
        public void Read(BitReader r) { Kind = r.ReadByte(); Seconds = (ushort)r.ReadVarUInt(); Prune = r.ReadBool(); BranchId = r.ReadString(128); }
    }

    public sealed class FollowHostModule : CtModule
    {
        public override string Name => "FollowHost";
        public override int Order => 8;
        public override void Init() => FollowHost.Init();
        public override void Update() => FollowHost.Update();
        public override void OnSceneLoaded(string sceneName) => FollowHost.Reset();
        public override void OnSessionEnded(string reason) => FollowHost.Reset();
        public override void OnPeerLeftRun(NetPeerInfo peer) => FollowHost.OnPeerLeft(peer.Id);
    }
}
