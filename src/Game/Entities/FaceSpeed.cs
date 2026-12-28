using System.Collections.Generic;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Entities
{
    [HarmonyPatch(typeof(DEN_Face), nameof(DEN_Face.Update))]
    internal static class FaceSpeed
    {
        private const int LevelReads = 3;
        private static readonly System.Action<float> SlowAll = PuppetCalls.Static<float>(typeof(DEN_Face), "SetGlobalUpdateSpeedMultiplier");

        internal static void Multiply(float mult) => SlowAll?.Invoke(mult);

        private static M_Level Level(WorldLoader.LevelInfo current, DEN_Face face) => MassControl.LevelFor(current, AIPlayer.ForTransform(face.target));

        private static float Multiplier(M_Level level, DEN_Face face) => MassLevels.ForPlayer(level, AIPlayer.ForTransform(face.target));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var getLevel = AccessTools.Method(typeof(WorldLoader.LevelInfo), nameof(WorldLoader.LevelInfo.GetLevel), System.Type.EmptyTypes);
            var multiplier = AccessTools.Field(typeof(M_Level), nameof(M_Level.massSpeedMult));
            var list = new List<CodeInstruction>(instructions);
            var levels = list.FindAll(i => (i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && Equals(i.operand, getLevel));
            var multipliers = list.FindAll(i => i.opcode == OpCodes.Ldfld && Equals(i.operand, multiplier));
            if (levels.Count != LevelReads || multipliers.Count != 1)
            {
                CtLog.Warn($"[Entities] DEN_Face.Update: found {levels.Count} level reads and {multipliers.Count} speed reads, the Face keeps the host's level speed");
                return list;
            }
            foreach (var read in levels) Replace(list, read, nameof(Level));
            Replace(list, multipliers[0], nameof(Multiplier));
            return list;
        }

        private static void Replace(List<CodeInstruction> list, CodeInstruction read, string with)
        {
            read.opcode = OpCodes.Ldarg_0;
            read.operand = null;
            list.Insert(list.IndexOf(read) + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FaceSpeed), with)));
        }
    }
}
