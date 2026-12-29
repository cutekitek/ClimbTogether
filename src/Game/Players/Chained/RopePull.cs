using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal static class RopePull
    {
        private const float PullRate = 4f;
        private const float DragRate = 6f;
        private const float DragSpeed = 8f;
        private const float HeldRate = 12f;
        private const float MaxHeldPullSpeed = 4f;
        private const float FirmAt = 1f;
        private const float FirmRate = 4f;
        private const float MaxPullSpeed = 8f;
        private const float MaxGrippingPullSpeed = 1f;
        private const float MaxOtherSpeed = 15f;

        public static float MaxOver;

        public static void Apply(ENT_Player p, ChainLink link, bool atA, float length)
        {
            bool held = RopeClimb.On(link);
            float over = held ? RopeClimb.Over() : link.Over(length);
            if (over <= 0f) return;
            if (over > MaxOver) MaxOver = over;
            Vector3 me = link.Path.End(atA), other = link.Path.End(!atA);
            Vector3 inward = link.Path.Next(atA) - me;
            if (inward.sqrMagnitude < 1e-4f) return;
            inward = held ? RopeClimb.Heading(p, link, atA, inward.normalized) : inward.normalized;
            Vector3 otherInward = (link.Path.Next(!atA) - other).normalized;
            RopeBody mine = atA ? link.EndA.Body : link.EndB.Body, theirs = atA ? link.EndB.Body : link.EndA.Body;
            if (held) mine = RopeBody.Loose;
            float share = ChainedRules.Share(mine, theirs);

            ref Vector3 vel = ref PlayerGrabPatches.Vel(p);
            float outSpeed = -Vector3.Dot(vel, inward) * PlayerGrab.VelScale;
            float otherOut = Mathf.Clamp(-Vector3.Dot(atA ? link.VelB : link.VelA, otherInward), -MaxOtherSpeed, MaxOtherSpeed);
            float tension = Mathf.Clamp01(over / FirmAt);
            bool dragging = mine == RopeBody.Standing && theirs >= RopeBody.Standing;
            float cancel = dragging
                ? outSpeed - DragSpeed * (1f - tension)
                : Mathf.Min(outSpeed, outSpeed + otherOut) * Mathf.Lerp(share, 1f, tension);
            if (outSpeed > 0f && cancel > 0f)
            {
                vel += inward * (cancel / PlayerGrab.VelScale);
                outSpeed -= cancel;
            }
            if (held && RopeClimb.Slipping) return;
            float rate = over * (held ? HeldRate : mine == RopeBody.Standing ? DragRate : PullRate) + Mathf.Max(0f, over - FirmAt) * FirmRate;
            float want = Mathf.Min(rate * share, mine == RopeBody.Gripping ? MaxGrippingPullSpeed : held ? MaxHeldPullSpeed : MaxPullSpeed);
            if (-outSpeed < want && (outSpeed <= 0f || mine == RopeBody.Loose)) vel += inward * ((want + outSpeed) / PlayerGrab.VelScale);
        }
    }

    [HarmonyPatch(typeof(ENT_Player), "Movement")]
    internal static class Patch_ENT_Player_Movement_Chained
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(ENT_Player __instance)
        {
            if (!Net.Active || !Chain.Enabled) return;
            try { Chain.AfterMovement(__instance); }
            catch (Exception e) { CtLog.Debug("[Chained] movement: " + e.Message); }
        }
    }
}
