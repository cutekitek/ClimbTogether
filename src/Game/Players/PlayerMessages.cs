using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [NetMessage(MsgIds.PlayersBase + 0, RateLimit = 90)]
    public struct PoseMsg : INetMessage
    {
        public PoseState State;
        public void Write(BitWriter w) => State.Write(w);
        public void Read(BitReader r) { State = default; State.Read(r); }
    }

    [NetMessage(MsgIds.PlayersBase + 1, RateLimit = 60)]
    public struct HandEventMsg : INetMessage
    {
        public byte Hand;
        public bool Grab;
        public ushort Level;
        public Vector3 LocalPos;

        public void Write(BitWriter w)
        {
            w.WriteBits(Hand, 1); w.WriteBool(Grab);
            w.WriteVarUInt(Level); w.WritePos(LocalPos);
        }

        public void Read(BitReader r)
        {
            Hand = (byte)r.ReadBits(1); Grab = r.ReadBool();
            Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos();
        }
    }

    [NetMessage(MsgIds.PlayersBase + 3, RateLimit = 30)]
    public struct DamageTakenMsg : INetMessage
    {
        public float Amount;
        public string Type;
        public float HealthAfter;
        public void Write(BitWriter w) { w.WriteHalf(Amount); w.WriteString(Type, 32); w.WriteRanged(HealthAfter, 0f, 1f, 7); }
        public void Read(BitReader r) { Amount = r.ReadHalf(); Type = r.ReadString(32); HealthAfter = r.ReadRanged(0f, 1f, 7); }
    }

    [NetMessage(MsgIds.PlayersBase + 4, RateLimit = 10)]
    public struct TeleportedMsg : INetMessage
    {
        public ushort Level;
        public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    [NetMessage(MsgIds.PlayersBase + 5, RateLimit = 5)]
    public struct DiedMsg : INetMessage
    {
        public string Type;
        public ushort Level;
        public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteString(Type, 32); w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Type = r.ReadString(32); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    [NetMessage(MsgIds.PlayersBase + 6, RateLimit = 5)]
    public struct RespawnedMsg : INetMessage
    {
        public ushort Level;
        public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    [NetMessage(MsgIds.PlayersBase + 7, HostOnly = true, RateLimit = 10)]
    public struct RespawnAssignMsg : INetMessage
    {
        public ushort Level;
        public Vector3 LocalPos;
        public float Yaw;
        public bool Exact;
        public void Write(BitWriter w) { w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteAngle(Yaw); w.WriteBool(Exact); }
        public void Read(BitReader r) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Yaw = r.ReadAngle(); Exact = r.ReadBool(); }
    }

    [NetMessage(MsgIds.PlayersBase + 8, HostOnly = true, RateLimit = 20)]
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
            w.WriteBits((uint)n, 4);
            for (int i = 0; i < n; i++) { w.WriteByte(list[i].Peer); w.WriteBool(list[i].Alive); w.WriteBool(list[i].RespawnAssigned); }
        }

        public static List<RosterEntry> ReadList(BitReader r)
        {
            int n = (int)r.ReadBits(4);
            if (n > NetConst.MaxPlayers) { n = 0; r.MarkOverflow(); }
            var list = new List<RosterEntry>(n);
            for (int i = 0; i < n; i++) list.Add(new RosterEntry { Peer = r.ReadByte(), Alive = r.ReadBool(), RespawnAssigned = r.ReadBool() });
            return list;
        }
    }

    [NetMessage(MsgIds.PlayersBase + 9, HostOnly = true, RateLimit = 2)]
    public struct GameOverMsg : INetMessage
    {
        public string Type;
        public void Write(BitWriter w) => w.WriteString(Type, 32);
        public void Read(BitReader r) => Type = r.ReadString(32);
    }


    [NetMessage(MsgIds.PlayersBase + 10, RateLimit = 60)]
    public struct ProxyHitMsg : INetMessage
    {
        public float Amount;
        public string Type;
        public List<string> Tags;
        public ushort Level;
        public bool HasPosition;
        public Vector3 Position;
        public Vector3 Force;
        public Vector3 Direction;
        public float Intensity;
        public bool IsLight;
        public float Fire, Shock, Wet;
        public NetId Source;
        public bool PlayerAttack;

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
            w.WriteBool(PlayerAttack);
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
            PlayerAttack = r.ReadBool();
        }
    }

    public enum ProxyForceKind : byte { AddForce = 0, AddForceMaxVel = 1, TonguePull = 2, SetForce = 3, Acceleration = 4, ClampToAxis = 5 }

    [NetMessage(MsgIds.PlayersBase + 11, RateLimit = 120)]
    public struct ProxyForceMsg : INetMessage
    {
        public ProxyForceKind Kind;
        public Vector3 Force;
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

    [NetMessage(MsgIds.PlayersBase + 12, HostOnly = true, RateLimit = 30)]
    public struct ProxyGrappleMsg : INetMessage
    {
        public bool Grappled;
        public void Write(BitWriter w) => w.WriteBool(Grappled);
        public void Read(BitReader r) => Grappled = r.ReadBool();
    }

    [NetMessage(MsgIds.PlayersBase + 13, RateLimit = 30)]
    public struct ProxyEffectMsg : INetMessage
    {
        public string Effect;
        public float Amount;
        public void Write(BitWriter w) { w.WriteString(Effect, 16); w.WriteFloat(Amount); }
        public void Read(BitReader r) { Effect = r.ReadString(16); Amount = r.ReadFloat(); }
    }

    [NetMessage(MsgIds.PlayersBase + 14, HostOnly = true, RateLimit = 20)]
    public struct ProxyBuffMsg : INetMessage
    {
        public string Json;
        public void Write(BitWriter w) => w.WriteString(Json, 2048);
        public void Read(BitReader r) => Json = r.ReadString(2048);
    }

    [NetMessage(MsgIds.PlayersBase + 15, HostOnly = true, RateLimit = 5)]
    public struct ProxyKillMsg : INetMessage
    {
        public string Type;
        public void Write(BitWriter w) => w.WriteString(Type, 32);
        public void Read(BitReader r) => Type = r.ReadString(32);
    }
}
