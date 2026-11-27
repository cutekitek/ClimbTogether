using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Economy devices. Stock and state come from the host via the game's own SaveableObject format
    /// (ENV_VendingMachine / ENV_RationVendor GetSaveInfo/SetSaveInfo), sent when a client indexes a level, after
    /// every host purchase/kill, and in the join ledger. Purchases execute on the host only (spawns are replicated by
    /// runtime-spawn adoption, roach costs hit the shared pool). Spawning device code (printer, recycler, barterer,
    /// roach trader stock, disk vendor) is skipped on clients. The artifact altar rolls per player (ArtifactAltar.cs).
    /// </summary>
    public static class Devices
    {
        internal static readonly AccessTools.FieldRef<ENV_VendingMachine, bool> HasGenerated = AccessTools.FieldRefAccess<ENV_VendingMachine, bool>("hasGenerated");
        internal static readonly AccessTools.FieldRef<ENV_VendingMachine, bool> Dead = AccessTools.FieldRefAccess<ENV_VendingMachine, bool>("dead");

        private static readonly Dictionary<NetId, (DeviceKind kind, string json)> _pendingStates = new Dictionary<NetId, (DeviceKind, string)>();
        private static readonly List<(byte peer, ushort level, float time)> _requests = new List<(byte, ushort, float)>();
        private static readonly Dictionary<ushort, float> _hostIndexed = new Dictionary<ushort, float>();
        public static int StatesSent, StatesApplied, Actions;

        public static void Init()
        {
            Net.On<DeviceState>(OnState);
            Net.On<DeviceStateRequest>((m, ctx) => { if (Net.IsHost && !ctx.IsLocal && _requests.Count < 64) _requests.Add((ctx.Sender, m.Level, Time.time)); });
            Net.On<DeviceAction>(OnAction);
        }

        public static void Reset() { _pendingStates.Clear(); _requests.Clear(); _hostIndexed.Clear(); }

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active) return;
            if (Net.IsHost) _hostIndexed[level] = Time.time;      // broadcast once vendors generated their stock
            else Net.Send(new DeviceStateRequest { Level = level }, Target.Host);
            ApplyPending();
        }

        public static void OnLevelForgotten(ushort level) => _hostIndexed.Remove(level);

        // ---------------- host: state out ----------------

        private static IEnumerable<(NetId id, DeviceKind kind, MonoBehaviour dev)> DevicesIn(Transform root)
        {
            foreach (var vm in root.GetComponentsInChildren<ENV_VendingMachine>(true))
                if (StaticIds.TryGet(vm.transform, out var id)) yield return (id, DeviceKind.Vending, vm);
            foreach (var rv in root.GetComponentsInChildren<ENV_RationVendor>(true))
                if (StaticIds.TryGet(rv.transform, out var id)) yield return (id, DeviceKind.RationVendor, rv);
        }

        private static bool Ready(MonoBehaviour dev) => !(dev is ENV_VendingMachine vm) || HasGenerated(vm);

        private static string StateOf(MonoBehaviour dev)
        {
            try
            {
                if (dev is ENV_VendingMachine vm) return HasGenerated(vm) ? vm.GetSaveInfo().data : null;
                if (dev is ENV_RationVendor rv) return rv.door != null ? rv.GetSaveInfo().data : null;
            }
            catch (Exception e) { CtLog.Debug("[Devices] state: " + e.Message); }
            return null;
        }

        internal static void TickHost()
        {
            if (!Net.IsHost) return;
            // levels the host indexed: broadcast once all vendors generated (Start ran)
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

        /// <summary>Sends every device state of a level. False if some device is not ready yet (retry), unless forced.</summary>
        private static bool SendLevel(ushort level, Target target, bool force)
        {
            if (!LevelSpace.TryGetLevel(level, out var root)) return force;
            var list = new List<(NetId, DeviceKind, MonoBehaviour)>(DevicesIn(root));
            if (!force) foreach (var d in list) if (!Ready(d.Item3)) return false;
            foreach (var (id, kind, dev) in list)
            {
                string json = StateOf(dev);
                if (json == null) continue;
                Net.Send(new DeviceState { Id = id, Kind = kind, Json = json }, target);
                StatesSent++;
            }
            return true;
        }

        /// <summary>Host: a device changed (purchase, kill): push its state to everyone.</summary>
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
                foreach (var (id, kind, dev) in DevicesIn(lvl.Value))
                {
                    var json = StateOf(dev);
                    if (json != null) all.Add((id, kind, json));
                }
            }
            w.WriteVarUInt((uint)all.Count);
            foreach (var (id, kind, json) in all) { id.Write(w); w.WriteByte((byte)kind); w.WriteJson(json); }
        }

        internal static void ReadAllStates(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 4096) return;
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var id = NetId.Read(r); var kind = (DeviceKind)r.ReadByte(); var json = r.ReadJson();
                if (!r.Overflow) _pendingStates[id] = (kind, json);
            }
            ApplyPending();
        }

        // ---------------- client: state in ----------------

        private static void OnState(DeviceState m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            _pendingStates[m.Id] = (m.Kind, m.Json);
            ApplyPending();
        }

        private static void ApplyPending()
        {
            if (_pendingStates.Count == 0) return;
            List<NetId> done = null;
            foreach (var kv in _pendingStates)
            {
                if (!StaticIds.TryResolve(kv.Key, out var t) || t == null) continue;
                Apply(t, kv.Value.kind, kv.Value.json);
                (done ?? (done = new List<NetId>())).Add(kv.Key);
            }
            if (done != null) foreach (var id in done) _pendingStates.Remove(id);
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
                        if (data.isDead && Dead(vm)) data.isDead = false;   // SetSaveInfo re-fires onDestroy otherwise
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

        // ---------------- actions ----------------

        /// <summary>ENV_VendingMachine.Buy prefix. True = run vanilla.</summary>
        internal static bool BeforeBuy(ENV_VendingMachine vm, int i, bool force)
        {
            if (!Net.IsClient) return true;
            if (force || InteractScope.ClientWorldEffectsBlocked) return false;      // host buys; we only see the result
            if (StaticIds.TryGet(vm.transform, out var id))
                Net.Send(new DeviceAction { Id = id, Kind = DeviceActionKind.VendBuy, Arg = i }, Target.Host);
            return false;
        }

        /// <summary>ENV_VendingMachine.Damage / Kill prefix on clients: the host decides. True = run vanilla.</summary>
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
                    vm.Buy(m.Arg, false, false);                 // postfix broadcasts the new state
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
