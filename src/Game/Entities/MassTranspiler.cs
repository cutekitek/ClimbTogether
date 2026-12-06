using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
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

            var speedSites = new List<int>();
            for (int i = 0; i < list.Count - 1; i++)
                if (list[i].opcode == OpCodes.Ldfld && Equals(list[i].operand, pdF) && list[i + 1].opcode == OpCodes.Ldc_R4 &&
                    list[i + 1].operand is float c && (Mathf.Approximately(c, 0.07f) || Mathf.Approximately(c, 300f)))
                    speedSites.Add(i);
            bool speedOk = speedSites.Count == 2;
            if (speedOk)
                foreach (int i in speedSites) { list[i].opcode = OpCodes.Call; list[i].operand = AccessTools.Method(typeof(MassControl), nameof(MassControl.SpeedDistance)); }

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

            int buffs = InsertBuffHelpers(list);

            int travel = 0;
            foreach (var ci in list)
                if (ci.opcode == OpCodes.Call && Equals(ci.operand, travelM)) { ci.operand = AccessTools.Method(typeof(MassControl), nameof(MassControl.TravelDistance)); travel++; }

            var getLevelM = AccessTools.Method(typeof(WorldLoader.LevelInfo), nameof(WorldLoader.LevelInfo.GetLevel), Type.EmptyTypes);
            var levelSites = new List<int>();
            for (int i = 0; i < list.Count; i++)
                if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) && getLevelM != null && Equals(list[i].operand, getLevelM))
                    levelSites.Add(i);
            bool levelOk = levelSites.Count == 3;
            if (levelOk)
                foreach (int i in levelSites) { list[i].opcode = OpCodes.Call; list[i].operand = AccessTools.Method(typeof(MassControl), nameof(MassControl.LevelForMass)); }

            var lvlMultF = AccessTools.Field(typeof(M_Level), nameof(M_Level.massSpeedMult));
            int lvlMult = 0;
            foreach (var ci in list)
                if (ci.opcode == OpCodes.Ldfld && Equals(ci.operand, lvlMultF)) { ci.opcode = OpCodes.Call; ci.operand = AccessTools.Method(typeof(MassLevels), nameof(MassLevels.For)); lvlMult++; }

            int best = MassRun.RewriteBestReads(list);

            var killSites = new List<int>();
            for (int i = 0; i < list.Count; i++)
                if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) && list[i].operand is MethodInfo km && km.Name == nameof(GameEntity.Kill) &&
                    !km.IsStatic && typeof(GameEntity).IsAssignableFrom(km.DeclaringType) && (km.GetParameters().Length == 1 || km.GetParameters().Length == 2))
                    killSites.Add(i);
            bool killOk = killSites.Count == 1;
            if (killOk)
            {
                bool one = ((MethodInfo)list[killSites[0]].operand).GetParameters().Length == 1;
                list[killSites[0]].opcode = OpCodes.Call;
                list[killSites[0]].operand = AccessTools.Method(typeof(MassControl), one ? nameof(MassControl.MassKill1) : nameof(MassControl.MassKill));
            }

            Summary = $"speed {(speedOk ? "ok" : "MISSING(" + speedSites.Count + ")")}, clamps {(clampOk ? "ok" : "MISSING(" + clampSites.Count + ")")}, buffs {buffs}/4, travel {travel}/2, " +
                      $"level {(levelOk ? "ok" : "MISSING(" + levelSites.Count + ")")}, levelMult {lvlMult}/1, best {best}/2, kill {(killOk ? "ok" : "MISSING(" + killSites.Count + ")")}";
            if (!speedOk || !clampOk || buffs != 4 || travel != 2 || !levelOk || lvlMult != 1 || best != 2 || !killOk) CtLog.Warn("[Entities] DeathFloor lowest-player rewrite partial: " + Summary);
            else CtLog.Debug("[Entities] DeathFloor rewrite: " + Summary);
            return list;
        }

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
