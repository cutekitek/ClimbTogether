using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    /// <summary>One generated level instance as the host built it.</summary>
    public sealed class ChainEntry
    {
        /// <summary>Game level instance id (WorldLoader idCounter value). LevelSpace id = Id + 1.</summary>
        public int Id;
        public string Level, Region, SubRegion;
        public bool Flipped;
        /// <summary>The host called M_Level.SetFlipped for this level (not called for the first level of a batch).</summary>
        public bool FlipCalled;
        public bool StopLevel;
        public bool Pausing;
        public int LevelSeed;
        public int SafeAreaId;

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
            return e;
        }

        public override string ToString() => $"#{Id} {Level} [{Region}/{SubRegion}] flip={(Flipped ? 1 : 0)}{(FlipCalled ? "" : "(n0)")} seed={LevelSeed}";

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
            if (n > MaxEntries) return list; // malformed: caller sees an empty list
            for (uint i = 0; i < n && !r.Overflow; i++) list.Add(Read(r));
            return list;
        }

        public const int MaxEntries = 512;
    }

    /// <summary>
    /// A batch of chain entries. <see cref="PrevId"/> is the game id of the level the batch chains onto (-1 = start
    /// of a branch / fresh world). <see cref="ParentLevel"/> is the LevelSpace id of the branch's parent level (0 = root).
    /// </summary>
    public sealed class ChainChunk
    {
        public int PrevId = -1;
        public ushort ParentLevel;
        /// <summary>The host regenerated its world from scratch (RestartGenerationFromLevelList): unload everything first.</summary>
        public bool Reset;
        public bool HasAnchor;
        public Vector3 AnchorPos;
        public Quaternion AnchorRot = Quaternion.identity;
        public List<ChainEntry> Entries = new List<ChainEntry>();

        public void Write(BitWriter w)
        {
            w.WriteVarInt(PrevId);
            w.WriteUShort(ParentLevel);
            w.WriteBool(Reset);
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
            var c = new ChainChunk { PrevId = r.ReadVarInt(), ParentLevel = r.ReadUShort(), Reset = r.ReadBool(), HasAnchor = r.ReadBool() };
            if (c.HasAnchor)
            {
                c.AnchorPos = r.ReadVector3();
                c.AnchorRot = new Quaternion(r.ReadFloat(), r.ReadFloat(), r.ReadFloat(), r.ReadFloat());
            }
            c.Entries = ChainEntry.ReadList(r);
            return c;
        }
    }

    // ------------------------------------------------------------------ run lifecycle

    /// <summary>Host → client: load this run (fresh start, restart, or join-in-progress).</summary>
    [NetMessage(MsgIds.WorldBase + 0, HostOnly = true)]
    public struct RunStartMsg : INetMessage
    {
        public SessionConfig Config;
        /// <summary>The host already released its start gate (join-in-progress).</summary>
        public bool AlreadyRunning;
        /// <summary>The host's current (alive) root chain; may be empty at a fresh start.</summary>
        public ChainChunk Initial;

        public void Write(BitWriter w)
        {
            Config.Write(w);
            w.WriteBool(AlreadyRunning);
            w.WriteBool(Initial != null);
            Initial?.Write(w);
        }

        public void Read(BitReader r)
        {
            Config = SessionConfig.Read(r);
            AlreadyRunning = r.ReadBool();
            Initial = r.ReadBool() ? ChainChunk.Read(r) : null;
        }
    }

    /// <summary>Host → clients: newly generated levels.</summary>
    [NetMessage(MsgIds.WorldBase + 1, HostOnly = true)]
    public struct ChainChunkMsg : INetMessage
    {
        public uint RunId;
        public ChainChunk Chunk;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); Chunk.Write(w); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Chunk = ChainChunk.Read(r); }
    }

    /// <summary>Client → host: my world for this run is built and indexed.</summary>
    [NetMessage(MsgIds.WorldBase + 2, RateLimit = 5)]
    public struct WorldReadyMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    /// <summary>Host → all: a peer's in-game state.</summary>
    [NetMessage(MsgIds.WorldBase + 3, HostOnly = true)]
    public struct PeerStatusMsg : INetMessage
    {
        public byte Peer; public bool InGame;
        public void Write(BitWriter w) { w.WriteByte(Peer); w.WriteBool(InGame); }
        public void Read(BitReader r) { Peer = r.ReadByte(); InGame = r.ReadBool(); }
    }

    /// <summary>Host → clients: everyone loaded, release the start freeze.</summary>
    [NetMessage(MsgIds.WorldBase + 4, HostOnly = true)]
    public struct StartReleaseMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    /// <summary>Client → host: structure hashes of levels the client indexed.</summary>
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
            if (n > Max) n = 0;
            Levels = new ushort[n]; Hashes = new uint[n];
            for (int i = 0; i < n; i++) { Levels[i] = r.ReadUShort(); Hashes[i] = r.ReadUInt(); }
        }
    }

    /// <summary>Host → one client: the structure hash of a level differs. Carries the host's entry for diagnosis.</summary>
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

    /// <summary>Host → clients: the host went back to the main menu.</summary>
    [NetMessage(MsgIds.WorldBase + 7, HostOnly = true)]
    public struct ReturnToMenuMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    /// <summary>Client → host: send me the current run (I am at the menu / my scene got out of sync).</summary>
    [NetMessage(MsgIds.WorldBase + 8, RateLimit = 2)]
    public struct RequestRunMsg : INetMessage
    {
        public void Write(BitWriter w) { }
        public void Read(BitReader r) { }
    }

    /// <summary>Client → host: I left the run (went to the menu).</summary>
    [NetMessage(MsgIds.WorldBase + 9, RateLimit = 2)]
    public struct ClientLeftRunMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    // ------------------------------------------------------------------ flags

    /// <summary>Host → clients: a game flag changed (apply with save:false).</summary>
    [NetMessage(MsgIds.WorldBase + 10, HostOnly = true)]
    public struct FlagSetMsg : INetMessage
    {
        public string Name; public bool State; public string Data; public bool Presession;
        public void Write(BitWriter w) { w.WriteString(Name, 128); w.WriteBool(State); w.WriteString(Data ?? "", 512); w.WriteBool(Presession); }
        public void Read(BitReader r) { Name = r.ReadString(128); State = r.ReadBool(); Data = r.ReadString(512); Presession = r.ReadBool(); }
    }

    /// <summary>Client → host: I set a game flag locally, please make it authoritative.</summary>
    [NetMessage(MsgIds.WorldBase + 11, RateLimit = 60)]
    public struct FlagRequestMsg : INetMessage
    {
        public string Name; public bool State; public string Data; public bool Presession;
        public void Write(BitWriter w) { w.WriteString(Name, 128); w.WriteBool(State); w.WriteString(Data ?? "", 512); w.WriteBool(Presession); }
        public void Read(BitReader r) { Name = r.ReadString(128); State = r.ReadBool(); Data = r.ReadString(512); Presession = r.ReadBool(); }
    }

    // ------------------------------------------------------------------ win

    /// <summary>Host → clients: the run was won.</summary>
    [NetMessage(MsgIds.WorldBase + 12, HostOnly = true)]
    public struct RunWinMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    /// <summary>Client → host: a client triggered the win condition.</summary>
    [NetMessage(MsgIds.WorldBase + 13, RateLimit = 2)]
    public struct WinRequestMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }
}
