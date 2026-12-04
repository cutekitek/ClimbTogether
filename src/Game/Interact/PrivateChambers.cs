using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Per-player chambers: the Rho artifact rooms of the Endless break rooms (play-test report: "Transition_Habitation_To_Abyss_01
    /// was already closed when we approached it", "everybody was teleported", "players floating in mid-air").
    /// <para>Vanilla (every Endless break room: M1_Silos_SafeArea_Endless_01, M2_Pipeworks_Break_01,
    /// M3_Habitation_Endless_Breakroom_01, M4_Abyss_Endless_Breakroom_01, M5_Nest_Endless_Breakroom_01,
    /// M6_Core_Endless_Break_01, S3_RottenDuct_Endless_Break_01): <c>Prop_Rho_Monolith_01_Portal</c> carries a CL_Button,
    /// a UT_ChamberLoader (chambers RC_Artifact_Basic_Chamber_01..03, picked with the loader's level-seeded rng) and a
    /// "Proximity Trigger" zone that makes the button interactable while the local player stands at it. The press runs
    /// <c>FlashVignette("whiteout")</c>, <c>SetActive(false)</c> on the portal (used up) and <c>EnterChamber()</c>: the
    /// chamber is instantiated at the portal (parent null), the LOCAL player is teleported into it, the whole world is
    /// hidden (<c>WorldLoader.HideWorld</c>), perks are stashed and the mass is switched off. The chamber is a short climb
    /// to <c>Prop_Rho_Monolith_01_Item_Giver</c> (CL_Button, one press): AddItems (a random artifact), whiteout,
    /// <c>M_Chamber.LeaveChamber</c> (ShowWorld, teleport back to the portal, perks back, mass back on, chamber destroyed).</para>
    /// <para>What went wrong in a session:</para>
    /// <list type="bullet">
    /// <item>The portal is an ordinary level CL_Button, so Clickables replicated the press: every machine ran the chain,
    /// teleported its own player into a chamber and hid its world; the portal was gone for everybody.</item>
    /// <item>The chamber is no level, so positions inside it went on the wire as "closest level" coordinates: the others
    /// saw the climbers floating in the air around the break room / next level.</item>
    /// <item>Those positions (and the host's own, inside its chamber) lie up to tens of metres above the portal. The run-once
    /// "Goo_Stopper" radius of the next level (Transition_Habitation_To_Abyss_01: 60 m, closes Door_Habitation_Room_01,
    /// host-gated by Doors) counted the climbers as inside / past it and closed the door before anybody reached it.</item>
    /// </list>
    /// <para>Now:</para>
    /// <list type="bullet">
    /// <item>A button whose chain enters a non-networked chamber is a local control (<see cref="Computers.IsLocalOnly"/>):
    /// only the presser goes in, the portal is used up only on the presser's machine, the others can still take it.</item>
    /// <item>A chamber loaded from such a loader gets a level id of its own (<see cref="AreaRules.PrivateChamberLevel"/>,
    /// from the loader's static id), registered in LevelSpace on the machine that loaded it: positions inside it are
    /// chamber-local on the wire. Machines without that chamber cannot resolve them, so the avatar is hidden there; two
    /// players in the same portal's chamber (each in their own copy) see each other in it.</item>
    /// <item><see cref="Areas"/>: a remote player is drawn (avatar, proxy, pings) only in the local player's area; door
    /// gates never count a player in another area as inside or past a zone, so the way on stays open for them.</item>
    /// <item>Every machine posts a chat notice when a teammate goes into / comes back from another area, and the F8 overlay
    /// lists who is where (<see cref="SplitAreasDebug"/>).</item>
    /// </list>
    /// </summary>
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

        /// <summary>Button / toggle instance id → its chain enters a per-player chamber.</summary>
        private static readonly Dictionary<int, bool> _entryControl = new Dictionary<int, bool>();
        /// <summary>Loaders some button enters (instance ids).</summary>
        private static readonly HashSet<int> _privateLoaders = new HashSet<int>();
        private static readonly Dictionary<UT_ChamberLoader, Rec> _byLoader = new Dictionary<UT_ChamberLoader, Rec>();
        private static readonly Dictionary<ushort, Rec> _byLevel = new Dictionary<ushort, Rec>();
        public static int Loads, Entries, Leaves;

        /// <summary><c>-ct-no-areas</c>: the 0.3.11 behaviour (before / after comparisons in tests).</summary>
        public static readonly bool Disabled = Array.Exists(Environment.GetCommandLineArgs(), a => string.Equals(a, "-ct-no-areas", StringComparison.OrdinalIgnoreCase));

        internal static void Reset()
        {
            foreach (var r in new List<Rec>(_byLevel.Values)) Forget(r);
            _byLevel.Clear(); _byLoader.Clear(); _entryControl.Clear(); _privateLoaders.Clear();
        }

        // ------------------------------------------------------------------ classification

        /// <summary>Does this button's chain enter a chamber that is not networked (a per-player chamber)?</summary>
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

        /// <summary>A loader entered by a button press (the monolith portal), not a bazaar, not a scripted chamber.</summary>
        internal static bool IsPrivateLoader(UT_ChamberLoader l)
        {
            if (l == null || Chambers.IsNetworked(l)) return false;
            if (_privateLoaders.Contains(l.GetInstanceID())) return true;
            var b = l.GetComponent<CL_Button>();
            return b != null && IsEntryControl(b) && _privateLoaders.Contains(l.GetInstanceID());
        }

        // ------------------------------------------------------------------ vanilla hooks

        /// <summary>LoadChamber postfix: give a per-player chamber its level id (positions inside it are chamber-local).</summary>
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

        /// <summary>EnterChamber postfix.</summary>
        internal static void AfterEnter(UT_ChamberLoader l)
        {
            if (!Net.Active || l == null || !_byLoader.TryGetValue(l, out var r)) return;
            r.LocalInside = true;
            Entries++;
            CtLog.Info($"[Areas] local player went into {r.Chamber?.name} (level {r.Level}): only this player, the world is hidden here");
        }

        /// <summary>LeaveChamber postfix (vanilla destroys the chamber at the end of the frame).</summary>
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

        /// <summary>Chamber level of a position inside an active per-player chamber, else NoLevel (Chambers' Locate wrapper).</summary>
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
                    if (p.sqrMagnitude > 400f * 400f) continue;      // stray far-away helper meshes
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            if (!any) b = new Bounds(Vector3.zero, Vector3.one * 80f);
            b.Expand(6f);
            return b;
        }

        // ------------------------------------------------------------------ per frame: notices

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

    /// <summary>
    /// The area (world or a chamber) each player is in, for drawing and gates. A remote player is shown only in the local
    /// player's area; door gates treat players in another area as neither inside nor past a zone.
    /// </summary>
    public static class Areas
    {
        /// <summary>The local player's level id as seen on the wire (chamber level while inside one).</summary>
        public static ushort LocalLevel => PlayerRegistry.Local?.Level ?? LevelSpace.NoLevel;

        /// <summary>Should a remote player / ping at <paramref name="level"/> be drawn here?</summary>
        public static bool SameAsLocal(ushort level) => !Net.Active || PrivateChambers.Disabled || AreaRules.SameArea(LocalLevel, level);

        /// <summary>The player is in a chamber, outside the shared world.</summary>
        public static bool IsAway(NetPlayer p) => p != null && !PrivateChambers.Disabled && AreaRules.IsChamberLevel(p.Level);
    }

    /// <summary>F8 overlay / self-test line: who is in which area.</summary>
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
