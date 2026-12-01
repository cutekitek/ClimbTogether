using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Physics props (CL_Prop / CL_Prop_Grabbable): host-owned by default, grab → RequestAuthority, release + settle →
    /// ReleaseAuthority (NetBody). Damage/kill are host-authoritative; clients forward them.
    /// </summary>
    public static class Props
    {
        internal static readonly AccessTools.FieldRef<CL_Prop, Rigidbody> Rigid = AccessTools.FieldRefAccess<CL_Prop, Rigidbody>("rigid");
        internal static readonly AccessTools.FieldRef<CL_Prop, bool> DistanceLock = AccessTools.FieldRefAccess<CL_Prop, bool>("distanceLock");
        internal static readonly AccessTools.FieldRef<CL_Prop, bool> DistanceLockWasKinematic = AccessTools.FieldRefAccess<CL_Prop, bool>("distanceLockWasKinematic");
        internal static readonly AccessTools.FieldRef<CL_Prop, System.Collections.Generic.List<ENT_Player.Hand>> HandsHolding =
            AccessTools.FieldRefAccess<CL_Prop, System.Collections.Generic.List<ENT_Player.Hand>>("handsHolding");

        public static void Init()
        {
            Net.On<PropDamage>(OnDamage);
            Net.On<PropKilled>(OnKilled);
            NetSpawner.RegisterKind(SpawnKinds.Prop, PropFactory);
            SpawnRouting.Register(20, go =>
            {
                if (go == null || go.GetComponent<CL_Prop>() == null || go.GetComponent<Item_Object>() != null) return false;
                // AI entities that are also props (DEN_Turret carries its own CL_Prop) belong to the Entities module
                // (order 50): as a plain prop the turret's AI ran unregistered (no shots, hits or kills replicated).
                if (go.GetComponent<AIGameEntity>() != null) return false;
                var nb = Items.EnsureBody(go);
                return nb.IsRegistered || AnnounceProp(go, nb, NetConst.HostPeer, nb.Rigid != null ? nb.Rigid.linearVelocity : Vector3.zero);
            });
        }

        internal static bool AnnounceProp(GameObject go, NetBody nb, byte authority, Vector3 vel)
        {
            var ge = go.GetComponent<GameEntity>();
            string prefab = ge != null ? ge.entityPrefabID : null;
            if (string.IsNullOrEmpty(prefab)) return false;   // no asset id: cannot be recreated remotely (Entities may take it)
            ushort lvl = InteractScope.LevelFor(go.transform);
            if (lvl != LevelSpace.NoLevel && LevelSpace.TryGetLevel(lvl, out var lt)) vel = lt.InverseTransformVector(vel);
            NetSpawner.Announce(SpawnKinds.Prop, go, nb, w => { w.WriteString(prefab, 128); w.WriteHalfVector3(vel); }, authority);
            return true;
        }

        private static GameObject PropFactory(in SpawnInfo info, BitReader extra)
        {
            string prefab = extra.ReadString(128);
            Vector3 vel = extra.ReadHalfVector3();
            if (extra.Overflow || string.IsNullOrEmpty(prefab)) return null;
            if (!LevelSpace.TryToWorld(info.Level, info.LocalPosition, out var pos)) return null;
            var asset = CL_AssetManager.GetAssetGameObject(prefab);
            if (asset == null || asset.GetComponent<CL_Prop>() == null) return null;
            GameObject go;
            using (Net.Suppress()) go = UnityEngine.Object.Instantiate(asset, pos, LevelSpace.RotToWorld(info.Level, info.Rotation), InteractScope.LevelParent(info.Level));
            var nb = go.AddComponent<NetBody>();
            nb.Setup();
            if (info.Authority == Net.LocalPeer && nb.Rigid != null)
            {
                if (info.Level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(info.Level, out var lt)) vel = lt.TransformVector(vel);
                nb.Rigid.linearVelocity = vel;
            }
            return go;
        }

        // ---------------- damage / kill ----------------

        /// <summary>CL_Prop.Damage prefix (client): forward to host instead of applying. True = run vanilla.</summary>
        internal static bool BeforeDamage(CL_Prop prop, Damageable.DamageInfo info, ref bool result)
        {
            if (!Net.IsClient || Net.Suppressed || prop.targetEntity != null || info == null) return true;
            var nb = prop.GetComponent<NetBody>();
            if (nb == null || !nb.IsRegistered) return true;
            Net.Send(new PropDamage { Id = nb.Id, Amount = info.amount, Type = info.type }, Target.Host);
            result = false;
            return false;
        }

        private static void OnDamage(PropDamage m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var nb = Replicator.Get<NetBody>(m.Id);
            if (nb == null || nb.Prop == null || nb.Prop.dead) return;
            if (!InteractScope.InRange(ctx.Sender, nb.transform.position, 80f)) return;
            float amount = Mathf.Clamp(m.Amount, 0f, 10000f);
            try { nb.Prop.Damage(Damageable.DamageInfo.CreateDamageInfo(amount, m.Type ?? "")); }
            catch (Exception e) { CtLog.Warn("[Props] damage: " + e.Message); }
        }

        /// <summary>CL_Prop.Kill prefix: clients forward; true = run vanilla.</summary>
        internal static bool BeforeKill(CL_Prop prop)
        {
            if (!Net.IsClient || Net.Suppressed || prop.targetEntity != null) return true;
            var nb = prop.GetComponent<NetBody>();
            if (nb == null || !nb.IsRegistered) return true;
            Net.Send(new PropKilled { Id = nb.Id }, Target.Host);
            return false;
        }

        internal static void AfterKill(CL_Prop prop)
        {
            if (!Net.IsHost || prop.targetEntity != null) return;
            var nb = prop.GetComponent<NetBody>();
            if (nb == null || !nb.IsRegistered) return;
            Ledger.Record(nb.Id, LedgerKind.PropKilled);
            Net.Send(new PropKilled { Id = nb.Id }, Target.Others);
        }

        /// <summary>
        /// CL_Prop.Kill delays the break by a random time unless health is already very low or the damage carries
        /// "SkipPropDelayedKill" (decompiled). A replicated kill must break now: the host's despawn follows right
        /// behind and would otherwise remove the copy before it explodes (seen: barrel exploded on the host only).
        /// </summary>
        private static Damageable.DamageInfo NetKillInfo()
        {
            var info = Damageable.DamageInfo.CreateDamageInfo(9999f, "net");
            if (info.tags == null) info.tags = new System.Collections.Generic.List<string>();
            info.tags.Add("SkipPropDelayedKill");
            return info;
        }

        private static void OnKilled(PropKilled m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var nb = InteractScope.Resolve<NetBody>(m.Id);
            if (Net.IsHost)
            {
                if (nb == null || nb.Prop == null || nb.Prop.dead) return;
                if (!InteractScope.InRange(ctx.Sender, nb.transform.position, 80f)) return;
                nb.Prop.Kill("", NetKillInfo());   // postfix broadcasts
                return;
            }
            if (!ctx.FromHost) return;
            CtLog.Debug($"[Props] host killed {m.Id}: local copy {(nb == null ? "missing" : nb.Prop == null ? "no prop" : nb.Prop.dead ? "already dead" : "alive -> killing")}");
            if (nb == null) { Ledger.ApplyLater(m.Id, LedgerKind.PropKilled); return; }
            if (Items.IsInLocalInventory(nb.gameObject)) { Items.ResyncKept++; return; }   // an item prop we carry: not the world copy
            if (nb.Prop == null || nb.Prop.dead) return;
            using (Net.Suppress())
            {
                try { nb.Prop.Kill("", NetKillInfo()); }
                catch (Exception e) { CtLog.Warn("[Props] remote kill: " + e.Message); }
            }
        }

        // ---------------- grab ----------------

        internal static void OnGrab(CL_Prop prop, Clickable.InteractionInfo info)
        {
            if (!Net.Active || Net.Suppressed || info == null || info.player == null || info.player != ENT_Player.GetPlayer()) return;
            var nb = prop.GetComponent<NetBody>();
            if (nb != null) nb.OnLocalGrab();
        }

        internal static void OnRelease(CL_Prop prop)
        {
            if (!Net.Active) return;
            var nb = prop.GetComponent<NetBody>();
            if (nb == null) return;
            var hh = HandsHolding(prop);
            if (hh == null || hh.Count == 0) nb.OnLocalRelease();
        }

        // ---------------- distance culling ----------------

        /// <summary>CL_Prop.TickUpdate replacement while in a session: nearest player instead of the local one.</summary>
        internal static bool TickUpdate(CL_Prop prop)
        {
            if (!Net.Active) return true;
            var nb = prop.GetComponent<NetBody>();
            if (nb != null && nb.IsRegistered && !nb.HasAuthority) return false;   // follower: NetBody owns kinematic
            float best = float.PositiveInfinity;
            Vector3 p = prop.transform.position;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var pl = all[i];
                if (pl == null || (pl.TargetObject == null && !pl.IsLocal)) continue;
                Vector3 d = pl.Position - p;
                float m = Mathf.Abs(d.x) + Mathf.Abs(d.y) + Mathf.Abs(d.z);
                if (m < best) best = m;
            }
            if (float.IsInfinity(best))
            {
                var lp = ENT_Player.GetPlayer();
                if (lp == null) return false;
                best = DarkMachineFunctions.GetManhattanDistance(lp.transform.position, p);
            }
            var rigid = Rigid(prop);
            if (rigid == null) return false;
            if (best > 250f)
            {
                if (best > 5000f && Net.IsHost) prop.gameObject.SetActive(false);
                if (!DistanceLock(prop))
                {
                    DistanceLockWasKinematic(prop) = rigid.isKinematic;
                    rigid.isKinematic = true;
                    DistanceLock(prop) = true;
                }
            }
            else if (DistanceLock(prop))
            {
                rigid.isKinematic = DistanceLockWasKinematic(prop);
                DistanceLock(prop) = false;
            }
            return false;
        }
    }
}
