using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Killcam for a local death in a session (first phase of <see cref="Spectator"/>): for <see cref="Duration"/>
    /// seconds the camera leaves the head, pulls back and slowly orbits so it frames the death spot (a lying puppet of
    /// the local player marks the corpse) and, if known, the killer. Then the spectator follows a living teammate.
    ///
    /// Killer: <c>Damageable.DamageInfo.sourceEntity</c> / <c>sourceObject</c> of the killing blow (ENT_Player.Kill's
    /// argument; forwarded proxy hits on this machine carry the replicated attacker as sourceEntity), else of the last
    /// hit taken within <see cref="LastHitWindow"/> s (ENT_Player.Damage runs Kill from inside, so the hit is recorded in
    /// a Damage prefix), else the death mass (DEN_DeathFloor kills with Kill(objectType) and no info) when its surface is
    /// near the corpse, else the last hit's position. The vanilla death message for the death type is shown too.
    /// Purely local and camera-only: the dead body stays parked where DeathFlow wants it.
    /// </summary>
    internal static class Killcam
    {
        public const float Duration = 3.5f;
        public const float LastHitWindow = 4f;

        // last hit (local player)
        private static GameEntity _lastEntity;
        private static GameObject _lastObject;
        private static Vector3 _lastPos;
        private static float _lastTime = -100f;

        // current killcam
        /// <summary>True during the killcam phase; expires by itself after <see cref="Duration"/> (no camera needed).</summary>
        public static bool Active
        {
            get
            {
                if (_active && Time.unscaledTime - _start >= Duration) _active = false;
                return _active;
            }
        }
        private static bool _active;
        public static string KillerName { get; private set; }
        public static string DeathMessage { get; private set; }
        private static float _start;
        private static Vector3 _corpse;          // death spot, world (refreshed from the level-local copy every frame)
        private static ushort _corpseLevel = LevelSpace.NoLevel;
        private static Vector3 _corpseLocal;
        private static Vector3 _corpseRootOffset;
        private static float _yaw;
        private static Transform _killerT;
        private static GameEntity _killerEntity;
        private static bool _killerIsMass;
        private static bool _hasKillerPoint;
        private static Vector3 _killerPoint;
        private static RemoteAvatar _corpseAvatar;
        private static Vector3 _camVel;

        public static float Remaining => Active ? Mathf.Max(0f, Duration - (Time.unscaledTime - _start)) : 0f;

        /// <summary>ENT_Player.Damage prefix (local player, session only).</summary>
        public static void RecordHit(Damageable.DamageInfo info)
        {
            if (info == null) return;
            var src = info.sourceEntity;
            if (src != null && src == ENT_Player.playerObject) src = null;
            if (src == null && info.sourceObject == null && info.position == Vector3.zero) return;
            _lastEntity = src;
            _lastObject = info.sourceObject;
            _lastPos = src != null ? src.transform.position : info.sourceObject != null ? info.sourceObject.transform.position : info.position;
            _lastTime = Time.unscaledTime;
        }

        public static void Begin(ENT_Player p, string type, Damageable.DamageInfo info)
        {
            End();
            _active = true;
            _start = Time.unscaledTime;
            _corpse = p.transform.position;
            _corpseLevel = LevelSpace.ToLocal(_corpse, out _corpseLocal);
            _yaw = p.transform.eulerAngles.y;
            _camVel = Vector3.zero;
            ResolveKiller(info, type);
            try { DeathMessage = CL_LocalizationManager.GetLocalization("deathmessages", (type ?? "").ToLowerInvariant()); } catch { DeathMessage = null; }
            if (string.IsNullOrEmpty(DeathMessage)) DeathMessage = null;
            try
            {
                string name = PlayerRegistry.Local?.Name ?? "me";
                _corpseAvatar = new RemoteAvatar(Net.LocalPeer, name + "_corpse");
                _corpseAvatar.PoseCorpse(_corpse, _yaw, p.gameObject.layer);
                _corpseRootOffset = _corpseAvatar.Root.transform.position - _corpse;
            }
            catch (Exception e) { CtLog.Debug("[Players] killcam corpse: " + e.Message); _corpseAvatar = null; }
            CtLog.Info($"[Players] killcam: {type} killer={(KillerName ?? "unknown")}");
        }

        /// <summary>Killcam phase over (time up, skipped, respawn, game over or scene change).</summary>
        public static void Finish() { _active = false; }

        /// <summary>
        /// Every LateUpdate while spectating: keep the death spot (and the corpse marker, which stays until respawn)
        /// glued to its level across floating-origin shifts.
        /// </summary>
        public static void Tick()
        {
            if (_corpseLevel != LevelSpace.NoLevel && LevelSpace.TryToWorld(_corpseLevel, _corpseLocal, out var w)) _corpse = w;
            if (_corpseAvatar?.Root != null) _corpseAvatar.Root.transform.position = _corpse + _corpseRootOffset;
        }

        /// <summary>Removes the corpse marker as well (respawn / scene change / session end).</summary>
        public static void End()
        {
            _active = false;
            _corpseLevel = LevelSpace.NoLevel;
            _corpseAvatar?.Destroy();
            _corpseAvatar = null;
            _killerT = null; _killerEntity = null; _killerIsMass = false; _hasKillerPoint = false;
            KillerName = null; DeathMessage = null;
        }

        private static void ResolveKiller(Damageable.DamageInfo info, string type)
        {
            _killerT = null; _killerEntity = null; _killerIsMass = false; _hasKillerPoint = false; KillerName = null;
            GameEntity ent = info?.sourceEntity;
            GameObject obj = info?.sourceObject;
            if (ent == ENT_Player.playerObject) ent = null;
            bool recent = Time.unscaledTime - _lastTime <= LastHitWindow;
            if (ent == null && obj == null && recent) { ent = _lastEntity; obj = _lastObject; }
            if (ent != null) { _killerEntity = ent; _killerT = ent.transform; KillerName = Pretty(ent.gameObject.name); return; }
            if (obj != null) { _killerT = obj.transform; KillerName = Pretty(obj.name); return; }

            try
            {
                var mass = UnityEngine.Object.FindAnyObjectByType<DEN_DeathFloor>();
                if (mass != null && mass.isActiveAndEnabled && mass.transform.position.y > _corpse.y - 10f)
                {
                    _killerT = mass.transform; _killerIsMass = true; KillerName = "the Mass";
                    return;
                }
            }
            catch { }

            if (info != null && info.position != Vector3.zero) { _hasKillerPoint = true; _killerPoint = info.position; }
            else if (recent) { _hasKillerPoint = true; _killerPoint = _lastPos; }
        }

        private static string Pretty(string n)
        {
            if (string.IsNullOrEmpty(n)) return null;
            n = n.Replace("(Clone)", "");
            foreach (var pre in new[] { "DEN_", "Denizen_", "ENT_", "Entity_", "Prop_", "ENV_" })
                if (n.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) { n = n.Substring(pre.Length); break; }
            n = n.Replace('_', ' ').Trim();
            return n.Length == 0 ? null : n;
        }

        private static bool TryKiller(out Vector3 pos)
        {
            pos = default;
            if (_killerIsMass && _killerT != null)
            {
                pos = new Vector3(_corpse.x, _killerT.position.y, _corpse.z);
                return true;
            }
            if (_killerT != null)
            {
                if (_killerEntity != null && _killerEntity.dead && (_killerT.position - _corpse).sqrMagnitude > 60f * 60f) return false;
                pos = _killerT.position + Vector3.up * 0.4f;
            }
            else if (_hasKillerPoint) pos = _killerPoint;
            else return false;
            float d = (pos - _corpse).magnitude;
            return d > 0.3f && d < 60f && !float.IsNaN(d);
        }

        /// <summary>Places the camera (world space). Returns false once the killcam is over.</summary>
        public static bool UpdateCamera(Transform cam, int ignoreLayer)
        {
            if (!Active || cam == null) return false;
            float t = Time.unscaledTime - _start;
            if (t >= Duration) { _active = false; return false; }
            float dt = Time.unscaledDeltaTime;
            float ease = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / 1.2f));
            Vector3 corpse = _corpse + Vector3.up * 0.4f;

            Vector3 focus, desired;
            if (TryKiller(out var killer))
            {
                // Over the corpse's shoulder, opposite the killer, so both are in frame; slow orbit.
                Vector3 sep = killer - corpse;
                Vector3 flat = new Vector3(sep.x, 0f, sep.z);
                Vector3 away = flat.sqrMagnitude > 0.01f ? -flat.normalized : Quaternion.Euler(0f, _yaw, 0f) * Vector3.back;
                away = Quaternion.Euler(0f, 25f + t * 10f, 0f) * away;
                float dist = Mathf.Clamp(sep.magnitude * 0.55f + 2.5f, 3f, 12f) * Mathf.Lerp(0.5f, 1f, ease);
                focus = Vector3.Lerp(corpse, killer, 0.45f);
                desired = corpse + away * dist + Vector3.up * Mathf.Lerp(1.2f, 2.2f + Mathf.Max(0f, sep.y) * 0.3f, ease);
            }
            else
            {
                // No known killer: rise above the body and orbit it.
                float yaw = _yaw + 180f + t * 22f;
                focus = corpse;
                desired = corpse + Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * Mathf.Lerp(1.5f, 3.8f, ease) + Vector3.up * Mathf.Lerp(1.4f, 2.6f, ease);
            }

            // Keep the camera out of walls.
            Vector3 dir = desired - focus;
            float len = dir.magnitude;
            if (len > 0.01f)
            {
                int mask = ~0;
                if (ignoreLayer >= 0) mask &= ~(1 << ignoreLayer);
                if (Physics.SphereCast(focus, 0.2f, dir / len, out var hit, len, mask, QueryTriggerInteraction.Ignore))
                    desired = focus + dir / len * Mathf.Max(0.4f, hit.distance - 0.1f);
            }

            Vector3 pos = Vector3.SmoothDamp(cam.position, desired, ref _camVel, 0.35f, Mathf.Infinity, dt);
            if ((pos - desired).sqrMagnitude > 40f * 40f) pos = desired;
            var look = focus - pos;
            cam.SetPositionAndRotation(pos, Quaternion.LookRotation(look.sqrMagnitude > 1e-4f ? look : Vector3.forward));
            return true;
        }
    }
}
