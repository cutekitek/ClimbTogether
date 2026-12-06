using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    internal readonly struct PersistentCall
    {
        public readonly UnityEngine.Object Target;
        public readonly string Method;
        public readonly int Mode;
        public readonly int State;
        private readonly object _args;

        public PersistentCall(UnityEngine.Object target, string method, int mode, int state, object args)
        {
            Target = target; Method = method; Mode = mode; State = state; _args = args;
        }

        public UnityEngine.Object ObjectArg => UnityEventCalls.Arg(_args, UnityEventCalls.ArgObject) as UnityEngine.Object;
        public object IntArg => UnityEventCalls.Arg(_args, UnityEventCalls.ArgInt);
        public object FloatArg => UnityEventCalls.Arg(_args, UnityEventCalls.ArgFloat);
        public object StringArg => UnityEventCalls.Arg(_args, UnityEventCalls.ArgString);
        public object BoolArg => UnityEventCalls.Arg(_args, UnityEventCalls.ArgBool);
    }

    internal static class UnityEventCalls
    {
        internal const int ArgObject = 0, ArgInt = 1, ArgFloat = 2, ArgString = 3, ArgBool = 4;
        private static readonly string[] ArgFields = { "m_ObjectArgument", "m_IntArgument", "m_FloatArgument", "m_StringArgument", "m_BoolArgument" };

        private static FieldInfo _group, _calls, _target, _method, _mode, _state, _args;
        private static FieldInfo[] _argFields;

        public static IList RawCalls(UnityEventBase ev)
        {
            if (ev == null) return null;
            if (_group == null) _group = AccessTools.Field(typeof(UnityEventBase), "m_PersistentCalls");
            var group = _group?.GetValue(ev);
            if (group == null) return null;
            if (_calls == null) _calls = AccessTools.Field(group.GetType(), "m_Calls");
            return _calls?.GetValue(group) as IList;
        }

        public static IEnumerable<PersistentCall> Calls(UnityEventBase ev)
        {
            var calls = RawCalls(ev);
            if (calls == null) yield break;
            foreach (var call in calls)
            {
                if (call == null) continue;
                if (_target == null)
                {
                    var ct = call.GetType();
                    _target = AccessTools.Field(ct, "m_Target"); _method = AccessTools.Field(ct, "m_MethodName");
                    _mode = AccessTools.Field(ct, "m_Mode"); _args = AccessTools.Field(ct, "m_Arguments"); _state = AccessTools.Field(ct, "m_CallState");
                }
                yield return new PersistentCall(_target.GetValue(call) as UnityEngine.Object, _method.GetValue(call) as string,
                    Convert.ToInt32(_mode.GetValue(call)), Convert.ToInt32(_state.GetValue(call)), _args.GetValue(call));
            }
        }

        public static object ArgsAt(UnityEventBase ev, int index)
        {
            var calls = RawCalls(ev);
            if (calls == null || index >= calls.Count || calls[index] == null) return null;
            var call = calls[index];
            if (_args == null) _args = AccessTools.Field(call.GetType(), "m_Arguments");
            return _args?.GetValue(call);
        }

        internal static object Arg(object args, int which)
        {
            if (args == null) return null;
            if (_argFields == null)
            {
                var at = args.GetType();
                _argFields = Array.ConvertAll(ArgFields, n => AccessTools.Field(at, n));
            }
            return _argFields[which]?.GetValue(args);
        }
    }

    internal static class UnityEventArgs
    {
        public static float Float(UnityEventBase ev, int i)
        {
            try { var v = UnityEventCalls.Arg(UnityEventCalls.ArgsAt(ev, i), UnityEventCalls.ArgFloat); return v != null ? Convert.ToSingle(v) : float.NaN; }
            catch { return float.NaN; }
        }

        public static bool Bool(UnityEventBase ev, int i)
        {
            try { return UnityEventCalls.Arg(UnityEventCalls.ArgsAt(ev, i), UnityEventCalls.ArgBool) is bool b && b; }
            catch { return false; }
        }

        public static string String(UnityEventBase ev, int i)
        {
            try { return UnityEventCalls.Arg(UnityEventCalls.ArgsAt(ev, i), UnityEventCalls.ArgString) as string; }
            catch { return null; }
        }
    }
}
