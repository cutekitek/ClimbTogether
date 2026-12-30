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
    public static class MassControl
    {
        private sealed class Report { public MassReportMsg Msg; public float Time; }

        private static readonly Dictionary<byte, Report> _reports = new Dictionary<byte, Report>();
        private const float ReportTtl = 2f;
        private const float SwitchMeters = 3f;

        public static void ApplyFrameMultiplier(float mult)
        {
            if (Net.IsClient) { _clientFrameAcc *= mult; return; }
            if (DEN_DeathFloor.instance != null) DEN_DeathFloor.instance.SetUpdateSpeedMultiplier(mult);
            FaceSpeed.Multiply(mult);
        }

        public static NetPlayer ChasedPlayer => ChaseTarget();

        public static NetPlayer ChaseTarget()
        {
            int frame = Time.frameCount;
            if (frame == _chaseFrame) return _chase;
            _chaseFrame = frame;
            var announced = MassAbyss.HostTarget();
            if (announced != null) { _chase = announced; return _chase; }
            var all = PlayerRegistry.InRun;
            var best = PlayerRegistry.Lowest(Trusted);
            var cur = _chase;
            bool curOk = cur != null && Trusted(cur) && PlayerRegistry.Get(cur.Peer) == cur;
            var nearest = Net.IsClient ? null : MassAbyss.Pick(all, Trusted, best, curOk ? cur : null);
            if (nearest != null) best = nearest;
            else if (best != null && curOk && cur != best && best.Position.y > cur.Position.y - SwitchMeters)
                best = cur;
            _chase = best ?? MassRun.LowestPresent();
            return _chase;
        }

        private static NetPlayer _chase;
        private static int _chaseFrame = -1;

        private static bool Trusted(NetPlayer p) =>
            p != null && p.Alive && !MassRun.Away(p) && !MassTeam.Sheltered(p.Peer) &&
            (p.IsLocal || (p.TargetObject != null && (p.Level == LevelSpace.NoLevel || LevelSpace.TryGetLevel(p.Level, out _))));

        internal static M_Level LevelOf(NetPlayer p)
        {
            if (p == null) return null;
            ushort id = p.Level;
            if (id == LevelSpace.NoLevel || !LevelSpace.TryGetLevel(id, out _)) id = LevelSpace.Locate(p.Position);
            return GameLevels.ById(id);
        }

        public static M_Level LevelForMass(WorldLoader.LevelInfo li)
        {
            return LevelFor(li, Net.IsHost ? ChaseTarget() : null);
        }

        internal static M_Level LevelFor(WorldLoader.LevelInfo li, NetPlayer p)
        {
            var vanilla = li?.GetLevel();
            if (!Net.IsHost || p == null || p.IsLocal) return vanilla;
            var lvl = LevelOf(p);
            return lvl != null ? lvl : vanilla;
        }

        public static void MassKill1(GameEntity player, string type) => MassKill(player, type, null);

        public static void MassKill(GameEntity player, string type, Damageable.DamageInfo info)
        {
            if (player == null) return;
            if (Net.Active && (ClimbTogether.Game.Players.Spectator.Active || (PlayerRegistry.Local != null && !PlayerRegistry.Local.Alive))) return;
            if (MassTeam.LocalSheltered) return;
            if (Net.Active) CtLog.Info($"[Entities] mass killed the local player (mass y {Height:0.0}, player y {player.transform.position.y:0.0})");
            player.Kill(type, info);
        }

        public static float Height => DEN_DeathFloor.GetHeight();

        private static float PerkEffectMult
        {
            get
            {
                float m = 1f, now = Time.time;
                foreach (var kv in _reports)
                    if (now - kv.Value.Time < ReportTtl && IsAlive(kv.Key)) m *= Mathf.Clamp(kv.Value.Msg.FrameMult, 0f, 10f);
                return m;
            }
        }

        public static float CombinedEffectMult => PerkEffectMult * ZoneEffectMult;

        private static float ZoneEffectMult
        {
            get
            {
                float slow = 1f, now = Time.time;
                var chased = ChaseTarget();
                var local = PlayerRegistry.Local;
                if (local != null && local.Alive) slow = Slower(slow, _hostZoneLast, local, chased);
                foreach (var kv in _reports)
                    if (now - kv.Value.Time < ReportTtl && IsAlive(kv.Key)) slow = Slower(slow, Mathf.Clamp(kv.Value.Msg.ZoneMult, 0f, 10f), PlayerRegistry.Get(kv.Key), chased);
                return slow;
            }
        }

        private static float Slower(float now, float zone, NetPlayer inside, NetPlayer chased)
        {
            if (zone > 1f) return inside == chased && now >= 1f ? Mathf.Max(now, zone) : now;
            return MassRun.Away(inside) || MassTeam.Sheltered(inside.Peer) ? now : Mathf.Min(now, zone);
        }

        private static bool IsAlive(byte peer) { var p = PlayerRegistry.Get(peer); return p != null && p.Alive; }

        internal static void OnReport(MassReportMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            if (Net.GetPeer(ctx.Sender) is NetPeerInfo info && !info.InGame) return;
            if (!Finite(m.TravelDistance) || !Finite(m.MassResist) || !Finite(m.MassSpeedMult) || !Finite(m.MassSlow)
                || !Finite(m.LimitMassDistance) || !Finite(m.FrameMult) || !Finite(m.ZoneMult)) return;
            if (!_reports.TryGetValue(ctx.Sender, out var r)) _reports[ctx.Sender] = r = new Report();
            r.Msg = m; r.Time = Time.time;
        }

        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        internal static void ForgetPeer(byte peer) { _reports.Remove(peer); MassGate.ForgetPeer(peer); }

        internal static void Clear()
        {
            _reports.Clear(); _clientFrameAcc = 1f; _clientFrameLast = 1f; _clientZoneAcc = 1f; _clientZoneLast = 1f; _hostZoneAcc = 1f; _hostZoneLast = 1f;
            _chasedPeer = NetConst.InvalidPeer; _stuckSince = -1f; _chase = null; _chaseFrame = -1;
            MassGate.Clear(); MassCatchUp.Clear(); MassScopes.Clear(); MassAbyss.Clear(); MassNet.ResetVisualGate();
        }


        private static float _clientFrameAcc = 1f, _clientFrameLast = 1f, _clientZoneAcc = 1f, _clientZoneLast = 1f, _hostZoneAcc = 1f, _hostZoneLast = 1f, _nextReport;

        internal static void CaptureClientFrameMult(float s) { _clientFrameAcc *= s; }
        internal static void CaptureClientZoneMult(float s) { _clientZoneAcc *= s; }
        internal static void CaptureHostZoneMult(float s) { _hostZoneAcc *= s; }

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

        internal static void HostUpdate()
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return;
            MassRun.HostTick();
            _hostZoneLast = _hostZoneAcc;
            _hostZoneAcc = 1f;
            float m = CombinedEffectMult;
            if (!Mathf.Approximately(m, 1f)) f.SetUpdateSpeedMultiplier(m);
            FaceSpeed.Multiply(PerkEffectMult);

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
            MassTeam.HostTick(f);
            MassAbyss.HostAnnounce(chased);
            MassRun.HoldIfAllAway(f, chased);
            Watchdog(f, chased, m);
        }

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
            bool explained = !MassNet.Active(f) || MassNet.SpeedMult(f) <= 0.01f || effectMult <= 0.01f || lvlMult <= 0.01f || MassGate.Recentering(f);
            string msg = $"[Entities] mass stuck for {now - _stuckSince:0}s at y {y:0.0} while chasing {chased} (y {chased.Position.y:0.0}): " +
                         $"active {MassNet.Active(f)} canKill {MassNet.CanKill(f)} speed {f.GetCurrentSpeed():0.###} speedMult {MassNet.SpeedMult(f):0.##} " +
                         $"frameMult {f.GetCurrentSpeedMult():0.##} effects x{effectMult:0.##} levelMult {lvlMult:0.##} recentering {MassGate.Recentering(f)} " +
                         $"| {MassGate.Describe()}";
            if (explained) CtLog.Info(msg); else CtLog.Warn(msg);
        }


        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, float> PlayerDistance = AccessTools.FieldRefAccess<DEN_DeathFloor, float>("playerDistance");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, ENT_Player> PlayerF = AccessTools.FieldRefAccess<DEN_DeathFloor, ENT_Player>("player");

        public static float SpeedDistance(DEN_DeathFloor floor)
        {
            float vanilla = PlayerDistance(floor);
            if (!Net.IsHost || floor == null) return vanilla;
            var p = ChaseTarget();
            return p == null ? vanilla : Mathf.Abs(floor.transform.position.y - p.Position.y);
        }

        public static Vector3 RefPosition(DEN_DeathFloor floor)
        {
            var lp = floor != null ? PlayerF(floor) : null;
            Vector3 vanilla = lp != null ? lp.transform.position : (floor != null ? floor.transform.position : Vector3.zero);
            if (!Net.IsHost) return vanilla;
            var p = ChaseTarget();
            return p == null ? vanilla : p.Position;
        }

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

        public static float TravelDistance()
        {
            float v = CL_GameManager.GetPlayerTravelDistance();
            if (!Net.IsHost) return v;
            float now = Time.time;
            foreach (var kv in _reports)
                if (now - kv.Value.Time < ReportTtl * 5f && kv.Value.Msg.TravelDistance > v) v = kv.Value.Msg.TravelDistance;
            return v;
        }

        internal static int ReportCount => _reports.Count;
    }

    public sealed class MassNet : NetObject
    {
        public static readonly NetId MassId = NetId.Static(0, NetId.MaxIndex - 2);

        public static MassNet Instance { get; private set; }

        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> Active = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("active");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> CanKill = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("canKill");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> HasStarted = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("hasStarted");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> Rubberband = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("rubberbandActive");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, float> SpeedMult = AccessTools.FieldRefAccess<DEN_DeathFloor, float>("speedMult");

        private struct MSnap { public float Y; public float V; }
        public const float JumpMeters = 5f;
        public static int Jumps;

        private static MSnap Lerp(in MSnap a, in MSnap b, float t)
        {
            if (Mathf.Abs(b.Y - a.Y) > JumpMeters) return t < 1f ? a : b;
            t = Mathf.Clamp01(t);
            return new MSnap { Y = Mathf.Lerp(a.Y, b.Y, t), V = Mathf.Lerp(a.V, b.V, t) };
        }
        private readonly SnapshotBuffer<MSnap> _buf = new SnapshotBuffer<MSnap>(Lerp, 32);

        public DEN_DeathFloor Floor { get; private set; }
        public bool HasState { get; private set; }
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
            w.WriteBool(MassGate.ObjectActive);
        }

        private static bool _hiddenByGate;
        private static DEN_DeathFloor _gateFloor;

        internal static void ResetVisualGate()
        {
            var f = _gateFloor;
            if (_hiddenByGate && f != null && f.visualRoot != null && DEN_DeathFloor.currentGooVisualOverride == null) f.visualRoot.SetActive(true);
            _hiddenByGate = false;
            _gateFloor = null;
            if (Instance != null) Instance._repObject = true;
        }

        internal static void ApplyObjectVisual(DEN_DeathFloor f, bool objectActive)
        {
            if (f == null || f.visualRoot == null) return;
            if (f != _gateFloor) { _gateFloor = f; _hiddenByGate = false; }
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
            if (HasState && Mathf.Abs(y - RepY) > JumpMeters)
            {
                Jumps++;
                CtLog.Info($"[Entities] host mass jumped from y {RepY + LevelSpace.WorldOffset().y:0.0} to {y + LevelSpace.WorldOffset().y:0.0}: taken as a jump, not interpolated");
            }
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
            if (_repObject && Floor.setCorruptionHeight && FXManager.fxMan != null) FXManager.fxMan.corruptionHeight = world;
            if (!MassGate.Recentering(Floor)) { Active(Floor) = _repActive; CanKill(Floor) = _repCanKill; }
        }

        internal void WriteJoin(BitWriter w) => WriteState(w);
        internal void ReadJoin(BitReader r) => ReadState(r, Net.Time);

        private void Update()
        {
            if (Floor == null) return;
            float y = Floor.transform.position.y;
            if (_haveLast && Time.deltaTime > 0f)
            {
                float raw = (y - _lastY) / Time.deltaTime;
                if (Mathf.Abs(raw) > 200f) raw = 0f;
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

    [HarmonyPatch]
    internal static class DeathFloorPatches
    {
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.Update))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> UpdateTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = instructions.ToList();
            try { return MassTranspiler.Rewrite(list); }
            catch (Exception e) { CtLog.Warn("[Entities] DeathFloor transpiler failed, mass stays vanilla: " + e.Message); return list; }
        }

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.Update))]
        [HarmonyPrefix]
        private static void UpdatePrefix(DEN_DeathFloor __instance)
        {
            if (MassNet.IsClientPuppet) MassNet.Instance.ApplyHeight();
            else if (Net.IsHost) MassCatchUp.BeforeUpdate(__instance);
        }

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.Update))]
        [HarmonyPostfix]
        private static void UpdatePostfix(DEN_DeathFloor __instance)
        {
            if (MassNet.IsClientPuppet) MassNet.Instance.ApplyHeight();
            else if (Net.IsHost) MassCatchUp.AfterUpdate(__instance);
        }

        [HarmonyPatch(typeof(DEN_DeathFloor), "LateUpdate")]
        [HarmonyPostfix]
        private static void LateUpdatePostfix(DEN_DeathFloor __instance)
        {
            if (MassNet.IsClientPuppet) { MassNet.Instance.ApplyHeight(); return; }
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
