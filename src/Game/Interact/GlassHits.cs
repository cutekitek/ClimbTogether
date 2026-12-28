using System;
using System.Collections.Generic;
using ClimbTogether.Game.Entities;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class GlassHits
    {
        public const float MaxHitDistance = 60f;

        private static readonly Dictionary<int, NetId> _ids = new Dictionary<int, NetId>();
        private static readonly PendingStates<GlassStateMsg> _pending = new PendingStates<GlassStateMsg>("GlassHits", ApplyState);
        private static readonly AccessTools.FieldRef<FX_Glass, bool> HasShattered = AccessTools.FieldRefAccess<FX_Glass, bool>("hasShattered");
        private static readonly AccessTools.FieldRef<FX_Glass, uint[]> Regions = AccessTools.FieldRefAccess<FX_Glass, uint[]>("shatteredRegionsStaging");
        private static FX_Glass _runInto;
        public static int Sent, Applied, Rejected, StatesSent, StatesApplied;

        public static void Init()
        {
            Net.On<GlassHitMsg>(OnMsg);
            Net.On<GlassStateMsg>(OnState);
        }

        public static void Reset() { _ids.Clear(); _pending.Clear(); _runInto = null; }

        internal static void OnLevelIndexed() => _pending.ApplyResolvable();
        internal static void OnLevelForgotten(ushort level) => _pending.ForgetLevel(level);

        internal static void SendLevel(byte peer, ushort level)
        {
            if (!LevelSpace.TryGetLevel(level, out var root)) return;
            foreach (var g in root.GetComponentsInChildren<FX_Glass>(true))
            {
                var regions = Regions(g);
                if (regions == null || (g.health >= g.maxHealth && Array.TrueForAll(regions, r => r == 0u)) || !TryGetId(g, out var id)) continue;
                Net.Send(new GlassStateMsg { Id = id, Health = g.health, Regions = (uint[])regions.Clone() }, Target.ToPeer(peer));
                StatesSent++;
            }
        }

        private static void OnState(GlassStateMsg m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost) return;
            _pending.Receive(m.Id, m);
        }

        private static void ApplyState(NetId id, GlassStateMsg m, Transform t)
        {
            var g = t.GetComponent<FX_Glass>();
            if (g == null) return;
            var bytes = new byte[m.Regions.Length * sizeof(uint)];
            Buffer.BlockCopy(m.Regions, 0, bytes, 0, bytes.Length);
            string state = m.Health + ":" + Convert.ToBase64String(bytes);
            if (Regions(g) == null) g.startingState = state;
            else g.SetState(state);
            if (m.Health <= 0f) g.gameObject.layer = DarkMachineFunctions.FirstOneBit((uint)(int)g.noHealthLayer);
            StatesApplied++;
        }

        private static bool TryGetId(FX_Glass g, out NetId id)
        {
            id = NetId.None;
            if (g == null) return false;
            int key = g.GetInstanceID();
            if (_ids.TryGetValue(key, out id)) return id.IsStatic;
            if (!StaticIds.TryGet(g.transform, out id) || !id.IsStatic) return false;
            if (g.GetComponentInParent<GameEntity>() != null) id = NetId.None;
            _ids[key] = id;
            return id.IsStatic;
        }

        internal static void BeforeDamage(FX_Glass g, Damageable.DamageInfo info)
        {
            if (!Net.Active || Breakables.Disabled || Net.Suppressed || g == null || info == null) return;
            var lp = ENT_Player.GetPlayer();
            bool own = lp != null && info.sourceEntity != null && info.sourceEntity == (GameEntity)lp;
            if (!own && !Explosions.ForwardingOwned) return;
            Send(g, info);
        }

        internal static void BeginUpdate(FX_Glass g) => _runInto = Net.Active && !HasShattered(g) ? g : null;
        internal static void EndUpdate() => _runInto = null;

        internal static void AfterDamage(FX_Glass g, Damageable.DamageInfo info, float healthBefore)
        {
            if (_runInto == null || _runInto != g || Breakables.Disabled || Net.Suppressed || g.health >= healthBefore) return;
            Send(g, info);
        }

        private static void Send(FX_Glass g, Damageable.DamageInfo info)
        {
            if (!TryGetId(g, out var id)) return;
            var msg = new GlassHitMsg { Hit = DamageWire.From(id, -1, info), Peer = Net.LocalPeer };
            Net.Send(msg, Net.IsHost ? Target.Others : Target.Host, Delivery.Reliable);
            Sent++;
        }

        private static void OnMsg(GlassHitMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var g = InteractScope.Resolve<FX_Glass>(m.Hit.Id);
            if (g == null) { Rejected++; return; }
            byte who = ctx.FromHost ? m.Peer : ctx.Sender;
            var p = PlayerRegistry.Get(who);
            if (Net.IsHost)
            {
                if (p == null || !p.Alive || !(m.Hit.Amount >= 0f) || m.Hit.Amount > 500f
                    || Vector3.Distance(p.Position, g.transform.position) > MaxHitDistance) { Rejected++; return; }
                m.Peer = ctx.Sender;
                Net.Send(m, Target.AllExcept(ctx.Sender), Delivery.Reliable);
            }
            else if (!ctx.FromHost) return;
            var info = DamageWire.ToInfo(m.Hit, p?.Entity);
            try
            {
                using (Net.Suppress()) g.Damage(info);
                Applied++;
            }
            catch (Exception e) { CtLog.Debug("[GlassHits] apply: " + e.Message); }
        }

        public static string Describe() => $"glass hits sent={Sent} applied={Applied} rejected={Rejected} states sent={StatesSent} applied={StatesApplied}";
    }

    [NetMessage(MsgIds.InteractBase + 7, RateLimit = 40)]
    public struct GlassHitMsg : INetMessage
    {
        public DamageRequestMsg Hit; public byte Peer;
        public void Write(BitWriter w) { Hit.Write(w); w.WriteByte(Peer); }
        public void Read(BitReader r) { Hit = default; Hit.Read(r); Peer = r.ReadByte(); }
    }

    [NetMessage(MsgIds.InteractBase + 8, HostOnly = true)]
    public struct GlassStateMsg : INetMessage
    {
        public const int RegionWords = 16;
        public NetId Id; public float Health; public uint[] Regions;

        public void Write(BitWriter w)
        {
            w.WriteNetId(Id); w.WriteFloat(Health);
            for (int i = 0; i < RegionWords; i++) w.WriteUInt(i < Regions.Length ? Regions[i] : 0u);
        }

        public void Read(BitReader r)
        {
            Id = r.ReadNetId(); Health = r.ReadFloat();
            Regions = new uint[RegionWords];
            for (int i = 0; i < RegionWords; i++) Regions[i] = r.ReadUInt();
        }
    }

    [HarmonyPatch(typeof(FX_Glass), nameof(FX_Glass.Damage), new[] { typeof(Damageable.DamageInfo) })]
    internal static class Patch_FX_Glass_Damage
    {
        private static void Prefix(FX_Glass __instance, Damageable.DamageInfo __0, out float __state)
        {
            __state = __instance.health;
            try { GlassHits.BeforeDamage(__instance, __0); }
            catch (Exception e) { CtLog.Debug("[GlassHits] damage prefix: " + e.Message); }
        }

        private static void Postfix(FX_Glass __instance, Damageable.DamageInfo __0, float __state) => GlassHits.AfterDamage(__instance, __0, __state);
    }

    [HarmonyPatch(typeof(FX_Glass), "Update")]
    internal static class Patch_FX_Glass_Update
    {
        private static void Prefix(FX_Glass __instance) => GlassHits.BeginUpdate(__instance);
        private static void Finalizer() => GlassHits.EndUpdate();
    }
}
