using System.Collections.Generic;
using ClimbTogether.Networking;
using SaveState = CL_SaveManager.SaveState;

namespace ClimbTogether.Game.Players
{
    internal static class TeamDisks
    {
        private const int MaxShown = 64;

        internal static bool IsDisk(SaveState s) => s != null && s.type == SaveState.SaveType.disk;

        internal static List<SaveState> All => CL_SaveManager.saveStates.FindAll(IsDisk);

        internal static int Total => Count(CL_SaveManager.saveStates);

        internal static SaveState Newest => CL_SaveManager.GetMostRecentSaveStateByType(SaveState.SaveType.disk, false);

        internal static SaveState Find(string computer) => CL_SaveManager.saveStates.Find(s => IsDisk(s) && s.id == computer);

        internal static int Count(List<SaveState> states)
        {
            int n = 0;
            if (states != null) foreach (var s in states) if (IsDisk(s) && s.amount > 0) n += s.amount;
            return n;
        }

        internal static void Clear() => CL_SaveManager.saveStates.RemoveAll(IsDisk);

        internal static void Take(SaveState disk, int amount)
        {
            disk.amount -= amount;
            if (disk.amount <= 0) CL_SaveManager.saveStates.Remove(disk);
        }

        internal static SaveState Shown(string computer, int amount, float travel) => new SaveState
        {
            id = computer, flag = "disk", type = SaveState.SaveType.disk, amount = amount, playerTravelDistance = travel,
        };

        internal static byte[] Pack()
        {
            var w = new BitWriter(256);
            var disks = All;
            int n = disks.Count < MaxShown ? disks.Count : MaxShown;
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) { w.WriteString(disks[i].id ?? "", 96); w.WriteVarInt(disks[i].amount); w.WriteFloat(disks[i].playerTravelDistance); }
            return w.ToArray();
        }

        internal static void Apply(byte[] data)
        {
            var r = new BitReader(data);
            uint n = r.ReadVarUInt();
            if (n > MaxShown) return;
            var shown = new List<SaveState>();
            for (uint i = 0; i < n && !r.Overflow; i++) shown.Add(Shown(r.ReadString(96), r.ReadVarInt(), r.ReadFloat()));
            if (r.Overflow) return;
            Clear();
            CL_SaveManager.saveStates.AddRange(shown);
        }
    }
}
