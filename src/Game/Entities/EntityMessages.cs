using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    [NetMessage(MsgIds.EntitiesBase + 0, RateLimit = 60)]
    public struct EntityKilledMsg : INetMessage
    {
        public NetId Id;
        public string Type;
        public byte Killer;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteString(Type, 64); w.WriteByte(Killer); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Type = r.ReadString(64); Killer = r.ReadByte(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 1, RateLimit = 40)]
    public struct DamageRequestMsg : INetMessage
    {
        public NetId Id;
        public short Hitbox;
        public float Amount;
        public string Type;
        public string[] Tags;
        public ushort Level;
        public Vector3 LocalPos;
        public Vector3 Direction;
        public Vector3 Force;
        public float Intensity;
        public bool IsLight;
        public float Fire, Wet, Shock;

        public void Write(BitWriter w)
        {
            w.WriteNetId(Id); w.WriteVarInt(Hitbox); w.WriteFloat(Amount); w.WriteString(Type, 64);
            int n = Tags == null ? 0 : Mathf.Min(Tags.Length, 12);
            w.WriteByte((byte)n);
            for (int i = 0; i < n; i++) w.WriteString(Tags[i], 48);
            w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteHalfVector3(Direction); w.WriteHalfVector3(Force);
            w.WriteHalf(Intensity); w.WriteBool(IsLight); w.WriteHalf(Fire); w.WriteHalf(Wet); w.WriteHalf(Shock);
        }

        public void Read(BitReader r)
        {
            Id = r.ReadNetId(); Hitbox = (short)r.ReadVarInt(); Amount = r.ReadFloat(); Type = r.ReadString(64);
            int n = r.ReadByte();
            if (n > 12) { n = 0; r.MarkOverflow(); }
            Tags = new string[n];
            for (int i = 0; i < n; i++) Tags[i] = r.ReadString(48);
            Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Direction = r.ReadHalfVector3(); Force = r.ReadHalfVector3();
            Intensity = r.ReadHalf(); IsLight = r.ReadBool(); Fire = r.ReadHalf(); Wet = r.ReadHalf(); Shock = r.ReadHalf();
        }
    }

    [NetMessage(MsgIds.EntitiesBase + 2, RateLimit = 60)]
    public struct EntityAttackMsg : INetMessage
    {
        public NetId Id; public byte Attack;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Attack); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Attack = r.ReadByte(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 3, RateLimit = 60)]
    public struct EntityHurtMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 4, RateLimit = 60)]
    public struct TurretShotMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 5, RateLimit = 120)]
    public struct ProjectileMsg : INetMessage
    {
        public const byte KindInit = 0, KindVelMult = 1, KindTarget = 2, KindImpact = 3;
        public byte Kind;
        public uint Seq;
        public string Prefab;
        public ushort Level;
        public Vector3 LocalPos;
        public Quaternion LocalRot;
        public Vector3 LocalVelocity;
        public float VelMult;
        public NetId Source;
        public byte SourcePeer;
        public NetId TargetEntity;
        public byte TargetPeer;

        public void Write(BitWriter w)
        {
            w.WriteByte(Kind); w.WriteVarUInt(Seq);
            if (Kind == KindInit)
            {
                w.WriteString(Prefab, 96); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(LocalRot);
                w.WriteVector3(LocalVelocity); w.WriteHalf(VelMult); w.WriteNetId(Source); w.WriteByte(SourcePeer); w.WriteByte(TargetPeer);
            }
            else if (Kind == KindVelMult) { w.WriteHalf(VelMult); w.WriteVarUInt(Level); w.WritePos(LocalPos); }
            else if (Kind == KindImpact) { w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(LocalRot); }
            else { w.WriteNetId(TargetEntity); w.WriteByte(TargetPeer); }
        }

        public void Read(BitReader r)
        {
            Kind = r.ReadByte(); Seq = r.ReadVarUInt();
            if (Kind == KindInit)
            {
                Prefab = r.ReadString(96); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); LocalRot = r.ReadRotation();
                LocalVelocity = r.ReadVector3(); VelMult = r.ReadHalf(); Source = r.ReadNetId(); SourcePeer = r.ReadByte(); TargetPeer = r.ReadByte();
            }
            else if (Kind == KindVelMult) { VelMult = r.ReadHalf(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
            else if (Kind == KindImpact) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); LocalRot = r.ReadRotation(); }
            else { TargetEntity = r.ReadNetId(); TargetPeer = r.ReadByte(); }
        }
    }

    [NetMessage(MsgIds.EntitiesBase + 6, RateLimit = 12)]
    public struct MassReportMsg : INetMessage
    {
        public float TravelDistance;
        public float MassResist, MassSpeedMult, MassSlow, LimitMassDistance;
        public float FrameMult;
        public float ZoneMult;
        public void Write(BitWriter w)
        {
            w.WriteFloat(TravelDistance); w.WriteHalf(MassResist); w.WriteHalf(MassSpeedMult); w.WriteHalf(MassSlow);
            w.WriteHalf(LimitMassDistance); w.WriteHalf(FrameMult); w.WriteHalf(ZoneMult);
        }
        public void Read(BitReader r)
        {
            TravelDistance = r.ReadFloat(); MassResist = r.ReadHalf(); MassSpeedMult = r.ReadHalf(); MassSlow = r.ReadHalf();
            LimitMassDistance = r.ReadHalf(); FrameMult = r.ReadHalf(); ZoneMult = r.ReadHalf();
        }
    }

    [NetMessage(MsgIds.EntitiesBase + 8, RateLimit = 20)]
    public struct MassCommandMsg : INetMessage
    {
        public byte Cmd; public float Value;
        public void Write(BitWriter w) { w.WriteByte(Cmd); w.WriteFloat(Value); }
        public void Read(BitReader r) { Cmd = r.ReadByte(); Value = r.ReadFloat(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 12, RateLimit = 40)]
    public struct MassEventMsg : INetMessage
    {
        private const int MaxCalls = 24;

        public MassSource Source;
        public byte Flags;
        public bool Chamber;
        public MassCall[] Calls;

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Source.Id); w.WriteVarUInt(Source.Level); w.WriteByte(Flags); w.WriteBool(Chamber);
            int n = System.Math.Min(Calls?.Length ?? 0, MaxCalls);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) { w.WriteByte((byte)Calls[i].Cmd); w.WriteFloat(Calls[i].Value); w.WriteVarUInt(Calls[i].Level); }
        }

        public void Read(BitReader r)
        {
            Source.Id = r.ReadVarUInt(); Source.Level = (ushort)r.ReadVarUInt(); Flags = r.ReadByte(); Chamber = r.ReadBool();
            uint n = r.ReadVarUInt();
            if (n > MaxCalls) { r.MarkOverflow(); n = 0; }
            Calls = new MassCall[n];
            for (int i = 0; i < n; i++) Calls[i] = new MassCall((MassCmd)r.ReadByte(), r.ReadFloat(), (ushort)r.ReadVarUInt());
        }
    }

    [NetMessage(MsgIds.EntitiesBase + 9, HostOnly = true)]
    public struct TickAttachMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 10, RateLimit = 30)]
    public struct GripHitMsg : INetMessage
    {
        public const byte FlagDrop = 1;
        public const byte FlagWithThreshold = 2;
        public const byte FlagGate = 4;
        public const byte FlagOnlyHanging = 8;
        public const byte FlagCanResist = 16;

        public byte Flags;
        public float Cooldown;
        public float Threshold;
        public float Stamina;
        public void Write(BitWriter w) { w.WriteByte(Flags); w.WriteHalf(Cooldown); w.WriteHalf(Threshold); w.WriteHalf(Stamina); }
        public void Read(BitReader r) { Flags = r.ReadByte(); Cooldown = r.ReadHalf(); Threshold = r.ReadHalf(); Stamina = r.ReadHalf(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 11, RateLimit = 20)]
    public struct EggSackMsg : INetMessage
    {
        public const byte KindHitRequest = 0, KindDamaged = 1, KindSpawnStart = 2;
        public NetId Id; public byte Kind;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Kind); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Kind = r.ReadByte(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 32, RateLimit = 40)]
    public struct TongueHitMsg : INetMessage
    {
        public byte Tongue, Part;
        public DamageRequestMsg Hit;
        public void Write(BitWriter w) { w.WriteByte(Tongue); w.WriteByte(Part); Hit.Write(w); }
        public void Read(BitReader r) { Tongue = r.ReadByte(); Part = r.ReadByte(); Hit = default; Hit.Read(r); }
    }

    [NetMessage(MsgIds.EntitiesBase + 33, RateLimit = 10)]
    public struct TongueReleaseMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    internal static class DamageWire
    {
        public static DamageRequestMsg From(NetId id, short hitbox, Damageable.DamageInfo info)
        {
            var m = new DamageRequestMsg
            {
                Id = id, Hitbox = hitbox, Amount = Mathf.Clamp(info.amount, -1000f, 1000f), Type = info.type ?? "",
                Tags = info.tags != null ? info.tags.ToArray() : new string[0],
                Direction = info.direction, Force = info.force, Intensity = info.intensity, IsLight = info.isLight,
            };
            m.Level = LevelSpace.ToLocal(info.position, out m.LocalPos);
            if (info.hitEffects != null) { m.Fire = info.hitEffects.fire; m.Wet = info.hitEffects.wet; m.Shock = info.hitEffects.shock; }
            return m;
        }

        public static Damageable.DamageInfo ToInfo(in DamageRequestMsg m, GameEntity source)
        {
            var info = new Damageable.DamageInfo
            {
                amount = Finite(m.Amount) ? Mathf.Clamp(m.Amount, 0f, 500f) : 0f,
                type = m.Type ?? "",
                tags = new List<string>(m.Tags ?? new string[0]),
                direction = Finite(m.Direction) ? m.Direction : Vector3.zero,
                force = Finite(m.Force) ? m.Force : Vector3.zero,
                intensity = Finite(m.Intensity) ? m.Intensity : 1f,
                isLight = m.IsLight,
                sourceEntity = source,
            };
            if (Finite(m.LocalPos) && LevelSpace.TryToWorld(m.Level, m.LocalPos, out var wp)) info.position = wp;
            float fire = Effect(m.Fire), wet = Effect(m.Wet), shock = Effect(m.Shock);
            if (fire > 0f || wet > 0f || shock > 0f)
                info.hitEffects = new GameEntity.EntityEffects { fire = fire, wet = wet, shock = shock };
            return info;
        }

        private static bool Finite(float v) => Players.Finite.Ok(v);
        private static bool Finite(Vector3 v) => Players.Finite.Ok(v);
        private static float Effect(float v) => Finite(v) ? Mathf.Clamp(v, 0f, 60f) : 0f;
    }

    [NetMessage(MsgIds.EntitiesBase + 34, RateLimit = 240)]
    public struct ProjectilePoseMsg : INetMessage
    {
        public uint Seq;
        public double Time;
        public ushort Level;
        public Vector3 LocalPos;
        public Quaternion LocalRot;
        public bool Tethered;
        public bool Stuck;
        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Seq); w.WriteDouble(Time); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(LocalRot); w.WriteBool(Tethered); w.WriteBool(Stuck);
        }
        public void Read(BitReader r)
        {
            Seq = r.ReadVarUInt(); Time = r.ReadDouble(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); LocalRot = r.ReadRotation(); Tethered = r.ReadBool(); Stuck = r.ReadBool();
        }
    }

    [NetMessage(MsgIds.EntitiesBase + 35, RateLimit = 120)]
    public struct ProjectileEndMsg : INetMessage
    {
        public uint Seq;
        public void Write(BitWriter w) { w.WriteVarUInt(Seq); }
        public void Read(BitReader r) { Seq = r.ReadVarUInt(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 37, RateLimit = 30)]
    public struct VentVictimMsg : INetMessage
    {
        public NetId Id;
        public bool Hanging;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteBool(Hanging); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Hanging = r.ReadBool(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 39, RateLimit = 10)]
    public struct GantryBatteryMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 40, RateLimit = 20)]
    public struct EntityTakenMsg : INetMessage
    {
        public NetId Id; public byte Picker; public bool Refused, InWorld;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Picker); w.WriteBool(Refused); w.WriteBool(InWorld); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Picker = r.ReadByte(); Refused = r.ReadBool(); InWorld = r.ReadBool(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 38, RateLimit = 10)]
    public struct VentReleaseMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 36, RateLimit = 60)]
    public struct TurretCarryMsg : INetMessage
    {
        public const byte FlagFinal = 1, FlagHeld = 2;
        public NetId Id;
        public byte Flags;
        public ushort Level;
        public Vector3 LocalPos;
        public Quaternion LocalRot;
        public Vector3 LocalVel, LocalAngVel;
        public void Write(BitWriter w)
        {
            w.WriteNetId(Id); w.WriteByte(Flags); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(LocalRot);
            w.WriteHalfVector3(LocalVel); w.WriteHalfVector3(LocalAngVel);
        }
        public void Read(BitReader r)
        {
            Id = r.ReadNetId(); Flags = r.ReadByte(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); LocalRot = r.ReadRotation();
            LocalVel = r.ReadHalfVector3(); LocalAngVel = r.ReadHalfVector3();
        }
    }

    [NetMessage(MsgIds.EntitiesBase + 42, RateLimit = 20)]
    public struct RoachKillRequestMsg : INetMessage
    {
        public NetId Id;
        public string Type;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteString(Type ?? "", 32); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Type = r.ReadString(32); }
    }

    [NetMessage(MsgIds.EntitiesBase + 43, RateLimit = 60)]
    public struct RoachDeathFxMsg : INetMessage
    {
        public NetId Id;
        public ushort Level;
        public Vector3 LocalPos;
        public string Prefab;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteString(Prefab ?? "", 96); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Prefab = r.ReadString(96); }
    }

    [NetMessage(MsgIds.EntitiesBase + 44, RateLimit = 10)]
    public struct MotherAngerMsg : INetMessage
    {
        public NetId Id;
        public bool Crush;
        public byte Offender;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteBool(Crush); w.WriteByte(Offender); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Crush = r.ReadBool(); Offender = r.ReadByte(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 55, RateLimit = 10)]
    public struct MotherTradeMsg : INetMessage
    {
        public NetId Id;
        public byte Trade;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Trade); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Trade = r.ReadByte(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 45, RateLimit = 30)]
    public struct ItemDropLayerMsg : INetMessage
    {
        public NetId Id;
        public byte Layer;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Layer); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Layer = r.ReadByte(); }
    }
}
