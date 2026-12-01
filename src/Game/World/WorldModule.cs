using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// World &amp; run lifecycle module (WS-C): session config, host-authoritative level chain, level registry /
    /// static-id indexing, free-roaming streaming, floating-origin tracking, pause, flags and progression guards.
    /// </summary>
    public sealed class WorldModule : CtModule
    {
        public override string Name => "World";
        public override int Order => 0;

        internal static readonly Dictionary<byte, PeerHashStatus> HashStatus = new Dictionary<byte, PeerHashStatus>();
        internal static string LastJoinCheck = "";

        public override void Init()
        {
            LevelSpace.Locate = LevelChain.Locate;
            LevelSpace.WorldOffset = () => Vector3.up * GameAccess.WorldOffset(CL_GameManager.gMan);

            RunLifecycle.Init();
            FlagSync.Init();
            BranchSync.Init();
            SessionPause.Init();
            Net.On<ChainChunkMsg>(OnChainChunk);
            Net.On<LevelHashMsg>(OnLevelHash);
            Net.On<LevelMismatchMsg>(OnLevelMismatch);
            JoinSync.Register("world", 0, WriteWorld, ReadWorld);
        }

        public override void Update()
        {
            if (!Net.Active) return;
            SessionPause.Tick();
            var wl = WorldLoader.instance;
            if (Net.IsHost)
            {
                HostPublishNow();
                RunLifecycle.HostUpdate();
                try { Streaming.HostContinueForRemotes(wl); } catch (Exception e) { CtLog.Error("[World] remote continuation", e); }
            }
            else
            {
                RunLifecycle.ClientUpdate();
                RunLifecycle.RetryDeferredRunStart();
                LevelChain.ClientDriveChunks();
                FlushHashes();
            }
            BranchSync.Update(); // client: stashed announcements; host: generations deferred while the world is hidden
            Recenter(wl);
        }

        public override void OnSceneLoaded(string sceneName)
        {
            SessionPause.OnSceneLoaded();
            BranchSync.Reset();
            if (Net.IsHost) RunLifecycle.HostSceneLoaded(sceneName);
            else if (Net.IsClient) RunLifecycle.ClientSceneLoaded(sceneName);
        }

        public override void OnSessionStarted()
        {
            WorldPause.MenuOpen = false;
            HashStatus.Clear();
            ProgressionGuards.SnapshotProfile();
            if (Net.IsHost)
            {
                LevelChain.IndexExisting();
                RunLifecycle.HostSessionStarted();
            }
        }

        public override void OnSessionEnded(string reason)
        {
            // a menu left open by the session's pause would stay up over a running single-player world
            if (WorldPause.MenuOpen && CL_GameManager.gMan != null) { try { CL_GameManager.gMan.UnPause(); } catch { } }
            WorldPause.MenuOpen = false;
            SessionPause.Reset();
            RunLifecycle.SessionEnded();
            LevelChain.ForgetAllIndices();
            Streaming.Reset();
            BranchSync.Reset();
            HashStatus.Clear();
            ProgressionGuards.RestoreProfile();
        }

        public override void OnPeerJoined(NetPeerInfo peer) { RunLifecycle.PeerJoined(peer); SessionPause.PeerJoined(peer.Id); }

        public override void OnGUI() { if (Net.Active) SessionPause.OnGUI(); }

        public override void OnPeerLeft(NetPeerInfo peer)
        {
            RunLifecycle.PeerLeft(peer);
            SessionPause.PeerLeft(peer.Id);
            HashStatus.Remove(peer.Id);
        }

        // ---------------------------------------------------------------- chain distribution

        /// <summary>Host: publish finished levels to every peer following the run.</summary>
        internal static void HostPublishNow()
        {
            if (!Net.IsHost) return;
            var chunks = LevelChain.HostCollect(WorldLoader.instance);
            if (chunks == null || !RunLifecycle.HostRunActive) return;
            foreach (var c in chunks)
            {
                var msg = new ChainChunkMsg { RunId = RunLifecycle.RunId, Chunk = c };
                foreach (var peer in RunLifecycle.Followers) Net.Send(msg, Target.ToPeer(peer));
                CtLog.Info($"[World] published {c.Entries.Count} levels (#{c.Entries[0].Id}..#{c.Entries[c.Entries.Count - 1].Id}, prev #{c.PrevId}{(c.Reset ? ", reset" : "")}) to {RunLifecycle.Followers.Count} peers");
            }
        }

        /// <summary>Chain chunks that arrived before their RunStart was applied (see RunLifecycle.OnRunStart).</summary>
        internal static readonly System.Collections.Generic.List<(uint Run, ChainChunk Chunk)> EarlyChunks = new System.Collections.Generic.List<(uint, ChainChunk)>();

        private static void OnChainChunk(ChainChunkMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || m.Chunk == null) return;
            var cfg = RunLifecycle.ClientConfig;
            if (cfg == null || m.RunId != cfg.RunId)
            {
                // RunStart may still be deferred (client booting) or in flight: keep chunks of newer runs for later.
                if (cfg == null || m.RunId > cfg.RunId) { EarlyChunks.Add((m.RunId, m.Chunk)); if (EarlyChunks.Count > 64) EarlyChunks.RemoveAt(0); }
                CtLog.Debug($"[World] chunk for run {m.RunId} stashed/ignored");
                return;
            }
            if (m.Chunk.Entries.Count == 0) return;
            LevelChain.Pending.Add((m.Chunk, Time.realtimeSinceStartup));
        }

        // ---------------------------------------------------------------- structure hashes

        private static void FlushHashes()
        {
            var pend = LevelChain.PendingHashes;
            var cfg = RunLifecycle.ClientConfig;
            if (pend.Count == 0 || cfg == null) return;
            int n = Math.Min(pend.Count, LevelHashMsg.Max);
            var msg = new LevelHashMsg { RunId = cfg.RunId, Levels = new ushort[n], Hashes = new uint[n] };
            for (int i = 0; i < n; i++) { msg.Levels[i] = pend[i].id; msg.Hashes[i] = pend[i].hash; }
            pend.RemoveRange(0, n);
            Net.Send(msg, Target.Host);
        }

        private static void OnLevelHash(LevelHashMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || m.RunId != RunLifecycle.RunId || m.Levels == null) return;
            HashStatus.TryGetValue(ctx.Sender, out var st);
            byte peer = ctx.Sender;
            for (int i = 0; i < m.Levels.Length; i++)
                LevelChain.HostVerify(peer, m.Levels[i], m.Hashes[i], mm => Net.Send(mm, Target.ToPeer(peer)), ref st);
            HashStatus[ctx.Sender] = st;
        }

        private static void OnLevelMismatch(LevelMismatchMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            LevelChain.ClientMismatch(in m);
        }

        // ---------------------------------------------------------------- join sync "world"

        private static void WriteWorld(BitWriter w)
        {
            w.WriteVarUInt(RunLifecycle.RunId);
            var ids = new List<ushort>(LevelChain.Indexed.Keys);
            ids.Sort();
            w.WriteVarUInt((uint)Math.Min(ids.Count, 1024));
            for (int i = 0; i < ids.Count && i < 1024; i++) w.WriteUShort(ids[i]);
        }

        private static void ReadWorld(BitReader r)
        {
            uint run = r.ReadVarUInt();
            uint n = r.ReadVarUInt();
            if (n > 1024) return;
            int missing = 0, have = 0;
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                ushort id = r.ReadUShort();
                if (LevelChain.Indexed.ContainsKey(id)) have++; else missing++;
            }
            LastJoinCheck = $"run {run}: host {n} levels, have {have}, missing {missing}";
            if (missing > 0) CtLog.Warn("[World] join check: " + LastJoinCheck + " (levels below the joiner's chain start are expected to be missing)");
            else CtLog.Info("[World] join check: " + LastJoinCheck);
        }

        // ---------------------------------------------------------------- floating origin

        /// <summary>
        /// Every machine recentres for its own local player (vanilla only does it inside the continuation branch, which
        /// never runs on clients). The shift itself is not synchronized: the wire uses level-local coordinates and
        /// LevelSpace.WorldOffset reads CL_GameManager.currentWorldOffset.
        /// </summary>
        private static void Recenter(WorldLoader wl)
        {
            var gm = CL_GameManager.gMan;
            if (gm == null || wl == null || !WorldLoader.isLoaded || GameAccess.WorldLoaderLoading(wl) || LevelChain.GenRunning > 0) return;
            var cur = wl.currentBranch?.currentLevel?.GetLevel();
            if (cur == null) return;
            float y = cur.transform.position.y;
            if (y <= 10000f) return;
            float amount = -y + 500f;
            CtLog.Info($"[World] recentring local world: {y:F0} -> 500");
            gm.SetWorldOffset(amount);
        }
    }

    /// <summary>Debug surface (picked up by DevModule.Status and the UI overlay).</summary>
    public static class WorldDebug
    {
        public static string Describe()
        {
            var sb = new StringBuilder();
            var wl = WorldLoader.instance;
            if (Net.IsHost) sb.Append($"run#{RunLifecycle.RunId}{(RunLifecycle.HostRunActive ? "" : "(menu)")} followers={RunLifecycle.Followers.Count} ready={RunLifecycle.Ready.Count}");
            else if (Net.IsClient) sb.Append($"run#{RunLifecycle.ClientConfig?.RunId.ToString() ?? "-"} following={RunLifecycle.ClientFollowing} built={RunLifecycle.ClientWorldBuilt} pending={LevelChain.Pending.Count}");
            else sb.Append("offline");
            sb.Append($" gate={(StartGate.Holding ? $"HOLD {StartGate.Elapsed:F0}s" : StartGate.Released ? "released" : "-")}");
            if (wl != null)
            {
                int total = 0, active = 0;
                foreach (var li in LevelChain.AllLevelInfos(wl)) { total++; var l = li.GetLevel(); if (l != null && l.gameObject.activeInHierarchy) active++; }
                sb.Append($" chain={total} active={active} indexed={LevelChain.Indexed.Count} keep={Streaming.KeepCount} seed={wl.seed} offset={GameAccess.WorldOffset(CL_GameManager.gMan):F0}");
                sb.Append($" gen={(GameAccess.WorldLoaderLoading(wl) ? "busy" : "idle")}");
            }
            sb.Append(" players=[");
            foreach (var p in PlayerRegistry.All) sb.Append($"{p.Peer}:L{p.Level} ");
            sb.Append("]");
            if (Net.IsHost && WorldModule.HashStatus.Count > 0)
            {
                sb.Append(" hash=[");
                foreach (var kv in WorldModule.HashStatus) sb.Append($"{kv.Key}:{kv.Value.Ok}ok/{kv.Value.Bad}bad/{kv.Value.Unknown}? ");
                sb.Append("]");
            }
            if (LevelChain.Mismatches > 0) sb.Append($" MISMATCHES={LevelChain.Mismatches}");
            if (WorldPause.MenuOpen) sb.Append(" menu");
            if (!string.IsNullOrEmpty(WorldModule.LastJoinCheck)) sb.Append(" join(").Append(WorldModule.LastJoinCheck).Append(")");
            return sb.ToString();
        }
    }
}
