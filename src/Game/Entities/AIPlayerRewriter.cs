using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Generic transpiler: inside AI code, redirects reads of the single local player to <see cref="AIPlayer"/>.
    ///
    /// Redirected patterns (instance methods only, <c>this</c> = the AI/zone/module):
    /// <list type="bullet">
    /// <item><c>call ENT_Player.GetPlayer()</c> / <c>ldsfld ENT_Player.playerObject</c> → <c>AIPlayer.Get(this)</c></item>
    /// <item><c>ldfld CL_GameManager.localPlayer</c> → <c>AIPlayer.FromGMan(gm, this)</c></item>
    /// <item><c>(player).cCon.velocity</c> → <c>AIPlayer.VelocityOf(this)</c></item>
    /// </list>
    /// A site is only redirected when a small forward stack scan proves the value's consumer accepts any GameEntity
    /// (Component/GameEntity members such as <c>.transform</c>, <c>.dead</c>, <c>.curBuffs</c>, <c>Damage</c>, <c>Kill</c>,
    /// <c>AddForce</c>, a GameEntity-typed local, a null test, a pop). Sites that need ENT_Player-only members
    /// (<c>cam</c>, <c>DropHang</c>, <c>DamageGripStrength</c>, ...) and identity comparisons (<c>x == GetPlayer()</c>)
    /// stay vanilla: on the host they keep meaning "the host's own player", which is correct for camera / grip /
    /// "is this MY player" checks (remote victims get those effects through their proxy or not at all; see report).
    /// If anything about a method's IL looks unexpected the method is returned unchanged.
    /// </summary>
    public static class AIPlayerRewriter
    {
        public sealed class SiteStat
        {
            public string Method;
            public int Redirected;
            public int Kept;
            public override string ToString() => $"{Method}: {Redirected} redirected, {Kept} kept";
        }

        public static readonly List<SiteStat> Stats = new List<SiteStat>();

        internal static readonly MethodInfo GetPlayerM = AccessTools.Method(typeof(ENT_Player), nameof(ENT_Player.GetPlayer));
        internal static readonly FieldInfo PlayerObjectF = AccessTools.Field(typeof(ENT_Player), nameof(ENT_Player.playerObject));
        internal static readonly FieldInfo LocalPlayerF = AccessTools.Field(typeof(CL_GameManager), nameof(CL_GameManager.localPlayer));
        private static readonly FieldInfo CConF = AccessTools.Field(typeof(ENT_Player), nameof(ENT_Player.cCon));
        private static readonly MethodInfo VelGetter = AccessTools.PropertyGetter(typeof(CharacterController), nameof(CharacterController.velocity));
        private static readonly MethodInfo GetHelper = AccessTools.Method(typeof(AIPlayer), nameof(AIPlayer.Get));
        private static readonly MethodInfo GManHelper = AccessTools.Method(typeof(AIPlayer), nameof(AIPlayer.FromGMan));
        private static readonly MethodInfo VelHelper = AccessTools.Method(typeof(AIPlayer), nameof(AIPlayer.VelocityOf));

        /// <summary>Methods handled by dedicated prefixes (not rewritten).</summary>
        private static readonly HashSet<string> SkipNames = new HashSet<string> { "IsPlayerInWaveZone", "GetManhattenDistanceFromPlayer", "CheckForPlayer" };

        public static bool IsPlayerRead(CodeInstruction ci) =>
            (ci.opcode == OpCodes.Call && ci.operand is MethodInfo m && m == GetPlayerM) ||
            (ci.opcode == OpCodes.Ldsfld && ci.operand is FieldInfo f && f == PlayerObjectF) ||
            (ci.opcode == OpCodes.Ldfld && ci.operand is FieldInfo g && g == LocalPlayerF);

        /// <summary>True if the method's original IL reads the local player at all.</summary>
        public static bool HasSites(MethodBase m)
        {
            try
            {
                if (m == null || m.IsStatic || m.IsAbstract || m.IsGenericMethodDefinition || m.DeclaringType == null || m.DeclaringType.IsValueType) return false;
                if (SkipNames.Contains(m.Name)) return false;
                if (m.GetMethodBody() == null) return false;
                var ins = OriginalInstructions(m);
                return ins.Any(IsPlayerRead);
            }
            catch { return false; }
        }

        /// <summary>Candidate methods: every declared method of the given types that reads the local player.</summary>
        public static IEnumerable<MethodBase> CandidateMethods(IEnumerable<Type> types)
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var seen = new HashSet<MethodBase>();
            foreach (var t in types)
            {
                if (t == null || t.IsGenericTypeDefinition) continue;
                foreach (var m in t.GetMethods(F))
                    if (!seen.Contains(m) && HasSites(m)) { seen.Add(m); yield return m; }
            }
        }

        public static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var src = instructions.ToList();
            try
            {
                var code = new List<CodeInstruction>(src.Count + 16);
                var stat = new SiteStat { Method = original.DeclaringType?.Name + "." + original.Name };
                IList<LocalVariableInfo> locals = null;
                try { locals = original.GetMethodBody()?.LocalVariables; } catch { }

                for (int i = 0; i < src.Count; i++)
                {
                    var ci = src[i];
                    bool isGet = ci.opcode == OpCodes.Call && ci.operand is MethodInfo mi && mi == GetPlayerM;
                    bool isObj = ci.opcode == OpCodes.Ldsfld && ci.operand is FieldInfo fi && fi == PlayerObjectF;
                    bool isLocalField = ci.opcode == OpCodes.Ldfld && ci.operand is FieldInfo lf && lf == LocalPlayerF;
                    if (!isGet && !isObj && !isLocalField) { code.Add(ci); continue; }

                    // velocity pattern: player ; ldfld cCon ; callvirt get_velocity
                    if (i + 2 < src.Count && src[i + 1].opcode == OpCodes.Ldfld && src[i + 1].operand is FieldInfo cf && cf == CConF &&
                        (src[i + 2].opcode == OpCodes.Callvirt || src[i + 2].opcode == OpCodes.Call) && src[i + 2].operand is MethodInfo vg && vg == VelGetter)
                    {
                        if (isLocalField) code.Add(new CodeInstruction(OpCodes.Pop)); // drop gMan
                        var a = new CodeInstruction(OpCodes.Ldarg_0);
                        a.MoveLabelsFrom(ci); a.MoveBlocksFrom(ci);
                        code.Add(a);
                        var call = new CodeInstruction(OpCodes.Call, VelHelper);
                        call.MoveLabelsFrom(src[i + 1]);
                        code.Add(call);
                        var nop = new CodeInstruction(OpCodes.Nop);
                        nop.MoveLabelsFrom(src[i + 2]);
                        code.Add(nop);
                        i += 2;
                        stat.Redirected++;
                        continue;
                    }

                    if (!SafeConsumer(src, i + 1, locals))
                    {
                        code.Add(ci);
                        stat.Kept++;
                        continue;
                    }

                    var ld = new CodeInstruction(OpCodes.Ldarg_0);
                    ld.MoveLabelsFrom(ci); ld.MoveBlocksFrom(ci);
                    code.Add(ld);
                    code.Add(new CodeInstruction(OpCodes.Call, isLocalField ? GManHelper : GetHelper));
                    stat.Redirected++;
                }

                lock (Stats) Stats.Add(stat);
                CtLog.Debug("[Entities] AIPlayer " + stat);
                return code;
            }
            catch (Exception e)
            {
                CtLog.Warn($"[Entities] AIPlayer rewrite of {original?.DeclaringType?.Name}.{original?.Name} failed, left vanilla: {e.Message}");
                return src;
            }
        }

        /// <summary>
        /// Forward scan from <paramref name="start"/>: does the value just pushed end up consumed by something that
        /// accepts any GameEntity? Conservative: anything not understood returns false.
        /// </summary>
        internal static bool SafeConsumer(List<CodeInstruction> code, int start, IList<LocalVariableInfo> locals)
        {
            int depth = 0; // values pushed above ours
            for (int k = start; k < code.Count && k < start + 12; k++)
            {
                var ins = code[k];
                var op = ins.opcode;
                if (HasLabels(ins)) return false; // control flow joins: give up

                if (IsPush(op)) { depth++; continue; }

                if (op == OpCodes.Ldfld || op == OpCodes.Ldflda)
                {
                    if (depth == 0)
                        return op == OpCodes.Ldfld && ins.operand is FieldInfo f && f.DeclaringType != null && f.DeclaringType.IsAssignableFrom(typeof(GameEntity));
                    continue; // consumes one, pushes one
                }

                if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
                {
                    if (!(ins.operand is MethodBase m)) return false;
                    var ps = m.GetParameters();
                    bool inst = !m.IsStatic && op != OpCodes.Newobj;
                    int needed = ps.Length + (inst ? 1 : 0);
                    if (depth >= needed)
                    {
                        depth -= needed;
                        bool returns = op == OpCodes.Newobj || (m is MethodInfo rm && rm.ReturnType != typeof(void));
                        if (returns) depth++;
                        continue;
                    }
                    // our value is consumed here
                    if (m.Name == "op_Equality" || m.Name == "op_Inequality" || m.Name == "Equals" || m.Name == "ReferenceEquals")
                        return false; // identity checks ("is this MY player") stay vanilla
                    int idx = needed - 1 - depth;
                    Type pt = inst ? (idx == 0 ? m.DeclaringType : ps[idx - 1].ParameterType) : ps[idx].ParameterType;
                    if (pt == null || pt.IsByRef) return false;
                    return pt.IsAssignableFrom(typeof(GameEntity));
                }

                if (IsStloc(op, ins, out int li))
                {
                    if (depth > 0) { depth--; continue; }
                    if (locals == null || li < 0 || li >= locals.Count) return false;
                    return locals[li].LocalType.IsAssignableFrom(typeof(GameEntity));
                }

                if (op == OpCodes.Pop)
                {
                    if (depth == 0) return true;
                    depth--; continue;
                }

                if (op == OpCodes.Brtrue || op == OpCodes.Brtrue_S || op == OpCodes.Brfalse || op == OpCodes.Brfalse_S)
                    return depth == 0; // null test of our value

                return false;
            }
            return false;
        }

        // Harmony's Label/ILGenerator types live in mscorlib, which this netstandard build does not reference
        // directly: touch them only through reflection / Harmony extension methods.
        private static readonly FieldInfo LabelsF = AccessTools.Field(typeof(CodeInstruction), "labels");
        private static MethodInfo _getOriginal;

        internal static bool HasLabels(CodeInstruction ci) => LabelsF?.GetValue(ci) is System.Collections.ICollection c && c.Count > 0;

        /// <summary>PatchProcessor.GetOriginalInstructions(MethodBase, ILGenerator = null) via reflection.</summary>
        internal static List<CodeInstruction> OriginalInstructions(MethodBase m)
        {
            if (_getOriginal == null)
                _getOriginal = typeof(PatchProcessor).GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(x => x.Name == "GetOriginalInstructions" && x.GetParameters().Length >= 1 && x.GetParameters()[0].ParameterType == typeof(MethodBase));
            if (_getOriginal == null) return new List<CodeInstruction>();
            var args = new object[_getOriginal.GetParameters().Length];
            args[0] = m;
            return (_getOriginal.Invoke(null, args) as IEnumerable<CodeInstruction>)?.ToList() ?? new List<CodeInstruction>();
        }

        private static bool IsPush(OpCode op) =>
            op == OpCodes.Ldarg || op == OpCodes.Ldarg_0 || op == OpCodes.Ldarg_1 || op == OpCodes.Ldarg_2 || op == OpCodes.Ldarg_3 || op == OpCodes.Ldarg_S ||
            op == OpCodes.Ldarga || op == OpCodes.Ldarga_S ||
            op == OpCodes.Ldloc || op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3 || op == OpCodes.Ldloc_S ||
            op == OpCodes.Ldloca || op == OpCodes.Ldloca_S ||
            op == OpCodes.Ldc_I4 || op == OpCodes.Ldc_I4_S || op == OpCodes.Ldc_I4_M1 || op == OpCodes.Ldc_I4_0 || op == OpCodes.Ldc_I4_1 ||
            op == OpCodes.Ldc_I4_2 || op == OpCodes.Ldc_I4_3 || op == OpCodes.Ldc_I4_4 || op == OpCodes.Ldc_I4_5 || op == OpCodes.Ldc_I4_6 ||
            op == OpCodes.Ldc_I4_7 || op == OpCodes.Ldc_I4_8 || op == OpCodes.Ldc_I8 || op == OpCodes.Ldc_R4 || op == OpCodes.Ldc_R8 ||
            op == OpCodes.Ldstr || op == OpCodes.Ldnull || op == OpCodes.Ldsfld || op == OpCodes.Ldsflda;

        private static bool IsStloc(OpCode op, CodeInstruction ins, out int index)
        {
            index = -1;
            if (op == OpCodes.Stloc_0) index = 0;
            else if (op == OpCodes.Stloc_1) index = 1;
            else if (op == OpCodes.Stloc_2) index = 2;
            else if (op == OpCodes.Stloc_3) index = 3;
            else if (op == OpCodes.Stloc || op == OpCodes.Stloc_S)
            {
                if (ins.operand is LocalBuilder lb) index = lb.LocalIndex;
                else if (ins.operand is int n) index = n;
                else if (ins.operand is byte b) index = b;
                else return true; // unknown operand form: index stays -1 -> caller rejects
            }
            else return false;
            return true;
        }
    }

    /// <summary>
    /// Applies <see cref="AIPlayerRewriter"/> to every AI method (host-simulated families only, local scares excluded)
    /// that reads the local player. One patch class, many targets; each target is rewritten independently.
    /// </summary>
    [HarmonyPatch]
    internal static class AIPlayerRedirectPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var types = new List<Type>(EntityFamilies.ReplicatedAiTypes());
            types.Add(typeof(Barnacle_Tongue_Basic));
            types.Add(typeof(ENV_DenizenWaveZone));
            types.Add(typeof(ENV_TickEggSack));
            foreach (var t in EntityFamilies.GameTypes())
            {
                if (typeof(DenizenMovementModule).IsAssignableFrom(t) || typeof(DenizenAttackModule).IsAssignableFrom(t)) types.Add(t);
                if (t.DeclaringType != null && typeof(DenizenAttackModule).IsAssignableFrom(t.DeclaringType)) types.Add(t); // AttackClass
            }
            var list = AIPlayerRewriter.CandidateMethods(types).ToList();
            CtLog.Info($"[Entities] AIPlayer redirect: {list.Count} AI methods read the local player");
            return list;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
            => AIPlayerRewriter.Rewrite(instructions, __originalMethod);
    }
}
