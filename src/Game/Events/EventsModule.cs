using System;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Events
{
    /// <summary>
    /// Workstream G: session events (host-rolled, replicated), event world controllers, announcements and console.
    /// See README.md in this folder for the module classification and hook list.
    /// </summary>
    public sealed class EventsModule : CtModule
    {
        public override string Name => "Events";
        public override int Order => 50;

        private float _policyTimer;
        private bool _lastAllow, _lastGamemode;
        private float _pendingTimer;

        public override void Init()
        {
            EventsConsole.Init();

            Net.On<EvStartedMsg>(EventsClient.OnStarted);
            Net.On<EvStoppedMsg>(EventsClient.OnStopped);
            Net.On<EvStopAllMsg>(EventsClient.OnStopAll);
            Net.On<EvModulesTriggeredMsg>(EventsClient.OnModulesTriggered);
            Net.On<EvStartRequestMsg>(EventsHost.OnStartRequest);
            Net.On<EvLocatorActiveMsg>(EventsWorld.OnLocatorActive);
            Net.On<EvAnnouncementMsg>(EventsWorld.OnAnnouncement);
            Net.On<EvColdStateMsg>(EventsWorld.OnColdState);
            Net.On<EvColdForceRequestMsg>(EventsWorld.OnColdForceRequest);
            Net.On<EvHerDomainMsg>(EventsWorld.OnHerDomain);
            Net.On<EvConsoleForwardMsg>(EventsConsole.OnForward);
            Net.On<EvConsoleReplyMsg>(EventsConsole.OnReply);
            Net.On<EvCheatPolicyMsg>(EventsConsole.OnPolicy);

            EventsJoinSync.Register();
            JoinSync.Completed += EventsJoinSync.TryApply;
            StaticIds.LevelIndexed += (lvl, root) => { if (Net.IsClient) EventsWorld.RetryPending(); };

            EventsConsole.EnsureRegistered();
        }

        public override void Update()
        {
            EventsConsole.EnsureRegistered();
            if (!Net.Active) return;

            if (Net.IsHost)
            {
                EventsHost.Tick(Time.deltaTime);
                _policyTimer -= Time.unscaledDeltaTime;
                if (_policyTimer <= 0f)
                {
                    _policyTimer = 2f;
                    var pol = EventsConsole.CurrentPolicy();
                    if (pol.AllowClientCheats != _lastAllow || pol.GamemodeAllowsCheats != _lastGamemode)
                    {
                        _lastAllow = pol.AllowClientCheats; _lastGamemode = pol.GamemodeAllowsCheats;
                        Net.Send(pol, Target.Others);
                    }
                }
            }
            else
            {
                EventsClient.Tick();
                if (EventsJoinSync.HasPending) EventsJoinSync.TryApply();
                if (EventsWorld.PendingCount > 0)
                {
                    _pendingTimer -= Time.unscaledDeltaTime;
                    if (_pendingTimer <= 0f) { _pendingTimer = 0.5f; EventsWorld.RetryPending(); }
                }
            }
        }

        public override void OnSceneLoaded(string sceneName)
        {
            // Scene reload resets CL_EventManager statics (its Start) – drop all per-run bookkeeping with it.
            // Host messages / the join blob that arrived while loading are kept (applied once the scene is ready).
            ResetRun(sceneOnly: true);
            EventsRuntime.ClearCaches();
        }

        public override void OnSessionStarted()
        {
            ResetRun();
            if (Net.IsHost)
            {
                var pol = EventsConsole.CurrentPolicy();
                _lastAllow = pol.AllowClientCheats; _lastGamemode = pol.GamemodeAllowsCheats;
                // Events already running in the host's world when the session opens are part of the join blob.
                if (EventsRuntime.LiveDict != null)
                    foreach (var kv in EventsRuntime.LiveDict)
                        if (kv.Value != null && !EventsRuntime.Live.ContainsKey(kv.Key))
                            EventsRuntime.Live[kv.Key] = new EventsRuntime.LiveInfo { Id = kv.Key, Asset = EventsRuntime.CleanName(kv.Value.name), StartTime = Net.Time };
            }
        }

        public override void OnSessionEnded(string reason)
        {
            ResetRun();
            EventsConsole.UnwrapAll();
            EventsConsole.HostAllowsClientCheats = false;
            EventsConsole.HostGamemodeAllowsCheats = false;
        }

        public override void OnPeerJoined(NetPeerInfo peer)
        {
            if (Net.IsHost && peer != null && !peer.IsLocal) Net.Send(EventsConsole.CurrentPolicy(), Target.ToPeer(peer.Id));
        }

        public override void OnPeerLeft(NetPeerInfo peer)
        {
            if (peer != null) EventsHost.ForgetPeer(peer.Id);
        }

        private static void ResetRun(bool sceneOnly = false)
        {
            EventsRuntime.ResetRunState();
            EventsHost.ResetRunState();
            if (!sceneOnly)
            {
                EventsClient.ResetRunState();
                EventsWorld.ResetRunState();
                EventsJoinSync.Reset();
            }
            Mod_AddModuleAfterTrigger_Patch.Reset();
            Mod_CameraDirectionCheck_Patch.Reset();
        }
    }

    /// <summary>Debug surface (picked up by the Dev self-test).</summary>
    public static class EventsDebug
    {
        public static string Describe()
        {
            var sb = new StringBuilder("events: ");
            var d = EventsRuntime.LiveDict;
            if (d == null || d.Count == 0) sb.Append("none");
            else
            {
                bool first = true;
                foreach (var kv in d)
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    sb.Append(kv.Key);
                    if (EventsRuntime.Live.TryGetValue(kv.Key, out var info)) sb.Append('(').Append((Net.Time - info.StartTime).ToString("F0")).Append("s #").Append(info.TriggerPeer).Append(')');
                }
            }
            sb.Append(" | pending world ").Append(EventsWorld.PendingCount)
              .Append(" | join ").Append(EventsJoinSync.HasPending ? "pending" : "-")
              .Append(" | cheats ").Append(Net.IsHost ? (EventsConsole.HostPolicyAllows ? "allowed" : "blocked") : (EventsConsole.HostAllowsClientCheats ? "allowed" : "blocked"))
              .Append(" | netgraph ").Append(EventsConsole.NetGraphRequested ? "on" : "off");
            return sb.ToString();
        }
    }
}
