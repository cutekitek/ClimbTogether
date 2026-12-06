namespace ClimbTogether.Networking
{
    public static class SeqMath
    {
        public static bool Newer(ushort a, ushort b) => a != b && (ushort)(a - b) < 0x8000;

        public static int Diff(ushort a, ushort b) => (short)(ushort)(a - b);
    }

    public sealed class AckWindow
    {
        public const int HistoryBits = 32;

        public bool HasAny { get; private set; }
        public ushort Latest { get; private set; }
        public uint Mask { get; private set; }
        public bool AckPending { get; set; }

        public void Reset() { HasAny = false; Latest = 0; Mask = 0; AckPending = false; }

        public bool Receive(ushort seq)
        {
            if (!HasAny)
            {
                HasAny = true; Latest = seq; Mask = 0; AckPending = true;
                return true;
            }
            int d = SeqMath.Diff(seq, Latest);
            if (d == 0) return false;
            if (d > 0)
            {
                if (d > HistoryBits) Mask = 0;
                else if (d == HistoryBits) Mask = 1u << 31;
                else Mask = (Mask << d) | (1u << (d - 1));
                Latest = seq; AckPending = true;
                return true;
            }
            int idx = -d - 1;
            if (idx >= HistoryBits) return false;
            uint bit = 1u << idx;
            if ((Mask & bit) != 0) return false;
            Mask |= bit; AckPending = true;
            return true;
        }

        public bool Contains(ushort seq)
        {
            if (!HasAny) return false;
            int d = SeqMath.Diff(seq, Latest);
            if (d == 0) return true;
            if (d > 0) return false;
            int idx = -d - 1;
            return idx < HistoryBits && (Mask & (1u << idx)) != 0;
        }
    }
}
