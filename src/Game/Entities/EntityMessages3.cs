using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    // Wire ids: MsgIds.EntitiesBase + 34..40 (steered projectiles, carried props, vent victim, gantry battery, denizen pickups). +41: MassAbyss; +42..+47: EntityMessages4.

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
    /// Held victim → host (~10 Hz while the host-simulated vent arm holds this player): is the victim hanging on? The
    /// host's arm loses hand stamina while the victim hangs (vanilla PullTarget) and only checks "stuck" otherwise.
    /// </summary>
    [NetMessage(MsgIds.EntitiesBase + 37, RateLimit = 30)]
    public struct VentVictimMsg : INetMessage
    {
        public NetId Id;
        public bool Hanging;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteBool(Hanging); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Hanging = r.ReadBool(); }
    }

    /// <summary>Client → host: my puppet DEN_GantryTurret lost a powercell (OnRemoveBattery); run it on the real one.</summary>
    [NetMessage(MsgIds.EntitiesBase + 39, RateLimit = 10)]
    public struct GantryBatteryMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    /// <summary>
    /// Picker → host (client) / host → others: a denizen that is also a world item (slug grub, gold roach...) was picked
    /// up; hide it.
    /// </summary>
    [NetMessage(MsgIds.EntitiesBase + 40, RateLimit = 20)]
    public struct EntityTakenMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    /// <summary>Held victim → host: vanilla released me on my machine (ClearGrapple → ReleaseGrapple); let go.</summary>
    [NetMessage(MsgIds.EntitiesBase + 38, RateLimit = 10)]
    public struct VentReleaseMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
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
