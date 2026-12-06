namespace ClimbTogether.Networking
{
    public static class ReplStats
    {
        public static readonly RateCounter StatesSent = new RateCounter();
        public static readonly RateCounter StatesRecv = new RateCounter();
        public static readonly RateCounter ReliableSent = new RateCounter();
        public static readonly RateCounter SnapshotsSent = new RateCounter();
        public static readonly RateCounter SnapshotsRecv = new RateCounter();
        public static readonly RateCounter BytesSent = new RateCounter();
        public static readonly RateCounter BytesRecv = new RateCounter();
        public static readonly RateCounter Rejected = new RateCounter();
        public static readonly RateCounter Spawns = new RateCounter();
        public static readonly RateCounter Despawns = new RateCounter();

        public static int ObjectsRegistered => Replicator.Objects.Count;
        public static int PendingStates => Replicator.PendingCount;
        public static int QueuedSpawns => NetSpawner.QueuedCount;
        public static int LiveSpawns => NetSpawner.LiveCount;
        public static int Receivers { get; internal set; }
        public static int InFlight { get; internal set; }
        public static long PacketsLost { get; internal set; }

        private static readonly RateCounter[] All =
            { StatesSent, StatesRecv, ReliableSent, SnapshotsSent, SnapshotsRecv, BytesSent, BytesRecv, Rejected, Spawns, Despawns };

        internal static void Update(double now) { foreach (var c in All) c.Update(now); }

        public static void Reset()
        {
            foreach (var c in All) c.Reset();
            Receivers = 0; InFlight = 0; PacketsLost = 0;
        }

        public static string Summary() =>
            $"repl objs={ObjectsRegistered} pend={PendingStates} live={LiveSpawns} spawnQ={QueuedSpawns} rx#={Receivers} | " +
            $"tx {StatesSent.PerSecond:0} st/s {SnapshotsSent.PerSecond:0} pk/s {BytesSent.PerSecond / 1024f:0.0} KB/s | " +
            $"rx {StatesRecv.PerSecond:0} st/s {BytesRecv.PerSecond / 1024f:0.0} KB/s | inflight={InFlight} lost={PacketsLost} rej={Rejected.Total}";
    }
}
