using System;
using BepInEx.Configuration;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy
{
    [NetMessage(MsgIds.EconomyBase + 8, HostOnly = true, RateLimit = 10)]
    public struct EconomyStateMsg : INetMessage
    {
        public float Multiplier; public byte Players; public bool RespawnEnabled; public ushort RespawnCost;
        public void Write(BitWriter w)
        {
            w.WriteFloat(Multiplier); w.WriteByte(Players); w.WriteBool(RespawnEnabled); w.WriteVarUInt(RespawnCost);
        }
        public void Read(BitReader r)
        {
            Multiplier = r.ReadFloat(); Players = r.ReadByte(); RespawnEnabled = r.ReadBool(); RespawnCost = (ushort)r.ReadVarUInt();
        }
    }

    internal static class RoachIncome
    {
        public static readonly RunSetting Setting = new RunSetting("ct_multiply_roaches", "Multiply roaches",
            "Roach income is multiplied by the number of players.",
            ConfigKeys.Economy, "RoachIncomeScalesWithPlayers",
            "Host: every roach income (deposits, Roach Banker, recycler, win bank-out...) is multiplied by the number of players in the session. False = vanilla amounts. It can also be switched in the run settings before a run starts.");

        private static ConfigEntry<float> _factor;
        private static float _clientMult = 1f;
        private static byte _clientPlayers = 1;
        private static float _lastLogged = -1f;
        public static int Scaled, ScaledFrom, ScaledTo;

        public static void Bind()
        {
            Setting.Bind();
            _factor = ConfigKeys.Bind(ConfigKeys.Economy, "RoachIncomeFactor", 1f,
                "Host: extra factor on roach income, applied on top of the player scaling (0.1 - 10). 1 = none.");
        }

        public static bool ScalingOn => Setting.Enabled;
        public static float Factor => _factor != null ? _factor.Value : 1f;

        public static float Multiplier => !Net.Active ? 1f : Net.IsHost ? EconomyMath.Multiplier(Net.PlayerCount, ScalingOn, Factor) : _clientMult;
        public static int Players => !Net.Active ? 1 : Net.IsHost ? Net.PlayerCount : _clientPlayers;
        public static string CurrentMultiplierText => Multiplier.ToString("0.##");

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

        internal static void BeforeBank()
        {
            if (!Net.Active) return;
            EconomyModule.BeforeBank();
            float m = Multiplier;
            int run = CL_GameManager.runRoaches;
            int share = EconomyMath.BankShare(run, m);
            if (share == run) return;
            CtLog.Info($"[Economy] run end: banking {share} of the shared {run} run roaches (income multiplier x{m:0.##})");
            CL_GameManager.runRoaches = share;
        }

        private static bool _keepSavedBank;

        internal static void LeavingRun(World.SessionConfig config)
        {
            var mode = CL_GameManager.GetBaseGamemode();
            _keepSavedBank = config == null || mode == null || !mode.saveRoaches || config.IronKnuckle || config.Competitive || config.ActiveSettings.Contains("unlimited");
            if (_keepSavedBank) return;
            int run = CL_GameManager.runRoaches, share = EconomyMath.BankShare(run, _clientMult);
            CL_GameManager.runRoaches = share;
            CtLog.Info($"[Economy] left the run: {share} of the shared {run} run roaches are this player's");
        }

        internal static void LeftRun()
        {
            if (!_keepSavedBank) return;
            _keepSavedBank = false;
            var mode = CL_GameManager.GetBaseGamemode();
            CL_GameManager.runRoaches = 0;
            if (mode != null) CL_GameManager.globalRoaches = StatManager.saveData.GetRoachBankByID(mode.GetRoachBankID()).value;
            CtLog.Info($"[Economy] left a run that does not bank roaches: the bank stays at {CL_GameManager.globalRoaches}");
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
