using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Economy
{
    internal static class RoachBank
    {
        private static bool _heldDeposited, _finishing;

        internal static void Reset() { _heldDeposited = _finishing = false; }

        internal static bool AlreadyDeposited => _finishing;

        internal static void Withdrawn(int amount)
        {
            if (!Net.Active || !StartGate.LoadingIn || amount <= 0) return;
            EconomyModule.AddStart(amount);
        }

        internal static void DepositHeld()
        {
            var mode = CL_GameManager.gamemode;
            if (!Net.Active || _heldDeposited || mode == null || !mode.saveRoaches || Inventory.instance == null) return;
            _heldDeposited = true;
            int held = 0;
            foreach (var item in Inventory.instance.GetItemsByTag("roach"))
                if (item.data != null && item.data.Count > 0 && int.TryParse(item.data[0], out int value)) held += value;
            if (held <= 0) return;
            CtLog.Info($"[Economy] run won: {held} carried roaches go to the shared roaches");
            EconomyModule.Deposit(held);
        }

        internal static bool BeginFinish() => _finishing = Net.Active && _heldDeposited;
        internal static void EndFinish() => _finishing = false;
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.WithdrawRoachesFromGlobalBank))]
    internal static class StartingRoachesPatch
    {
        private static void Postfix(int __result) => RoachBank.Withdrawn(__result);
    }

    [HarmonyPatch(typeof(CL_GameManager), "EndGameSequence")]
    internal static class HeldRoachesPatch
    {
        private static void Prefix(bool __0) { if (__0) RoachBank.DepositHeld(); }
    }

    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.Finish))]
    internal static class FinishDepositPatch
    {
        private static void Prefix() => RoachBank.BeginFinish();
        private static void Finalizer() => RoachBank.EndFinish();
    }
}
