using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Events
{
    internal static class EventsRuntime
    {
        internal static SessionEvent AllowStartOf;
        internal static int AllowStop;

        internal static int SilentDepth;
        internal static bool Silent => SilentDepth > 0;
        internal static readonly HashSet<SessionEvent> SilentFirstUpdate = new HashSet<SessionEvent>();

        internal sealed class LiveInfo
        {
            public string Id, Asset;
            public double StartTime;
            public ushort Level;
            public byte TriggerPeer;
        }

        internal static readonly Dictionary<string, LiveInfo> Live = new Dictionary<string, LiveInfo>();

        internal static void ResetRunState()
        {
            Live.Clear();
            SilentFirstUpdate.Clear();
            SilentDepth = 0;
            AllowStartOf = null;
            AllowStop = 0;
            _assetCache = null;
        }

        private static readonly FieldInfo F_currentEventDict = Field(typeof(CL_EventManager), "currentEventDict");
        private static readonly FieldInfo F_previousEventDict = Field(typeof(CL_EventManager), "previousEventDict");

        internal static Dictionary<string, SessionEvent> LiveDict => F_currentEventDict?.GetValue(null) as Dictionary<string, SessionEvent>;
        internal static Dictionary<string, SessionEvent> PreviousDict => F_previousEventDict?.GetValue(null) as Dictionary<string, SessionEvent>;

        internal static bool IsLive(string id) { var d = LiveDict; return d != null && id != null && d.ContainsKey(id); }

        internal static SessionEvent GetLive(string id)
        {
            var d = LiveDict;
            return d != null && id != null && d.TryGetValue(id, out var se) ? se : null;
        }

        internal static readonly AccessTools.FieldRef<SessionEventModule, SessionEvent> ModuleEvent = Ref<SessionEventModule, SessionEvent>("sessionEvent");
        internal static readonly AccessTools.FieldRef<SessionEvent, M_Level> StartLevel = Ref<SessionEvent, M_Level>("startLevel");
        internal static readonly AccessTools.FieldRef<SessionEvent, M_Subregion> StartSubregion = Ref<SessionEvent, M_Subregion>("startSubregion");
        internal static readonly AccessTools.FieldRef<SessionEvent, M_Region> StartRegion = Ref<SessionEvent, M_Region>("startRegion");

        internal static SessionEvent EventOf(SessionEventModule m) => m != null && ModuleEvent != null ? ModuleEvent(m) : null;

        internal static string CleanName(string n)
        {
            if (string.IsNullOrEmpty(n)) return n ?? "";
            const string clone = "(Clone)";
            while (n.EndsWith(clone, StringComparison.Ordinal)) n = n.Substring(0, n.Length - clone.Length);
            return n;
        }

        internal static ushort LevelIdOf(M_Level l)
            => l != null && LevelSpace.TryGetId(l.transform, out var id) ? id : LevelSpace.NoLevel;

        internal static M_Level LevelFromId(ushort id)
            => id != LevelSpace.NoLevel && LevelSpace.TryGetLevel(id, out var t) ? t.GetComponent<M_Level>() : null;

        internal static bool GameReady => CL_GameManager.gMan != null && CL_GameManager.gMan.localPlayer != null && ENT_Player.playerObject != null;

        private static Dictionary<string, SessionEvent> _assetCache;
        private static Dictionary<string, SessionEvent> _assetByName;

        internal static SessionEvent FindAsset(string id, string assetName)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (_assetCache == null || attempt == 1) BuildAssetCache();
                if (!string.IsNullOrEmpty(id) && _assetCache.TryGetValue(id, out var se) && se != null) return se;
                if (!string.IsNullOrEmpty(assetName) && _assetByName.TryGetValue(assetName, out se) && se != null) return se;
            }
            return null;
        }

        private static void BuildAssetCache()
        {
            _assetCache = new Dictionary<string, SessionEvent>();
            _assetByName = new Dictionary<string, SessionEvent>();
            try
            {
                var db = CL_AssetManager.GetFullCombinedAssetDatabase();
                if (db?.sessionEvents != null) foreach (var se in db.sessionEvents) AddAsset(se);
            }
            catch (Exception e) { CtLog.Debug("Events: asset database not ready: " + e.Message); }
            try { foreach (var se in Resources.FindObjectsOfTypeAll<SessionEvent>()) AddAsset(se); }
            catch (Exception e) { CtLog.Debug("Events: FindObjectsOfTypeAll<SessionEvent> failed: " + e.Message); }
        }

        private static void AddAsset(SessionEvent se)
        {
            if (se == null || se.name == null || se.name.EndsWith("(Clone)", StringComparison.Ordinal)) return;
            if (!string.IsNullOrEmpty(se.id) && !_assetCache.ContainsKey(se.id)) _assetCache[se.id] = se;
            if (!_assetByName.ContainsKey(se.name)) _assetByName[se.name] = se;
        }

        private static Dictionary<string, AudioClip> _clipCache;

        internal static AudioClip FindClip(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (_clipCache == null || attempt == 1)
                {
                    _clipCache = new Dictionary<string, AudioClip>();
                    try
                    {
                        foreach (var c in Resources.FindObjectsOfTypeAll<AudioClip>())
                            if (c != null && !_clipCache.ContainsKey(c.name)) _clipCache[c.name] = c;
                    }
                    catch (Exception e) { CtLog.Debug("Events: clip scan failed: " + e.Message); }
                }
                if (_clipCache.TryGetValue(name, out var clip) && clip != null) return clip;
            }
            return null;
        }

        internal static void ClearCaches() { _assetCache = null; _assetByName = null; _clipCache = null; }

        internal static FieldInfo Field(Type t, string name)
        {
            var f = t == null ? null : AccessTools.Field(t, name);
            if (f == null) CtLog.Warn($"Events: field {t?.Name}.{name} not found (game update?) – dependent feature disabled");
            return f;
        }

        internal static AccessTools.FieldRef<T, F> Ref<T, F>(string name)
        {
            try { return AccessTools.FieldRefAccess<T, F>(name); }
            catch (Exception e) { CtLog.Warn($"Events: field {typeof(T).Name}.{name} unavailable: {e.Message}"); return null; }
        }

        internal static AccessTools.FieldRef<object, F> RefObj<F>(Type t, string name)
        {
            try { return t == null ? null : AccessTools.FieldRefAccess<F>(t, name); }
            catch (Exception e) { CtLog.Warn($"Events: field {t?.Name}.{name} unavailable: {e.Message}"); return null; }
        }
    }
}
