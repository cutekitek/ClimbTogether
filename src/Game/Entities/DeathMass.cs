using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Public death-mass API for other workstreams (perks, items, events).
    ///
    /// The mass (DEN_DeathFloor) is simulated by the host only. Its rubber-band speed-up and the "&gt;300 m away" boost
    /// use the distance to the LOWEST living player; mass buffs (massResist / massSpeedMult / massSlow) are the
    /// strongest value among living players; limitMassDistance and the "masshuntplayer" clamp are relative to the
    /// lowest living player; the start / ease-in travel distance is the furthest any player climbed; the level /
    /// subregion massSpeedMult is the chased player's level (not the host's current level); goo speed zones and world
    /// scripts (see <see cref="MassGate"/>) only count for the chased player.
    /// "Lowest living player" = <see cref="ChaseTarget"/> (positions this machine can trust, 1.5 m hysteresis).
    /// Clients render the replicated height and run only presentation + their own kill check.
    /// </summary>
    public static class MassControl
    {
        private struct Effect { public float Mult; public float Until; }
        private sealed class Report { public MassReportMsg Msg; public float Time; }

        private static readonly Dictionary<string, Effect> _effects = new Dictionary<string, Effect>();
        private static readonly Dictionary<byte, Report> _reports = new Dictionary<byte, Report>();
        private const float ReportTtl = 2f;

        /// <summary>
        /// Apply a speed multiplier to the mass for <paramref name="duration"/> seconds (e.g. MassDampener 0.5 for 10 s).
        /// Any peer may call it; clients forward to the host. Re-applying the same <paramref name="key"/> replaces it.
        /// duration &lt;= 0 removes the effect. In single player it is applied locally (same host code path).
        /// </summary>
        public static void ApplyHostEffect(string key, float speedMult, float duration)
        {
            if (string.IsNullOrEmpty(key)) key = "anon";
            if (Net.IsClient) { Net.Send(new MassEffectMsg { Key = key, Mult = speedMult, Duration = duration }, Target.Host); return; }
            SetEffect(key, speedMult, duration);
        }

        /// <summary>
        /// Per-frame multiplier (same semantics as DEN_DeathFloor.SetUpdateSpeedMultiplier, i.e. call it every frame
        /// while active). On clients it is accumulated and reported to the host; on the host it is applied directly.
        /// Suitable as F's <c>MassSpeed.Apply</c>.
        /// </summary>
        public static void ApplyFrameMultiplier(float mult)
        {
            if (Net.IsClient) { _clientFrameAcc *= mult; return; }
            if (DEN_DeathFloor.instance != null) DEN_DeathFloor.instance.SetUpdateSpeedMultiplier(mult);
        }

        public static void ClearHostEffect(string key) { lock (_effects) _effects.Remove(key ?? "anon"); }

        /// <summary>The player the mass currently chases (lowest living player; nearest in the Abyss), null if nobody is alive.</summary>
        public static NetPlayer ChasedPlayer => ChaseTarget();

        /// <summary>
        /// Lowest living player whose position this machine can trust: remote players whose level is not loaded here
        /// (other branch, unloaded/forgotten level) only keep a stale interpolated position, so they are skipped unless
        /// nobody else qualifies. Null when nobody is alive.
        /// </summary>
        public static NetPlayer ChaseTarget()
        {
            int frame = Time.frameCount;
            if (frame == _chaseFrame) return _chase;
            _chaseFrame = frame;
            // clients: the host's announced target (MassAbyss / MassChaseMsg), so every machine names the same player
            var announced = MassAbyss.HostTarget();
            if (announced != null) { _chase = announced; return _chase; }
            NetPlayer best = null;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (!Trusted(p)) continue;
                if (best == null || p.Position.y < best.Position.y) best = p;
            }
            var cur = _chase;
            bool curOk = cur != null && Trusted(cur) && PlayerRegistry.Get(cur.Peer) == cur;
            // Abyss: the nearest living player (from the mass surface), with its own hysteresis
            var nearest = Net.IsClient ? null : MassAbyss.Pick(all, Trusted, best, curOk ? cur : null);
            if (nearest != null) best = nearest;
            // elsewhere: 1.5 m hysteresis so two players climbing side by side do not flip the target every frame
            else if (best != null && curOk && cur != best && best.Position.y > cur.Position.y - 1.5f)
                best = cur;
            // nobody trusted: the lowest living player still in the world; players in a chamber (another area) are
            // absent, and with everybody away the mass has no target and holds (MassRun.HoldIfAllAway)
            _chase = best ?? MassRun.LowestPresent();
            return _chase;
        }

        private static NetPlayer _chase;
        private static int _chaseFrame = -1;

        private static bool Trusted(NetPlayer p) =>
            p != null && p.Alive && !MassRun.Away(p) &&
            (p.IsLocal || (p.TargetObject != null && (p.Level == LevelSpace.NoLevel || LevelSpace.TryGetLevel(p.Level, out _))));

        /// <summary>M_Level the chased player is in (null if unknown).</summary>
        internal static M_Level LevelOf(NetPlayer p)
        {
            if (p == null) return null;
            ushort id = p.Level;
            if (id == LevelSpace.NoLevel || !LevelSpace.TryGetLevel(id, out _)) id = LevelSpace.Locate(p.Position);
            return id != LevelSpace.NoLevel && LevelSpace.TryGetLevel(id, out var t) && t != null ? t.GetComponent<M_Level>() : null;
        }

        /// <summary>
        /// Transpiled over <c>LevelInfo.GetLevel()</c> in DEN_DeathFloor.Update (the level / subregion massSpeedMult):
        /// on the host the chased player's level instead of the host's own current level (a dead host parked in a
        /// breakroom, or a host in a secret-area branch, used to freeze the mass for everybody).
        /// </summary>
        public static M_Level LevelForMass(WorldLoader.LevelInfo li)
        {
            var vanilla = li?.GetLevel();
            if (!Net.IsHost) return vanilla;
            var p = ChaseTarget();
            if (p == null || p.IsLocal) return vanilla;
            var lvl = LevelOf(p);
            return lvl != null ? lvl : vanilla;
        }

        /// <summary>Transpiled over the local kill in DEN_DeathFloor.Update: never "kill" a dead / spectating local body.</summary>
        public static void MassKill1(GameEntity player, string type) => MassKill(player, type, null);

        public static void MassKill(GameEntity player, string type, Damageable.DamageInfo info)
        {
            if (player == null) return;
            if (Net.Active && (ClimbTogether.Game.Players.Spectator.Active || (PlayerRegistry.Local != null && !PlayerRegistry.Local.Alive))) return;
            if (Net.Active) CtLog.Info($"[Entities] mass killed the local player (mass y {Height:0.0}, player y {player.transform.position.y:0.0})");
            player.Kill(type, info);
        }

        /// <summary>Mass height in world coordinates on THIS machine (replicated on clients). -100000 when inactive.</summary>
        public static float Height => DEN_DeathFloor.GetHeight();

        public static float CombinedEffectMult
        {
            get
            {
                float m = 1f, now = Time.time;
                lock (_effects) foreach (var e in _effects.Values) if (e.Until > now) m *= e.Mult;
                foreach (var kv in _reports)
                    if (now - kv.Value.Time < ReportTtl && IsAlive(kv.Key)) m *= Mathf.Clamp(kv.Value.Msg.FrameMult, 0f, 10f);
                // goo speed zones are location effects: only the chased player's count (host's own: gated in MassGate)
                var chased = ChaseTarget();
                if (chased != null && !chased.IsLocal && _reports.TryGetValue(chased.Peer, out var cr) && now - cr.Time < ReportTtl)
                    m *= Mathf.Clamp(cr.Msg.ZoneMult, 0f, 10f);
                return m;
            }
        }

        internal static void SetEffect(string key, float mult, float duration)
        {
            lock (_effects)
            {
                if (duration <= 0f) _effects.Remove(key);
                else _effects[key] = new Effect { Mult = Mathf.Clamp(mult, 0f, 10f), Until = Time.time + Mathf.Min(duration, 3600f) };
            }
        }

        private static bool IsAlive(byte peer) { var p = PlayerRegistry.Get(peer); return p != null && p.Alive; }

        internal static void OnEffectMsg(MassEffectMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            if (!(m.Mult >= 0f) || float.IsNaN(m.Duration)) return;
            SetEffect("p" + ctx.Sender + ":" + (m.Key ?? ""), m.Mult, m.Duration);
        }

        internal static void OnReport(MassReportMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            // a client still in the previous run (or loading the new one) reports that run's travel distance, which
            // would start the new run's mass at once (MassRun: the state is reset per run)
            if (Net.GetPeer(ctx.Sender) is NetPeerInfo info && !info.InGame) return;
            if (!_reports.TryGetValue(ctx.Sender, out var r)) _reports[ctx.Sender] = r = new Report();
            r.Msg = m; r.Time = Time.time;
        }

        internal static void ForgetPeer(byte peer) { _reports.Remove(peer); MassGate.ForgetPeer(peer); MassLevels.ForgetPeer(peer); }

        internal static void Clear()
        {
            lock (_effects) _effects.Clear();
            _reports.Clear(); _clientFrameAcc = 1f; _clientFrameLast = 1f; _clientZoneAcc = 1f; _clientZoneLast = 1f;
            _chasedPeer = NetConst.InvalidPeer; _stuckSince = -1f; _chase = null; _chaseFrame = -1;
            MassGate.Clear(); MassLevels.Clear(); MassScopes.Clear(); MassAbyss.Clear();
        }

        // ------------------------------------------------------------ client reporting

        private static float _clientFrameAcc = 1f, _clientFrameLast = 1f, _clientZoneAcc = 1f, _clientZoneLast = 1f, _nextReport;

        internal static void CaptureClientFrameMult(float s) { _clientFrameAcc *= s; }
        internal static void CaptureClientZoneMult(float s) { _clientZoneAcc *= s; }

        /// <summary>Client LateUpdate: close the frame, report at ~4 Hz.</summary>
        internal static void ClientLateUpdate()
        {
            _clientFrameLast = _clientFrameAcc;
            _clientFrameAcc = 1f;
            _clientZoneLast = _clientZoneAcc;
            _clientZoneAcc = 1f;
            if (Time.unscaledTime < _nextReport) return;
            _nextReport = Time.unscaledTime + 0.25f;
            var lp = ENT_Player.GetPlayer();
            var b = lp != null ? lp.curBuffs : null;
            float travel = 0f;
            try { travel = CL_GameManager.GetPlayerTravelDistance(); } catch { }
            Net.Send(new MassReportMsg
            {
                TravelDistance = travel,
                MassResist = b != null ? b.GetBuff("massResist") : 0f,
                MassSpeedMult = b != null ? b.GetBuff("massSpeedMult") : 0f,
                MassSlow = b != null ? b.GetBuff("massSlow") : 0f,
                LimitMassDistance = b != null ? b.GetBuff("limitMassDistance") : 0f,
                FrameMult = _clientFrameLast,
                ZoneMult = _clientZoneLast,
            }, Target.Host, Delivery.Unreliable);
        }

        private static byte _chasedPeer = NetConst.InvalidPeer;
        private static float _stuckSince = -1f, _stuckY, _nextStuckLog, _nextInactiveLog;

        /// <summary>Host Update: per-frame effects + remote frame multipliers, chase target changes, stuck watchdog.</summary>
        internal static void HostUpdate()
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return;
            MassGate.CaptureBaseline(f);
            MassRun.HostTick();   // forget the location state of players who just died
            float m = CombinedEffectMult;
            if (!Mathf.Approximately(m, 1f)) f.SetUpdateSpeedMultiplier(m);

            var chased = ChaseTarget();
            byte peer = chased != null ? chased.Peer : NetConst.InvalidPeer;
            if (peer != _chasedPeer)
            {
                _chasedPeer = peer;
                var lvl = LevelOf(chased);
                CtLog.Info($"[Entities] mass now chases {(chased != null ? chased.ToString() : "nobody (no living player)")} ({MassAbyss.Describe()})" +
                           (chased != null ? $" at y {chased.Position.y:0.0} in {(lvl != null ? lvl.name : "unknown level")}" : "") +
                           $"; mass y {f.transform.position.y:0.0} active {MassNet.Active(f)}");
                _stuckSince = -1f;
            }
            // session writes + the chased player's location writes (last write wins), every frame
            MassGate.OnChasedChanged(chased);
            MassAbyss.HostAnnounce(chased);
            MassRun.HoldIfAllAway(f, chased);
            Watchdog(f, chased, m);
        }

        /// <summary>Logs (throttled) when the mass should be climbing toward the chased player but does not move.</summary>
        private static void Watchdog(DEN_DeathFloor f, NetPlayer chased, float effectMult)
        {
            float now = Time.time;
            if (!f.gameObject.activeInHierarchy)
            {
                if (now >= _nextInactiveLog)
                {
                    _nextInactiveLog = now + 20f;
                    CtLog.Warn($"[Entities] mass object is inactive in the hierarchy (self {f.gameObject.activeSelf}): it neither moves nor kills");
                }
                return;
            }
            float y = f.transform.position.y;
            bool shouldMove = chased != null && MassNet.HasStarted(f) && chased.Position.y > y + 2f;
            if (!shouldMove || Mathf.Abs(y - _stuckY) > 0.05f) { _stuckY = y; _stuckSince = now; return; }
            if (_stuckSince < 0f) { _stuckSince = now; return; }
            if (now - _stuckSince < 5f || now < _nextStuckLog) return;
            _nextStuckLog = now + 20f;
            float lvlMult = 1f;
            try
            {
                var lvl = LevelForMass(WorldLoader.instance != null ? WorldLoader.instance.GetCurrentLevel() : null);
                if (lvl != null) lvlMult = MassLevels.For(lvl) * (lvl.subRegion != null ? lvl.subRegion.massSpeedMult : 1f);
            }
            catch { }
            // a world script / zone of the chased player pausing it is legitimate (Info); anything else is a bug (Warn)
            bool explained = !MassNet.Active(f) || MassNet.SpeedMult(f) <= 0.01f || effectMult <= 0.01f || lvlMult <= 0.01f || MassGate.Recentering(f);
            string msg = $"[Entities] mass stuck for {now - _stuckSince:0}s at y {y:0.0} while chasing {chased} (y {chased.Position.y:0.0}): " +
                         $"active {MassNet.Active(f)} canKill {MassNet.CanKill(f)} speed {f.GetCurrentSpeed():0.###} speedMult {MassNet.SpeedMult(f):0.##} " +
                         $"frameMult {f.GetCurrentSpeedMult():0.##} effects x{effectMult:0.##} levelMult {lvlMult:0.##} recentering {MassGate.Recentering(f)} " +
                         $"| {MassGate.Describe()}";
            if (explained) CtLog.Info(msg); else CtLog.Warn(msg);
        }

        // ------------------------------------------------------------ transpiled helpers (host only)

        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, float> PlayerDistance = AccessTools.FieldRefAccess<DEN_DeathFloor, float>("playerDistance");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, ENT_Player> PlayerF = AccessTools.FieldRefAccess<DEN_DeathFloor, ENT_Player>("player");

        /// <summary>Distance used for the rubber band / far boost: |mass − lowest living player| (host).</summary>
        public static float SpeedDistance(DEN_DeathFloor floor)
        {
            float vanilla = PlayerDistance(floor);
            if (!Net.IsHost || floor == null) return vanilla;
            var p = ChaseTarget();
            return p == null ? vanilla : Mathf.Abs(floor.transform.position.y - p.Position.y);
        }

        /// <summary>Reference position for the clamps (masshuntplayer / limitMassDistance): the lowest living player.</summary>
        public static Vector3 RefPosition(DEN_DeathFloor floor)
        {
            var lp = floor != null ? PlayerF(floor) : null;
            Vector3 vanilla = lp != null ? lp.transform.position : (floor != null ? floor.transform.position : Vector3.zero);
            if (!Net.IsHost) return vanilla;
            var p = ChaseTarget();
            return p == null ? vanilla : p.Position;
        }

        /// <summary>Team value of a mass buff (host): max over living players; limitMassDistance = the chased player's.</summary>
        public static float BuffFor(float vanilla, string key)
        {
            if (!Net.IsHost) return vanilla;
            var lowest = ChaseTarget();
            var local = PlayerRegistry.Local;
            float now = Time.time;
            if (key == "limitMassDistance")
            {
                if (lowest == null || lowest.IsLocal) return vanilla;
                return _reports.TryGetValue(lowest.Peer, out var lr) && now - lr.Time < ReportTtl ? lr.Msg.LimitMassDistance : 0f;
            }
            float best = local == null || local.Alive ? vanilla : 0f;
            foreach (var kv in _reports)
            {
                if (now - kv.Value.Time >= ReportTtl || !IsAlive(kv.Key)) continue;
                var m = kv.Value.Msg;
                float v = key == "massResist" ? m.MassResist : key == "massSpeedMult" ? m.MassSpeedMult : key == "massSlow" ? m.MassSlow : 0f;
                if (v > best) best = v;
            }
            return best;
        }

        /// <summary>Travel distance for the start / ease-in: the furthest any player got (host).</summary>
        public static float TravelDistance()
        {
            float v = CL_GameManager.GetPlayerTravelDistance();
            if (!Net.IsHost) return v;
            float now = Time.time;
            foreach (var kv in _reports)
                if (now - kv.Value.Time < ReportTtl * 5f && kv.Value.Msg.TravelDistance > v) v = kv.Value.Msg.TravelDistance;
            return v;
        }

        internal static IEnumerable<(string, float)> DescribeEffects()
        {
            float now = Time.time;
            lock (_effects) foreach (var kv in _effects) if (kv.Value.Until > now) yield return (kv.Key, kv.Value.Mult);
        }

        internal static int ReportCount => _reports.Count;
    }

    /// <summary>
    /// Replicated death mass (AlwaysRelevant). Host writes the offset-free height, its velocity and the flags; clients
    /// interpolate/extrapolate the height and copy the flags into their DEN_DeathFloor so the vanilla presentation
    /// (sounds, shake, corruption shader) and the LOCAL kill check run against the replicated height.
    /// </summary>
    public sealed class MassNet : NetObject
    {
        /// <summary>Reserved static id: level instance 0 (never a real level, = LevelSpace.NoLevel), last indices.</summary>
        public static readonly NetId MassId = NetId.Static(0, NetId.MaxIndex - 2);

        public static MassNet Instance { get; private set; }

        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> Active = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("active");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> CanKill = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("canKill");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> HasStarted = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("hasStarted");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> Rubberband = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("rubberbandActive");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, float> SpeedMult = AccessTools.FieldRefAccess<DEN_DeathFloor, float>("speedMult");

        private struct MSnap { public float Y; public float V; }
        private static MSnap Lerp(in MSnap a, in MSnap b, float t) => new MSnap { Y = Mathf.LerpUnclamped(a.Y, b.Y, t), V = Mathf.Lerp(a.V, b.V, t) };
        private readonly SnapshotBuffer<MSnap> _buf = new SnapshotBuffer<MSnap>(Lerp, 32);

        public DEN_DeathFloor Floor { get; private set; }
        public bool HasState { get; private set; }
        /// <summary>Client: replicated offset-free height (latest sample).</summary>
        public float RepY { get; private set; }
        public float RepV { get; private set; }
        private float _lastY; private float _vel; private bool _haveLast;

        public override bool AlwaysRelevant => true;
        public override float SendRateHz => 10f;

        internal static void Ensure()
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return;
            if (Instance == null || Instance.Floor != f)
            {
                Instance = f.GetComponent<MassNet>() ?? f.gameObject.AddComponent<MassNet>();
                Instance.Floor = f;
                JoinStash.ApplyMass(Instance);
            }
            if (Net.Active && !Instance.IsRegistered) Replicator.Register(Instance, MassId, NetConst.HostPeer);
        }

        public override void WriteState(BitWriter w)
        {
            var f = Floor;
            if (f == null) { w.WriteBool(false); return; }
            w.WriteBool(true);
            float y = LevelSpace.ToLocal(LevelSpace.NoLevel, f.transform.position).y;
            w.WriteFixed(y, 0.01f);
            w.WriteHalf(Mathf.Round(_vel * 20f) / 20f);
            w.WriteHalf(f.GetCurrentSpeed());
            w.WriteHalf(SpeedMult(f));
            w.WriteHalf(f.maxSpeed);
            w.WriteBool(Active(f)); w.WriteBool(CanKill(f)); w.WriteBool(HasStarted(f)); w.WriteBool(Rubberband(f));
            w.WriteBool(MassGate.ObjectActive);   // SetGooObjectActive / DestroyMass: hidden + stopped everywhere
            // the visual root itself is NOT replicated: UT_GooVisualOverride is per-machine, per-level presentation;
            // only the "object active" bit above hides it (MassGate: SetGooObjectActive(false) / DestroyMass)
        }

        private static bool _hiddenByGate;

        /// <summary>Every machine: SetGooObjectActive(false) / DestroyMass hide the mass (vanilla disables the object;
        /// here it stays alive so replication and the kill check keep working). Leaves UT_GooVisualOverride alone.</summary>
        internal static void ApplyObjectVisual(DEN_DeathFloor f, bool objectActive)
        {
            if (f == null || f.visualRoot == null) return;
            if (!objectActive)
            {
                if (!_hiddenByGate && f.visualRoot.activeSelf) { f.visualRoot.SetActive(false); _hiddenByGate = true; }
                if (f.setCorruptionHeight && FXManager.fxMan != null) FXManager.fxMan.corruptionHeight = -10000f;
            }
            else if (_hiddenByGate)
            {
                _hiddenByGate = false;
                if (DEN_DeathFloor.currentGooVisualOverride == null) f.visualRoot.SetActive(true);
            }
        }

        public override void ReadState(BitReader r, double time)
        {
            if (!r.ReadBool()) return;
            float y = r.ReadFixed(0.01f);
            float v = r.ReadHalf();
            float speed = r.ReadHalf();
            float smult = r.ReadHalf();
            float maxSpeed = r.ReadHalf();
            bool active = r.ReadBool(), canKill = r.ReadBool(), started = r.ReadBool(), rubber = r.ReadBool();
            bool objectActive = r.ReadBool();
            if (r.Overflow || HasAuthority) return;
            _buf.Push(time, new MSnap { Y = y, V = v });
            RepY = y; RepV = v;
            _repActive = active; _repCanKill = canKill; _repObject = objectActive;
            var f = Floor;
            if (f == null) return;
            ApplyObjectVisual(f, objectActive);
            if (!HasState) { HasState = true; ApplyHeight(); }
            Active(f) = active; CanKill(f) = canKill; Rubberband(f) = rubber;
            f.speed = speed; SpeedMult(f) = smult; f.maxSpeed = maxSpeed;
            if (started && !HasStarted(f))
            {
                HasStarted(f) = true;
                try { f.clipHandler?.PlaySound("goo:roar"); CL_CameraControl.Shake(f.roarShake); } catch { }
            }
            else HasStarted(f) = started;
        }

        private bool _repActive = true, _repCanKill = true, _repObject = true;
        /// <summary>Client: replicated "object active" (false = the host hid / stopped the mass object).</summary>
        public bool RepObjectActive => _repObject;

        /// <summary>Client: put the floor at the replicated height (x/z follow the local player, as vanilla).</summary>
        internal void ApplyHeight()
        {
            if (!HasState || Floor == null || HasAuthority) return;
            float y = RepY;
            if (_buf.SampleNow(out var s)) y = s.Y;
            float world = y + LevelSpace.WorldOffset().y;
            var lp = ENT_Player.GetPlayer();
            var p = Floor.transform.position;
            if (lp != null) { p.x = lp.transform.position.x; p.z = lp.transform.position.z; }
            p.y = world;
            Floor.transform.position = p;
            if (Floor.setCorruptionHeight && FXManager.fxMan != null) FXManager.fxMan.corruptionHeight = world;
            // states only arrive when the host's bytes change (a parked mass sends nothing): keep the replicated flags
            // asserted so nothing local (scripts, console) can silently switch off this machine's kill check
            if (!MassGate.Recentering(Floor)) { Active(Floor) = _repActive; CanKill(Floor) = _repCanKill; }
        }

        /// <summary>Snapshot for JoinSync.</summary>
        internal void WriteJoin(BitWriter w) => WriteState(w);
        internal void ReadJoin(BitReader r) => ReadState(r, Net.Time);

        private void Update()
        {
            if (Floor == null) return;
            float y = Floor.transform.position.y;
            if (_haveLast && Time.deltaTime > 0f)
            {
                float raw = (y - _lastY) / Time.deltaTime;
                if (Mathf.Abs(raw) > 200f) raw = 0f; // teleports / recentering
                _vel = Mathf.Lerp(_vel, raw, Mathf.Clamp01(Time.deltaTime * 4f));
            }
            _lastY = y; _haveLast = true;
        }

        protected override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        internal static bool IsClientPuppet => Net.IsClient && Instance != null && Instance.HasState && Instance.Floor != null;
    }

    /// <summary>DEN_DeathFloor patches (all owned by Entities).</summary>
    [HarmonyPatch]
    internal static class DeathFloorPatches
    {
        // ---- host: lowest-player transpile of Update ----
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.Update))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> UpdateTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = instructions.ToList();
            try { return MassTranspiler.Rewrite(list); }
            catch (Exception e) { CtLog.Warn("[Entities] DeathFloor transpiler failed, mass stays vanilla: " + e.Message); return list; }
        }

        // ---- client: replicated height before (kill check) and after (undo integration) vanilla Update ----
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.Update))]
        [HarmonyPrefix]
        private static void UpdatePrefix() { if (MassNet.IsClientPuppet) MassNet.Instance.ApplyHeight(); }

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.Update))]
        [HarmonyPostfix]
        private static void UpdatePostfix() { if (MassNet.IsClientPuppet) MassNet.Instance.ApplyHeight(); }

        [HarmonyPatch(typeof(DEN_DeathFloor), "LateUpdate")]
        [HarmonyPostfix]
        private static void LateUpdatePostfix(DEN_DeathFloor __instance)
        {
            if (MassNet.IsClientPuppet) { MassNet.Instance.ApplyHeight(); return; }
            // host: vanilla x/z follow the chased player; keep the visual plane under our own camera
            if (Net.IsHost)
            {
                var lp = ENT_Player.GetPlayer();
                if (lp == null) return;
                var p = __instance.transform.position;
                p.x = lp.transform.position.x; p.z = lp.transform.position.z;
                __instance.transform.position = p;
            }
        }
    }
}
