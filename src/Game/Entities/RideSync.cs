using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Rideable denizens: a CL_Handhold on the entity carrying a HandholdModule_FlierSteering (the Abyss moths). While
    /// a player hangs on it, the module's LateUpdate steers the flier (SetTargetPosition / SetLookVector from the
    /// rider's camera and Move input) and the flier's AI movement carries the rider.
    /// <para>Play-test bug: on a client the moth is a puppet: no AI movement runs, the module's steering goes nowhere
    /// and the body follows the host's snapshots, so the client hangs on a moth that never moves ("stuck, like the
    /// turrets").</para>
    /// <para>Fix: like attached ticks, the rider's machine becomes the entity's authority while riding: the local
    /// player grabbing the steering handhold requests authority (granted by the host when the moth is host-owned), the
    /// client then runs the vanilla AI + steering and replicates the pose to everyone; 1.5 s after the last hand let
    /// go the authority goes back to the host. A host rider is vanilla.</para>
    /// </summary>
    public sealed class RideAuthority : MonoBehaviour
    {
        public static int Requests, Granted, Released;

        private EntityNet _net;
        private readonly List<CL_Handhold> _holds = new List<CL_Handhold>();
        private float _lastRide = -100f, _requestedAt = -100f;
        private bool _riding;

        internal static void TryAttach(EntityNet n)
        {
            if (n == null || n.Entity == null || n.GetComponent<RideAuthority>() != null) return;
            List<CL_Handhold> holds = null;
            foreach (var h in n.Entity.GetComponentsInChildren<CL_Handhold>(true))
            {
                if (h == null || h.modules == null) continue;
                foreach (var m in h.modules)
                    if (m is HandholdModule_FlierSteering) { (holds ??= new List<CL_Handhold>()).Add(h); break; }
            }
            if (holds == null) return;
            var r = n.gameObject.AddComponent<RideAuthority>();
            r._net = n;
            r._holds.AddRange(holds);
        }

        private bool LocalRiding()
        {
            for (int i = 0; i < _holds.Count; i++)
            {
                var h = _holds[i];
                if (h != null && h.GetHolding()) return true;   // CL_Handhold.hands only ever holds this machine's hands
            }
            return false;
        }

        private void Update()
        {
            if (!Net.Active || _net == null || !_net.IsRegistered || _net.Entity == null) return;
            bool riding = LocalRiding() && !_net.Entity.dead;
            float now = Time.time;
            if (riding)
            {
                _lastRide = now;
                if (!_riding) CtLog.Info($"[Entities] riding {_net.name} {_net.Id} (authority #{_net.Authority})");
                if (!_net.HasAuthority && now - _requestedAt > 2f)
                {
                    _requestedAt = now;
                    Requests++;
                    Replicator.RequestAuthority(_net.Id);
                }
            }
            else if (_riding) CtLog.Info($"[Entities] stopped riding {_net.name}");
            _riding = riding;

            // a client that simulates the moth gives it back to the host shortly after the ride
            if (Net.IsClient && _net.HasAuthority && now - _lastRide > 1.5f)
            {
                Released++;
                CtLog.Info($"[Entities] {_net.name}: ride over, simulation back to the host");
                Replicator.ReleaseAuthority(_net.Id);
                _lastRide = now;   // do not spam while the release is in flight
            }
        }

        internal void OnAuthorityChanged(byte newPeer)
        {
            if (newPeer == Net.LocalPeer && Net.IsClient) { Granted++; CtLog.Info($"[Entities] {_net.name}: simulated here while riding"); }
        }

        public static string Describe() => $"rides requested {Requests} granted {Granted} released {Released}";
    }
}
