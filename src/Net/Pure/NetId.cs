using System;

namespace ClimbTogether.Networking
{
    public readonly struct NetId : IEquatable<NetId>
    {
        public readonly uint Value;
        public NetId(uint value) { Value = value; }

        public const int LevelBits = 12, IndexBits = 19;
        public const uint MaxIndex = (1u << IndexBits) - 1u;

        public static readonly NetId None = default;
        public bool IsNone => Value == 0;
        public bool IsDynamic => (Value & 0x8000_0000u) != 0;
        public bool IsStatic => !IsNone && !IsDynamic;

        public static NetId Static(ushort levelInstance, uint index)
        {
            if (index >= MaxIndex) throw new ArgumentOutOfRangeException(nameof(index), "level has too many transforms");
            uint lvl = (uint)levelInstance & ((1u << LevelBits) - 1u);
            return new NetId((lvl << IndexBits) | (index + 1u));
        }

        public static NetId Dynamic(byte owner, uint counter) => new NetId(0x8000_0000u | ((uint)(owner & 0xFF) << 23) | (counter & 0x7F_FFFF));

        public ushort LevelInstance => IsStatic ? (ushort)(Value >> IndexBits) : (ushort)0;
        public uint Index => IsStatic ? (Value & MaxIndex) - 1u : 0u;
        public byte DynamicOwner => IsDynamic ? (byte)((Value >> 23) & 0xFF) : NetConst.InvalidPeer;
        public uint DynamicCounter => IsDynamic ? Value & 0x7F_FFFF : 0;

        public static ushort LevelInstanceKey(ushort levelInstance) => (ushort)(levelInstance & ((1 << LevelBits) - 1));

        public void Write(BitWriter w) => w.WriteVarUInt(Value);
        public static NetId Read(BitReader r) => new NetId(r.ReadVarUInt());

        public bool Equals(NetId o) => Value == o.Value;
        public override bool Equals(object obj) => obj is NetId o && o.Value == Value;
        public override int GetHashCode() => (int)Value;
        public static bool operator ==(NetId a, NetId b) => a.Value == b.Value;
        public static bool operator !=(NetId a, NetId b) => a.Value != b.Value;
        public override string ToString() => IsNone ? "NetId(none)" : IsDynamic ? $"NetId(dyn {DynamicOwner}:{DynamicCounter})" : $"NetId(lvl {LevelInstance}#{Index})";
    }
}
