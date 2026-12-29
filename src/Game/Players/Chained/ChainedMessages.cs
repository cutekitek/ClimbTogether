using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    [NetMessage(MsgIds.PlayersBase + 59, HostOnly = true, RateLimit = 30)]
    public struct ChainTableMsg : INetMessage
    {
        public bool Enabled;
        public float Length;
        public List<byte> Order;
        public uint Cuts;

        public void Write(BitWriter w)
        {
            w.WriteBool(Enabled);
            w.WriteHalf(Length);
            int n = Order == null ? 0 : Mathf.Min(Order.Count, NetConst.MaxPlayers);
            w.WriteBits((uint)n, 4);
            for (int i = 0; i < n; i++) w.WriteBits(Order[i], 4);
            w.WriteBits(Cuts, NetConst.MaxPlayers);
        }

        public void Read(BitReader r)
        {
            Enabled = r.ReadBool();
            Length = r.ReadHalf();
            int n = (int)r.ReadBits(4);
            if (n > NetConst.MaxPlayers) { n = 0; r.MarkOverflow(); }
            Order = new List<byte>(n);
            for (int i = 0; i < n; i++) Order.Add((byte)r.ReadBits(4));
            Cuts = r.ReadBits(NetConst.MaxPlayers);
        }
    }

    [NetMessage(MsgIds.PlayersBase + 61, HostOnly = true, RateLimit = 30)]
    public struct ChainBreakMsg : INetMessage
    {
        public byte A, B;
        public bool LoneA, LoneB;
        public RopeCorner At;

        public void Write(BitWriter w)
        {
            w.WriteBits(A, 4);
            w.WriteBits(B, 4);
            w.WriteBool(LoneA);
            w.WriteBool(LoneB);
            w.WriteVarUInt(At.Level);
            w.WritePos(At.Local);
        }

        public void Read(BitReader r)
        {
            A = (byte)r.ReadBits(4);
            B = (byte)r.ReadBits(4);
            LoneA = r.ReadBool();
            LoneB = r.ReadBool();
            At = new RopeCorner { Level = (ushort)r.ReadVarUInt(), Local = r.ReadPos() };
        }
    }

    public struct RopeCorner
    {
        public ushort Level;
        public Vector3 Local;
    }

    [NetMessage(MsgIds.PlayersBase + 60, HostOnly = true, RateLimit = 120)]
    public struct ChainPathMsg : INetMessage
    {
        public byte A, B;
        public List<RopeCorner> Corners;
        public bool Freed;

        public void Write(BitWriter w)
        {
            w.WriteBits(A, 4);
            w.WriteBits(B, 4);
            int n = Corners == null ? 0 : Mathf.Min(Corners.Count, RopePath.MaxCorners);
            w.WriteBits((uint)n, 4);
            for (int i = 0; i < n; i++) { w.WriteVarUInt(Corners[i].Level); w.WritePos(Corners[i].Local); }
            w.WriteBool(Freed);
        }

        public void Read(BitReader r)
        {
            A = (byte)r.ReadBits(4);
            B = (byte)r.ReadBits(4);
            int n = (int)r.ReadBits(4);
            if (n > RopePath.MaxCorners) { n = 0; r.MarkOverflow(); }
            Corners = new List<RopeCorner>(n);
            for (int i = 0; i < n && !r.Overflow; i++) Corners.Add(new RopeCorner { Level = (ushort)r.ReadVarUInt(), Local = r.ReadPos() });
            Freed = r.ReadBool();
        }
    }
}
