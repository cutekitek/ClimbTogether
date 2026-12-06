using System;
using System.Reflection;
using HarmonyLib;

namespace ClimbTogether
{
    public static class GameReflection
    {
        public static AccessTools.FieldRef<T, F> Ref<T, F>(string name)
        {
            try { return AccessTools.FieldRefAccess<T, F>(name); }
            catch (Exception e) { Missing("field", typeof(T), name, e.Message); return null; }
        }

        public static AccessTools.FieldRef<F> StaticRef<F>(Type type, string name)
        {
            try { return AccessTools.StaticFieldRefAccess<F>(AccessTools.Field(type, name)); }
            catch (Exception e) { Missing("static field", type, name, e.Message); return null; }
        }

        public static FieldInfo Field(Type type, string name)
        {
            var f = type == null ? null : AccessTools.Field(type, name);
            if (f == null) Missing("field", type, name, null);
            return f;
        }

        public static MethodInfo Method(Type type, string name, Type[] parameters = null)
        {
            var m = type == null ? null : AccessTools.Method(type, name, parameters);
            if (m == null) Missing("method", type, name, null);
            return m;
        }

        private static void Missing(string kind, Type type, string name, string detail)
            => CtLog.Warn($"Game {kind} {type?.Name}.{name} not found (game update?); dependent feature disabled{(detail != null ? ": " + detail : "")}");
    }
}
