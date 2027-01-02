using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    internal sealed class WalkerAnim
    {
        private const float MaxSpeed = 25f, MinSpeed = 0.25f;
        private Vector3 _lastPosition, _velocity, _lastForward;
        private bool _started;

        internal void Update(DEN_BasicDenizen denizen)
        {
            var walker = denizen.movementModule as DenizenMovement_SimpleWalker;
            var climber = denizen.movementModule as DenizenMovement_Climber;
            float dt = Time.deltaTime;
            if ((walker == null && climber == null) || dt <= 0f) return;

            var t = denizen.transform;
            if (!_started) { _started = true; _lastPosition = t.position; _lastForward = t.forward; }
            var velocity = (t.position - _lastPosition) / dt;
            _lastPosition = t.position;
            if (velocity.sqrMagnitude < MaxSpeed * MaxSpeed) _velocity = Vector3.Lerp(_velocity, velocity, 1f - Mathf.Exp(-8f * dt));
            float turn = Vector3.SignedAngle(_lastForward, t.forward, t.up);
            _lastForward = t.forward;

            if (climber != null)
            {
                if (climber.useAnimator) Walk(climber.animator, climber.animWalkSpeedFloat, climber.animWalkBool, climber.animWalkSpeedMult, climber.walkAnimSpeedRequirement);
                return;
            }
            if (!walker.useAnimator || walker.animator == null) return;
            Walk(walker.animator, walker.animWalkSpeedFloat, walker.animWalkBool, walker.animWalkSpeedMult, walker.walkAnimSpeedRequirement);
            if (walker.useDirectionalAnimatorBlending) Blend(walker, t, turn * walker.directionalAnimatorTurnMagnitudeMultiplier, dt);
            if (walker.useVerticalAimAnimatorBlend) Aim(walker, denizen, dt);
        }

        private void Walk(Animator animator, string speedFloat, string walkBool, float speedMult, float requirement)
        {
            if (animator == null) return;
            float speed = _velocity.magnitude < MinSpeed ? 0f : _velocity.magnitude;
            animator.SetFloat(speedFloat, speed * speedMult);
            animator.SetBool(walkBool, speed > requirement);
        }

        private void Blend(DenizenMovement_SimpleWalker walker, Transform t, float turn, float dt)
        {
            var animator = walker.animator;
            var local = t.InverseTransformVector(_velocity) * walker.directionalAnimatorVelocityMagnitudeMultiplier;
            if (local.magnitude >= walker.directionalAnimatorDeadzone)
            {
                Approach(animator, walker.animDirectionalStrafeBlendID, local.x, dt);
                Approach(animator, walker.animDirectionalWalkBlendID, local.z, dt);
            }
            if (string.IsNullOrEmpty(walker.animDirectionalTurningID)) return;
            bool turning = Mathf.Abs(turn) >= walker.directionalAnimatorTurnDeadzone;
            animator.SetBool(walker.animTurnBool, turning);
            Approach(animator, walker.animDirectionalTurningID, turning ? turn : 0f, dt);
        }

        private static void Aim(DenizenMovement_SimpleWalker walker, AIGameEntity entity, float dt)
        {
            float want = 0f;
            if (entity.target != null)
            {
                var local = entity.transform.InverseTransformVector(entity.target.position - entity.transform.position);
                if (local.z > 0.1f) want = local.y / local.z * walker.animVerticalAimMultiplier;
            }
            Approach(walker.animator, walker.animVerticalAim, want, dt);
        }

        private static void Approach(Animator animator, string id, float value, float dt)
        {
            if (!string.IsNullOrEmpty(id)) animator.SetFloat(id, Mathf.Lerp(animator.GetFloat(id), value, dt * 2f));
        }
    }
}
