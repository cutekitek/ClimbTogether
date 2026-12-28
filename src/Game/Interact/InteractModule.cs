using System;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public sealed class InteractModule : CtModule
    {
        public override string Name => "Interact";
        public override int Order => 30;

        public override void Init()
        {
            Items.Init();
            GrenadeThrowers.Init();
            Props.Init();
            Handholds.Init();
            Lightning.Init();
            Artifacts.Init();
            Clickables.Init();
            Devices.Init();
            Vehicles.Init();
            WorldStates.Init();
            Ropes.Init();
            Traps.Init();
            WorldDevices.Init();
            LevelStates.Init();
            Doors.Init();
            Hatches.Init();
            Lifts.Init();
            Machines.Init();
            Bazaar.Init();
            Breakables.Init();
            GlassHits.Init();
            ZoneRelay.Init();
            RecoveryLocker.Init();
            StaticIds.LevelIndexed += OnLevelIndexed;
            StaticIds.LevelForgotten += OnLevelForgotten;
        }

        private static void OnLevelIndexed(ushort level, Transform root)
        {
            try
            {
                StaticObjects.OnLevelIndexed(level, root);
                Ledger.ApplyResolvable();
                Devices.OnLevelIndexed(level, root);
                if (Net.Active) LevelStates.OnLevelIndexed(level);
                Doors.OnLevelIndexed(level, root);
                Hatches.OnLevelIndexed(level, root);
                Lifts.OnLevelIndexed(level, root);
                WorldStates.OnLevelIndexed(level, root);
                InteractReplay.OnLevelIndexed(level, root);
                Computers.OnLevelIndexed(level, root);
                Machines.OnLevelIndexed(level, root);
                Bazaar.OnLevelIndexed(level, root);
                GlassHits.OnLevelIndexed();
            }
            catch (Exception e) { CtLog.Error("[Interact] level indexed", e); }
        }

        private static void OnLevelForgotten(ushort level)
        {
            InteractScope.LastLevelForgetFrame = Time.frameCount;
            Devices.OnLevelForgotten(level);
            WorldStates.OnLevelForgotten(level);
            InteractReplay.OnLevelForgotten(level);
            Doors.OnLevelForgotten(level);
            Hatches.OnLevelForgotten(level);
            Lifts.OnLevelForgotten(level);
            Bazaar.OnLevelForgotten(level);
            GlassHits.OnLevelForgotten(level);
            Ledger.ForgetLevel(level);
            Machines.PruneHooked();
            WorldFxSpawns.PruneMarked();
            Levers.Prune();
            Ropes.Prune();
            Traps.Prune();
        }

        public override void Update()
        {
            if (!Net.Active) return;
            Items.TickAdoption();
            Items.TickPending();
            Clickables.TickLevers();
            InteractReplay.Tick();
            Devices.TickHost();
            Ropes.Tick();
            WorldStates.TickHost();
            WorldStates.TickClient();
            Doors.TickHost();
            Hatches.TickClient();
            Lifts.TickHost();
            RecoveryLocker.Tick();
        }

        public override void OnSessionStarted() => ResetAll();
        public override void OnSessionEnded(string reason) => ResetAll();

        public override void OnSceneLoaded(string sceneName)
        {
            ResetServices();
            Machines.PruneHooked();
            if (!Net.Active) return;
            foreach (var kv in LevelSpace.Levels)
            {
                if (kv.Value == null || !StaticIds.IsIndexed(kv.Key)) continue;
                try
                {
                    Doors.OnLevelIndexed(kv.Key, kv.Value);
                    WorldStates.OnLevelIndexed(kv.Key, kv.Value);
                    InteractReplay.OnLevelIndexed(kv.Key, kv.Value);
                    Hatches.OnLevelIndexed(kv.Key, kv.Value);
                    Lifts.OnLevelIndexed(kv.Key, kv.Value);
                    Devices.OnLevelIndexed(kv.Key, kv.Value);
                    Computers.OnLevelIndexed(kv.Key, kv.Value);
                    Machines.OnLevelIndexed(kv.Key, kv.Value);
                    Bazaar.OnLevelIndexed(kv.Key, kv.Value);
                }
                catch (Exception e) { CtLog.Error("[Interact] re-index after scene load", e); }
            }
        }

        public override void OnPeerLeftRun(NetPeerInfo peer)
        {
            Clickables.OnPeerLeft(peer.Id);
            Vehicles.OnPeerLeft(peer.Id);
            Ropes.OnPeerLeft(peer.Id);
            Traps.OnPeerLeft(peer.Id);
            Doors.OnPeerLeft(peer.Id);
        }

        private static void ResetAll()
        {
            ResetServices();
            InteractScope.LastLevelForgetFrame = -100;
        }

        private static void ResetServices()
        {
            Items.Reset(); Clickables.Reset(); InteractReplay.Reset(); Devices.Reset(); Vehicles.Reset(); Ledger.Reset();
            WorldStates.Reset(); Ropes.Reset(); Traps.Reset(); WorldDevices.Reset();
            Doors.Reset(); Bazaar.Reset(); Computers.Reset(); Hatches.Reset(); Lifts.Reset();
            Breakables.Reset(); GlassHits.Reset(); ZoneRelay.Reset(); Artifacts.Reset(); RecoveryLocker.Reset(); ItemInserts.Reset();
        }
    }

    public static class InteractDebug
    {
        public static string Describe()
        {
            var sb = new StringBuilder();
            int bodies = 0, owned = 0, anchors = 0, cranes = 0;
            foreach (var o in Replicator.Objects.Values)
            {
                if (o is NetBody nb) { bodies++; if (nb.HasAuthority) owned++; }
                else if (o is NetAnchor) anchors++;
                else if (o is NetCrane) cranes++;
            }
            sb.Append($"bodies={bodies} (mine {owned}) pitons={anchors} cranes={cranes} statics={StaticObjects.Registered}; ");
            sb.Append(Items.Describe()).Append("; ");
            sb.Append($"handholds breaks={Handholds.Breaks} hammers={Handholds.Hammers} pitons out/in={Handholds.PitonsPlaced}/{Handholds.PitonsReceived}; ");
            sb.Append(Clickables.Describe()).Append("; ");
            sb.Append(Devices.Describe()).Append("; ");
            sb.Append(Vehicles.Describe()).Append("; ");
            sb.Append(WorldStates.Describe()).Append("; ");
            sb.Append(Ropes.Describe()).Append("; ");
            sb.Append(Traps.Describe()).Append("; ");
            sb.Append(WorldDevices.Describe()).Append("; ");
            sb.Append(Doors.Describe()).Append("; ");
            sb.Append(Breakables.Describe()).Append("; ");
            sb.Append(GlassHits.Describe()).Append("; ");
            sb.Append(ZoneRelay.Describe()).Append("; ");
            sb.Append(Hatches.Describe()).Append("; ");
            sb.Append(Lifts.Describe()).Append("; ");
            sb.Append(Machines.Describe()).Append("; ");
            sb.Append(Bazaar.Describe()).Append("; ");
            sb.Append(Computers.Describe()).Append("; ");
            sb.Append(Artifacts.Describe()).Append("; ");
            sb.Append($"ledger={Ledger.Count} waiting={Ledger.Waiting} mirror={InteractScope.MirrorDepth}");
            return sb.ToString();
        }
    }
}
