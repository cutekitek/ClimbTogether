using System;
using System.Collections.Generic;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class Devices
    {
        internal static readonly AccessTools.FieldRef<ENV_VendingMachine, bool> HasGenerated = AccessTools.FieldRefAccess<ENV_VendingMachine, bool>("hasGenerated");
        internal static readonly AccessTools.FieldRef<ENV_VendingMachine, bool> Dead = AccessTools.FieldRefAccess<ENV_VendingMachine, bool>("dead");

        private static readonly PendingStates<(DeviceKind kind, string json)> _pendingStates = new PendingStates<(DeviceKind kind, string json)>("Devices", (id, s, t) => Apply(t, s.kind, s.json));
        private static readonly List<(byte peer, ushort level, float time)> _requests = new List<(byte, ushort, float)>();
        private static readonly Dictionary<ushort, float> _hostIndexed = new Dictionary<ushort, float>();
        private static readonly Dictionary<ushort, List<(NetId id, DeviceKind kind, MonoBehaviour dev)>> _byLevel = new Dictionary<ushort, List<(NetId, DeviceKind, MonoBehaviour)>>();
        private static readonly AccessTools.FieldRef<ENV_VendingMachine, List<ENV_VendingMachine.Purchase>> CurrentStock = AccessTools.FieldRefAccess<ENV_VendingMachine, List<ENV_VendingMachine.Purchase>>("currentList");
        private static float _nextHostTick;
        public static int StatesSent, StatesApplied, Actions;
        private const int MaxJoinStates = 4096;

        public static void Init()
        {
            Net.On<DeviceState>(OnState);
            Net.On<DeviceAction>(OnAction);
        }

        public static void Reset() { _pendingStates.Clear(); _requests.Clear(); _hostIndexed.Clear(); _byLevel.Clear(); }

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active) return;
            _byLevel.Remove(level);
            if (Net.IsHost && root != null)
            {
                var ml = root.GetComponent<M_Level>();
                if (ml == null || ml.GetLevelSeed() != 0) RollVendors(root);
                _hostIndexed[level] = Time.time;
            }
            _pendingStates.ApplyResolvable();
        }

        internal static void RollVendors(Transform root, bool again = false)
        {
            if (!Net.IsHost || root == null) return;
            foreach (var vm in root.GetComponentsInChildren<ENV_VendingMachine>(true))
            {
                if (!vm.randomGeneration || (HasGenerated(vm) && !again)) continue;
                HasGenerated(vm) = false;
                try { vm.Start(); }
                catch (Exception e) { CtLog.Warn("[Devices] vendor roll: " + e.Message); }
            }
        }

        internal static void RollWithSavedSeed(M_Level level, int seed)
        {
            if (!Net.IsHost || level == null || level.GetLevelSeed() == seed) return;
            WorldAccess.ML_levelSeed(level) = seed;
            RollVendors(level.transform, true);
        }

        internal static void QueueLevel(byte peer, ushort level)
        {
            if (_requests.Count < 64) _requests.Add((peer, level, Time.time));
        }

        public static void OnLevelForgotten(ushort level) { _hostIndexed.Remove(level); _byLevel.Remove(level); _pendingStates.ForgetLevel(level); }

        private static List<(NetId id, DeviceKind kind, MonoBehaviour dev)> DevicesOf(ushort level, Transform root)
        {
            if (_byLevel.TryGetValue(level, out var list)) return list;
            list = new List<(NetId, DeviceKind, MonoBehaviour)>(DevicesIn(root));
            _byLevel[level] = list;
            return list;
        }


        private static IEnumerable<(NetId id, DeviceKind kind, MonoBehaviour dev)> DevicesIn(Transform root)
        {
            foreach (var vm in root.GetComponentsInChildren<ENV_VendingMachine>(true))
                if (StaticIds.TryGet(vm.transform, out var id)) yield return (id, DeviceKind.Vending, vm);
            foreach (var rv in root.GetComponentsInChildren<ENV_RationVendor>(true))
                if (StaticIds.TryGet(rv.transform, out var id)) yield return (id, DeviceKind.RationVendor, rv);
        }

        internal static bool Rolled(ENV_VendingMachine vm) => vm != null && (HasGenerated(vm) || !vm.randomGeneration);

        private static bool Ready(MonoBehaviour dev) => !(dev is ENV_VendingMachine vm) || Rolled(vm);

        private static string StateOf(MonoBehaviour dev)
        {
            try
            {
                if (dev is ENV_VendingMachine vm) return Rolled(vm) ? vm.GetSaveInfo().data : null;
                if (dev is ENV_RationVendor rv) return rv.door != null ? rv.GetSaveInfo().data : null;
            }
            catch (Exception e) { CtLog.Debug("[Devices] state: " + e.Message); }
            return null;
        }

        internal static void TickHost()
        {
            if (!Net.IsHost || (_hostIndexed.Count == 0 && _requests.Count == 0) || Time.time < _nextHostTick) return;
            _nextHostTick = Time.time + 0.25f;
            if (_hostIndexed.Count > 0)
            {
                List<ushort> done = null;
                foreach (var kv in _hostIndexed)
                {
                    if (Time.time - kv.Value < 0.5f) continue;
                    if (SendLevel(kv.Key, Target.Others, Time.time - kv.Value > 10f)) (done ?? (done = new List<ushort>())).Add(kv.Key);
                }
                if (done != null) foreach (var l in done) _hostIndexed.Remove(l);
            }
            for (int i = _requests.Count - 1; i >= 0; i--)
            {
                var (peer, level, t) = _requests[i];
                if (Net.GetPeer(peer) == null) { _requests.RemoveAt(i); continue; }
                if (SendLevel(level, Target.ToPeer(peer), Time.time - t > 10f)) _requests.RemoveAt(i);
            }
        }

        private static bool SendLevel(ushort level, Target target, bool force)
        {
            if (!LevelSpace.TryGetLevel(level, out var root) || root == null) return force;
            var list = DevicesOf(level, root);
            if (!force)             foreach (var d in list) if (d.dev != null && !Ready(d.dev)) return false;
            foreach (var (id, kind, dev) in list)
            {
                if (dev == null) continue;
                string json = StateOf(dev);
                if (json == null) continue;
                Net.Send(new DeviceState { Id = id, Kind = kind, Json = json }, target);
                StatesSent++;
            }
            return true;
        }

        internal static void Broadcast(MonoBehaviour dev, DeviceKind kind)
        {
            if (!Net.IsHost || dev == null || !StaticIds.TryGet(dev.transform, out var id)) return;
            string json = StateOf(dev);
            if (json == null) return;
            Net.Send(new DeviceState { Id = id, Kind = kind, Json = json }, Target.Others);
            StatesSent++;
        }

        internal static void WriteAllStates(BitWriter w)
        {
            var all = new List<(NetId, DeviceKind, string)>();
            foreach (var lvl in LevelSpace.Levels)
            {
                if (lvl.Value == null) continue;
                foreach (var (id, kind, dev) in DevicesOf(lvl.Key, lvl.Value))
                {
                    if (dev == null) continue;
                    var json = StateOf(dev);
                    if (json != null) all.Add((id, kind, json));
                }
            }
            int n = Math.Min(all.Count, MaxJoinStates);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) { all[i].Item1.Write(w); w.WriteByte((byte)all[i].Item2); w.WriteJson(all[i].Item3); }
        }

        internal static void ReadAllStates(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > MaxJoinStates) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var id = NetId.Read(r); var kind = (DeviceKind)r.ReadByte(); var json = r.ReadJson();
                if (!r.Overflow) _pendingStates.Add(id, (kind, json));
            }
            _pendingStates.ApplyResolvable();
        }


        private static void OnState(DeviceState m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            _pendingStates.Receive(m.Id, (m.Kind, m.Json));
        }

        private static void Apply(Transform t, DeviceKind kind, string json)
        {
            using (Net.Suppress())
            {
                try
                {
                    if (kind == DeviceKind.Vending)
                    {
                        var vm = t.GetComponent<ENV_VendingMachine>();
                        if (vm == null) return;
                        var data = JsonUtility.FromJson<ENV_VendingMachine.VendorSaveData>(json);
                        if (data == null) return;
                        if (data.isDead && Dead(vm)) data.isDead = false;
                        RestoreStock(vm);
                        vm.SetSaveInfo(new SaveableInfo { id = vm.vendorId, data = JsonUtility.ToJson(data) }, null);
                    }
                    else if (kind == DeviceKind.RationVendor)
                    {
                        var rv = t.GetComponent<ENV_RationVendor>();
                        if (rv != null) rv.SetSaveInfo(new SaveableInfo { id = rv.saveId, data = json }, null);
                    }
                    StatesApplied++;
                }
                catch (Exception e) { CtLog.Warn("[Devices] apply state: " + e.Message); }
            }
        }


        private static void RestoreStock(ENV_VendingMachine vm)
        {
            vm.Initialize();
            var current = CurrentStock(vm);
            var full = vm.purchaseSpawntable != null ? vm.purchaseSpawntable.purchaseList : vm.purchaseList;
            if (current == null || full == null) return;
            foreach (var p in full)
                if (p != null && !current.Contains(p)) current.Add(p);
        }

        internal static bool BeforeBuy(ENV_VendingMachine vm, int i, bool force)
        {
            if (!Net.IsClient) return true;
            if (force || InteractScope.ClientWorldEffectsBlocked) return false;
            if (StaticIds.TryGet(vm.transform, out var id))
                Net.Send(new DeviceAction { Id = id, Kind = DeviceActionKind.VendBuy, Arg = i }, Target.Host);
            return false;
        }

        internal static bool BeforeVendorKill(ENV_VendingMachine vm, string type)
        {
            if (!Net.IsClient) return true;
            if (!InteractScope.ClientWorldEffectsBlocked && type != null && type.Contains("explosion") && !Dead(vm) && StaticIds.TryGet(vm.transform, out var id))
                Net.Send(new DeviceAction { Id = id, Kind = DeviceActionKind.VendKill }, Target.Host);
            return false;
        }

        private static void OnAction(DeviceAction m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var vm = InteractScope.Resolve<ENV_VendingMachine>(m.Id);
            if (vm == null) return;
            Actions++;
            switch (m.Kind)
            {
                case DeviceActionKind.VendBuy:
                    if (vm.buttons == null || m.Arg < 0 || m.Arg >= vm.buttons.Length) return;
                    if (!InteractScope.InRange(ctx.Sender, vm.transform.position, 10f)) return;
                    vm.Buy(m.Arg, false, false);
                    break;
                case DeviceActionKind.VendKill:
                    if (Dead(vm) || !InteractScope.InRange(ctx.Sender, vm.transform.position, 80f)) return;
                    vm.Kill("explosion");
                    break;
            }
        }

        public static string Describe() => $"devices sent={StatesSent} applied={StatesApplied} pending={_pendingStates.Count} req={_requests.Count} actions={Actions}";
    }
}
