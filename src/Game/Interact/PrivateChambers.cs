using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    public static class PrivateChambers
    {
        private sealed class Rec
        {
            public UT_ChamberLoader Loader;
            public M_Chamber Chamber;
            public ushort Level;
            public Bounds Local;
            public bool LocalInside;
        }

        private static readonly AccessTools.FieldRef<UT_ChamberLoader, M_Chamber> Spawned = AccessTools.FieldRefAccess<UT_ChamberLoader, M_Chamber>("spawnedChamber");

        private static readonly Dictionary<int, bool> _entryControl = new Dictionary<int, bool>();
        private static readonly HashSet<int> _privateLoaders = new HashSet<int>();
        private static readonly Dictionary<UT_ChamberLoader, Rec> _byLoader = new Dictionary<UT_ChamberLoader, Rec>();
        private static readonly Dictionary<ushort, Rec> _byLevel = new Dictionary<ushort, Rec>();
        public static int Loads, Entries, Leaves;

        public static readonly bool Disabled = Array.Exists(Environment.GetCommandLineArgs(), a => string.Equals(a, "-ct-no-areas", StringComparison.OrdinalIgnoreCase));

        internal static void Reset()
        {
            foreach (var r in new List<Rec>(_byLevel.Values)) Forget(r);
            _byLevel.Clear(); _byLoader.Clear(); _entryControl.Clear(); _privateLoaders.Clear();
        }


        internal static bool IsEntryControl(Component c)
        {
            if (Disabled || !(c is CL_Button b)) return false;
            int key = b.GetInstanceID();
            if (_entryControl.TryGetValue(key, out bool v)) return v;
            v = EntersPrivate(b.activeEvent);
            if (!v && b is CL_ToggleButton t) v = EntersPrivate(t.onEvent) || EntersPrivate(t.offEvent);
            _entryControl[key] = v;
            return v;
        }

        private static bool EntersPrivate(UnityEventBase ev)
        {
            if (ev == null) return false;
            bool any = false;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                if (!(ev.GetPersistentTarget(i) is UT_ChamberLoader l) || ev.GetPersistentMethodName(i) != nameof(UT_ChamberLoader.EnterChamber)) continue;
                if (Chambers.IsNetworked(l)) continue;
                _privateLoaders.Add(l.GetInstanceID());
                any = true;
            }
            return any;
        }

        internal static bool IsPrivateLoader(UT_ChamberLoader l)
        {
            if (l == null || Chambers.IsNetworked(l)) return false;
            if (_privateLoaders.Contains(l.GetInstanceID())) return true;
            var b = l.GetComponent<CL_Button>();
            return b != null && IsEntryControl(b) && _privateLoaders.Contains(l.GetInstanceID());
        }


        internal static void AfterLoad(UT_ChamberLoader l)
        {
            if (!Net.Active || Disabled || !IsPrivateLoader(l)) return;
            var ch = Spawned(l);
            if (ch == null) return;
            if (!StaticIds.TryGet(l.transform, out var lid) || !lid.IsStatic)
            {
                CtLog.Warn($"[Areas] chamber loader {l.name} has no static id; {ch.name} keeps vanilla positions");
                return;
            }
            ushort level = AreaRules.PrivateChamberLevel(lid.Value);
            if (_byLevel.TryGetValue(level, out var other) && other.Chamber != null && other.Loader != l)
            {
                CtLog.Warn($"[Areas] level id {level} already used by {other.Chamber.name}; {ch.name} keeps vanilla positions");
                return;
            }
            if (_byLoader.TryGetValue(l, out var old)) Forget(old);
            var rec = new Rec { Loader = l, Chamber = ch, Level = level, Local = LocalBounds(ch.transform) };
            _byLoader[l] = rec; _byLevel[level] = rec;
            LevelSpace.Register(level, ch.transform);
            Chambers.EnsureLocate();
            Loads++;
            CtLog.Info($"[Areas] per-player chamber {ch.name} (loader {lid}, {l.name}) is level {level} here, bounds {rec.Local.size}");
        }

        internal static void AfterEnter(UT_ChamberLoader l)
        {
            if (!Net.Active || l == null || !_byLoader.TryGetValue(l, out var r)) return;
            r.LocalInside = true;
            Entries++;
            CtLog.Info($"[Areas] local player went into {r.Chamber?.name} (level {r.Level}): only this player, the world is hidden here");
        }

        internal static void AfterLeave(UT_ChamberLoader l)
        {
            if (!Net.Active || l == null || !_byLoader.TryGetValue(l, out var r) || !r.LocalInside) return;
            r.LocalInside = false;
            Leaves++;
            CtLog.Info($"[Areas] local player left {r.Chamber?.name} (level {r.Level}) at {ENT_Player.playerObject?.transform.position}");
            if (l.destroyChamberOnExit) Forget(r);
        }

        private static void Forget(Rec r)
        {
            LevelSpace.Unregister(r.Level);
            _byLevel.Remove(r.Level);
            if (r.Loader != null) _byLoader.Remove(r.Loader);
        }

        internal static ushort Locate(Vector3 p)
        {
            if (_byLevel.Count == 0) return LevelSpace.NoLevel;
            foreach (var r in _byLevel.Values)
            {
                if (r.Chamber == null || !r.Chamber.gameObject.activeInHierarchy) continue;
                if (r.Local.Contains(r.Chamber.transform.InverseTransformPoint(p))) return r.Level;
            }
            return LevelSpace.NoLevel;
        }

        internal static bool LocalInsideAny()
        {
            foreach (var r in _byLevel.Values) if (r.LocalInside) return true;
            return false;
        }

        private static Bounds LocalBounds(Transform root)
        {
            bool any = false; var b = new Bounds(Vector3.zero, Vector3.zero);
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null || mf.GetComponent<MeshRenderer>() == null) continue;
                var mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var p = root.InverseTransformPoint(mf.transform.TransformPoint(c));
                    if (p.sqrMagnitude > 400f * 400f) continue;
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            if (!any) b = new Bounds(Vector3.zero, Vector3.one * 80f);
            b.Expand(6f);
            return b;
        }


        private static readonly Dictionary<byte, ushort> _lastArea = new Dictionary<byte, ushort>();

        internal static void Tick()
        {
            List<Rec> gone = null;
            foreach (var r in _byLevel.Values) if (r.Chamber == null) (gone ?? (gone = new List<Rec>())).Add(r);
            if (gone != null) foreach (var r in gone) { CtLog.Info($"[Areas] chamber level {r.Level} destroyed"); Forget(r); }

            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == null) continue;
                ushort area = AreaRules.AreaOf(p.Level);
                if (!_lastArea.TryGetValue(p.Peer, out var was)) { _lastArea[p.Peer] = area; continue; }
                if (was == area) continue;
                _lastArea[p.Peer] = area;
                CtLog.Info($"[Areas] {p} is now in {AreaRules.AreaName(area)} (level {p.Level}){(p.IsLocal ? "" : Areas.SameAsLocal(p.Level) ? ": same area, shown" : ": another area, hidden here")}");
                if (p.IsLocal || !p.Alive) continue;
                string note = AreaRules.Notice(string.IsNullOrEmpty(p.Name) ? "Player " + p.Peer : p.Name, was, area);
                if (note != null) { try { UI.ChatFeed.System(note); } catch (Exception e) { CtLog.Debug("[Areas] notice: " + e.Message); } }
            }
        }

        internal static void OnPeerLeft(byte peer) => _lastArea.Remove(peer);

        public static string Describe()
        {
            var sb = new StringBuilder($"privateChambers={_byLevel.Count} loads={Loads} entries={Entries} leaves={Leaves}");
            foreach (var r in _byLevel.Values)
                sb.Append($" [{r.Level}:{(r.Chamber != null ? r.Chamber.name : "-")}{(r.LocalInside ? " inside" : "")}]");
            return sb.ToString();
        }
    }

    public static class Areas
    {
        public static ushort LocalLevel => PlayerRegistry.Local?.Level ?? LevelSpace.NoLevel;

        public static bool SameAsLocal(ushort level) => !Net.Active || PrivateChambers.Disabled || AreaRules.SameArea(LocalLevel, level);

        public static bool IsAway(NetPlayer p) => p != null && !PrivateChambers.Disabled && AreaRules.IsChamberLevel(p.Level);
    }

    public static class SplitAreasDebug
    {
        public static string Describe()
        {
            if (!Net.Active) return "-";
            var sb = new StringBuilder();
            foreach (var p in PlayerRegistry.All)
            {
                if (p == null) continue;
                sb.Append(p.Name).Append(p.IsLocal ? "(you)" : "").Append(": ")
                  .Append(AreaRules.IsChamberLevel(p.Level) ? AreaRules.AreaName(p.Level) + " " + p.Level : "world")
                  .Append(!p.IsLocal && !Areas.SameAsLocal(p.Level) ? " [another area]" : "").Append("; ");
            }
            return sb.Append(PrivateChambers.Describe()).ToString();
        }
    }

    public sealed class PrivateChambersModule : CtModule
    {
        public override string Name => "Areas";
        public override int Order => 33;
        public override void Update() { if (Net.Active) PrivateChambers.Tick(); }
        public override void OnSessionEnded(string reason) => PrivateChambers.Reset();
        public override void OnSceneLoaded(string sceneName) => PrivateChambers.Reset();
        public override void OnPeerLeft(NetPeerInfo peer) => PrivateChambers.OnPeerLeft(peer.Id);
    }

    [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LoadChamber))]
    internal static class Patch_UT_ChamberLoader_LoadChamber_Private
    {
        private static void Postfix(UT_ChamberLoader __instance) { try { PrivateChambers.AfterLoad(__instance); } catch (Exception e) { CtLog.Error("[Areas] load", e); } }
    }

    [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.EnterChamber))]
    internal static class Patch_UT_ChamberLoader_EnterChamber_Private
    {
        private static void Postfix(UT_ChamberLoader __instance) { try { PrivateChambers.AfterEnter(__instance); } catch (Exception e) { CtLog.Error("[Areas] enter", e); } }
    }

    [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LeaveChamber))]
    internal static class Patch_UT_ChamberLoader_LeaveChamber_Private
    {
        private static void Postfix(UT_ChamberLoader __instance) { try { PrivateChambers.AfterLeave(__instance); } catch (Exception e) { CtLog.Error("[Areas] leave", e); } }
    }
}
