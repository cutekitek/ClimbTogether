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
    /// lowest living player; the start / ease-in travel distance is the furthest any player climbed.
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

        /// <summary>The player the mass currently chases (lowest living player), null if nobody is alive.</summary>
        public static NetPlayer ChasedPlayer => PlayerRegistry.LowestAlive();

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
            if (!_reports.TryGetValue(ctx.Sender, out var r)) _reports[ctx.Sender] = r = new Report();
            r.Msg = m; r.Time = Time.time;
        }

        internal static void ForgetPeer(byte peer) => _reports.Remove(peer);

        internal static void Clear() { lock (_effects) _effects.Clear(); _reports.Clear(); _clientFrameAcc = 1f; _clientFrameLast = 1f; }

        // ------------------------------------------------------------ client reporting

        private static float _clientFrameAcc = 1f, _clientFrameLast = 1f, _nextReport;

        internal static void CaptureClientFrameMult(float s) { _clientFrameAcc *= s; }

        /// <summary>Client LateUpdate: close the frame, report at ~4 Hz.</summary>
        internal static void ClientLateUpdate()
        {
            _clientFrameLast = _clientFrameAcc;
            _clientFrameAcc = 1f;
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
            }, Target.Host, Delivery.Unreliable);
        }

        /// <summary>Host Update: per-frame effects + remote frame multipliers.</summary>
        internal static void HostUpdate()
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return;
            float m = CombinedEffectMult;
            if (!Mathf.Approximately(m, 1f)) f.SetUpdateSpeedMultiplier(m);
        }

        // ------------------------------------------------------------ transpiled helpers (host only)

        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, float> PlayerDistance = AccessTools.FieldRefAccess<DEN_DeathFloor, float>("playerDistance");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, ENT_Player> PlayerF = AccessTools.FieldRefAccess<DEN_DeathFloor, ENT_Player>("player");

        /// <summary>Distance used for the rubber band / far boost: |mass − lowest living player| (host).</summary>
        public static float SpeedDistance(DEN_DeathFloor floor)
        {
            float vanilla = PlayerDistance(floor);
            if (!Net.IsHost || floor == null) return vanilla;
            var p = PlayerRegistry.LowestAlive();
            return p == null ? vanilla : Mathf.Abs(floor.transform.position.y - p.Position.y);
        }

        /// <summary>Reference position for the clamps (masshuntplayer / limitMassDistance): the lowest living player.</summary>
        public static Vector3 RefPosition(DEN_DeathFloor floor)
        {
            var lp = floor != null ? PlayerF(floor) : null;
            Vector3 vanilla = lp != null ? lp.transform.position : (floor != null ? floor.transform.position : Vector3.zero);
            if (!Net.IsHost) return vanilla;
            var p = PlayerRegistry.LowestAlive();
            return p == null ? vanilla : p.Position;
        }

        /// <summary>Team value of a mass buff (host): max over living players; limitMassDistance = the chased player's.</summary>
        public static float BuffFor(float vanilla, string key)
        {
            if (!Net.IsHost) return vanilla;
            var lowest = PlayerRegistry.LowestAlive();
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
            w.WriteBool(f.visualRoot == null || f.visualRoot.activeSelf);
        }

        public override void ReadState(BitReader r, double time)
        {
            if (!r.ReadBool()) return;
            float y = r.ReadFixed(0.01f);
            float v = r.ReadHalf();
            float speed = r.ReadHalf();
            float smult = r.ReadHalf();
            float maxSpeed = r.ReadHalf();
            bool active = r.ReadBool(), canKill = r.ReadBool(), started = r.ReadBool(), rubber = r.ReadBool(), visual = r.ReadBool();
            if (r.Overflow || HasAuthority) return;
            _buf.Push(time, new MSnap { Y = y, V = v });
            RepY = y; RepV = v;
            var f = Floor;
            if (f == null) return;
            if (!HasState) { HasState = true; ApplyHeight(); }
            Active(f) = active; CanKill(f) = canKill; Rubberband(f) = rubber;
            f.speed = speed; SpeedMult(f) = smult; f.maxSpeed = maxSpeed;
            if (started && !HasStarted(f))
            {
                HasStarted(f) = true;
                try { f.clipHandler?.PlaySound("goo:roar"); CL_CameraControl.Shake(f.roarShake); } catch { }
            }
            else HasStarted(f) = started;
            if (f.visualRoot != null && f.visualRoot.activeSelf != visual) { using (Net.Suppress()) f.SetVisualActive(visual); }
        }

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

        // ---- clients capture per-frame multipliers (perks, goo zones) for the host ----
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetUpdateSpeedMultiplier))]
        [HarmonyPrefix]
        private static void FrameMultPrefix(DEN_DeathFloor __instance, float __0)
        {
            if (Net.IsClient && __instance.gameObject.activeInHierarchy) MassControl.CaptureClientFrameMult(__0);
        }

        // ---- clients forward world-script setter calls to the host ----
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetSpeed), new[] { typeof(float) })]
        [HarmonyPrefix] private static void SetSpeedP(float __0) => Fwd(MassCmd.SetSpeed, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetSpeedMultiplier))]
        [HarmonyPrefix] private static void SetSpeedMultP(float __0) => Fwd(MassCmd.SetSpeedMult, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetActive))]
        [HarmonyPrefix] private static void SetActiveP(bool __0) => Fwd(MassCmd.SetActive, __0 ? 1f : 0f);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetRubberbandActive))]
        [HarmonyPrefix] private static void SetRubberP(bool __0) => Fwd(MassCmd.SetRubberband, __0 ? 1f : 0f);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetVisualActive))]
        [HarmonyPrefix] private static void SetVisualP(bool __0) => Fwd(MassCmd.SetVisual, __0 ? 1f : 0f);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetSpeedIncreaseMultiplier))]
        [HarmonyPrefix] private static void SetIncP(float __0) => Fwd(MassCmd.SetIncrease, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.AdjustSpeed))]
        [HarmonyPrefix] private static void AdjustP(float __0) => Fwd(MassCmd.AdjustSpeed, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.RaiseOverTime))]
        [HarmonyPrefix] private static void RaiseP(float __0) => Fwd(MassCmd.Raise, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetHeight), new[] { typeof(float) })]
        [HarmonyPrefix] private static void SetHeightP(float __0) => Fwd(MassCmd.SetHeight, OffsetFree(__0));
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.MoveToHeightOfTransform))]
        [HarmonyPrefix] private static void MoveToP(Transform __0) { if (__0 != null) Fwd(MassCmd.MoveToHeight, OffsetFree(__0.position.y)); }
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetHeightRelativeToTransform))]
        [HarmonyPrefix] private static void SetRelP(float __0, Transform __1) { if (__1 != null) Fwd(MassCmd.SetHeight, OffsetFree(__1.position.y + __0)); }

        private static float OffsetFree(float worldY) => worldY - LevelSpace.WorldOffset().y;

        private static void Fwd(MassCmd cmd, float v)
        {
            if (!Net.IsClient || Net.Suppressed) return;
            Net.Send(new MassCommandMsg { Cmd = (byte)cmd, Value = v }, Target.Host, Delivery.Reliable);
        }
    }

    internal enum MassCmd : byte { SetSpeed, SetSpeedMult, SetActive, SetRubberband, SetVisual, SetIncrease, AdjustSpeed, Raise, SetHeight, MoveToHeight }

    internal static class MassCommands
    {
        private static readonly MethodInfo MoveSeq = AccessTools.Method(typeof(DEN_DeathFloor), "MoveToHeightSequence");
        public static int Applied;

        internal static void OnCommand(MassCommandMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var f = DEN_DeathFloor.instance;
            if (f == null || float.IsNaN(m.Value) || float.IsInfinity(m.Value)) return;
            float v = m.Value;
            using (Net.Suppress())
            {
                switch ((MassCmd)m.Cmd)
                {
                    case MassCmd.SetSpeed: f.SetSpeed(Mathf.Clamp(v, 0f, 1000f)); break;
                    case MassCmd.SetSpeedMult: f.SetSpeedMultiplier(Mathf.Clamp(v, 0f, 100f)); break;
                    case MassCmd.SetActive: f.SetActive(v > 0.5f); break;
                    case MassCmd.SetRubberband: f.SetRubberbandActive(v > 0.5f); break;
                    case MassCmd.SetVisual: f.SetVisualActive(v > 0.5f); break;
                    case MassCmd.SetIncrease: f.SetSpeedIncreaseMultiplier(Mathf.Clamp(v, 0f, 100f)); break;
                    case MassCmd.AdjustSpeed: f.AdjustSpeed(Mathf.Clamp(v, -100f, 100f)); break;
                    case MassCmd.Raise: f.RaiseOverTime(Mathf.Clamp(v, -1000f, 1000f)); break;
                    case MassCmd.SetHeight: f.SetHeight(v + LevelSpace.WorldOffset().y); break;
                    case MassCmd.MoveToHeight:
                        if (MoveSeq?.Invoke(f, new object[] { v + LevelSpace.WorldOffset().y }) is IEnumerator it) f.StartCoroutine(it);
                        break;
                    default: return;
                }
            }
            Applied++;
        }
    }

    /// <summary>
    /// Rewrites DEN_DeathFloor.Update for the host (each helper returns the vanilla value off-host):
    /// the 2 speed reads of playerDistance → <see cref="MassControl.SpeedDistance"/>; the 4 player-position reads of the
    /// masshuntplayer / limitMassDistance clamps → <see cref="MassControl.RefPosition"/>; mass buff reads →
    /// <see cref="MassControl.BuffFor"/>; GetPlayerTravelDistance → <see cref="MassControl.TravelDistance"/>.
    /// The non-finite reset, playerDistance itself (sounds/shake), the x/z follow and the local kill check keep the
    /// local player. Each group is applied only if its anchor count matches.
    /// </summary>
    internal static class MassTranspiler
    {
        internal static readonly string[] BuffKeys = { "massResist", "massSpeedMult", "massSlow", "limitMassDistance" };
        internal static readonly MethodInfo GetBuffM = AccessTools.Method(typeof(GameEntity.EntityBuff), "GetBuff", new[] { typeof(string) });
        private static readonly MethodInfo BuffForM = AccessTools.Method(typeof(MassControl), nameof(MassControl.BuffFor));
        public static string Summary = "not applied";

        public static List<CodeInstruction> Rewrite(List<CodeInstruction> list)
        {
            var pdF = AccessTools.Field(typeof(DEN_DeathFloor), "playerDistance");
            var playerF = AccessTools.Field(typeof(DEN_DeathFloor), "player");
            var getTransform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
            var getPosition = AccessTools.PropertyGetter(typeof(Transform), nameof(Transform.position));
            var travelM = AccessTools.Method(typeof(CL_GameManager), nameof(CL_GameManager.GetPlayerTravelDistance));

            // 1) rubber band + far boost
            var speedSites = new List<int>();
            for (int i = 0; i < list.Count - 1; i++)
                if (list[i].opcode == OpCodes.Ldfld && Equals(list[i].operand, pdF) && list[i + 1].opcode == OpCodes.Ldc_R4 &&
                    list[i + 1].operand is float c && (Mathf.Approximately(c, 0.07f) || Mathf.Approximately(c, 300f)))
                    speedSites.Add(i);
            bool speedOk = speedSites.Count == 2;
            if (speedOk)
                foreach (int i in speedSites) { list[i].opcode = OpCodes.Call; list[i].operand = AccessTools.Method(typeof(MassControl), nameof(MassControl.SpeedDistance)); }

            // 2) clamps after "masshuntplayer"
            int anchor = list.FindIndex(x => x.opcode == OpCodes.Ldstr && (x.operand as string) == "masshuntplayer");
            var clampSites = new List<int>();
            if (anchor >= 0)
                for (int i = anchor; i < list.Count - 2; i++)
                    if (list[i].opcode == OpCodes.Ldfld && Equals(list[i].operand, playerF) && Equals(list[i + 1].operand, getTransform) && Equals(list[i + 2].operand, getPosition))
                        clampSites.Add(i);
            bool clampOk = clampSites.Count == 4;
            if (clampOk)
                foreach (int i in clampSites)
                {
                    list[i].opcode = OpCodes.Call; list[i].operand = AccessTools.Method(typeof(MassControl), nameof(MassControl.RefPosition));
                    list[i + 1].opcode = OpCodes.Nop; list[i + 1].operand = null;
                    list[i + 2].opcode = OpCodes.Nop; list[i + 2].operand = null;
                }

            // 3) buffs
            int buffs = InsertBuffHelpers(list);

            // 4) travel distance
            int travel = 0;
            foreach (var ci in list)
                if (ci.opcode == OpCodes.Call && Equals(ci.operand, travelM)) { ci.operand = AccessTools.Method(typeof(MassControl), nameof(MassControl.TravelDistance)); travel++; }

            Summary = $"speed {(speedOk ? "ok" : "MISSING(" + speedSites.Count + ")")}, clamps {(clampOk ? "ok" : "MISSING(" + clampSites.Count + ")")}, buffs {buffs}/4, travel {travel}/2";
            if (!speedOk || !clampOk || buffs != 4 || travel != 2) CtLog.Warn("[Entities] DeathFloor lowest-player rewrite partial: " + Summary);
            else CtLog.Debug("[Entities] DeathFloor rewrite: " + Summary);
            return list;
        }

        /// <summary>After each <c>ldstr key; callvirt GetBuff</c> insert <c>ldstr key; call BuffFor</c>.</summary>
        internal static int InsertBuffHelpers(List<CodeInstruction> list)
        {
            int n = 0;
            for (int i = 1; i < list.Count; i++)
            {
                if ((list[i].opcode != OpCodes.Callvirt && list[i].opcode != OpCodes.Call) || !Equals(list[i].operand, GetBuffM)) continue;
                if (list[i - 1].opcode != OpCodes.Ldstr || !(list[i - 1].operand is string key) || Array.IndexOf(BuffKeys, key) < 0) continue;
                list.Insert(i + 1, new CodeInstruction(OpCodes.Ldstr, key));
                list.Insert(i + 2, new CodeInstruction(OpCodes.Call, BuffForM));
                i += 2; n++;
            }
            return n;
        }
    }
}
