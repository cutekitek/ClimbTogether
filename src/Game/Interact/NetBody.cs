using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public class NetBody : NetObject
    {
        public Rigidbody Rigid;
        public CL_Prop Prop;

        public bool HeldLocally;
        public bool AuthorityPending;
        private float _pendingSince;

        private float _settle;
        private float _ownedSince;
        private bool _forced;
        private bool _kinBeforeForce;

        protected struct BodyState { public ushort Level; public Vector3 Local; public Quaternion Rot; }
        private SnapshotBuffer<BodyState> _buf;
        private ushort _lastLevel;
        private Vector3 _lastVelLocal;

        public override float SendRateHz => 15f;
        public override float RelevanceRadius => 250f;

        public virtual void Setup()
        {
            if (Rigid == null) Rigid = GetComponent<Rigidbody>();
            if (Prop == null) Prop = GetComponent<CL_Prop>();
            if (_buf == null) _buf = new SnapshotBuffer<BodyState>(Lerp, 16);
        }

        private static BodyState Lerp(in BodyState a, in BodyState b, float t)
        {
            if (a.Level != b.Level) return t < 0.5f ? a : b;
            return new BodyState { Level = b.Level, Local = Vector3.LerpUnclamped(a.Local, b.Local, t), Rot = Quaternion.Slerp(a.Rot, b.Rot, Mathf.Clamp01(t)) };
        }

        public override void OnNetRegistered()
        {
            Setup();
            if (!HasAuthority) ForceKinematic(); else ReleaseKinematic();
        }

        public override void OnNetUnregistered()
        {
            ReleaseKinematic();
            AuthorityPending = false;
        }


        protected virtual void WriteFlags(BitWriter w) { }
        protected virtual void ReadFlags(BitReader r) { }

        public override void WriteState(BitWriter w)
        {
            bool active = gameObject.activeSelf;
            w.WriteBool(active);
            w.WriteBool(Prop != null && Prop.dead);
            w.WriteBool(Prop != null && Prop.stuck);
            WriteFlags(w);
            ushort level = InteractScope.LevelFor(transform);
            Vector3 local = LevelSpace.ToLocal(level, transform.position);
            w.WriteVarUInt(level);
            w.WritePos(local);
            w.WriteRotation(LevelSpace.RotToLocal(level, transform.rotation));
            bool moving = Rigid != null && !Rigid.isKinematic && !Rigid.IsSleeping() && Rigid.linearVelocity.sqrMagnitude > 0.0004f;
            w.WriteBool(moving);
            if (moving)
            {
                Vector3 v = Rigid.linearVelocity;
                if (level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(level, out var lt)) v = lt.InverseTransformVector(v);
                w.WriteHalfVector3(v);
            }
        }


        public override void ReadState(BitReader r, double time)
        {
            bool active = r.ReadBool();
            bool dead = r.ReadBool();
            bool stuck = r.ReadBool();
            ReadFlags(r);
            ushort level = (ushort)r.ReadVarUInt();
            Vector3 local = r.ReadPos();
            Quaternion rot = r.ReadRotation();
            bool moving = r.ReadBool();
            Vector3 vel = moving ? r.ReadHalfVector3() : Vector3.zero;
            if (r.Overflow || HasAuthority || IgnoreState()) return;
            if (AuthorityPending && Time.time - _pendingSince < 1.5f) return;

            if (Prop != null) { Prop.dead = dead; Prop.stuck = stuck; }
            if (gameObject.activeSelf != active)
            {
                using (Net.Suppress()) gameObject.SetActive(active);
            }
            Setup();
            _lastLevel = level; _lastVelLocal = vel;
            _buf.Push(time, new BodyState { Level = level, Local = local, Rot = rot });
        }

        protected virtual bool IgnoreState() => false;

        protected virtual bool Detached => false;

        protected virtual void Update()
        {
            if (!Net.Active || !IsRegistered) return;
            if (Detached) return;
            if (HasAuthority)
            {
                if (_forced) ReleaseKinematic();
                if (Authority != NetConst.HostPeer && !Net.IsHost) TickSettle();
                return;
            }
            if (AuthorityPending)
            {
                if (Time.time - _pendingSince < 1.5f) return;
                AuthorityPending = false;
            }
            if (!_forced) ForceKinematic();
            else if (Rigid != null && !Rigid.isKinematic) Rigid.isKinematic = true;
            if (_buf != null && _buf.SampleNow(out var s) && LevelSpace.TryToWorld(s.Level, s.Local, out var world))
            {
                var rot = LevelSpace.RotToWorld(s.Level, s.Rot);
                if (Rigid != null) { Rigid.position = world; Rigid.rotation = rot; }
                transform.SetPositionAndRotation(world, rot);
            }
        }

        private void TickSettle()
        {
            if (HeldLocally) { _settle = 0f; return; }
            bool still = Rigid == null || Rigid.isKinematic || Rigid.IsSleeping() || Rigid.linearVelocity.sqrMagnitude < 0.01f;
            _settle = still ? _settle + Time.deltaTime : 0f;
            if (_settle > 1f || Time.time - _ownedSince > 30f || !gameObject.activeInHierarchy)
            {
                _settle = 0f;
                Replicator.ReleaseAuthority(Id);
            }
        }

        public void OnLocalGrab()
        {
            HeldLocally = true;
            if (!Net.Active || !IsRegistered || HasAuthority) return;
            AuthorityPending = true;
            _pendingSince = Time.time;
            ReleaseKinematic();
            Replicator.RequestAuthority(Id);
        }

        public void OnLocalRelease() { HeldLocally = false; _settle = 0f; }

        public override void OnAuthorityChanged(byte oldPeer, byte newPeer)
        {
            AuthorityPending = false;
            if (newPeer == Net.LocalPeer)
            {
                _ownedSince = Time.time;
                ReleaseKinematic();
                if (Rigid != null && !Rigid.isKinematic && _lastVelLocal != Vector3.zero)
                {
                    Vector3 v = _lastVelLocal;
                    if (_lastLevel != LevelSpace.NoLevel && LevelSpace.TryGetLevel(_lastLevel, out var lt)) v = lt.TransformVector(v);
                    Rigid.linearVelocity = v;
                }
            }
            else
            {
                _buf?.Clear();
                ForceKinematic();
            }
        }

        public override bool CanTransferAuthority(byte requester) => Authority == requester || (Authority == NetConst.HostPeer && !HeldLocally);

        private void ForceKinematic()
        {
            if (Rigid == null || _forced || Detached) return;
            _kinBeforeForce = Rigid.isKinematic;
            Rigid.isKinematic = true;
            _forced = true;
        }

        private void ReleaseKinematic()
        {
            if (Rigid == null || !_forced) return;
            Rigid.isKinematic = (Prop != null && Prop.stuck) || _kinBeforeForce || Detached;
            _forced = false;
        }

        public void MarkOwnedNow() { _ownedSince = Time.time; _settle = 0f; }

        protected override void OnDestroy()
        {
            if (Net.IsHost && IsRegistered && Id.IsDynamic && Time.frameCount - InteractScope.LastLevelForgetFrame > 2
                && gameObject.scene.isLoaded)
            {
                try { NetSpawner.Despawn(Id); } catch (System.Exception e) { CtLog.Warn("Despawn on destroy: " + e.Message); }
            }
            base.OnDestroy();
        }

        public string Describe() => $"{name} {Id} auth={Authority} held={HeldLocally} pend={AuthorityPending} kinForced={_forced}";
    }

    public sealed class NetItem : NetBody
    {
        public Item_Object ItemObject;
        public bool LocallyTaken;
        public float TakenAt;
        public bool LocalOrigin;

        public override void Setup()
        {
            base.Setup();
            if (ItemObject == null) ItemObject = GetComponent<Item_Object>();
        }

        public bool InLocalInventory => ItemObject != null && ItemObject.itemData != null && ItemObject.itemData.inventory != null;

        protected override bool Detached => Items.FixesOn && (LocallyTaken || InLocalInventory);

        protected override bool IgnoreState() => LocallyTaken || Detached;

        public static int StaleUnregistered;

        protected override void Update()
        {
            if (Items.FixesOn && Net.Active && IsRegistered && !LocallyTaken && InLocalInventory && !HasAuthority)
            {
                StaleUnregistered++;
                CtLog.Info($"[Items] {name} {Id} is in the local inventory but was still replicated: unregistered");
                Replicator.Unregister(this);
                return;
            }
            base.Update();
        }

        protected override void WriteFlags(BitWriter w)
        {
            bool unpurchased = ItemObject != null && ItemObject.itemData != null && ItemObject.itemData.HasTag("unpurchased");
            w.WriteBool(unpurchased);
            w.WriteBool(ItemObject != null && ItemObject.canPickup);
        }

        protected override void ReadFlags(BitReader r)
        {
            bool unpurchased = r.ReadBool();
            bool canPickup = r.ReadBool();
            if (r.Overflow || ItemObject == null || ItemObject.itemData == null || HasAuthority) return;
            ItemObject.canPickup = canPickup;
            if (!unpurchased && ItemObject.itemData.HasTag("unpurchased"))
            {
                ItemObject.itemData.itemTags?.Remove("unpurchased");
                ItemObject.GetTagger()?.RemoveTag("ItemLocked");
            }
        }
    }

    public sealed class NetAnchor : NetObject
    {
        public override bool ReliableState => true;
        public override float SendRateHz => 1f;
        public override void WriteState(BitWriter w) { w.WriteBool(gameObject.activeSelf); }
        public override void ReadState(BitReader r, double time) { r.ReadBool(); }
        public override bool CanTransferAuthority(byte requester) => false;

        public bool HostDespawns;

        protected override void OnDestroy()
        {
            if (HostDespawns && IsRegistered && Net.IsHost && Id.IsDynamic && gameObject.scene.isLoaded) NetSpawner.Despawn(Id);
            base.OnDestroy();
        }
    }
}
