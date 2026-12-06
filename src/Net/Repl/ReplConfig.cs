using System;
using BepInEx.Configuration;

namespace ClimbTogether.Networking
{
    public static class ReplConfig
    {
        public static int BudgetBytesPerSec = 12 * 1024;
        public static float BurstSeconds = 0.25f;
        public static int NetTickRate = NetConst.TickRate;
        public static float LodFullFraction = 0.4f;
        public static float LodMinFactor = 0.25f;
        public static int MaxPendingStates = 4096;
        public static double PendingStateTtl = 10.0;
        public static int MaxQueuedSpawns = 1024;
        public static double SpawnQueueTtl = 300.0;

        internal static void Bind(ConfigFile cfg)
        {
            if (cfg == null) return;
            BudgetBytesPerSec = Math.Max(2048, cfg.Bind("Replication", "BudgetBytesPerSec", BudgetBytesPerSec,
                "Max bytes/second of object-state snapshots sent to each peer.").Value);
            NetTickRate = Math.Max(5, Math.Min(60, cfg.Bind("Replication", "TickRate", NetTickRate,
                "Snapshot tick rate in Hz (5..60).").Value));
        }
    }
}
