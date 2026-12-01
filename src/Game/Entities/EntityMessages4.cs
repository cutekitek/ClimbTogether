using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    // Wire ids: MsgIds.EntitiesBase + 42..47 (creatures pass: explosive roaches, bazaar roaches, the Nest mother).

    /// <summary>
    /// Client → authority: the local player killed this puppet roach directly (its <c>CL_Button</c> "Explode Sphere",
    /// whose UnityEvent calls <c>DEN_Roach.Kill("player")</c> and has no net id of its own). The authority runs the kill.
    /// </summary>
    [NetMessage(MsgIds.EntitiesBase + 42, RateLimit = 20)]
    public struct RoachKillRequestMsg : INetMessage
    {
        public NetId Id;
        public string Type;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteString(Type ?? "", 32); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Type = r.ReadString(32); }
    }

    /// <summary>
    /// Authority → others: a replicated roach's explosive death effect (<c>DEN_Roach.deathEffect</c> with a
    /// <c>UT_Explosion</c>, e.g. <c>Roach_Explosion</c> of <c>Denizen_Roach_Explosive</c>) was spawned at this level-local
    /// position. Every peer spawns the same effect there at once, so its explosion pushes and hurts that peer's own
    /// player with the vanilla force.
    /// </summary>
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

    /// <summary>
    /// Any peer → others (host relays): the Nest mother (<c>DEN_Mother</c>, a per-peer local scare; addressed by its
    /// static id) became angry on this machine. <see cref="Offender"/> is the player whose act enraged her (hits, a
    /// killed or eaten grub); only that player is crushed when <see cref="Crush"/> is set.
    /// </summary>
    [NetMessage(MsgIds.EntitiesBase + 44, RateLimit = 10)]
    public struct MotherAngerMsg : INetMessage
    {
        public NetId Id;
        public bool Crush;
        public byte Offender;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteBool(Crush); w.WriteByte(Offender); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Crush = r.ReadBool(); Offender = r.ReadByte(); }
    }

    /// <summary>
    /// Dropper → others (host relays): the layer vanilla <c>Inventory.DropItemIntoWorld</c> gave this dropped item
    /// (<c>Item.customDropLayer</c>, "Interactable No Collide"), sent when it differs from the prefab's layer (denizen
    /// items: roaches, grubs, rats...). Remote copies are built from the prefab and kept its layer, so a bazaar counter
    /// (<c>ENV_Barterer</c>: OverlapBox on its layer mask) never saw a roach another player put on it.
    /// </summary>
    [NetMessage(MsgIds.EntitiesBase + 45, RateLimit = 30)]
    public struct ItemDropLayerMsg : INetMessage
    {
        public NetId Id;
        public byte Layer;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Layer); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Layer = r.ReadByte(); }
    }
}
