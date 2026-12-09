using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Events
{
    internal static class EventsClient
    {
        private static readonly Queue<Action> _deferred = new Queue<Action>();
        private static float _lastRequestTime = -10f;
        private static string _lastRequestId;

        internal static void ResetRunState() => _deferred.Clear();

        private static void RunOrDefer(Action a)
        {
            if (EventsRuntime.GameReady && _deferred.Count == 0) a();
            else if (_deferred.Count < 256) _deferred.Enqueue(a);
        }

        internal static void Tick()
        {
            if (_deferred.Count == 0 || !EventsRuntime.GameReady) return;
            while (_deferred.Count > 0)
            {
                var a = _deferred.Dequeue();
                try { a(); } catch (Exception e) { CtLog.Error("Events: deferred apply", e); }
            }
        }

        internal static void RequestStart(SessionEvent asset)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (asset.id == _lastRequestId && now - _lastRequestTime < 1f) return;
            _lastRequestId = asset.id; _lastRequestTime = now;
            Net.Send(new EvStartRequestMsg { Id = asset.id, Asset = EventsRuntime.CleanName(asset.name) }, Target.Host);
        }

        internal static void OnStarted(EvStartedMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            double sent = ctx.SentTime;
            RunOrDefer(() => StartLocal(m.Id, m.Asset, m.Level, m.TriggerPeer, sent, 0f));
        }

        internal static bool StartLocal(string id, string assetName, ushort level, byte triggerPeer, double hostStart, float elapsed)
        {
            if (EventsRuntime.IsLive(id)) return true;
            var asset = EventsRuntime.FindAsset(id, assetName);
            if (asset == null) { CtLog.Warn($"Events: host started unknown event '{id}' ({assetName}) – skipped"); return false; }

            bool silent = elapsed > 0.5f;
            var prevAllow = EventsRuntime.AllowStartOf;
            EventsRuntime.AllowStartOf = asset;
            if (silent) EventsRuntime.SilentDepth++;
            try
            {
                using (Net.Suppress()) CL_EventManager.StartEvent(asset);
            }
            catch (Exception e) { CtLog.Error($"Events: starting '{id}' locally", e); }
            finally
            {
                EventsRuntime.AllowStartOf = prevAllow;
                if (silent) EventsRuntime.SilentDepth--;
            }

            var clone = EventsRuntime.GetLive(asset.id);
            if (clone == null) return false;
            EventsRuntime.Live[asset.id] = new EventsRuntime.LiveInfo
            {
                Id = asset.id, Asset = EventsRuntime.CleanName(asset.name), StartTime = hostStart - elapsed, Level = level, TriggerPeer = triggerPeer,
            };
            ApplyStartContext(clone, level);
            if (silent)
            {
                FastForward(clone, elapsed);
                EventsRuntime.SilentFirstUpdate.Add(clone);
            }
            return true;
        }

        private static void ApplyStartContext(SessionEvent clone, ushort level)
        {
            var lvl = GameLevels.ById(level);
            if (lvl == null) return;
            if (EventsRuntime.StartLevel != null) EventsRuntime.StartLevel(clone) = lvl;
            if (EventsRuntime.StartSubregion != null) EventsRuntime.StartSubregion(clone) = lvl.subRegion;
            if (EventsRuntime.StartRegion != null) EventsRuntime.StartRegion(clone) = lvl.region;
        }

        private static readonly AccessTools.FieldRef<SessionEventModule_AnnouncementSequence, float> F_annTimer = GameReflection.Ref<SessionEventModule_AnnouncementSequence, float>("timer");
        private static readonly AccessTools.FieldRef<SessionEventModule_ModuleSequencer, float> F_seqTimer = GameReflection.Ref<SessionEventModule_ModuleSequencer, float>("timer");
        private static readonly AccessTools.FieldRef<SessionEventModule_FXZone, float> F_fxBlend = GameReflection.Ref<SessionEventModule_FXZone, float>("blend");
        private static readonly AccessTools.FieldRef<SessionEventModule_Weather, float> F_wFadeCur = GameReflection.Ref<SessionEventModule_Weather, float>("fadeCur");
        private static readonly AccessTools.FieldRef<SessionEventModule_Weather, float> F_wFadeTarget = GameReflection.Ref<SessionEventModule_Weather, float>("fadeTarget");

        private static void FastForward(SessionEvent clone, float elapsed)
        {
            if (clone.modules == null) return;
            foreach (var m in clone.modules)
            {
                try
                {
                    switch (m)
                    {
                        case SessionEventModule_AnnouncementSequence a when F_annTimer != null: F_annTimer(a) += elapsed; break;
                        case SessionEventModule_ModuleSequencer s when F_seqTimer != null: F_seqTimer(s) += elapsed; break;
                        case SessionEventModule_FXZone f when F_fxBlend != null: F_fxBlend(f) = f.blendTarget; break;
                        case SessionEventModule_Weather w when F_wFadeCur != null && F_wFadeTarget != null: F_wFadeCur(w) = F_wFadeTarget(w); break;
                    }
                }
                catch (Exception e) { CtLog.Debug("Events: fast-forward " + m?.GetType().Name + ": " + e.Message); }
            }
        }

        internal static void OnStopped(EvStoppedMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            RunOrDefer(() => StopLocal(m.Id, m.ViaStopEvent));
        }

        internal static void StopLocal(string id, bool viaStopEvent)
        {
            EventsRuntime.Live.Remove(id);
            var clone = EventsRuntime.GetLive(id);
            if (clone == null) return;
            EventsRuntime.SilentFirstUpdate.Remove(clone);
            EventsRuntime.AllowStop++;
            try
            {
                using (Net.Suppress())
                {
                    if (viaStopEvent) clone.StopEvent();
                    else CL_EventManager.RemoveEvent(id);
                }
            }
            catch (Exception e) { CtLog.Error($"Events: stopping '{id}' locally", e); }
            finally { EventsRuntime.AllowStop--; }
        }

        internal static void OnStopAll(EvStopAllMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            RunOrDefer(StopAllLocal);
        }

        internal static void StopAllLocal()
        {
            EventsRuntime.Live.Clear();
            EventsRuntime.SilentFirstUpdate.Clear();
            EventsRuntime.AllowStop++;
            try { using (Net.Suppress()) CL_EventManager.StopAllEvents(); }
            catch (Exception e) { CtLog.Error("Events: StopAllEvents locally", e); }
            finally { EventsRuntime.AllowStop--; }
        }

        private static readonly AccessTools.FieldRef<SessionEventModule_AddModuleAfterTrigger, bool> F_amtTriggered = GameReflection.Ref<SessionEventModule_AddModuleAfterTrigger, bool>("hasTriggered");
        private static readonly AccessTools.FieldRef<SessionEventModule_CameraDirectionCheck, bool> F_cdcTriggered = GameReflection.Ref<SessionEventModule_CameraDirectionCheck, bool>("hasTriggered");
        private static readonly MethodInfo M_amtAddModules = AccessTools.Method(typeof(SessionEventModule_AddModuleAfterTrigger), "AddModules");

        internal static bool HasTriggered(SessionEventModule m)
        {
            switch (m)
            {
                case SessionEventModule_AddModuleAfterTrigger a: return F_amtTriggered != null && F_amtTriggered(a);
                case SessionEventModule_CameraDirectionCheck c: return F_cdcTriggered != null && F_cdcTriggered(c);
            }
            return false;
        }

        internal static void InvokeAddModules(SessionEventModule_AddModuleAfterTrigger a)
        {
            if (M_amtAddModules != null) M_amtAddModules.Invoke(a, null);
        }

        internal static void OnModulesTriggered(EvModulesTriggeredMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            string id = m.Id;
            ushort index = m.ModuleIndex;
            RunOrDefer(() => MirrorTrigger(id, index));
        }

        internal static void MirrorTrigger(string id, ushort index)
        {
            var clone = EventsRuntime.GetLive(id);
            if (clone?.modules == null || index >= clone.modules.Count) return;
            var mod = clone.modules[index];
            try
            {
                using (Net.Suppress())
                {
                    if (mod is SessionEventModule_AddModuleAfterTrigger a)
                    {
                        if (F_amtTriggered == null || !F_amtTriggered(a)) InvokeAddModules(a);
                    }
                    else if (mod is SessionEventModule_CameraDirectionCheck c)
                    {
                        if (F_cdcTriggered != null && F_cdcTriggered(c)) return;
                        if (F_cdcTriggered != null) F_cdcTriggered(c) = true;
                        if (c.modulesOnCheck != null) foreach (var sub in c.modulesOnCheck) clone.AddModule(sub);
                    }
                }
            }
            catch (Exception e) { CtLog.Error($"Events: mirroring trigger of '{id}'", e); }
        }
    }
}
