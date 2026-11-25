using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>Wire ids of the Players module (MsgIds.PlayersBase + 0..63).</summary>
    internal static class PlayerMsgIds
    {
        public const ushort Pose = MsgIds.PlayersBase + 0;
        public const ushort HandEvent = MsgIds.PlayersBase + 1;
        public const ushort HeldItem = MsgIds.PlayersBase + 2;
        public const ushort DamageTaken = MsgIds.PlayersBase + 3;
        public const ushort Teleported = MsgIds.PlayersBase + 4;
        public const ushort Died = MsgIds.PlayersBase + 5;
        public const ushort Respawned = MsgIds.PlayersBase + 6;
        public const ushort RespawnAssign = MsgIds.PlayersBase + 7;
        public const ushort Roster = MsgIds.PlayersBase + 8;
        public const ushort GameOver = MsgIds.PlayersBase + 9;
        public const ushort ProxyHit = MsgIds.PlayersBase + 10;
        public const ushort ProxyForce = MsgIds.PlayersBase + 11;
        public const ushort ProxyGrapple = MsgIds.PlayersBase + 12;
        public const ushort ProxyEffect = MsgIds.PlayersBase + 13;
        public const ushort ProxyBuff = MsgIds.PlayersBase + 14;
        public const ushort ProxyKill = MsgIds.PlayersBase + 15;
    }

    /// <summary>Owner → others, unreliable, ~30 Hz on change + 2 s keyframe. Stamp = ctx.SentTime (host session time).</summary>
    [NetMessage(PlayerMsgIds.Pose, RateLimit = 90)]
    public struct PoseMsg : INetMessage
    {
        public PoseState State;
        public void Write(BitWriter w) => State.Write(w);
        public void Read(BitReader r) { State = default; State.Read(r); }
    }

    /// <summary>Owner → others, reliable: a hand grabbed/released something (crisp puppet hand snap).</summary>
    [NetMessage(PlayerMsgIds.HandEvent, RateLimit = 60)]
    public struct HandEventMsg : INetMessage
    {
        public byte Hand;          // 0/1
        public bool Grab;          // false = release
        public byte State;         // ENT_Player.InteractType
        public NetId Handhold;     // StaticIds id of the hold target transform, None if unknown/dynamic
        public ushort Level;
        public Vector3 LocalPos;   // hold point, level-local

        public void Write(BitWriter w)
        {
            w.WriteBits(Hand, 1); w.WriteBool(Grab); w.WriteBits(State, 3);
            w.WriteNetId(Handhold);
            w.WriteVarUInt(Level); w.WritePos(LocalPos);
        }

        public void Read(BitReader r)
        {
            Hand = (byte)r.ReadBits(1); Grab = r.ReadBool(); State = (byte)r.ReadBits(3);
            Handhold = r.ReadNetId();
            Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos();
        }
    }

    /// <summary>Owner → others, reliable: item held in a hand changed (Item.prefabName, "" = empty).</summary>
    [NetMessage(PlayerMsgIds.HeldItem, RateLimit = 20)]
    public struct HeldItemMsg : INetMessage
    {
        public byte Hand;
        public string PrefabName;
        public void Write(BitWriter w) { w.WriteBits(Hand, 1); w.WriteString(PrefabName, 64); }
        public void Read(BitReader r) { Hand = (byte)r.ReadBits(1); PrefabName = r.ReadString(64); }
    }

    /// <summary>Owner → others, reliable: the real player took damage (puppet flash / log).</summary>
    [NetMessage(PlayerMsgIds.DamageTaken, RateLimit = 30)]
    public struct DamageTakenMsg : INetMessage
    {
        public float Amount;
        public string Type;
        public float HealthAfter; // 0..1
        public void Write(BitWriter w) { w.WriteHalf(Amount); w.WriteString(Type, 32); w.WriteRanged(HealthAfter, 0f, 1f, 7); }
        public void Read(BitReader r) { Amount = r.ReadHalf(); Type = r.ReadString(32); HealthAfter = r.ReadRanged(0f, 1f, 7); }
    }

    /// <summary>Owner → others, reliable: the real player teleported (puppet snaps, no interpolation).</summary>
    [NetMessage(PlayerMsgIds.Teleported, RateLimit = 10)]
    public struct TeleportedMsg : INetMessage
    {
        public ushort Level;
        public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    /// <summary>Owner → all (incl. itself), reliable: the owner's player died at (Level, LocalPos).</summary>
    [NetMessage(PlayerMsgIds.Died, RateLimit = 5)]
    public struct DiedMsg : INetMessage
    {
        public string Type;
        public ushort Level;
        public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteString(Type, 32); w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Type = r.ReadString(32); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    /// <summary>Owner → all, reliable: the owner's player is alive again at (Level, LocalPos).</summary>
    [NetMessage(PlayerMsgIds.Respawned, RateLimit = 5)]
    public struct RespawnedMsg : INetMessage
    {
        public ushort Level;
        public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    /// <summary>Host → dead peer, reliable: respawn at this spot (a breakroom above the death point) once its level is loaded.</summary>
    [NetMessage(PlayerMsgIds.RespawnAssign, HostOnly = true, RateLimit = 10)]
    public struct RespawnAssignMsg : INetMessage
    {
        public ushort Level;
        public Vector3 LocalPos;
        public float Yaw;
        public void Write(BitWriter w) { w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteAngle(Yaw); }
        public void Read(BitReader r) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Yaw = r.ReadAngle(); }
    }

    /// <summary>Host → all, reliable: authoritative alive/dead state of every player.</summary>
    [NetMessage(PlayerMsgIds.Roster, HostOnly = true, RateLimit = 20)]
    public struct RosterMsg : INetMessage
    {
        public List<RosterEntry> Entries;

        public void Write(BitWriter w) => RosterEntry.WriteList(w, Entries);
        public void Read(BitReader r) => Entries = RosterEntry.ReadList(r);
    }

    public struct RosterEntry
    {
        public byte Peer;
        public bool Alive;
        public bool RespawnAssigned;

        public static void WriteList(BitWriter w, List<RosterEntry> list)
        {
            int n = list == null ? 0 : Mathf.Min(list.Count, NetConst.MaxPlayers);
            w.WriteBits((uint)n, 3);
            for (int i = 0; i < n; i++) { w.WriteByte(list[i].Peer); w.WriteBool(list[i].Alive); w.WriteBool(list[i].RespawnAssigned); }
        }

        public static List<RosterEntry> ReadList(BitReader r)
        {
            int n = (int)r.ReadBits(3);
            if (n > NetConst.MaxPlayers) n = NetConst.MaxPlayers;
            var list = new List<RosterEntry>(n);
            for (int i = 0; i < n; i++) list.Add(new RosterEntry { Peer = r.ReadByte(), Alive = r.ReadBool(), RespawnAssigned = r.ReadBool() });
            return list;
        }
    }

    /// <summary>Host → all (incl. itself), reliable: every player is dead → run the vanilla game-over flow.</summary>
    [NetMessage(PlayerMsgIds.GameOver, HostOnly = true, RateLimit = 2)]
    public struct GameOverMsg : INetMessage
    {
        public string Type;
        public void Write(BitWriter w) => w.WriteString(Type, 32);
        public void Read(BitReader r) => Type = r.ReadString(32);
    }

    // ---------------- Proxy → owner forwarding (any peer → owning peer) ----------------

    /// <summary>Damage dealt to a RemotePlayerProxy; the owner applies it to its real ENT_Player.</summary>
    [NetMessage(PlayerMsgIds.ProxyHit, RateLimit = 60)]
    public struct ProxyHitMsg : INetMessage
    {
        public float Amount;
        public string Type;
        public List<string> Tags;
        public ushort Level;          // frame of Position
        public bool HasPosition;
        public Vector3 Position;      // level-local
        public Vector3 Force;         // world (rotation-identical on every machine)
        public Vector3 Direction;
        public float Intensity;
        public bool IsLight;
        public float Fire, Shock, Wet; // hitEffects
        public NetId Source;          // NetObject id of the attacker, None if unknown

        public void Write(BitWriter w)
        {
            w.WriteFloat(Amount);
            w.WriteString(Type, 32);
            int n = Tags == null ? 0 : Mathf.Min(Tags.Count, 15);
            w.WriteBits((uint)n, 4);
            for (int i = 0; i < n; i++) w.WriteString(Tags[i], 32);
            w.WriteVarUInt(Level);
            w.WriteBool(HasPosition);
            if (HasPosition) w.WritePos(Position);
            w.WriteHalfVector3(Force);
            w.WriteHalfVector3(Direction);
            w.WriteHalf(Intensity);
            w.WriteBool(IsLight);
            w.WriteHalf(Fire); w.WriteHalf(Shock); w.WriteHalf(Wet);
            w.WriteNetId(Source);
        }

        public void Read(BitReader r)
        {
            Amount = r.ReadFloat();
            Type = r.ReadString(32);
            int n = (int)r.ReadBits(4);
            Tags = new List<string>(n);
            for (int i = 0; i < n; i++) Tags.Add(r.ReadString(32));
            Level = (ushort)r.ReadVarUInt();
            HasPosition = r.ReadBool();
            Position = HasPosition ? r.ReadPos() : Vector3.zero;
            Force = r.ReadHalfVector3();
            Direction = r.ReadHalfVector3();
            Intensity = r.ReadHalf();
            IsLight = r.ReadBool();
            Fire = r.ReadHalf(); Shock = r.ReadHalf(); Wet = r.ReadHalf();
            Source = r.ReadNetId();
        }
    }

    public enum ProxyForceKind : byte { AddForce = 0, AddForceMaxVel = 1, TonguePull = 2, SetForce = 3, Acceleration = 4 }

    /// <summary>Force/pull applied to a proxy (coalesced per frame for AddForce/TonguePull).</summary>
    [NetMessage(PlayerMsgIds.ProxyForce, RateLimit = 120)]
    public struct ProxyForceMsg : INetMessage
    {
        public ProxyForceKind Kind;
        public Vector3 Force;     // world
        public float MaxVel;
        public float MaxVelScale;
        public string Source;

        public void Write(BitWriter w)
        {
            w.WriteBits((uint)Kind, 3);
            w.WriteVector3(Force);
            if (Kind == ProxyForceKind.AddForceMaxVel) { w.WriteFloat(MaxVel); w.WriteFloat(MaxVelScale); }
            w.WriteString(Source, 32);
        }

        public void Read(BitReader r)
        {
            Kind = (ProxyForceKind)r.ReadBits(3);
            Force = r.ReadVector3();
            if (Kind == ProxyForceKind.AddForceMaxVel) { MaxVel = r.ReadFloat(); MaxVelScale = r.ReadFloat(); }
            Source = r.ReadString(32);
        }
    }

    [NetMessage(PlayerMsgIds.ProxyGrapple, RateLimit = 30)]
    public struct ProxyGrappleMsg : INetMessage
    {
        public bool Grappled;
        public void Write(BitWriter w) => w.WriteBool(Grappled);
        public void Read(BitReader r) => Grappled = r.ReadBool();
    }

    [NetMessage(PlayerMsgIds.ProxyEffect, RateLimit = 30)]
    public struct ProxyEffectMsg : INetMessage
    {
        public string Effect;
        public float Amount;
        public void Write(BitWriter w) { w.WriteString(Effect, 16); w.WriteFloat(Amount); }
        public void Read(BitReader r) { Effect = r.ReadString(16); Amount = r.ReadFloat(); }
    }

    /// <summary>A BuffContainer added to a proxy (JsonUtility of the container).</summary>
    [NetMessage(PlayerMsgIds.ProxyBuff, RateLimit = 20)]
    public struct ProxyBuffMsg : INetMessage
    {
        public string Json;
        public void Write(BitWriter w) => w.WriteString(Json, 2048);
        public void Read(BitReader r) => Json = r.ReadString(2048);
    }

    /// <summary>Something called Kill() on a proxy (scripted instant kills).</summary>
    [NetMessage(PlayerMsgIds.ProxyKill, RateLimit = 5)]
    public struct ProxyKillMsg : INetMessage
    {
        public string Type;
        public void Write(BitWriter w) => w.WriteString(Type, 32);
        public void Read(BitReader r) => Type = r.ReadString(32);
    }
}
