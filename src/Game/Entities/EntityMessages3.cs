using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    // Wire ids: MsgIds.EntitiesBase + 34..36 (play-test 3: steered projectiles, carried turrets). +37..+45 reserved.

    /// <summary>
    /// Shooter → others (~20 Hz, unreliable): pose of a steered projectile (boomerang scissors, return rebar, homing).
    /// Their vanilla steering reads the LOCAL player (ENT_Player.playerObject / camera), so replicas never simulate it:
    /// they follow this stream (<see cref="ProjectileReplicaDriver"/>).
    /// </summary>
    [NetMessage(MsgIds.EntitiesBase + 34, RateLimit = 240)]
    public struct ProjectilePoseMsg : INetMessage
    {
        public uint Seq;
        /// <summary>Shared session time (Net.Time) of the sample.</summary>
        public double Time;
        public ushort Level;
        public Vector3 LocalPos;
        public Quaternion LocalRot;
        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Seq); w.WriteDouble(Time); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(LocalRot);
        }
        public void Read(BitReader r)
        {
            Seq = r.ReadVarUInt(); Time = r.ReadDouble(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); LocalRot = r.ReadRotation();
        }
    }

    /// <summary>Shooter → others: a steered projectile ended (caught, expired, destroyed); remove the replica.</summary>
    [NetMessage(MsgIds.EntitiesBase + 35, RateLimit = 120)]
    public struct ProjectileEndMsg : INetMessage
    {
        public uint Seq;
        public void Write(BitWriter w) { w.WriteVarUInt(Seq); }
        public void Read(BitReader r) { Seq = r.ReadVarUInt(); }
    }

    /// <summary>
    /// Carrying client → host (~20 Hz unreliable, final sample reliable): the pose of a DEN_Turret the client is
    /// holding (CL_Prop grab) or that is still settling after the client let go. The host moves its turret
    /// (kinematic while carried) so its AI aims and shoots from the new pose and its snapshots carry it to everyone.
    /// </summary>
    [NetMessage(MsgIds.EntitiesBase + 36, RateLimit = 60)]
    public struct TurretCarryMsg : INetMessage
    {
        public const byte FlagFinal = 1, FlagHeld = 2;
        public NetId Id;
        public byte Flags;
        public ushort Level;
        public Vector3 LocalPos;
        public Quaternion LocalRot;
        /// <summary>Level-local linear / angular velocity (used by the host when the carry ends).</summary>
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
}
