using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Handhold world state: breakable holds breaking, piton hammering / loosening / breaking, and runtime pitons
    /// (dynamic spawn kind Piton) so other players can grab them. Per-hand effects (icy slip, damage holds, grip) stay
    /// local to whoever holds the handhold; only the resulting world change is replicated. Remote avatars never call
    /// CL_Handhold.Interact, so hold timers only run on the holder's machine and the first peer to break a hold
    /// reports it (host validates existence, applies, relays, records it in the join ledger).
    /// </summary>
    public static class Handholds
    {
        internal static readonly AccessTools.FieldRef<CL_Handhold, float> OffsetAmount = AccessTools.FieldRefAccess<CL_Handhold, float>("offsetAmount");
        internal static readonly AccessTools.FieldRef<CL_Handhold, bool> InUse = AccessTools.FieldRefAccess<CL_Handhold, bool>("inUse");
        internal static readonly AccessTools.FieldRef<CL_Handhold, bool> SkipFixedUpdate = AccessTools.FieldRefAccess<CL_Handhold, bool>("skipFixedUpdate");
        internal static readonly AccessTools.FieldRef<HandItem_Piton, RaycastHit> PitonHitInfo = AccessTools.FieldRefAccess<HandItem_Piton, RaycastHit>("hit");

        public static int Breaks, Hammers, PitonsPlaced, PitonsReceived;

        public static void Init()
        {
            Net.On<HandholdEvent>(OnEvent);
            Net.On<HandholdHammer>(OnHammer);
            NetSpawner.RegisterKind(SpawnKinds.Piton, PitonFactory);
        }

        // ---------------- break ----------------

        internal static void AfterBreak(CL_Handhold_Breakable hh)
        {
            if (!Net.Active || Net.Suppressed) return;
            if (!InteractScope.TryGetId(hh, out var id)) return;
            Breaks++;
            Report(new HandholdEvent { Id = id, Kind = HandholdEventKind.Break }, hh.hideOnBreak);
        }

        /// <summary>CL_Handhold.FixedUpdate prefix: does this tick break the piton?</summary>
        internal static bool WillPitonBreak(CL_Handhold hh)
            => Net.Active && !hh.secure && InUse(hh) && !SkipFixedUpdate(hh) && hh.secureAmount < 0f;

        internal static void AfterPitonBreak(CL_Handhold hh, NetId id)
        {
            if (id.IsNone || Net.Suppressed) return;
            Breaks++;
            Report(new HandholdEvent { Id = id, Kind = HandholdEventKind.PitonBreak }, true);
        }

        private static void Report(HandholdEvent ev, bool permanent)
        {
            if (Net.IsHost)
            {
                if (permanent) Ledger.Record(ev.Id, LedgerKind.HandholdBroken);
                Net.Send(ev, Target.Others);
                if (ev.Kind == HandholdEventKind.PitonBreak && ev.Id.IsDynamic) NetSpawner.Despawn(ev.Id);
            }
            else Net.Send(ev, Target.Host);
        }

        private static void OnEvent(HandholdEvent m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!Net.IsHost && !ctx.FromHost) return;
            var hh = InteractScope.Resolve<CL_Handhold>(m.Id);
            if (Net.IsHost)
            {
                if (hh == null) return;                    // unknown / already gone: nothing to relay
                bool permanent = m.Kind == HandholdEventKind.PitonBreak || (hh is CL_Handhold_Breakable b && b.hideOnBreak);
                Apply(hh, m.Kind);
                if (permanent) Ledger.Record(m.Id, LedgerKind.HandholdBroken);
                Net.Send(m, Target.AllExcept(ctx.Sender));
                if (m.Kind == HandholdEventKind.PitonBreak && m.Id.IsDynamic) NetSpawner.Despawn(m.Id);
                return;
            }
            if (hh == null) { if (m.Id.IsStatic) Ledger.ApplyLater(m.Id, LedgerKind.HandholdBroken); return; }
            Apply(hh, m.Kind);
        }

        private static void Apply(CL_Handhold hh, HandholdEventKind kind)
        {
            using (Net.Suppress())
            {
                try
                {
                    if (kind == HandholdEventKind.Break && hh is CL_Handhold_Breakable b)
                    {
                        if (b.gameObject.activeSelf) b.Break();
                    }
                    else
                    {
                        if (hh.breakObject != null) UnityEngine.Object.Instantiate(hh.breakObject, hh.transform.position, hh.transform.rotation);
                        hh.ForceDropHands();
                        UnityEngine.Object.Destroy(hh.gameObject);
                    }
                }
                catch (Exception e) { CtLog.Warn("[Handholds] apply: " + e.Message); }
            }
        }

        /// <summary>Join ledger: the handhold is already broken (no sound / effects).</summary>
        internal static void ApplyBrokenSilently(Transform t)
        {
            var hh = t.GetComponent<CL_Handhold>();
            if (hh == null) { t.gameObject.SetActive(false); return; }
            hh.ForceDropHands();
            if (hh is CL_Handhold_Breakable b && !b.hideOnBreak) return;   // slip-only breakables have no lasting state
            t.gameObject.SetActive(false);
        }

        // ---------------- hammer / loosen ----------------

        internal static void AfterHammer(CL_Handhold hh, float amount) => SendSecure(hh, amount);

        internal static void AfterStopInteract(CL_Handhold hh)
        {
            if (hh.secure || hh.secureAmount >= 1f) return;    // only loosening pitons change while held
            SendSecure(hh, 0f);
        }

        private static void SendSecure(CL_Handhold hh, float amount)
        {
            if (!Net.Active || Net.Suppressed || hh == null) return;
            if (!InteractScope.TryGetId(hh, out var id)) return;
            Hammers++;
            var m = new HandholdHammer { Id = id, Amount = amount, Secure = hh.secure, SecureAmount = hh.secureAmount, OffsetAmount = OffsetAmount(hh) };
            Net.Send(m, Net.IsHost ? Target.Others : Target.Host);
        }

        private static void OnHammer(HandholdHammer m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!Net.IsHost && !ctx.FromHost) return;
            var hh = InteractScope.Resolve<CL_Handhold>(m.Id);
            if (hh == null) return;
            if (Net.IsHost)
            {
                if (!InteractScope.InRange(ctx.Sender, hh.transform.position, 15f)) return;
                Net.Send(m, Target.AllExcept(ctx.Sender));
            }
            using (Net.Suppress())
            {
                try
                {
                    if (m.Amount > 0f && m.Amount < 5f) hh.HammerIn(m.Amount);
                    hh.secure = m.Secure;
                    hh.secureAmount = m.SecureAmount;
                    OffsetAmount(hh) = m.OffsetAmount;
                }
                catch (Exception e) { CtLog.Warn("[Handholds] hammer: " + e.Message); }
            }
        }

        // ---------------- runtime pitons ----------------

        internal struct PitonState { public Transform Root; public int Count; public bool UsedBefore; }

        internal static PitonState BeforePitonHit(HandItem_Piton piton)
        {
            var st = new PitonState { UsedBefore = piton.used };
            if (!Net.Active) return st;
            try { st.Root = WorldLoader.GetCurrentLevelParentRoot(); } catch { }
            st.Count = st.Root != null ? st.Root.childCount : 0;
            return st;
        }

        internal static void AfterPitonHit(HandItem_Piton piton, PitonState st)
        {
            if (!Net.Active || Net.Suppressed || st.Root == null || st.UsedBefore || !piton.used) return;
            if (st.Root.childCount <= st.Count) return;
            var go = st.Root.GetChild(st.Root.childCount - 1).gameObject;
            if (go.GetComponent<CL_Handhold>() == null || go.GetComponent<NetObject>() != null) return;
            string prefab = piton.item != null ? piton.item.prefabName : "";
            NetId parentId = NetId.None;
            try
            {
                var hit = PitonHitInfo(piton);
                if (hit.collider != null) InteractScope.TryGetId(hit.collider, out parentId);
            }
            catch { }
            var anchor = go.AddComponent<NetAnchor>();
            PitonsPlaced++;
            NetSpawner.Announce(SpawnKinds.Piton, go, anchor, w => { w.WriteString(prefab, 128); parentId.Write(w); }, Net.LocalPeer);
        }

        private static GameObject PitonFactory(in SpawnInfo info, BitReader extra)
        {
            string prefab = extra.ReadString(128);
            var parentId = NetId.Read(extra);
            if (extra.Overflow) return null;
            var io = CL_AssetManager.GetItemObjectPrefab(prefab);
            var hi = io != null && io.itemData != null ? io.itemData.handItemAsset as HandItem_Piton : null;
            if (hi == null || hi.pitonWorldObject == null) { CtLog.Warn("[Handholds] no piton prefab for " + prefab); return null; }
            if (!LevelSpace.TryToWorld(info.Level, info.LocalPosition, out var pos)) return null;
            GameObject go;
            using (Net.Suppress())
            {
                go = UnityEngine.Object.Instantiate(hi.pitonWorldObject, pos, LevelSpace.RotToWorld(info.Level, info.Rotation));
                go.transform.parent = InteractScope.LevelParent(info.Level);
                Transform surface = null;
                if (!parentId.IsNone)
                {
                    if (Replicator.TryGet(parentId, out var pno)) surface = pno.transform;
                    else if (StaticIds.TryResolve(parentId, out var st)) surface = st;
                }
                if (surface != null) go.AddComponent<UT_SoftParent>().Initialize(surface);
            }
            go.AddComponent<NetAnchor>();
            PitonsReceived++;
            return go;
        }
    }
}
