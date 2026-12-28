using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Integration
{
    public sealed class DesyncMonitorModule : CtModule
    {
        public override string Name => "DesyncMonitor";
        public override int Order => 112;

        public const float IntervalSeconds = 10f;
        private const int Chain = 1, Alive = 2, Roaches = 4, Flags = 8;
        private const int HardMask = Chain | Alive | Roaches;

        private float _next;
        private uint _seq;
        private readonly Dictionary<byte, int> _strikes = new Dictionary<byte, int>();
        private readonly Dictionary<byte, uint> _answered = new Dictionary<byte, uint>();
        public static int ProbesSent, Reports, Mismatches, Resyncs;
        public static string LastMismatch = "-";

        public override void Init()
        {
            Net.On<DesyncProbe>(OnProbe);
            Net.On<DesyncReport>(OnReport);
        }

        public override void OnSessionEnded(string reason) { _strikes.Clear(); _answered.Clear(); _seq = 0; }
        public override void OnSceneLoaded(string sceneName) => _strikes.Clear();

        public override void Update()
        {
            if (!Net.IsHost || !NetScene.IsGameplay || CL_GameManager.gMan == null) return;
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + IntervalSeconds;
            var probe = Capture();
            probe.Seq = ++_seq;
            Net.Send(probe, Target.Others, Delivery.Reliable);
            ProbesSent++;
        }

        private static DesyncProbe Capture()
        {
            var p = new DesyncProbe();
            ushort max = 0;
            foreach (var id in LevelSpace.Levels.Keys) if (id > max && !Game.Interact.Chambers.IsChamberLevel(id)) max = id;
            p.ChainHead = max;
            uint alive = 0;
            foreach (var pl in PlayerRegistry.InRun) if (pl.Alive && pl.Peer < 32) alive |= 1u << pl.Peer;
            p.AliveMask = alive;
            p.Roaches = CL_GameManager.runRoaches;
            uint h = 2166136261;
            var flags = CL_GameManager.gMan != null ? CL_GameManager.gMan.sessionFlags : null;
            if (flags != null)
            {
                var names = new List<string>();
                foreach (var f in flags)
                {
                    if (f == null || string.IsNullOrEmpty(f.name)) continue;
                    if (f.name.StartsWith("hasvisited-") || f.name.StartsWith("hasgeneratedthisrun-") || Game.World.FlagSync.IsLocalOnly(f.name)) continue;
                    names.Add(f.name + "=" + f.state);
                }
                names.Sort(System.StringComparer.Ordinal);
                foreach (var n in names) foreach (char c in n) h = (h ^ c) * 16777619;
            }
            p.FlagsHash = h;
            return p;
        }

        private static void OnProbe(DesyncProbe m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || !NetScene.IsGameplay || !JoinSync.IsSynced) return;
            var mine = Capture();
            int diff = 0;
            if (mine.ChainHead + 2 < m.ChainHead) diff |= Chain;
            if (mine.AliveMask != m.AliveMask) diff |= Alive;
            if (mine.Roaches != m.Roaches) diff |= Roaches;
            if (mine.FlagsHash != m.FlagsHash) diff |= Flags;
            Net.Send(new DesyncReport { Seq = m.Seq, Diff = (byte)diff }, Target.Host, Delivery.Reliable);
            if (diff != 0)
                CtLog.Warn($"[Desync] probe {m.Seq}: differs in {Describe(diff)} (host chain {m.ChainHead}/alive {m.AliveMask:X}/roaches {m.Roaches}; " +
                           $"mine {mine.ChainHead}/{mine.AliveMask:X}/{mine.Roaches})");
        }

        private void OnReport(DesyncReport m, MessageContext ctx)
        {
            if (!Net.IsHost || m.Seq == 0 || m.Seq != _seq) return;
            if (_answered.TryGetValue(ctx.Sender, out uint last) && last == m.Seq) return;
            _answered[ctx.Sender] = m.Seq;
            Reports++;
            _strikes.TryGetValue(ctx.Sender, out int strikes);
            if ((m.Diff & HardMask) == 0) { _strikes[ctx.Sender] = 0; if (m.Diff != 0) LastMismatch = $"peer {ctx.Sender}: {Describe(m.Diff)}"; return; }
            Mismatches++;
            LastMismatch = $"peer {ctx.Sender}: {Describe(m.Diff)} (probe {m.Seq})";
            strikes++;
            _strikes[ctx.Sender] = strikes;
            if (strikes >= 2)
            {
                _strikes[ctx.Sender] = 0;
                Resyncs++;
                CtLog.Warn($"[Desync] peer {ctx.Sender} disagrees on {Describe(m.Diff)} twice in a row: full resync");
                JoinSync.SendTo(ctx.Sender);
            }
        }

        private static string Describe(int d)
        {
            var parts = new List<string>();
            if ((d & Chain) != 0) parts.Add("chain");
            if ((d & Alive) != 0) parts.Add("alive");
            if ((d & Roaches) != 0) parts.Add("roaches");
            if ((d & Flags) != 0) parts.Add("flags");
            return parts.Count == 0 ? "nothing" : string.Join("+", parts);
        }
    }

    public static class DesyncDebug
    {
        public static string Describe() =>
            $"probes {DesyncMonitorModule.ProbesSent} reports {DesyncMonitorModule.Reports} mismatches {DesyncMonitorModule.Mismatches} resyncs {DesyncMonitorModule.Resyncs} last {DesyncMonitorModule.LastMismatch}";
    }

    [NetMessage(MsgIds.IntegrationBase + 0, HostOnly = true)]
    public struct DesyncProbe : INetMessage
    {
        public uint Seq; public ushort ChainHead; public uint AliveMask; public int Roaches; public uint FlagsHash;
        public void Write(BitWriter w) { w.WriteVarUInt(Seq); w.WriteUShort(ChainHead); w.WriteUInt(AliveMask); w.WriteVarInt(Roaches); w.WriteUInt(FlagsHash); }
        public void Read(BitReader r) { Seq = r.ReadVarUInt(); ChainHead = r.ReadUShort(); AliveMask = r.ReadUInt(); Roaches = r.ReadVarInt(); FlagsHash = r.ReadUInt(); }
    }

    [NetMessage(MsgIds.IntegrationBase + 1, RateLimit = 4)]
    public struct DesyncReport : INetMessage
    {
        public uint Seq; public byte Diff;
        public void Write(BitWriter w) { w.WriteVarUInt(Seq); w.WriteByte(Diff); }
        public void Read(BitReader r) { Seq = r.ReadVarUInt(); Diff = r.ReadByte(); }
    }
}
