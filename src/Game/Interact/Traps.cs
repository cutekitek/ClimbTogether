using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// ENV_BearTrap (a Denizen excluded from entity replication; owned here).
    /// <list type="bullet">
    /// <item><b>Trigger</b>: vanilla only snaps on the local player (GrabPlayer from its trigger). The victim's own
    /// machine runs the snap, so the victim's owner takes the damage and the grapple. Remote player proxies never
    /// trigger a trap (that would forward a second hit to the owner); non-player entities are grabbed on the host only.</item>
    /// <item><b>Holder</b>: the snap is reported (client → host). The host arbitrates races (first grab wins, the loser
    /// is released with a Deny) and relays; other peers show the trap shut (animation + grabEvent) without a grabbed
    /// entity. Release (struggle, ClearGrapple, death) is reported the same way.</item>
    /// <item><b>Damage / death</b>: every hit on a trap is relayed and re-applied under Suppress, so health converges
    /// and a hit frees the victim on every peer; death is recorded in <see cref="WorldStates"/> for joiners.</item>
    /// </list>
    /// </summary>
    public static class Traps
    {
        internal static readonly AccessTools.FieldRef<ENV_BearTrap, bool> Grappling = AccessTools.FieldRefAccess<ENV_BearTrap, bool>("grappling");

        /// <summary>Traps shown shut because another peer (or a host entity) is in them.</summary>
        private static readonly Dictionary<ENV_BearTrap, byte> _display = new Dictionary<ENV_BearTrap, byte>();
        /// <summary>Host: trap id → grabbed peer (InvalidPeer = host-simulated entity).</summary>
        private static readonly Dictionary<NetId, byte> _holders = new Dictionary<NetId, byte>();

        public static int Grabs, Denies, Hits, Kills;

        public static void Init() => Net.On<TrapEvent>(OnEvent);

        public static void Reset() { _display.Clear(); _holders.Clear(); }

        public static void OnPeerLeft(byte peer)
        {
            var rm = new List<ENV_BearTrap>();
            foreach (var kv in _display) if (kv.Value == peer && kv.Key != null) rm.Add(kv.Key);
            foreach (var t in rm) ApplyRelease(t);
            if (!Net.IsHost) return;
            var ids = new List<NetId>();
            foreach (var kv in _holders) if (kv.Value == peer) ids.Add(kv.Key);
            foreach (var id in ids)
            {
                _holders.Remove(id);
                Net.Send(new TrapEvent { Id = id, Kind = TrapEventKind.Release, Peer = peer }, Target.Others);
            }
        }

        private static bool IsLocalPlayer(GameEntity e) => e != null && e == ENT_Player.GetPlayer();

        // ---------------- grab ----------------

        /// <summary>ENV_BearTrap.TryGrabEntity prefix. True = run vanilla.</summary>
        internal static bool BeforeGrab(ENV_BearTrap trap, Transform t)
        {
            if (!Net.Active || Net.Suppressed || t == null) return true;
            if (t.GetComponentInParent<RemotePlayerProxy>() != null) return false;     // the owner's machine snaps it
            if (_display.ContainsKey(trap)) return false;                              // someone else is in it
            if (Net.IsClient)
            {
                var hb = t.GetComponent<Hitbox>();
                var e = hb != null ? hb.GetGameEntity() : null;
                if (!IsLocalPlayer(e)) return false;                                   // entities: host only
            }
            return true;
        }

        internal static void AfterGrab(ENV_BearTrap trap, GameEntity before)
        {
            if (!Net.Active || Net.Suppressed || before != null || trap.grabbedEntity == null) return;
            if (!StaticIds.TryGet(trap.transform, out var id)) return;
            bool local = IsLocalPlayer(trap.grabbedEntity);
            byte peer = local ? Net.LocalPeer : NetConst.InvalidPeer;
            Grabs++;
            if (Net.IsHost)
            {
                _holders[id] = peer;
                Net.Send(new TrapEvent { Id = id, Kind = TrapEventKind.Grab, Peer = peer }, Target.Others);
            }
            else if (local) Net.Send(new TrapEvent { Id = id, Kind = TrapEventKind.Grab, Peer = peer }, Target.Host);
        }

        private static void SetDisplay(ENV_BearTrap trap, byte peer)
        {
            if (trap == null || trap.dead) return;
            _display[trap] = peer;
            using (InteractScope.Apply())
            {
                try { trap.ShutAnimation(); trap.grabEvent?.Invoke(); }
                catch (Exception e) { CtLog.Warn("[Traps] shut: " + e.Message); }
            }
        }

        // ---------------- release ----------------

        internal struct ReleaseState { public bool Was; public bool Local; public bool Entity; }

        internal static ReleaseState BeforeRelease(ENV_BearTrap trap)
        {
            var s = default(ReleaseState);
            if (!Net.Active || trap == null) return s;
            s.Was = Grappling(trap) && trap.grabbedEntity != null;
            s.Local = s.Was && IsLocalPlayer(trap.grabbedEntity);
            s.Entity = s.Was && !s.Local;
            return s;
        }

        internal static void AfterRelease(ENV_BearTrap trap, ReleaseState s)
        {
            if (!Net.Active || trap == null) return;
            _display.Remove(trap);
            if (Net.Suppressed || !s.Was || !StaticIds.TryGet(trap.transform, out var id)) return;
            if (Net.IsHost)
            {
                _holders.Remove(id);
                Net.Send(new TrapEvent { Id = id, Kind = TrapEventKind.Release, Peer = s.Local ? Net.LocalPeer : NetConst.InvalidPeer }, Target.Others);
            }
            else if (s.Local) Net.Send(new TrapEvent { Id = id, Kind = TrapEventKind.Release, Peer = Net.LocalPeer }, Target.Host);
        }

        /// <summary>Opens a trap shown shut for someone else (fires releaseEvent, recovery timer, animation).</summary>
        private static void ApplyRelease(ENV_BearTrap trap)
        {
            if (trap == null) return;
            bool shown = _display.Remove(trap);
            if (!shown || trap.grabbedEntity != null) return;
            using (InteractScope.Apply())
            {
                try { Grappling(trap) = true; trap.ReleaseGrapple(); }
                catch (Exception e) { CtLog.Warn("[Traps] release: " + e.Message); }
            }
        }

        // ---------------- damage / kill ----------------

        /// <summary>ENV_BearTrap.Damage prefix: report a local hit (vanilla still runs locally).</summary>
        internal static void BeforeDamage(ENV_BearTrap trap, Damageable.DamageInfo info)
        {
            if (!Net.Active || Net.Suppressed || info == null || trap.dead || !StaticIds.TryGet(trap.transform, out var id)) return;
            float a = info.amount;
            if (float.IsNaN(a) || float.IsInfinity(a) || a == 0f) return;
            Hits++;
            var m = new TrapEvent { Id = id, Kind = TrapEventKind.Hit, Peer = Net.LocalPeer, Amount = a, Type = info.type ?? "" };
            if (Net.IsHost) { _holders.Remove(id); Net.Send(m, Target.Others); }
            else Net.Send(m, Target.Host);
        }

        /// <summary>ENV_BearTrap.Kill postfix.</summary>
        internal static void AfterKill(ENV_BearTrap trap, bool wasDead)
        {
            if (!Net.Active || wasDead || !trap.dead) return;
            WorldStates.Record(trap, WorldStateKind.TrapDead, 1);
            if (Net.Suppressed || !StaticIds.TryGet(trap.transform, out var id)) return;
            Kills++;
            Net.Send(new TrapEvent { Id = id, Kind = TrapEventKind.Kill, Peer = Net.LocalPeer }, Net.IsHost ? Target.Others : Target.Host);
        }

        // ---------------- network ----------------

        private static void OnEvent(TrapEvent m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var trap = InteractScope.Resolve<ENV_BearTrap>(m.Id);
            if (Net.IsHost) { HostEvent(trap, m, ctx.Sender); return; }
            if (!ctx.FromHost || trap == null) return;
            switch (m.Kind)
            {
                case TrapEventKind.Grab:
                    if (m.Peer == Net.LocalPeer || trap.grabbedEntity != null) return;   // ours, or we race (host will Deny us)
                    SetDisplay(trap, m.Peer);
                    break;
                case TrapEventKind.Deny:
                    Denies++;
                    using (InteractScope.Apply()) { try { trap.ReleaseGrapple(); } catch (Exception e) { CtLog.Warn("[Traps] deny: " + e.Message); } }
                    if (m.Peer != Net.LocalPeer) SetDisplay(trap, m.Peer);
                    break;
                case TrapEventKind.Release:
                    ApplyRelease(trap);
                    break;
                case TrapEventKind.Hit:
                    ApplyHit(trap, m.Amount, m.Type);
                    break;
                case TrapEventKind.Kill:
                    ApplyKill(trap);
                    break;
            }
        }

        private static void HostEvent(ENV_BearTrap trap, TrapEvent m, byte sender)
        {
            if (trap == null) return;
            switch (m.Kind)
            {
                case TrapEventKind.Grab:
                {
                    if (trap.dead || !InteractScope.InRange(sender, trap.transform.position, 20f)) { Deny(m.Id, sender, NetConst.InvalidPeer); return; }
                    byte holder;
                    if (trap.grabbedEntity != null) holder = IsLocalPlayer(trap.grabbedEntity) ? Net.LocalPeer : NetConst.InvalidPeer;
                    else if (!_holders.TryGetValue(m.Id, out holder)) holder = sender;
                    if (holder != sender) { Deny(m.Id, sender, holder); return; }
                    _holders[m.Id] = sender;
                    SetDisplay(trap, sender);
                    Grabs++;
                    Net.Send(new TrapEvent { Id = m.Id, Kind = TrapEventKind.Grab, Peer = sender }, Target.AllExcept(sender));
                    break;
                }
                case TrapEventKind.Release:
                    if (!_holders.TryGetValue(m.Id, out var h) || h != sender) return;
                    _holders.Remove(m.Id);
                    ApplyRelease(trap);
                    Net.Send(new TrapEvent { Id = m.Id, Kind = TrapEventKind.Release, Peer = sender }, Target.AllExcept(sender));
                    break;
                case TrapEventKind.Hit:
                    if (trap.dead || !InteractScope.InRange(sender, trap.transform.position, 60f)) return;
                    _holders.Remove(m.Id);
                    ApplyHit(trap, m.Amount, m.Type);
                    Net.Send(m, Target.AllExcept(sender));
                    break;
                case TrapEventKind.Kill:
                    if (trap.dead || !InteractScope.InRange(sender, trap.transform.position, 60f)) return;
                    _holders.Remove(m.Id);
                    ApplyKill(trap);
                    Net.Send(m, Target.AllExcept(sender));
                    break;
            }
        }

        private static void Deny(NetId id, byte to, byte holder)
        {
            Denies++;
            Net.Send(new TrapEvent { Id = id, Kind = TrapEventKind.Deny, Peer = holder }, Target.ToPeer(to));
        }

        private static void ApplyHit(ENV_BearTrap trap, float amount, string type)
        {
            if (trap.dead || float.IsNaN(amount) || float.IsInfinity(amount)) return;
            amount = Mathf.Clamp(amount, -1000f, 1000f);
            _display.Remove(trap);
            using (InteractScope.Apply())
            {
                try { trap.Damage(Damageable.DamageInfo.CreateDamageInfo(amount, type ?? "")); }
                catch (Exception e) { CtLog.Warn("[Traps] hit: " + e.Message); }
            }
        }

        private static void ApplyKill(ENV_BearTrap trap)
        {
            if (trap.dead) return;
            _display.Remove(trap);
            using (InteractScope.Apply())
            {
                try { trap.Kill("", null); }
                catch (Exception e) { CtLog.Warn("[Traps] kill: " + e.Message); }
            }
        }

        public static string Describe() => $"traps grabs={Grabs} denies={Denies} hits={Hits} kills={Kills} shown={_display.Count} held={_holders.Count}";
    }
}
