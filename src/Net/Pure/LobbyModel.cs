using System;
using System.Collections.Generic;
using System.Text;

namespace ClimbTogether.Networking
{
    public enum LobbyScreen : byte
    {
        None = 0,
        Info = 1,
        Setup = 2,
        Starting = 3,
    }

    public struct LobbyMember
    {
        public byte Peer;
        public bool Ready;
        public bool InScreen;
        public float Mult;
    }

    public sealed class LobbyState
    {
        public const int MaxList = 64, MaxName = 96, MaxMembers = 8;

        public uint Epoch;
        public uint SettingsRev;
        public LobbyScreen Screen;
        public string ModeAsset = "", ModeName = "";
        public List<string> Settings = new List<string>();
        public List<string> HostOnly = new List<string>();
        public List<LobbyMember> Members = new List<LobbyMember>();

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Epoch);
            w.WriteVarUInt(SettingsRev);
            w.WriteByte((byte)Screen);
            w.WriteString(ModeAsset ?? "", MaxName);
            w.WriteString(ModeName ?? "", MaxName);
            WriteList(w, Settings);
            WriteList(w, HostOnly);
            int n = Math.Min(Members.Count, MaxMembers);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++)
            {
                var m = Members[i];
                w.WriteByte(m.Peer); w.WriteBool(m.Ready); w.WriteBool(m.InScreen); w.WriteHalf(m.Mult);
            }
        }

        public static LobbyState Read(BitReader r)
        {
            var s = new LobbyState
            {
                Epoch = r.ReadVarUInt(),
                SettingsRev = r.ReadVarUInt(),
            };
            byte screen = r.ReadByte();
            s.Screen = screen <= (byte)LobbyScreen.Starting ? (LobbyScreen)screen : LobbyScreen.None;
            s.ModeAsset = r.ReadString(MaxName);
            s.ModeName = r.ReadString(MaxName);
            s.Settings = ReadList(r);
            s.HostOnly = ReadList(r);
            uint n = r.ReadVarUInt();
            if (n > MaxMembers) { r.MarkOverflow(); n = 0; }
            for (uint i = 0; i < n && !r.Overflow; i++)
                s.Members.Add(new LobbyMember { Peer = r.ReadByte(), Ready = r.ReadBool(), InScreen = r.ReadBool(), Mult = r.ReadHalf() });
            return s;
        }

        public static void WriteList(BitWriter w, List<string> list)
        {
            int n = list == null ? 0 : Math.Min(list.Count, MaxList);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) w.WriteString(list[i] ?? "", MaxName);
        }

        public static List<string> ReadList(BitReader r)
        {
            uint n = r.ReadVarUInt();
            var list = new List<string>();
            if (n > MaxList) { r.MarkOverflow(); return list; }
            for (uint i = 0; i < n && !r.Overflow; i++) list.Add(r.ReadString(MaxName));
            return list;
        }

        public string WorldSignature()
        {
            var sb = new StringBuilder();
            sb.Append(ModeAsset).Append('|');
            foreach (var x in Settings) sb.Append(x).Append(',');
            sb.Append('|');
            foreach (var x in HostOnly) sb.Append(x).Append(',');
            return sb.ToString();
        }

        public LobbyMember? Member(byte peer)
        {
            foreach (var m in Members) if (m.Peer == peer) return m;
            return null;
        }
    }

    public static class LobbyRules
    {
        public static bool BudgetOk(IEnumerable<(bool binding, int cost)> picks, out int used, out int available)
        {
            used = 0; available = 1;
            foreach (var (binding, cost) in picks)
            {
                if (binding) available += cost; else used += cost;
            }
            return used <= available;
        }

        public static void Count(IReadOnlyList<LobbyMember> members, byte hostPeer, out int ready, out int clients)
        {
            ready = 0; clients = 0;
            foreach (var m in members)
            {
                if (m.Peer == hostPeer) continue;
                clients++;
                if (m.Ready) ready++;
            }
        }
    }

    public sealed class StartAnyway
    {
        public float Window = 8f;
        private float _armedUntil = float.NegativeInfinity;

        public bool Armed(float now) => now <= _armedUntil;

        public bool Press(int ready, int clients, float now)
        {
            if (ready >= clients) { Disarm(); return true; }
            if (Armed(now)) { Disarm(); return true; }
            _armedUntil = now + Window;
            return false;
        }

        public void Disarm() => _armedUntil = float.NegativeInfinity;
    }
}
