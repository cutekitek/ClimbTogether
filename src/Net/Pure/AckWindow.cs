namespace ClimbTogether.Networking
{
    /// <summary>Wrap-around comparison for 16-bit sequence numbers and epochs.</summary>
    public static class SeqMath
    {
        /// <summary>True if <paramref name="a"/> is newer than <paramref name="b"/> (half-range rule).</summary>
        public static bool Newer(ushort a, ushort b) => a != b && (ushort)(a - b) < 0x8000;

        /// <summary>Signed distance a - b in the wrap-around space (-32768..32767).</summary>
        public static int Diff(ushort a, ushort b) => (short)(ushort)(a - b);
    }

    /// <summary>
    /// Receiver side of the snapshot ack protocol: remembers the newest sequence received from a sender plus a
    /// 32-bit history (bit i = sequence <c>Latest - 1 - i</c> was received). The receiver sends (Latest, Mask) back
    /// with its next tick so the sender can promote what arrived to the acknowledged baseline.
    /// </summary>
    public sealed class AckWindow
    {
        public const int HistoryBits = 32;

        public bool HasAny { get; private set; }
        public ushort Latest { get; private set; }
        public uint Mask { get; private set; }
        /// <summary>Something was received since the last ack went out.</summary>
        public bool AckPending { get; set; }

        public void Reset() { HasAny = false; Latest = 0; Mask = 0; AckPending = false; }

        /// <summary>Records <paramref name="seq"/>. False if it is a duplicate or older than the history window.</summary>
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
                // C# masks shift counts to 5 bits, so handle the large shifts explicitly.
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

        /// <summary>True if <paramref name="seq"/> is recorded as received.</summary>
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
