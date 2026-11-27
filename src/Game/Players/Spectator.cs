using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Spectator mode for a dead local player in a session.
    /// - Phase 1, killcam (<see cref="Killcam"/>, ~3.5 s): the camera frames the death spot and the killer. The body
    ///   stays where it died; a pending respawn and a game over wait until it is over. Space / mouse / Q / E skip it.
    /// - Phase 2, follow cam: third-person camera on a living teammate's avatar.
    /// - The real ENT_Player stays dead and Lock()ed (no movement, look or interaction; re-locked if the game unlocks it).
    /// - Its overlay camera (first-person hand sprites) is disabled.
    /// - The dead body follows the spectated teammate (cCon is disabled by Kill), so vanilla level streaming / level
    ///   tracking on this machine follows what the spectator is looking at; this is what lets the breakroom above the
    ///   death point get generated/loaded locally.
    /// - The main camera is placed behind the spectated teammate every LateUpdate (CL_CameraControl.LateUpdate, which
    ///   writes shake into the camera transform, is skipped while spectating; see PlayerPatches).
    /// Keys: left mouse / E / ']' = next teammate, right mouse / Q / '[' = previous. Mouse X orbits.
    /// </summary>
    internal static class Spectator
    {
        public static bool Active { get; private set; }
        public static RemotePlayer Target { get; private set; }

        private static ENT_Player _player;
        private static Transform _camT;
        private static Vector3 _camLocalPos;
        private static Quaternion _camLocalRot;
        private static bool _overlayWasEnabled;
        private static float _orbitYaw;
        private static Vector3 _deathSpot;
        private static readonly List<RemotePlayer> _candidates = new List<RemotePlayer>();
        private static Vector3 _camVel;
        private static readonly List<Collider> _disabledColliders = new List<Collider>();

        public static bool InKillcam => Active && Killcam.Active;

        public static void Begin(ENT_Player p, string deathType = "", Damageable.DamageInfo killInfo = null)
        {
            if (Active || p == null) return;
            Active = true;
            _player = p;
            _deathSpot = p.transform.position;
            try { p.GetSoftParent()?.Unparent(); } catch { }
            p.Lock();
            // The body is parked on the spectated teammate: its colliders must not block AI sight rays / projectiles
            // aimed at that teammate's proxy (cCon is already disabled by Kill and re-enabled by Revive).
            _disabledColliders.Clear();
            foreach (var c in p.GetComponentsInChildren<Collider>(false))
            {
                if (c == null || !c.enabled || c is CharacterController) continue;
                c.enabled = false;
                _disabledColliders.Add(c);
            }
            if (p.overlayCam != null) { _overlayWasEnabled = p.overlayCam.enabled; p.overlayCam.enabled = false; }
            if (p.cam != null)
            {
                _camT = p.cam.transform;
                _camLocalPos = _camT.localPosition;
                _camLocalRot = _camT.localRotation;
            }
            // Full health while spectating keeps the vanilla "hurt"/dying screen FX (health-driven) off; `dead` stays true.
            p.health = p.maxHealth;
            _orbitYaw = p.transform.eulerAngles.y;
            Target = null;
            PickTarget(0);
            _camVel = Vector3.zero;
            try { Killcam.Begin(p, deathType, killInfo); }
            catch (System.Exception e) { CtLog.Error("[Players] killcam", e); Killcam.End(); }
        }

        /// <summary>Restores the camera rig. The caller revives (or ends the run).</summary>
        public static void End()
        {
            if (!Active) return;
            Active = false;
            Target = null;
            Killcam.End();
            if (_camT != null) { _camT.localPosition = _camLocalPos; _camT.localRotation = _camLocalRot; }
            if (_player != null && _player.overlayCam != null) _player.overlayCam.enabled = _overlayWasEnabled;
            foreach (var c in _disabledColliders) if (c != null) c.enabled = true;
            _disabledColliders.Clear();
            _camT = null;
            _player = null;
        }

        /// <summary>Scene unloaded: everything is gone, just forget.</summary>
        public static void Reset() { Killcam.End(); Active = false; Target = null; _camT = null; _player = null; _disabledColliders.Clear(); }

        public static string TargetName => Target?.Name;

        private static void PickTarget(int dir)
        {
            RemotePlayers.CollectSpectatable(_candidates);
            if (_candidates.Count == 0) { Target = null; return; }
            int idx = Target == null ? -1 : _candidates.IndexOf(Target);
            if (idx < 0) { Target = _candidates[0]; return; }
            if (dir == 0) return;
            idx = (idx + dir + _candidates.Count) % _candidates.Count;
            Target = _candidates[idx];
        }

        public static void Update()
        {
            if (!Active) return;
            var p = ENT_Player.playerObject;
            if (p == null || p != _player) { Reset(); return; }
            if (!p.IsMoveLocked() || !p.IsLocked()) p.Lock();

            bool next = Input.GetKeyDown(KeyCode.Mouse0) || Input.GetKeyDown(KeyCode.E) || Input.GetKeyDown(KeyCode.RightBracket);
            bool prev = Input.GetKeyDown(KeyCode.Mouse1) || Input.GetKeyDown(KeyCode.Q) || Input.GetKeyDown(KeyCode.LeftBracket);
            if (Killcam.Active)
            {
                // Any of these just ends the killcam (no target cycling on the same press).
                if (next || prev || Input.GetKeyDown(KeyCode.Space)) Killcam.Finish();
            }
            else if (next) PickTarget(+1);
            else if (prev) PickTarget(-1);
            if (Target == null || !RemotePlayers.All.ContainsKey(Target.Peer) || Target.PoseDead
                || (Networking.PlayerRegistry.Get(Target.Peer)?.Alive ?? false) == false)
            {
                Target = null;
                PickTarget(0);
            }

            // The dead body follows the spectated teammate so local streaming follows the camera; once a respawn
            // breakroom is assigned it is parked there instead, so that room streams in on this machine (and, via
            // our pose, stays active on the host) before we respawn into it.
            if (Killcam.Active) return; // the body stays on the death spot while the killcam frames it
            if (DeathFlow.TryGetPendingWorld(out var pendingWorld))
                p.transform.position = pendingWorld;
            else if (Target != null && Target.Resolved)
                p.transform.position = Target.WorldPos;
        }

        public static void LateUpdate()
        {
            if (!Active || _camT == null) return;
            Killcam.Tick();
            if (Killcam.Active)
            {
                int ignore = _player != null ? _player.gameObject.layer : -1;
                if (Killcam.UpdateCamera(_camT, ignore)) return;
                _camVel = Vector3.zero; // killcam just ended: glide over to the follow camera
            }
            float dt = Time.unscaledDeltaTime;
            Vector3 focus;
            float targetYaw;
            if (Target != null && Target.Resolved && Target.Avatar != null && Target.Avatar.Visible)
            {
                focus = Target.Avatar.HeadPosition;
                targetYaw = Target.Current.Yaw;
            }
            else if (Target != null && Target.Resolved)
            {
                focus = Target.WorldPos + Vector3.up * 0.7f;
                targetYaw = Target.Current.Yaw;
            }
            else
            {
                focus = (_player != null ? _player.transform.position : _deathSpot) + Vector3.up * 0.7f;
                targetYaw = _orbitYaw;
            }

            float mouseX = 0f;
            try { mouseX = Input.GetAxisRaw("Mouse X"); } catch { }
            if (Mathf.Abs(mouseX) > 0.001f) _orbitYaw += mouseX * 3f;
            else _orbitYaw = Mathf.LerpAngle(_orbitYaw, targetYaw, 1f - Mathf.Exp(-dt * 1.5f));

            var rot = Quaternion.Euler(18f, _orbitYaw, 0f);
            Vector3 desired = focus - rot * Vector3.forward * 3.2f + Vector3.up * 0.4f;
            Vector3 dir = desired - focus;
            float dist = dir.magnitude;
            if (dist > 0.01f)
            {
                int mask = ~0;
                if (_player != null) mask &= ~(1 << _player.gameObject.layer);
                if (Physics.SphereCast(focus, 0.2f, dir / dist, out var hit, dist, mask, QueryTriggerInteraction.Ignore))
                    desired = focus + dir / dist * Mathf.Max(0.3f, hit.distance - 0.1f);
            }
            Vector3 pos = Vector3.SmoothDamp(_camT.position, desired, ref _camVel, 0.08f, Mathf.Infinity, dt);
            if ((pos - desired).sqrMagnitude > 25f) pos = desired; // target switched / teleported
            _camT.SetPositionAndRotation(pos, Quaternion.LookRotation((focus - pos).sqrMagnitude > 1e-4f ? focus - pos : rot * Vector3.forward));
        }
    }
}
