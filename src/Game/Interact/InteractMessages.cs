using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    internal static class WireExt
    {
        public static void WriteJson(this BitWriter w, string s) => w.WriteBlob(Encoding.UTF8.GetBytes(s ?? ""));
        public static string ReadJson(this BitReader r, int max = 64 * 1024)
        {
            var b = r.ReadBlob(max);
            return b == null ? "" : Encoding.UTF8.GetString(b);
        }
    }


    [NetMessage(MsgIds.InteractBase + 0, RateLimit = 20)]
    public struct ItemPickupRequest : INetMessage
    {
        public NetId Id; public bool Recheck;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Recheck); }
        public void Read(BitReader r) { Id = NetId.Read(r); Recheck = r.ReadBool(); }
    }

    [NetMessage(MsgIds.InteractBase + 1, HostOnly = true)]
    public struct ItemTaken : INetMessage
    {
        public NetId Id; public byte Peer;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte(Peer); }
        public void Read(BitReader r) { Id = NetId.Read(r); Peer = r.ReadByte(); }
    }

    public enum DenyReason : byte { Taken = 0, Gone = 1, NotAllowed = 2 }

    [NetMessage(MsgIds.InteractBase + 2, HostOnly = true)]
    public struct ItemPickupDenied : INetMessage
    {
        public NetId Id; public DenyReason Reason;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Reason); }
        public void Read(BitReader r) { Id = NetId.Read(r); Reason = (DenyReason)r.ReadByte(); }
    }

    [NetMessage(MsgIds.InteractBase + 3, RateLimit = 30)]
    public struct ItemRemoved : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) => Id.Write(w);
        public void Read(BitReader r) => Id = NetId.Read(r);
    }

    public enum ItemUseKind : byte { Use = 0, StopUse = 1, Eat = 2 }

    [NetMessage(MsgIds.InteractBase + 5, RateLimit = 30)]
    public struct ItemUseEvent : INetMessage
    {
        public byte Hand; public ItemUseKind Kind; public string Prefab;
        public void Write(BitWriter w) { w.WriteBits(Hand, 1); w.WriteBits((uint)Kind, 2); w.WriteString(Prefab ?? "", 96); }
        public void Read(BitReader r) { Hand = (byte)r.ReadBits(1); Kind = (ItemUseKind)r.ReadBits(2); Prefab = r.ReadString(96); }
    }


    public enum HandholdEventKind : byte { Break = 0, PitonBreak = 1 }

    [NetMessage(MsgIds.InteractBase + 10, RateLimit = 20)]
    public struct HandholdEvent : INetMessage
    {
        public NetId Id; public HandholdEventKind Kind;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (HandholdEventKind)r.ReadByte(); }
    }

    [NetMessage(MsgIds.InteractBase + 11, RateLimit = 20)]
    public struct HandholdHammer : INetMessage
    {
        public NetId Id; public float Amount; public bool Secure; public float SecureAmount; public float OffsetAmount;
        public void Write(BitWriter w) { Id.Write(w); w.WriteHalf(Amount); w.WriteBool(Secure); w.WriteHalf(SecureAmount); w.WriteHalf(OffsetAmount); }
        public void Read(BitReader r) { Id = NetId.Read(r); Amount = r.ReadHalf(); Secure = r.ReadBool(); SecureAmount = r.ReadHalf(); OffsetAmount = r.ReadHalf(); }
    }


    [NetMessage(MsgIds.InteractBase + 20, RateLimit = 20)]
    public struct ButtonPress : INetMessage
    {
        public NetId Id; public bool HasToggle; public bool State;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(HasToggle); w.WriteBool(State); }
        public void Read(BitReader r) { Id = NetId.Read(r); HasToggle = r.ReadBool(); State = r.ReadBool(); }
    }

    [NetMessage(MsgIds.InteractBase + 21, RateLimit = 20)]
    public struct HoldChange : INetMessage
    {
        public NetId Id; public bool Start; public float Value;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Start); w.WriteFloat(Value); }
        public void Read(BitReader r) { Id = NetId.Read(r); Start = r.ReadBool(); Value = r.ReadFloat(); }
    }

    [NetMessage(MsgIds.InteractBase + 22, HostOnly = true)]
    public struct HoldDenied : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) => Id.Write(w);
        public void Read(BitReader r) => Id = NetId.Read(r);
    }

    [NetMessage(MsgIds.InteractBase + 23, RateLimit = 40)]
    public struct LeverAngle : INetMessage
    {
        public NetId Id; public float Angle;
        public void Write(BitWriter w) { Id.Write(w); w.WriteFloat(Angle); }
        public void Read(BitReader r) { Id = NetId.Read(r); Angle = r.ReadFloat(); }
    }


    [NetMessage(MsgIds.InteractBase + 30, RateLimit = 60)]
    public struct PropDamage : INetMessage
    {
        public NetId Id; public float Amount; public string Type;
        public void Write(BitWriter w) { Id.Write(w); w.WriteFloat(Amount); w.WriteString(Type ?? "", 64); }
        public void Read(BitReader r) { Id = NetId.Read(r); Amount = r.ReadFloat(); Type = r.ReadString(64); }
    }

    [NetMessage(MsgIds.InteractBase + 31, RateLimit = 30)]
    public struct PropKilled : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) => Id.Write(w);
        public void Read(BitReader r) => Id = NetId.Read(r);
    }


    public enum DeviceKind : byte { Vending = 0, RationVendor = 1 }

    [NetMessage(MsgIds.InteractBase + 40, HostOnly = true)]
    public struct DeviceState : INetMessage
    {
        public NetId Id; public DeviceKind Kind; public string Json;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); w.WriteJson(Json); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (DeviceKind)r.ReadByte(); Json = r.ReadJson(); }
    }

    [NetMessage(MsgIds.InteractBase + 41, RateLimit = 10)]
    public struct LevelStateRequest : INetMessage
    {
        public ushort Level;
        public void Write(BitWriter w) => w.WriteVarUInt(Level);
        public void Read(BitReader r) => Level = (ushort)r.ReadVarUInt();
    }

    public enum DeviceActionKind : byte { VendBuy = 0, VendKill = 1 }

    [NetMessage(MsgIds.InteractBase + 42, RateLimit = 10)]
    public struct DeviceAction : INetMessage
    {
        public NetId Id; public DeviceActionKind Kind; public int Arg;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); w.WriteVarInt(Arg); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (DeviceActionKind)r.ReadByte(); Arg = r.ReadVarInt(); }
    }


    [NetMessage(MsgIds.InteractBase + 50, RateLimit = 10)]
    public struct SeatClaim : INetMessage
    {
        public NetId Id; public bool Claim;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Claim); }
        public void Read(BitReader r) { Id = NetId.Read(r); Claim = r.ReadBool(); }
    }

    [NetMessage(MsgIds.InteractBase + 51, HostOnly = true)]
    public struct SeatState : INetMessage
    {
        public NetId Id; public byte Occupant;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte(Occupant); }
        public void Read(BitReader r) { Id = NetId.Read(r); Occupant = r.ReadByte(); }
    }

    [NetMessage(MsgIds.InteractBase + 52, HostOnly = true)]
    public struct SeatDenied : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) => Id.Write(w);
        public void Read(BitReader r) => Id = NetId.Read(r);
    }
}
