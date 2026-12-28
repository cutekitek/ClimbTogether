using HarmonyLib;
using UnityEngine;

namespace ClimbTogether
{
    public static class GameFields
    {
        public static readonly AccessTools.FieldRef<UT_TriggerZone, bool> TriggerZoneHasRun = GameReflection.Ref<UT_TriggerZone, bool>("hasRun");
        public static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> TriggerRadiusHasRun = GameReflection.Ref<UT_PlayerTriggerRadius, bool>("hasRun");
        public static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> TriggerRadiusIsInside = GameReflection.Ref<UT_PlayerTriggerRadius, bool>("isInside");
        public static readonly AccessTools.FieldRef<UT_ChamberLoader, M_Chamber> ChamberLoaderSpawned = GameReflection.Ref<UT_ChamberLoader, M_Chamber>("spawnedChamber");
        public static readonly AccessTools.FieldRef<Projectile, GameEntity> ProjectileSource = GameReflection.Ref<Projectile, GameEntity>("sourceEntity");
        public static readonly AccessTools.FieldRef<Projectile, Vector3> ProjectileVelocity = GameReflection.Ref<Projectile, Vector3>("velocity");
        public static readonly AccessTools.FieldRef<Projectile, Vector3> ProjectileFullScale = GameReflection.Ref<Projectile, Vector3>("startScale");
        public static readonly AccessTools.FieldRef<GameEntity, bool> EntityGrappled = GameReflection.Ref<GameEntity, bool>("grappled");
        public static readonly AccessTools.FieldRef<CL_HoldLever, float> HoldLeverAngle = GameReflection.Ref<CL_HoldLever, float>("currentAngle");

        public static bool StepLocalRadius(UT_PlayerTriggerRadius pr, bool alive, Vector3 player, System.Action<UnityEngine.Events.UnityEvent> invoke)
        {
            float d = alive ? Vector3.Distance(player, pr.transform.position) : float.PositiveInfinity;
            if (d > pr.playerVicinity)
            {
                if (TriggerRadiusIsInside(pr)) { TriggerRadiusIsInside(pr) = false; invoke(pr.exitEvent); }
                return false;
            }
            if (TriggerRadiusIsInside(pr)) return false;
            TriggerRadiusIsInside(pr) = true;
            TriggerRadiusHasRun(pr) = true;
            invoke(pr.enterEvent);
            return true;
        }
    }
}
