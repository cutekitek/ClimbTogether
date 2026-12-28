using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    public sealed class ChainEntry
    {
        public int Id;
        public string Level, Region, SubRegion;
        public bool Flipped;
        public bool FlipCalled;
        public bool StopLevel;
        public bool Pausing;
        public int LevelSeed;
        public int SafeAreaId;
        public List<string> LoadStates;

        public ushort NetLevel => LevelChain.ToNetLevel(Id);

        public void Write(BitWriter w)
        {
            w.WriteVarInt(Id);
            w.WriteString(Level ?? "", 128);
            w.WriteString(Region ?? "", 128);
            w.WriteString(SubRegion ?? "", 128);
            w.WriteBool(Flipped); w.WriteBool(FlipCalled); w.WriteBool(StopLevel); w.WriteBool(Pausing);
            w.WriteInt(LevelSeed);
            w.WriteVarInt(SafeAreaId);
            int n = LoadStates == null ? 0 : Mathf.Min(LoadStates.Count, MaxLoadStates);
            if (n < (LoadStates?.Count ?? 0)) CtLog.Warn($"[World] level #{Id} {Level} has {LoadStates.Count} load states: only the first {n} are sent");
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) w.WriteString(LoadStates[i] ?? "", 128);
        }

        public static ChainEntry Read(BitReader r)
        {
            var e = new ChainEntry
            {
                Id = r.ReadVarInt(),
                Level = r.ReadString(128),
                Region = r.ReadString(128),
                SubRegion = r.ReadString(128),
            };
            e.Flipped = r.ReadBool(); e.FlipCalled = r.ReadBool(); e.StopLevel = r.ReadBool(); e.Pausing = r.ReadBool();
            e.LevelSeed = r.ReadInt();
            e.SafeAreaId = r.ReadVarInt();
            uint n = r.ReadVarUInt();
            if (n > MaxLoadStates) { r.MarkOverflow(); return e; }
            for (uint i = 0; i < n && !r.Overflow; i++) (e.LoadStates ??= new List<string>()).Add(r.ReadString(128));
            return e;
        }

        public override string ToString() => $"#{Id} {Level} [{Region}/{SubRegion}] flip={(Flipped ? 1 : 0)}{(FlipCalled ? "" : "(n0)")} seed={LevelSeed}{(LoadStates != null ? " states=" + string.Join(",", LoadStates) : "")}";

        public static void WriteList(BitWriter w, List<ChainEntry> list)
        {
            int n = list == null ? 0 : Mathf.Min(list.Count, MaxEntries);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) list[i].Write(w);
        }

        public static List<ChainEntry> ReadList(BitReader r)
        {
            uint n = r.ReadVarUInt();
            var list = new List<ChainEntry>();
            if (n > MaxEntries) { r.MarkOverflow(); return list; }
            for (uint i = 0; i < n && !r.Overflow; i++) list.Add(Read(r));
            return list;
        }

        public const int MaxEntries = 512;
        public const int MaxLoadStates = 16;
    }

    public sealed class ChainChunk
    {
        public int PrevId = -1;
        public ushort ParentLevel;
        public bool Reset;
        public bool MovePlayers;
        public bool HasAnchor;
        public Vector3 AnchorPos;
        public Quaternion AnchorRot = Quaternion.identity;
        public List<ChainEntry> Entries = new List<ChainEntry>();

        public void Write(BitWriter w)
        {
            w.WriteVarInt(PrevId);
            w.WriteUShort(ParentLevel);
            w.WriteBool(Reset);
            w.WriteBool(MovePlayers);
            w.WriteBool(HasAnchor);
            if (HasAnchor)
            {
                w.WriteVector3(AnchorPos);
                w.WriteFloat(AnchorRot.x); w.WriteFloat(AnchorRot.y); w.WriteFloat(AnchorRot.z); w.WriteFloat(AnchorRot.w);
            }
            ChainEntry.WriteList(w, Entries);
        }

        public static ChainChunk Read(BitReader r)
        {
            var c = new ChainChunk { PrevId = r.ReadVarInt(), ParentLevel = r.ReadUShort(), Reset = r.ReadBool(), MovePlayers = r.ReadBool(), HasAnchor = r.ReadBool() };
            if (c.HasAnchor)
            {
                c.AnchorPos = r.ReadVector3();
                c.AnchorRot = new Quaternion(r.ReadFloat(), r.ReadFloat(), r.ReadFloat(), r.ReadFloat());
            }
            c.Entries = ChainEntry.ReadList(r);
            return c;
        }
    }

    public sealed class BranchSnapshot
    {
        public const int Max = 32;
        public BranchCreatedMsg Created;
        public ChainChunk Chunk;

        public void Write(BitWriter w) { Created.Write(w); w.WriteBool(Chunk != null); Chunk?.Write(w); }

        public static BranchSnapshot Read(BitReader r)
        {
            var s = new BranchSnapshot();
            s.Created.Read(r);
            s.Chunk = r.ReadBool() ? ChainChunk.Read(r) : null;
            return s;
        }
    }


    [NetMessage(MsgIds.WorldBase + 0, HostOnly = true)]
    public struct RunStartMsg : INetMessage
    {
        public SessionConfig Config;
        public bool AlreadyRunning;
        public ChainChunk Initial;
        public bool PartialRoot;
        public string HostBranch;
        public List<BranchSnapshot> Branches;
        public int Revives;

        public void Write(BitWriter w)
        {
            Config.Write(w);
            w.WriteVarInt(Revives);
            w.WriteBool(AlreadyRunning);
            w.WriteBool(Initial != null);
            Initial?.Write(w);
            w.WriteBool(PartialRoot);
            w.WriteString(HostBranch ?? "", 128);
            int n = Branches == null ? 0 : Mathf.Min(Branches.Count, BranchSnapshot.Max);
            if (n < (Branches?.Count ?? 0)) CtLog.Warn($"[World] the run has {Branches.Count} side branches: only the first {n} are sent");
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) Branches[i].Write(w);
        }

        public void Read(BitReader r)
        {
            Config = SessionConfig.Read(r);
            Revives = r.ReadVarInt();
            AlreadyRunning = r.ReadBool();
            Initial = r.ReadBool() ? ChainChunk.Read(r) : null;
            PartialRoot = r.ReadBool();
            HostBranch = r.ReadString(128);
            Branches = new List<BranchSnapshot>();
            uint n = r.ReadVarUInt();
            if (n > BranchSnapshot.Max) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++) Branches.Add(BranchSnapshot.Read(r));
        }
    }

    [NetMessage(MsgIds.WorldBase + 1, HostOnly = true)]
    public struct ChainChunkMsg : INetMessage
    {
        public uint RunId;
        public ChainChunk Chunk;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); Chunk.Write(w); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Chunk = ChainChunk.Read(r); }
    }

    [NetMessage(MsgIds.WorldBase + 2, RateLimit = 5)]
    public struct WorldReadyMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    [NetMessage(MsgIds.WorldBase + 3, HostOnly = true)]
    public struct PeerStatusMsg : INetMessage
    {
        public byte Peer; public bool InRun, InGame;
        public void Write(BitWriter w) { w.WriteByte(Peer); w.WriteBool(InRun); w.WriteBool(InGame); }
        public void Read(BitReader r) { Peer = r.ReadByte(); InRun = r.ReadBool(); InGame = r.ReadBool(); }
    }

    [NetMessage(MsgIds.WorldBase + 4, HostOnly = true)]
    public struct StartReleaseMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    [NetMessage(MsgIds.WorldBase + 5, RateLimit = 20)]
    public struct LevelHashMsg : INetMessage
    {
        public const int Max = 64;
        public uint RunId;
        public ushort[] Levels;
        public uint[] Hashes;

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(RunId);
            int n = Levels == null ? 0 : System.Math.Min(Levels.Length, Max);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) { w.WriteUShort(Levels[i]); w.WriteUInt(Hashes[i]); }
        }

        public void Read(BitReader r)
        {
            RunId = r.ReadVarUInt();
            uint n = r.ReadVarUInt();
            if (n > Max) { r.MarkOverflow(); n = 0; }
            Levels = new ushort[n]; Hashes = new uint[n];
            for (int i = 0; i < n; i++) { Levels[i] = r.ReadUShort(); Hashes[i] = r.ReadUInt(); }
        }
    }

    [NetMessage(MsgIds.WorldBase + 6, HostOnly = true)]
    public struct LevelMismatchMsg : INetMessage
    {
        public ushort Level; public uint HostHash; public uint ClientHash;
        public ChainEntry HostEntry;
        public void Write(BitWriter w)
        {
            w.WriteUShort(Level); w.WriteUInt(HostHash); w.WriteUInt(ClientHash);
            w.WriteBool(HostEntry != null); HostEntry?.Write(w);
        }
        public void Read(BitReader r)
        {
            Level = r.ReadUShort(); HostHash = r.ReadUInt(); ClientHash = r.ReadUInt();
            HostEntry = r.ReadBool() ? ChainEntry.Read(r) : null;
        }
    }

    [NetMessage(MsgIds.WorldBase + 7, HostOnly = true)]
    public struct ReturnToMenuMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    [NetMessage(MsgIds.WorldBase + 8, RateLimit = 2)]
    public struct RequestRunMsg : INetMessage
    {
        public void Write(BitWriter w) { }
        public void Read(BitReader r) { }
    }

    [NetMessage(MsgIds.WorldBase + 9, RateLimit = 2)]
    public struct ClientLeftRunMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }


    [NetMessage(MsgIds.WorldBase + 10, HostOnly = true)]
    public struct FlagSetMsg : INetMessage
    {
        public string Name; public bool State; public string Data; public bool Presession;
        public void Write(BitWriter w) { w.WriteString(Name, FlagSync.MaxName); w.WriteBool(State); w.WriteString(Data ?? "", FlagSync.MaxData); w.WriteBool(Presession); }
        public void Read(BitReader r) { Name = r.ReadString(FlagSync.MaxName); State = r.ReadBool(); Data = r.ReadString(FlagSync.MaxData); Presession = r.ReadBool(); }
    }

    [NetMessage(MsgIds.WorldBase + 11, RateLimit = 60)]
    public struct FlagRequestMsg : INetMessage
    {
        public string Name; public bool State; public string Data; public bool Presession;
        public void Write(BitWriter w) { w.WriteString(Name, FlagSync.MaxName); w.WriteBool(State); w.WriteString(Data ?? "", FlagSync.MaxData); w.WriteBool(Presession); }
        public void Read(BitReader r) { Name = r.ReadString(FlagSync.MaxName); State = r.ReadBool(); Data = r.ReadString(FlagSync.MaxData); Presession = r.ReadBool(); }
    }


    [NetMessage(MsgIds.WorldBase + 12, HostOnly = true)]
    public struct RunWinMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    [NetMessage(MsgIds.WorldBase + 13, RateLimit = 2)]
    public struct WinRequestMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }
}
