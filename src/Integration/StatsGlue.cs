using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Networking;
using ClimbTogether.Networking.Session;
using ClimbTogether.UI;

namespace ClimbTogether.Integration
{
    /// <summary>Integrator glue: plugs the session layer's NetStats into the UI overlay and console net graph.</summary>
    public sealed class StatsGlueModule : CtModule
    {
        public override string Name => "StatsGlue";
        public override int Order => 110; // after UI

        public override void Init()
        {
            NetOverlay.RegisterSource(new DelegateNetStatsSource("Session",
                () => NetStats.Peers.Sum(p => p.BytesIn),
                () => NetStats.Peers.Sum(p => p.BytesOut),
                () => NetStats.Peers.Sum(p => p.PacketsIn),
                () => NetStats.Peers.Sum(p => p.PacketsOut),
                list =>
                {
                    var c = NetStats.Current;
                    list.Add(new KeyValuePair<string, long>("malformed", c.Malformed));
                    list.Add(new KeyValuePair<string, long>("rateLimited", c.DroppedRateLimited));
                    list.Add(new KeyValuePair<string, long>("spoofed", c.DroppedSpoofed));
                    list.Add(new KeyValuePair<string, long>("unknown", c.DroppedUnknown));
                    list.Add(new KeyValuePair<string, long>("kicks", c.Kicks));
                }));
            NetOverlay.RegisterDebugSection("Traffic", () => NetStats.Summary());
            NetOverlay.RegisterDebugSection("Replication", () => ReplStats.Summary());
            Game.Events.EventsConsole.NetGraphToggled += v => NetOverlay.Visible = v;
        }
    }
}
