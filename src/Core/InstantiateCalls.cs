using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether
{
    public static class InstantiateCalls
    {
        public enum Shape { Plain, Parent, PosRot, PosRotParent }

        public static bool TryShape(CodeInstruction ci, out MethodInfo method, out Shape shape)
        {
            shape = default;
            method = ci.operand as MethodInfo;
            if (ci.opcode != OpCodes.Call || method == null || method.DeclaringType != typeof(Object) || method.Name != nameof(Object.Instantiate) || !method.IsGenericMethod)
                return false;
            var ps = method.GetParameters();
            if (ps.Length == 1) shape = Shape.Plain;
            else if (ps.Length == 2 && ps[1].ParameterType == typeof(Transform)) shape = Shape.Parent;
            else if (ps.Length == 3 && ps[1].ParameterType == typeof(Vector3) && ps[2].ParameterType == typeof(Quaternion)) shape = Shape.PosRot;
            else if (ps.Length == 4 && ps[1].ParameterType == typeof(Vector3) && ps[2].ParameterType == typeof(Quaternion) && ps[3].ParameterType == typeof(Transform)) shape = Shape.PosRotParent;
            else return false;
            return true;
        }

        public static List<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions, Func<Shape, MethodInfo> wrapperFor, out int count)
        {
            var list = instructions.ToList();
            count = 0;
            foreach (var ci in list)
            {
                if (!TryShape(ci, out var m, out var shape)) continue;
                var wrapper = wrapperFor(shape);
                if (wrapper == null) continue;
                ci.operand = wrapper.MakeGenericMethod(m.GetGenericArguments());
                count++;
            }
            return list;
        }

        public static List<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions, Shape shape, MethodInfo wrapper, string missing)
        {
            var list = Redirect(instructions, s => s == shape ? wrapper : null, out int n);
            if (n == 0) CtLog.Warn(missing);
            return list;
        }
    }
}
