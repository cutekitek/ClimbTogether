using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using DarkMachine.AI;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Replicated denizen. The authority (host, or the victim of an attached tick) runs the real AI and writes state;
    /// everybody else runs the same prefab as a puppet: decision logic skipped (<see cref="PuppetPatches"/>), rigidbody
    /// kinematic, transform interpolated from snapshots, animator fed from replicated walking/grounded flags.
    ///
    /// State (base): level-local pose, velocity, walking/grounded/dead flags, AI state index, target peer, health,
    /// then family extras (<see cref="WriteExtra"/>).
    /// </summary>
    public partial class EntityNet : NetObject
    {
        private static readonly Dictionary<GameEntity, EntityNet> _byEntity = new Dictionary<GameEntity, EntityNet>();
        public static IEnumerable<EntityNet> All => _byEntity.Values;
        public static int Count => _byEntity.Count;

        public static EntityNet Of(GameEntity e) => e != null && _byEntity.TryGetValue(e, out var n) && n != null ? n : null;

        /// <summary>True if <paramref name="e"/> is replicated and this machine only renders it.</summary>
        public static bool IsPuppet(GameEntity e)
        {
            if (!Net.Active || e == null) return false;
            return _byEntity.TryGetValue(e, out var n) && n != null && !n.HasAuthority;
        }

        internal static readonly AccessTools.FieldRef<AIGameEntity, List<AIStateComponent>> AiStates =
            AccessTools.FieldRefAccess<AIGameEntity, List<AIStateComponent>>("aiStates");
        internal static readonly AccessTools.FieldRef<AIGameEntity, AIStateComponent> CurrentState =
            AccessTools.FieldRefAccess<AIGameEntity, AIStateComponent>("currentState");

        public GameEntity Entity { get; private set; }
        public AIGameEntity AI { get; private set; }
        public DEN_BasicDenizen Basic { get; private set; }
        public Rigidbody Body { get; private set; }
        public EntityFamily Family { get; private set; }

        /// <summary>Replicated animation inputs (puppet side), read by the movement-module postfix.</summary>
        internal bool RepWalking, RepGrounded;
        internal bool KillSent;
        /// <summary>Set when the level owning this entity is being torn down locally (no despawn broadcast).</summary>
        internal bool LevelDying;
        internal ushort SpawnLevel;

        private bool _puppetApplied;
        private bool _savedKinematic;
        private int _repState = -1;
        private byte _repTarget = NetConst.InvalidPeer;
        private float _repHealth = float.NaN;
        private bool _hasSnap;

        protected struct Snap
        {
            public ushort Level;
            public Vector3 Pos;
            public Quaternion Rot;
            public Vector3 Vel;
        }

        private static Snap LerpSnap(in Snap a, in Snap b, float t)
        {
            if (a.Level != b.Level) return b;
            return new Snap
            {
                Level = b.Level,
                Pos = Vector3.LerpUnclamped(a.Pos, b.Pos, t),
                Rot = Quaternion.SlerpUnclamped(a.Rot, b.Rot, Mathf.Clamp(t, 0f, 1.5f)),
                Vel = Vector3.Lerp(a.Vel, b.Vel, t),
            };
        }

        private readonly SnapshotBuffer<Snap> _buf = new SnapshotBuffer<Snap>(LerpSnap, 16);

        public bool IsPuppetNow => Net.Active && !HasAuthority;

        /// <summary>
        /// A denizen that is also an item (slug grub, rat, roach...) which the local player picked up while it was a
        /// puppet here: it is the local player's item now (hand, bag, or dropped back into the world by them). Its puppet
        /// pose must never be applied again: the snapshot buffer keeps returning the host's last pose (the pickup spot),
        /// and in the bag the world object is the bag visual, so it was drawn at the pickup spot by the inventory view.
        /// </summary>
        public bool TakenLocally;

        /// <summary>Aiming parts driven by a DenizenMovementModule_Turret (gantry turret head...), replicated for every family.</summary>
        internal readonly AimSegments Aim = new AimSegments();

        // ---------------------------------------------------------------- attach

        /// <summary>Adds (or returns) the family-specific NetObject for <paramref name="e"/>. Null for excluded types.</summary>
        public static EntityNet AttachFor(GameEntity e)
        {
            if (e == null) return null;
            var existing = Of(e);
            if (existing != null) return existing;
            var fam = EntityFamilies.Of(e);
            if (!EntityFamilies.IsReplicated(fam)) return null;
            EntityNet n;
            var go = e.gameObject;
            switch (fam)
            {
                case EntityFamily.Flier: n = go.AddComponent<FlierNet>(); break;
                case EntityFamily.Turret: n = go.AddComponent<TurretNet>(); break;
                case EntityFamily.Barnacle: n = go.AddComponent<BarnacleNet>(); break;
                case EntityFamily.Segmented: n = go.AddComponent<SegmentedNet>(); break;
                case EntityFamily.Swarm: n = go.AddComponent<SwarmNet>(); break;
                case EntityFamily.Singleton:
                    if (e is DEN_Teeth) n = go.AddComponent<TeethNet>();
                    else if (e is DEN_Face) n = go.AddComponent<FaceNet>();
                    else n = go.AddComponent<SingletonNet>();
                    break;
                case EntityFamily.Tick: n = go.AddComponent<TickNet>(); break;
                case EntityFamily.VentThing: n = go.AddComponent<VentNet>(); break;
                default: n = go.AddComponent<WalkerNet>(); break;
            }
            n.Bind(e, fam);
            return n;
        }

        private void Bind(GameEntity e, EntityFamily fam)
        {
            Entity = e;
            AI = e as AIGameEntity;
            Basic = e as DEN_BasicDenizen;
            Body = e.GetComponent<Rigidbody>();
            Family = fam;
            _byEntity[e] = this;
            AimSegments.Bind(this);
            RideAuthority.TryAttach(this);
            BindCarry();
            OnBind();
        }

        protected virtual void OnBind() { }

        // ---------------------------------------------------------------- replication settings

        public override float SendRateHz => 15f;
        public override float RelevanceRadius => 120f;

        // ---------------------------------------------------------------- authority side

        public override void WriteState(BitWriter w)
        {
            var t = Entity != null ? Entity.transform : transform;
            ushort lvl = LevelSpace.LevelOf(t);
            Vector3 local;
            if (lvl == LevelSpace.NoLevel) lvl = LevelSpace.ToLocal(t.position, out local);
            else local = LevelSpace.ToLocal(lvl, t.position);
            w.WriteVarUInt(lvl);
            w.WritePos(local);
            w.WriteRotation(LevelSpace.RotToLocal(lvl, t.rotation));

            Vector3 vel = Body != null && !Body.isKinematic ? Body.linearVelocity : (Entity != null ? Entity.GetTrueVelocity() : Vector3.zero);
            if (lvl != LevelSpace.NoLevel && LevelSpace.TryGetLevel(lvl, out var lt)) vel = lt.InverseTransformDirection(vel);
            w.WriteHalfVector3(Quantize(vel, 0.05f));

            bool dead = Entity != null && Entity.dead;
            bool walking = false, grounded = true;
            var mm = Basic != null ? Basic.movementModule : null;
            if (mm != null) { try { walking = mm.IsWalking(); grounded = mm.IsGrounded(); } catch { } }
            w.WriteBool(dead); w.WriteBool(walking); w.WriteBool(grounded);

            int stateIdx = -1;
            if (AI != null)
            {
                var states = AiStates(AI);
                var cur = CurrentState(AI);
                if (states != null && cur != null) stateIdx = states.IndexOf(cur);
            }
            w.WriteByte((byte)(stateIdx < 0 ? 255 : Mathf.Min(stateIdx, 254)));

            byte targetPeer = NetConst.InvalidPeer;
            if (AI != null && AI.target != null) { var p = AIPlayer.ForTransform(AI.target); if (p != null) targetPeer = p.Peer; }
            w.WriteByte(targetPeer);
            w.WriteHalf(Entity != null ? Mathf.Round(Entity.health * 10f) / 10f : 0f);

            WriteExtra(w);
            Aim.Write(w);
        }

        protected virtual void WriteExtra(BitWriter w) { }

        protected static Vector3 Quantize(Vector3 v, float q) =>
            new Vector3(Mathf.Round(v.x / q) * q, Mathf.Round(v.y / q) * q, Mathf.Round(v.z / q) * q);

        // ---------------------------------------------------------------- receiver side

        public override void ReadState(BitReader r, double time)
        {
            var s = new Snap
            {
                Level = (ushort)r.ReadVarUInt(),
                Pos = r.ReadPos(),
                Rot = r.ReadRotation(),
                Vel = r.ReadHalfVector3(),
            };
            bool dead = r.ReadBool();
            RepWalking = r.ReadBool();
            RepGrounded = r.ReadBool();
            int stateIdx = r.ReadByte();
            byte targetPeer = r.ReadByte();
            float health = r.ReadHalf();
            ReadExtra(r, time);
            Aim.Read(r);
            if (r.Overflow || HasAuthority || Entity == null || TakenLocally) return;

            _buf.Push(time, s);
            if (!_hasSnap && !PoseOverridden) { _hasSnap = true; ApplySnap(s); }

            bool hurt = float.IsNaN(_repHealth) ? health < Entity.maxHealth : health < _repHealth;
            _repHealth = health;
            Entity.health = health;
            // health-threshold presentation (sparks / fire at low health...) runs in GameEntity.Damage, i.e. only on the
            // authority: replay the thresholds the replicated health has crossed
            var hse = Entity.healthStateEvents;
            if (hurt && hse != null && hse.Count > 0 && !Entity.dead)
            {
                try { using (Net.Suppress()) foreach (var e in hse) e?.CheckEvent(Entity); }
                catch (Exception e) { CtLog.Debug($"[Entities] puppet health events {name}: {e.Message}"); }
            }
            if (stateIdx != _repState) { _repState = stateIdx; ApplyState(stateIdx); }
            if (targetPeer != _repTarget) { _repTarget = targetPeer; ApplyTarget(targetPeer); }
            if (dead && !Entity.dead) EntityKills.ApplyRemoteKill(this, "", NetConst.InvalidPeer);
        }

        protected virtual void ReadExtra(BitReader r, double time) { }

        private void ApplyState(int idx)
        {
            if (AI == null || idx == 255) return;
            var states = AiStates(AI);
            if (states == null || idx < 0 || idx >= states.Count) return;
            var st = states[idx];
            if (CurrentState(AI) == st) return;
            try
            {
                using (Net.Suppress()) AI.ChangeState(st.name);
                if (CurrentState(AI) != st) CurrentState(AI) = st; // CanEnterState refused: force (presentation only)
            }
            catch (Exception e) { CtLog.Debug($"[Entities] puppet state {st?.name} on {name}: {e.Message}"); }
        }

        private void ApplyTarget(byte peer)
        {
            if (AI == null) return;
            var p = peer == NetConst.InvalidPeer ? null : PlayerRegistry.Get(peer);
            AI.target = p != null && p.TargetObject != null ? p.TargetObject.transform : null;
        }

        private void ApplySnap(in Snap s)
        {
            if (!LevelSpace.TryToWorld(s.Level, s.Pos, out var wp)) return;
            var t = Entity.transform;
            t.SetPositionAndRotation(wp, LevelSpace.RotToWorld(s.Level, s.Rot));
        }

        /// <summary>Interpolated velocity (world) of the puppet, for families that animate from it.</summary>
        protected Vector3 PuppetVelocity { get; private set; }

        // ---------------------------------------------------------------- denizen items (grubs, roaches, rats...)

        private Interact.NetItem _item;
        private bool _itemLooked;

        /// <summary>The replicated world item this denizen also is (null if none, unregistered, or in an inventory).</summary>
        public Interact.NetItem BoundItem
        {
            get
            {
                if (!_itemLooked || (_item == null && Time.frameCount % 30 == 0)) { _itemLooked = true; _item = GetComponent<Interact.NetItem>(); }
                var ni = _item;
                if (ni == null || !ni.IsRegistered) return null;
                var io = ni.ItemObject;
                return io != null && io.itemData != null && io.itemData.inventory != null ? null : ni;
            }
        }

        /// <summary>Has a network identity every peer shares: its own registration, or the world item it is.</summary>
        public bool IsWired => BoundItem != null || IsRegistered;
        /// <summary>Id the peers address it by: the world item's when it is one (a dropped or runtime denizen item).</summary>
        public NetId WireId => BoundItem?.Id ?? Id;
        public byte WireAuthority => BoundItem?.Authority ?? Authority;

        /// <summary>The denizen behind an id: an entity, or the entity on a replicated world item.</summary>
        public static EntityNet Resolve(NetId id)
        {
            if (!Replicator.TryGet(id, out var o) || o == null) return null;
            if (o is EntityNet n) return n;
            var ge = o.GetComponent<GameEntity>();
            return ge != null ? Of(ge) : null;
        }

        public static int ItemBindings, ItemRegistrationsDropped;

        /// <summary>
        /// A denizen that is a replicated world item (spawned at runtime: its spawn went through the item route; or
        /// dropped by a player: the drop is announced as an item) is simulated where the ITEM is: its authority follows
        /// the item's, so the item's authority runs the AI and takes the hits, the others are puppets that follow the
        /// item pose and forward their hits / kills under the item's id. A stale entity registration (a level-placed
        /// denizen picked up and dropped back) is dropped here: the item is its identity now.
        /// </summary>
        private void SyncItemBinding()
        {
            if (!Net.Active) return;
            var ni = BoundItem;
            if (ni == null)
            {
                // an unregistered denizen item in the local inventory (bag visual, hand) is the local player's own
                if (!IsRegistered && _item != null && _item.ItemObject != null && _item.ItemObject.itemData != null
                    && _item.ItemObject.itemData.inventory != null && Authority != Net.LocalPeer) Authority = Net.LocalPeer;
                return;
            }
            if (IsRegistered)
            {
                CtLog.Info($"[Entities] {name}: entity registration {Id} dropped, it is world item {ni.Id} now");
                Replicator.Unregister(this);
                ItemRegistrationsDropped++;
            }
            TakenLocally = false;
            if (Authority != ni.Authority)
            {
                Authority = ni.Authority;
                ItemBindings++;
                _buf.Clear(); _hasSnap = false;
            }
        }

        protected virtual void Update()
        {
            SyncItemBinding();
            if (Entity == null || TakenLocally) return;
            bool puppet = IsPuppetNow;
            if (puppet != _puppetApplied) ApplyPuppetMode(puppet);
            CarryTick();
            if (!puppet) return;

            if (!PoseOverridden && _buf.SampleNow(out var s))
            {
                ApplySnap(s);
                PuppetVelocity = s.Level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(s.Level, out var lt) ? lt.TransformDirection(s.Vel) : s.Vel;
            }
            try { PuppetUpdate(); Aim.Apply(Time.deltaTime); }
            catch (Exception e) { CtLog.Debug($"[Entities] puppet update {name}: {e.Message}"); }
        }

        /// <summary>
        /// Puppet: this machine drives the root pose itself for now (e.g. the local player carries a turret), so
        /// snapshots are buffered but not applied.
        /// </summary>
        protected virtual bool PoseOverridden => CarryOverride;

        /// <summary>Drops buffered snapshots (after a local pose override, so stale samples never pull it back).</summary>
        protected void ClearSnapshots() { _buf.Clear(); _hasSnap = false; }

        /// <summary>Per-frame presentation on puppets (after the pose was applied).</summary>
        protected virtual void PuppetUpdate()
        {
            if (Basic != null && !Basic.dead) Basic.AnimationUpdate();
            if (Entity is DEN_Strider st && !st.dead) EntityPickups.StriderAnim(st, PuppetVelocity);
        }

        private void ApplyPuppetMode(bool puppet)
        {
            _puppetApplied = puppet;
            if (Body != null && GetComponent<Interact.NetItem>() == null)   // a world item's rigidbody belongs to its NetItem
            {
                if (puppet) { _savedKinematic = Body.isKinematic; Body.isKinematic = true; }
                else Body.isKinematic = _savedKinematic;
            }
            if (!puppet) _buf.Clear();
            OnPuppetModeChanged(puppet);
        }

        protected virtual void OnPuppetModeChanged(bool puppet) { }

        public override void OnAuthorityChanged(byte oldPeer, byte newPeer)
        {
            GetComponent<RideAuthority>()?.OnAuthorityChanged(newPeer);
            ResetCarry();
            _hasSnap = false;
            if (Entity != null) ApplyPuppetMode(IsPuppetNow);
        }

        public override void OnNetRegistered()
        {
            if (Entity != null) ApplyPuppetMode(IsPuppetNow);
        }

        public override void OnNetUnregistered()
        {
            if (Entity != null && _puppetApplied) ApplyPuppetMode(false);
        }

        protected override void OnDestroy()
        {
            if (Entity != null && _byEntity.TryGetValue(Entity, out var n) && n == this) _byEntity.Remove(Entity);
            try
            {
                if (IsRegistered && Net.Active && HasAuthority && Net.IsHost && Id.IsDynamic && !LevelDying && gameObject.scene.isLoaded)
                    NetSpawner.Despawn(Id);
            }
            catch (Exception e) { CtLog.Debug("[Entities] despawn: " + e.Message); }
            base.OnDestroy();
        }

        internal static void ClearAll() => _byEntity.Clear();

        /// <summary>Removes dead dictionary keys (destroyed without OnDestroy, e.g. scene unload edge cases).</summary>
        internal static void Gc()
        {
            List<GameEntity> dead = null;
            foreach (var kv in _byEntity) if (kv.Key == null || kv.Value == null) (dead ??= new List<GameEntity>()).Add(kv.Key);
            if (dead != null) foreach (var k in dead) _byEntity.Remove(k);
        }
    }

    // ------------------------------------------------------------------------ simple families

    /// <summary>Ground creatures: 15 Hz, 120 m relevance.</summary>
    public class WalkerNet : EntityNet { }

    /// <summary>Fliers: slightly higher rate (fast movers).</summary>
    public class FlierNet : EntityNet
    {
        public override float SendRateHz => 20f;
        public override float RelevanceRadius => 150f;
    }

    /// <summary>DEN_Teeth / DEN_Face: global stalkers, always relevant.</summary>
    public class SingletonNet : EntityNet
    {
        public override bool AlwaysRelevant => true;
    }
}
