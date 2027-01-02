using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Events
{
    internal static class EventsJoinSync
    {
        private const byte Version = 3;
        private const int MaxTriggered = 256;

        private sealed class EventEntry { public string Id, Asset; public float Elapsed; public ushort Level; public byte Trigger; public List<ushort> Triggered = new List<ushort>(); }
        private sealed class Snapshot
        {
            public double HostTime;
            public bool AllowCheats, GamemodeCheats;
            public List<EventEntry> Events = new List<EventEntry>();
            public bool HasCold, ColdBlizzard; public float ColdRemaining;
            public List<(NetId id, float remaining)> HerDomain = new List<(NetId, float)>();
            public List<(NetId id, bool state)> Locators = new List<(NetId, bool)>();
            public List<(string group, bool state)> LocatorGroups = new List<(string, bool)>();
            public List<(NetId locator, string prefab, uint seq)> Doors = new List<(NetId, string, uint)>();
        }

        private static Snapshot _pending;
        internal static bool HasPending => _pending != null;

        internal static void Register() => JoinSync.Register("events", 40, Write, Read);

        private static void Write(BitWriter w)
        {
            w.WriteByte(Version);
            var pol = EventsConsole.CurrentPolicy();
            w.WriteBool(pol.AllowClientCheats); w.WriteBool(pol.GamemodeAllowsCheats);

            var live = EventsRuntime.LiveDict;
            var entries = new List<EventEntry>();
            if (live != null)
                foreach (var kv in live)
                {
                    if (kv.Value == null) continue;
                    EventsRuntime.Live.TryGetValue(kv.Key, out var info);
                    var entry = new EventEntry
                    {
                        Id = kv.Key, Asset = info?.Asset ?? EventsRuntime.CleanName(kv.Value.name),
                        Elapsed = info != null ? (float)Math.Max(0, Net.Time - info.StartTime) : 60f,
                        Level = info?.Level ?? GameLevels.IdOf(EventsRuntime.StartLevel?.Invoke(kv.Value)),
                        Trigger = info?.TriggerPeer ?? NetConst.HostPeer,
                    };
                    var mods = kv.Value.modules;
                    if (mods != null)
                        for (int i = 0; i < mods.Count && i <= ushort.MaxValue && entry.Triggered.Count < MaxTriggered; i++)
                            if (EventsClient.HasTriggered(mods[i])) entry.Triggered.Add((ushort)i);
                    entries.Add(entry);
                }
            w.WriteVarUInt((uint)entries.Count);
            foreach (var e in entries)
            {
                w.WriteString(e.Id, EvLimits.IdBytes); w.WriteString(e.Asset, EvLimits.NameBytes);
                w.WriteFloat(e.Elapsed); w.WriteVarUInt(e.Level); w.WriteByte(e.Trigger);
                w.WriteVarUInt((uint)e.Triggered.Count);
                foreach (var t in e.Triggered) w.WriteUShort(t);
            }

            var cold = EventsWorld.ColdInstance;
            bool hasCold = cold != null && EventsWorld.F_hasBlizzard != null && EventsWorld.F_blizzardRemaining != null;
            w.WriteBool(hasCold);
            if (hasCold) { w.WriteBool(EventsWorld.F_hasBlizzard(cold)); w.WriteFloat(EventsWorld.F_blizzardRemaining(cold)); }

            var hers = new List<(NetId, float)>();
            if (EventsWorld.F_herRunning != null && EventsWorld.F_herTimer != null)
                foreach (var her in UnityEngine.Object.FindObjectsByType<Event_HerDomain>(FindObjectsSortMode.None))
                    if (her != null && EventsWorld.F_herRunning(her) && StaticIds.TryGet(her.transform, out var id)) hers.Add((id, EventsWorld.F_herTimer(her)));
            w.WriteVarUInt((uint)hers.Count);
            foreach (var (id, rem) in hers) { id.Write(w); w.WriteFloat(rem); }

            w.WriteVarUInt((uint)EventsHost.LocatorLedger.Count);
            foreach (var kv in EventsHost.LocatorLedger) { kv.Key.Write(w); w.WriteBool(kv.Value); }
            w.WriteVarUInt((uint)EventsHost.LocatorGroupLedger.Count);
            foreach (var kv in EventsHost.LocatorGroupLedger) { w.WriteString(kv.Key, EvLimits.NameBytes); w.WriteBool(kv.Value); }
            w.WriteVarUInt((uint)EventsHost.DoorLedger.Count);
            foreach (var (locator, prefab, seq) in EventsHost.DoorLedger) { locator.Write(w); w.WriteString(prefab, EvLimits.NameBytes); w.WriteVarUInt(seq); }
        }

        private static void Read(BitReader r)
        {
            var s = new Snapshot { HostTime = Net.Time };
            byte ver = r.ReadByte();
            if (ver != Version) { CtLog.Warn("Events: join blob version " + ver + " unsupported"); r.MarkOverflow(); return; }
            s.AllowCheats = r.ReadBool(); s.GamemodeCheats = r.ReadBool();

            uint n = r.ReadVarUInt();
            if (n > 1024) { CtLog.Warn("Events: join blob has too many events"); r.MarkOverflow(); return; }
            for (int i = 0; i < n && !r.Overflow; i++)
            {
                var e = new EventEntry
                {
                    Id = r.ReadString(EvLimits.IdBytes), Asset = r.ReadString(EvLimits.NameBytes),
                    Elapsed = Mathf.Clamp(r.ReadFloat(), 0f, 1e6f), Level = (ushort)r.ReadVarUInt(), Trigger = r.ReadByte(),
                };
                if (float.IsNaN(e.Elapsed)) e.Elapsed = 0f;
                uint t = r.ReadVarUInt();
                if (t > MaxTriggered) { CtLog.Warn("Events: join blob malformed"); r.MarkOverflow(); return; }
                for (uint j = 0; j < t && !r.Overflow; j++) e.Triggered.Add(r.ReadUShort());
                s.Events.Add(e);
            }

            s.HasCold = r.ReadBool();
            if (s.HasCold) { s.ColdBlizzard = r.ReadBool(); s.ColdRemaining = r.ReadFloat(); }

            n = r.ReadVarUInt();
            if (n > 1024) { CtLog.Warn("Events: join blob malformed"); r.MarkOverflow(); return; }
            for (int i = 0; i < n && !r.Overflow; i++) s.HerDomain.Add((NetId.Read(r), r.ReadFloat()));

            n = r.ReadVarUInt();
            if (n > 65536) { CtLog.Warn("Events: join blob malformed"); r.MarkOverflow(); return; }
            for (int i = 0; i < n && !r.Overflow; i++) s.Locators.Add((NetId.Read(r), r.ReadBool()));
            n = r.ReadVarUInt();
            if (n > 4096) { CtLog.Warn("Events: join blob malformed"); r.MarkOverflow(); return; }
            for (int i = 0; i < n && !r.Overflow; i++) s.LocatorGroups.Add((r.ReadString(EvLimits.NameBytes), r.ReadBool()));
            n = r.ReadVarUInt();
            if (n > 4096) { CtLog.Warn("Events: join blob malformed"); r.MarkOverflow(); return; }
            for (int i = 0; i < n && !r.Overflow; i++) s.Doors.Add((NetId.Read(r), r.ReadString(EvLimits.NameBytes), r.ReadVarUInt()));

            if (r.Overflow) { CtLog.Warn("Events: join blob truncated"); return; }
            EventsClient.ResetRunState();
            _pending = s;
            EventsConsole.HostAllowsClientCheats = s.AllowCheats;
            EventsConsole.HostGamemodeAllowsCheats = s.GamemodeCheats;
            TryApply();
        }

        internal static void TryApply()
        {
            var s = _pending;
            if (s == null || !Net.IsClient || !EventsRuntime.GameReady) return;
            _pending = null;
            try
            {
                EventsClient.StopAllLocal();
                double waited = Math.Max(0, Net.Time - s.HostTime);
                foreach (var e in s.Events)
                {
                    if (!EventsClient.StartLocal(e.Id, e.Asset, e.Level, e.Trigger, Net.Time, e.Elapsed + (float)waited)) continue;
                    foreach (var t in e.Triggered) EventsClient.MirrorTrigger(e.Id, t);
                }
                if (s.HasCold) EventsWorld.SetPendingCold(s.ColdBlizzard, s.ColdRemaining, s.HostTime);
                foreach (var (id, rem) in s.HerDomain) EventsWorld.ApplyHerDomain(id, rem, s.HostTime);
                foreach (var (id, st) in s.Locators) EventsWorld.ApplyLocator(id, st);
                foreach (var (g, st) in s.LocatorGroups) EventsWorld.ApplyGroupFallback(g, st);
                foreach (var (locator, prefab, seq) in s.Doors) EventsWorld.ApplyDoor(locator, prefab, seq);
                CtLog.Info($"Events: join state applied ({s.Events.Count} events, {s.Locators.Count} locators)");
            }
            catch (Exception ex) { CtLog.Error("Events: applying join state", ex); }
        }

        internal static void Reset() => _pending = null;
    }
}
