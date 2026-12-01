using System;
using BepInEx.Configuration;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy
{
    /// <summary>Host → all: the economy rules in force (income multiplier, player count, computer respawn cost) and the
    /// host-run perk effects. Sent on change and to joining peers.</summary>
    [NetMessage(MsgIds.EconomyBase + 8, HostOnly = true, RateLimit = 10)]
    public struct EconomyStateMsg : INetMessage
    {
        public float Multiplier; public byte Players; public bool RespawnEnabled; public ushort RespawnCost; public string Effects;
        public void Write(BitWriter w)
        {
            w.WriteFloat(Multiplier); w.WriteByte(Players); w.WriteBool(RespawnEnabled); w.WriteVarUInt(RespawnCost);
            w.WriteString(Effects ?? "", 200);
        }
        public void Read(BitReader r)
        {
            Multiplier = r.ReadFloat(); Players = r.ReadByte(); RespawnEnabled = r.ReadBool(); RespawnCost = (ushort)r.ReadVarUInt();
            Effects = r.ReadString(200);
        }
    }

    /// <summary>
    /// Roach income scales with the player count ("[Economy] RoachIncomeScalesWithPlayers", default on, times
    /// "RoachIncomeFactor", default 1).
    /// <para>Run roaches are one shared, host-authoritative pool (<see cref="EconomyModule"/>): every change of the pool
    /// ends up as a vanilla <c>CL_GameManager.AddRoaches(i, false)</c> on the host, either the host's own gameplay or a
    /// client's <see cref="RoachDelta"/> that the host applies with AddRoaches. The multiplier is applied there and only
    /// there, to gains (i &gt; 0): roach deposits in vending-machine slots (the roach pickups' conversion), the Roach
    /// Banker perk, the recycler, recycled save disks (App_SavePage), roaches banked from the inventory at a win
    /// (M_Gamemode.Finish). Spending (negative) is never scaled. A client's AddRoaches is never scaled on the client, so
    /// each gain is multiplied exactly once, with the player count at the moment the host books it (joins and leaves
    /// mid-run take effect for the next gain).</para>
    /// <para>Not scaled: the global (per-save) bank: the win bonus (AddRoaches(.., true)) is each player's own, and
    /// the starting roaches withdrawn from the bank at run start are a transfer. At the end of the run every player banks
    /// the shared pool divided by the multiplier (<see cref="EconomyMath.BankShare"/>), so the save's roach bank gets
    /// what it got before income was multiplied.</para>
    /// </summary>
    internal static class RoachIncome
    {
        private static ConfigEntry<bool> _scale;
        private static ConfigEntry<float> _factor;
        private static float _clientMult = 1f;
        private static byte _clientPlayers = 1;
        private static float _lastLogged = -1f;
        public static int Scaled, ScaledFrom, ScaledTo;

        public static void Bind(ConfigFile cfg)
        {
            _scale = cfg.Bind("Economy", "RoachIncomeScalesWithPlayers", true,
                "Host: every roach income (deposits, Roach Banker, recycler, win bank-out...) is multiplied by the number of players in the session. False = vanilla amounts.");
            _factor = cfg.Bind("Economy", "RoachIncomeFactor", 1f,
                "Host: extra factor on roach income, applied on top of the player scaling (0.1 - 10). 1 = none.");
        }

        public static bool ScalingOn => _scale == null || _scale.Value;
        public static float Factor => _factor != null ? _factor.Value : 1f;

        /// <summary>The multiplier in force: the host computes it, clients show the host's.</summary>
        public static float Multiplier => !Net.Active ? 1f : Net.IsHost ? EconomyMath.Multiplier(Net.PlayerCount, ScalingOn, Factor) : _clientMult;
        public static int Players => !Net.Active ? 1 : Net.IsHost ? Net.PlayerCount : _clientPlayers;
        public static string CurrentMultiplierText => Multiplier.ToString("0.##");

        /// <summary>Host AddRoaches prefix: scale a run-pool gain once.</summary>
        internal static void HostScale(ref int i, bool global)
        {
            if (!Net.IsHost || global || i <= 0) return;
            float m = Multiplier;
            if (m == 1f) return;
            int before = i;
            i = EconomyMath.ApplyIncome(i, m);
            Scaled++; ScaledFrom += before; ScaledTo += i;
            CtLog.Info($"[Economy] roach income {before} x{m:0.##} ({Net.PlayerCount} players) = {i}");
        }

        /// <summary>Client: the displayed value of an own, not yet acknowledged change (the host will scale a gain).</summary>
        internal static int DisplayDelta(int delta) => delta > 0 ? EconomyMath.ApplyIncome(delta, _clientMult) : delta;

        internal static void OnState(EconomyStateMsg m)
        {
            float mult = float.IsNaN(m.Multiplier) ? 1f : Mathf.Clamp(m.Multiplier, EconomyMath.MinFactor, EconomyMath.MaxFactor * NetConst.MaxPlayers);
            if (mult != _clientMult || m.Players != _clientPlayers)
                CtLog.Info($"[Economy] host: roach income multiplier x{mult:0.##} ({m.Players} players)");
            _clientMult = mult; _clientPlayers = m.Players;
        }

        internal static void LogIfChanged()
        {
            float m = Multiplier;
            if (m == _lastLogged) return;
            _lastLogged = m;
            CtLog.Info($"[Economy] roach income multiplier x{m:0.##} ({Players} players, scaling {(ScalingOn ? "on" : "off")}, factor {Factor:0.##})");
        }

        internal static void Reset() { _clientMult = 1f; _clientPlayers = 1; _lastLogged = -1f; }

        /// <summary>Run end (CL_GameManager.MoveRunRoachesIntoBank): bank the player's share of the scaled pool.</summary>
        internal static void BeforeBank()
        {
            if (!Net.Active) return;
            float m = Multiplier;
            int run = CL_GameManager.runRoaches;
            int share = EconomyMath.BankShare(run, m);
            if (share == run) return;
            CtLog.Info($"[Economy] run end: banking {share} of the shared {run} run roaches (income multiplier x{m:0.##})");
            CL_GameManager.runRoaches = share;
        }

        public static string Describe()
            => $"income x{CurrentMultiplierText} ({Players} players{(Net.IsHost ? $", scaling {(ScalingOn ? "on" : "off")}, factor {Factor:0.##}" : "")}) scaled={Scaled} ({ScaledFrom}->{ScaledTo})";
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.MoveRunRoachesIntoBank))]
    internal static class Patch_CL_GameManager_MoveRunRoachesIntoBank
    {
        private static void Prefix() => RoachIncome.BeforeBank();
    }
}
