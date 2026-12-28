using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    public static class StrengthInNumbers
    {
        public const float PerMate = 0.10f;
        public const float Cap = 0.45f;
        public const float FullRange = 16f;
        public const float Range = 40f;
        public const int MatesCounted = 3;
        public const float Interval = 0.25f;
        public const float Ease = 0.5f;

        private struct Member { public byte Peer; public Vector3 Pos; public float Eval; }

        private static readonly List<Member> _members = new List<Member>();
        private static readonly List<float> _weights = new List<float>();
        private static readonly CoopBuff _buff = new CoopBuff("ct_sin", ("addSpeed", 1f), ("addClimb", 1f), ("addJump", 1f), ("addStaminaRegen", 1f));
        private static float _target, _applied, _next;

        public static float Applied => _applied;
        public static float Target => _target;

        public static float Falloff(float d)
        {
            if (d <= FullRange) return 1f;
            if (d >= Range) return 0f;
            return 1f - (d - FullRange) / (Range - FullRange);
        }

        internal static void Tick()
        {
            var p = ENT_Player.GetPlayer();
            if (Time.time >= _next)
            {
                _next = Time.time + Interval;
                _target = Compute(p);
            }
            _applied = Mathf.MoveTowards(_applied, _target, Time.deltaTime * Cap / Ease);
            if (Mathf.Abs(_applied - _target) < 0.0005f) _applied = _target;
            _buff.Set(p, _applied);
            SinVignette.Set(_applied);
        }

        internal static void Reset()
        {
            _buff.Clear();
            SinVignette.Clear();
            _target = _applied = 0f;
            _members.Clear();
        }

        private static float Compute(ENT_Player p)
        {
            if (!CoopPerkConfig.Enabled || p == null || Spectator.IsOutOfPlay(p)) return 0f;
            var asset = CoopPerks.Asset(CoopPerkIds.StrengthInNumbers);
            _members.Clear();
            byte me = Net.LocalPeer;
            float myEval = 0f;
            var mine = p.perks != null ? p.GetPerk(CoopPerkIds.StrengthInNumbers) : null;
            if (mine != null) myEval = Mathf.Max(1f, mine.GetStackEvaluationMultiplier());
            Vector3 myPos = p.transform.position;
            _members.Add(new Member { Peer = me, Pos = myPos, Eval = myEval });
            foreach (var np in PlayerRegistry.InRun)
            {
                if (np == null || np.IsLocal || np.Peer == me || !np.Alive) continue;
                if (RemotePlayers.All.TryGetValue(np.Peer, out var rp) && rp.HasState && (rp.Current.Has(PoseFlags.Dead) || rp.Current.Has(PoseFlags.Spectating))) continue;
                int stacks = Perks.RemoteStack(np.Peer, CoopPerkIds.StrengthInNumbers);
                _members.Add(new Member { Peer = np.Peer, Pos = np.Position, Eval = stacks > 0 ? CoopPerks.StackEval(asset, stacks) : 0f });
            }
            float total = 0f;
            for (int c = 0; c < _members.Count; c++)
            {
                var carrier = _members[c];
                if (carrier.Eval <= 0f) continue;
                float reach = carrier.Peer == me ? 1f : Falloff(Vector3.Distance(carrier.Pos, myPos));
                if (reach <= 0f) continue;
                _weights.Clear();
                for (int t = 0; t < _members.Count; t++)
                {
                    if (t == c) continue;
                    float w = Falloff(Vector3.Distance(carrier.Pos, _members[t].Pos));
                    if (w > 0f) _weights.Add(w);
                }
                _weights.Sort((a, b) => b.CompareTo(a));
                float sum = 0f;
                for (int i = 0; i < _weights.Count && i < MatesCounted; i++) sum += _weights[i];
                total += PerMate * carrier.Eval * sum * reach;
            }
            return Mathf.Min(Cap, total);
        }

        public static string Describe() => $"strength in numbers target {_target:0.000} applied {_applied:0.000} | {SinVignette.Describe()}";
    }

    [Serializable]
    public class PerkModule_StrengthInNumbers : CoopPerkModule
    {
        public override string GetCounterString()
        {
            float b = StrengthInNumbers.Applied;
            return b > 0.005f ? "+" + Mathf.RoundToInt(b * 100f) + "%" : "";
        }
    }
}
