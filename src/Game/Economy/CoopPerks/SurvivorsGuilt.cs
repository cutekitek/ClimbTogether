using System;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    public static class SurvivorsGuilt
    {
        public const float ArmSeconds = 2f;
        public const float FadeSeconds = 1f;
        public const float RespawnDiscount = 0.5f;

        internal static bool LocalIsLastOne(ENT_Player p)
        {
            if (!CoopPerkConfig.Enabled || p == null || Spectator.IsOutOfPlay(p)) return false;
            int others = 0;
            foreach (var peer in Net.Peers)
            {
                if (peer.Id == Net.LocalPeer || !peer.InRun) continue;
                var np = PlayerRegistry.Get(peer.Id);
                if (np == null || np.Alive) return false;
                others++;
            }
            return others > 0;
        }

        internal static bool HostOnlyLivingPlayer(byte peer)
        {
            if (!Net.IsHost || DeathFlow.IsHostDead(peer)) return false;
            var me = PlayerRegistry.Get(peer);
            if (me == null || !me.Alive) return false;
            int others = 0;
            foreach (var p in Net.Peers)
            {
                if (p.Id == peer || !p.InRun) continue;
                others++;
                if (!DeathFlow.IsHostDead(p.Id)) return false;
            }
            return others > 0;
        }

        public static int HostRespawnCost(byte presser, int cost)
        {
            if (!Net.IsHost || cost <= 0 || !CoopPerkConfig.Enabled) return cost;
            if (!CoopPerks.Owns(presser, CoopPerkIds.SurvivorsGuilt) || !HostOnlyLivingPlayer(presser)) return cost;
            return Mathf.CeilToInt(cost * RespawnDiscount);
        }

        public static int LocalRespawnCost(int cost)
        {
            if (cost <= 0 || !CoopPerkConfig.Enabled || !CoopPerks.LocalHas(CoopPerkIds.SurvivorsGuilt)) return cost;
            return LocalIsLastOne(ENT_Player.GetPlayer()) ? Mathf.CeilToInt(cost * RespawnDiscount) : cost;
        }
    }

    [Serializable]
    public class PerkModule_SurvivorsGuilt : CoopPerkModule
    {
        private CoopBuff _buff;
        private float _heldFor;
        private float _fade;
        private bool _active;

        public override void Initialize(Perk p, bool firstTime)
        {
            base.Initialize(p, firstTime);
            _buff = new CoopBuff("ct_guilt", ("addSpeed", 0.5f), ("addClimb", 0.5f), ("addJump", 0.3f), ("addStaminaRegen", 0.5f), ("addGripStrength", 0.5f));
        }

        public override void Update()
        {
            base.Update();
            if (Owner == null || Player == null || _buff == null) return;
            bool last = SurvivorsGuilt.LocalIsLastOne(Player);
            if (!last)
            {
                if (_active) CtLog.Info("[CoopPerks] Survivor's Guilt off: a teammate is back");
                _heldFor = 0f; _fade = 0f; _active = false;
                _buff.Set(Player, 0f);
                return;
            }
            _heldFor += Time.deltaTime;
            if (!_active && _heldFor >= SurvivorsGuilt.ArmSeconds)
            {
                _active = true;
                CtLog.Info("[CoopPerks] Survivor's Guilt on: every teammate is dead");
                Notices.Toast("You're the last one.", NoticeKind.Error);
                Sting(Player);
            }
            if (_active) _fade = Mathf.MoveTowards(_fade, 1f, Time.deltaTime / SurvivorsGuilt.FadeSeconds);
            _buff.Set(Player, _fade);
        }

        private static void Sting(ENT_Player p)
        {
            try
            {
                var h = p.clipHandler;
                if (h == null) return;
                if (h.HasSound("perk:loss")) h.PlaySound("perk:loss");
                else if (h.HasSound("perk:timerhalf")) h.PlaySound("perk:timerhalf");
            }
            catch (Exception e) { CtLog.Debug("[CoopPerks] guilt sting: " + e.Message); }
        }

        public override void OnDestroy(Perk p)
        {
            _buff?.Clear();
            base.OnDestroy(p);
        }

        public override string GetCounterString() => _active ? "ALONE" : "";
    }
}
