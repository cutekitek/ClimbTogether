using HarmonyLib;
using UnityEngine;

namespace ClimbTogether
{
    public static class GameFields
    {
        public static readonly AccessTools.FieldRef<UT_TriggerZone, bool> TriggerZoneHasRun = GameReflection.Ref<UT_TriggerZone, bool>("hasRun");
        public static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> TriggerRadiusHasRun = GameReflection.Ref<UT_PlayerTriggerRadius, bool>("hasRun");
        public static readonly AccessTools.FieldRef<UT_ChamberLoader, M_Chamber> ChamberLoaderSpawned = GameReflection.Ref<UT_ChamberLoader, M_Chamber>("spawnedChamber");
        public static readonly AccessTools.FieldRef<Projectile, GameEntity> ProjectileSource = GameReflection.Ref<Projectile, GameEntity>("sourceEntity");
        public static readonly AccessTools.FieldRef<Projectile, Vector3> ProjectileVelocity = GameReflection.Ref<Projectile, Vector3>("velocity");
        public static readonly AccessTools.FieldRef<GameEntity, bool> EntityGrappled = GameReflection.Ref<GameEntity, bool>("grappled");
        public static readonly AccessTools.FieldRef<CL_HoldLever, float> HoldLeverAngle = GameReflection.Ref<CL_HoldLever, float>("currentAngle");
    }
}
