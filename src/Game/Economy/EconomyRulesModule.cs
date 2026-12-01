using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Economy
{
    /// <summary>
    /// Session economy rules: roach income scaled by the player count (<see cref="RoachIncome"/>), perks and trinkets
    /// not offered in a session (<see cref="SessionBans"/>), host-run perk effects decided from every player's perks
    /// (<see cref="SharedPerkEffects"/>) and respawning teammates from break-room computers (<see cref="RespawnComputer"/>).
    /// The host broadcasts the rules in force (<see cref="EconomyStateMsg"/>) on change and to joining peers.
    /// </summary>
    public sealed class EconomyRulesModule : CtModule
    {
        public override string Name => "EconomyRules";
        public override int Order => 41;

        private static string _lastSig = "";
        private static float _nextCheck;

        public override void Init()
        {
            var cfg = Plugin.Instance.Config;
            RoachIncome.Bind(cfg);
            RespawnComputer.Bind(cfg);
            SessionBans.Bind(cfg);
            RespawnComputer.Init();
            SharedPerkEffects.Init();
            Net.On<EconomyStateMsg>(OnState);
            Net.On<RespawnedMsg>((m, ctx) => RespawnComputer.OnRespawned(ctx.Sender));
        }

        public override void OnSessionStarted() { Reset(); SharedPerkEffects.Reset(); }
        public override void OnSessionEnded(string reason) { Reset(); SharedPerkEffects.Reset(); }
        public override void OnPeerJoined(NetPeerInfo peer) { _lastSig = ""; _nextCheck = 0f; Perks.Republish(); SharedPerkEffects.OnPeerJoined(); }
        public override void OnPeerLeft(NetPeerInfo peer) { _lastSig = ""; _nextCheck = 0f; RespawnComputer.OnPeerLeft(peer.Id); }

        private static void Reset()
        {
            _lastSig = ""; _nextCheck = 0f;
            RoachIncome.Reset(); RespawnComputer.Reset();
        }

        public override void Update()
        {
            if (!Net.Active) return;
            SessionBans.Tick();
            if (Net.IsHost) SharedPerkEffects.TickHost();
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 1f;
            RoachIncome.LogIfChanged();
            if (!Net.IsHost) return;
            var m = new EconomyStateMsg
            {
                Multiplier = RoachIncome.Multiplier, Players = (byte)Mathf.Clamp(Net.PlayerCount, 0, 255),
                RespawnEnabled = RespawnComputer.Enabled, RespawnCost = (ushort)RespawnComputer.Cost, Effects = SharedPerkEffects.Summary(),
            };
            string sig = $"{m.Multiplier}|{m.Players}|{m.RespawnEnabled}|{m.RespawnCost}|{m.Effects}";
            if (sig == _lastSig) return;
            _lastSig = sig;
            Net.Send(in m, Target.Others, Delivery.Reliable);
        }

        private static void OnState(EconomyStateMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            RoachIncome.OnState(m);
            RespawnComputer.OnState(m.RespawnEnabled, m.RespawnCost);
            SharedPerkEffects.OnState(m.Effects);
        }
    }

    public static class EconomyRulesDebug
    {
        public static string Describe() => RoachIncome.Describe() + "; " + SessionBans.Describe() + "; " + RespawnComputer.Describe();
    }
}
