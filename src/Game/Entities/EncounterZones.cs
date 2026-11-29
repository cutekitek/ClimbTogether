using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Host: player trigger zones that start host-simulated encounters also fire for remote players.
    /// <para>A <c>UT_TriggerZone</c> fires from Unity's OnTriggerEnter, i.e. only for the host's own CharacterController:
    /// a teammate's <see cref="RemotePlayerProxy"/> is a trigger without a Rigidbody and never sets a level trigger off.
    /// Encounters that live on the host therefore waited for the HOST to walk in. Core play test
    /// (M6_Core_Interrupt_04, host dead): <c>Trigger_StartWalls</c> → <c>DEN_DeathwallManager.StartIfNoneActive</c> never ran
    /// on the host (a dead host's body has its collider off), so the wall-mounted mass never moved for the client (the
    /// client's own copy of the zone only starts its puppet walls; the manager runs on the host).</para>
    /// <para>The host now checks each living remote player against the zones whose UnityEvent chain reaches entity
    /// world state (deathwalls, denizens, spawners, objects holding denizens) and runs the vanilla
    /// <c>OnTriggerEnter</c> / <c>OnTriggerExit</c> with that player's proxy collider, as if the proxy had walked in:
    /// run-once, tags, door gating and <c>TriggerActor</c> behave as for a real entry. Zones reaching the death mass are
    /// left to <see cref="MassGate"/> (per-player scripts reported by the owner).</para>
    /// </summary>
    internal static class EncounterZones
    {
        private static readonly MethodInfo EnterM = AccessTools.Method(typeof(UT_TriggerZone), "OnTriggerEnter", new[] { typeof(Collider) });
        private static readonly MethodInfo ExitM = AccessTools.Method(typeof(UT_TriggerZone), "OnTriggerExit", new[] { typeof(Collider) });

        private static readonly Dictionary<int, bool> _reaches = new Dictionary<int, bool>();
        private static readonly List<UT_TriggerZone> _zones = new List<UT_TriggerZone>();
        private static readonly HashSet<(int zone, byte peer)> _inside = new HashSet<(int, byte)>();
        private static float _nextScan, _nextTick;
        public static int Enters, Exits;
        /// <summary>Dev switch ("encounters off") to reproduce the vanilla behaviour.</summary>
        public static bool Enabled = true;

        /// <summary>
        /// Only a fallback: <see cref="Interact.ZoneRelay"/> (client reports its own entry, host runs the zone for it)
        /// covers the same zones and also refuses chains that act on the local player / camera / world loader, which
        /// this host-side poll does not check. Running both would fire repeating zones twice, so this one only runs
        /// when the relay is switched off (<c>-ct-no-zonerelay</c>).
        /// </summary>
        private static bool Active => Enabled && Interact.ZoneRelay.Disabled;

        internal static void Tick()
        {
            if (!Net.IsHost || EnterM == null || !Active) return;
            float now = Time.unscaledTime;
            if (now >= _nextScan) { _nextScan = now + 3f; Rescan(); }
            if (now < _nextTick || _zones.Count == 0) return;
            _nextTick = now + 0.2f;
            var all = PlayerRegistry.All;
            for (int i = 0; i < _zones.Count; i++)
            {
                var z = _zones[i];
                if (z == null || !z.isActiveAndEnabled) continue;
                var col = z.GetComponent<Collider>();
                if (col == null || !col.enabled || col.attachedRigidbody != null) continue; // a rigidbody zone gets real events
                int id = z.GetInstanceID();
                for (int k = 0; k < all.Count; k++)
                {
                    var p = all[k];
                    if (p.IsLocal || !(p.Entity is RemotePlayerProxy proxy) || proxy == null) continue;
                    var pc = proxy.GetComponent<Collider>();
                    if (pc == null) continue;
                    bool inside = p.Alive && Inside(col, p.Position);
                    var key = (id, p.Peer);
                    if (inside && _inside.Add(key)) Fire(z, pc, true, p);
                    else if (!inside && _inside.Remove(key)) Fire(z, pc, false, p);
                }
            }
        }

        private static bool Inside(Collider col, Vector3 feet)
        {
            var b = col.bounds;
            for (int i = 0; i < 2; i++)
            {
                var pt = feet + Vector3.up * (0.2f + i);
                if (!b.Contains(pt)) continue;
                if (col is MeshCollider mc && !mc.convex) return true; // ClosestPoint needs convex geometry: bounds only
                if ((col.ClosestPoint(pt) - pt).sqrMagnitude < 0.0025f) return true;
            }
            return false;
        }

        private static void Fire(UT_TriggerZone z, Collider proxyCol, bool enter, NetPlayer p)
        {
            try
            {
                (enter ? EnterM : ExitM)?.Invoke(z, new object[] { proxyCol });
                if (enter) Enters++; else Exits++;
                CtLog.Info($"[Entities] encounter zone '{z.name}' {(enter ? "entered" : "left")} by {p.Name}#{p.Peer} (run on the host)");
            }
            catch (Exception e) { CtLog.Warn($"[Entities] encounter zone '{z.name}': {(e.InnerException ?? e).Message}"); }
        }

        private static void Rescan()
        {
            _zones.Clear();
            foreach (var z in UnityEngine.Object.FindObjectsByType<UT_TriggerZone>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (z != null && Reaches(z)) _zones.Add(z);
            if (_inside.Count > 0)
            {
                var live = new HashSet<int>();
                foreach (var z in _zones) live.Add(z.GetInstanceID());
                _inside.RemoveWhere(k => !live.Contains(k.zone));
            }
        }

        /// <summary>Does this zone's enter/exit chain start host-simulated entity state (and not the death mass)?</summary>
        internal static bool Reaches(UT_TriggerZone z)
        {
            int key = z.GetInstanceID();
            if (_reaches.TryGetValue(key, out var v)) return v;
            v = false;
            try
            {
                if (z.entityTags != null && Array.IndexOf(z.entityTags, "Player") >= 0 && !MassScopes.ReachesMass(z, z.onEnter, z.onExit))
                    v = Chain(z.onEnter, 0) || Chain(z.onExit, 0);
            }
            catch (Exception e) { CtLog.Debug("[Entities] encounter chain scan: " + e.Message); }
            _reaches[key] = v;
            if (v) CtLog.Debug($"[Entities] encounter zone: {z.name} (level {LevelSpace.LevelOf(z.transform)})");
            return v;
        }

        private static bool Chain(UnityEventBase ev, int depth)
        {
            if (ev == null || depth > 4) return false;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i) ?? "";
                switch (target)
                {
                    case null: break;
                    case DEN_DeathwallManager _: case DEN_Deathwall _: return true;
                    case AIGameEntity ai when EntityFamilies.IsReplicated(EntityFamilies.Of(ai)): return true;
                    case UT_SpawnEntity _: case UT_SpawnEntityByID _: case UT_SPT_Spawner _: case UT_TriggerSpawner _:
                    case UT_RadiusSpawner _: case UT_ObjectSpawner _: case ENV_DenizenWaveZone _:
                        return true;
                    case UT_EventController ec:
                        if ((m == "PlayEvent" || m == "PlayAllEvents") && ec.events != null)
                            foreach (var e in ec.events) if (e != null && Chain(e.playEvents, depth + 1)) return true;
                        break;
                    case M_Level lvl:
                        if ((m == "SetLoadState" || m == "PlayLoadState") && lvl.loadStates != null)
                            foreach (var ls in lvl.loadStates) if (ls != null && Chain(ls.stateEvent, depth + 1)) return true;
                        break;
                    case GameObject go:
                        if (m == "SetActive" && HoldsEncounter(go)) return true;
                        break;
                }
            }
            return false;
        }

        private static bool HoldsEncounter(GameObject go)
        {
            foreach (var ai in go.GetComponentsInChildren<AIGameEntity>(true))
                if (EntityFamilies.IsReplicated(EntityFamilies.Of(ai))) return true;
            return go.GetComponentInChildren<DEN_Deathwall>(true) != null || go.GetComponentInChildren<ENV_DenizenWaveZone>(true) != null
                || go.GetComponentInChildren<UT_SpawnEntity>(true) != null || go.GetComponentInChildren<UT_SpawnEntityByID>(true) != null;
        }

        internal static void Clear() { _reaches.Clear(); _zones.Clear(); _inside.Clear(); _nextScan = 0f; }

        internal static string Describe()
        {
            var sb = new System.Text.StringBuilder($"{(Active ? "" : Enabled ? "(standby: ZoneRelay active) " : "(OFF) ")}{_zones.Count} encounter zones, enters {Enters}, exits {Exits}");
            foreach (var z in _zones) if (z != null) sb.Append("\n  ").Append(z.name).Append(" level ").Append(LevelSpace.LevelOf(z.transform));
            return sb.ToString();
        }
    }
}
