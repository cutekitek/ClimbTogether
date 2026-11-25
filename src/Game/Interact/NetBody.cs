using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Replicated physics object (CL_Prop, Item_Object, VEH_Driveable). The authority simulates; everyone else keeps
    /// the rigidbody kinematic and follows interpolated snapshots. Authority moves to a peer that grabs it (or drives
    /// it) and returns to the host once it is released and has settled.
    /// </summary>
    public class NetBody : NetObject
    {
        public Rigidbody Rigid;
        public CL_Prop Prop;

        /// <summary>A local hand (or the local driver) is holding it.</summary>
        public bool HeldLocally;
        /// <summary>Local grab sent an authority request; simulate locally until answered (max ~1.5 s).</summary>
        public bool AuthorityPending;
        private float _pendingSince;

        private float _settle;
        private float _ownedSince;
        private bool _forced;           // we forced kinematic (non-authority)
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

        // ---------------- authority side ----------------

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

        // ---------------- receiving side ----------------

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

        /// <summary>Subclasses: ignore incoming state (e.g. item locally picked up, waiting for the host).</summary>
        protected virtual bool IgnoreState() => false;

        protected virtual void Update()
        {
            if (!Net.Active || !IsRegistered) return;
            if (HasAuthority)
            {
                if (_forced) ReleaseKinematic();
                if (Authority != NetConst.HostPeer && !Net.IsHost) TickSettle();
                return;
            }
            if (AuthorityPending)
            {
                if (Time.time - _pendingSince < 1.5f) return;   // simulate locally while the request is in flight
                AuthorityPending = false;                        // denied / lost: fall back to following the host
            }
            if (!_forced) ForceKinematic();
            else if (Rigid != null && !Rigid.isKinematic) Rigid.isKinematic = true;   // game code re-enabled physics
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

        /// <summary>Local player grabbed it: ask for authority and simulate optimistically meanwhile.</summary>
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

        public override bool CanTransferAuthority(byte requester) => Authority == NetConst.HostPeer || Authority == requester;

        private void ForceKinematic()
        {
            if (Rigid == null || _forced) return;
            _kinBeforeForce = Rigid.isKinematic;
            Rigid.isKinematic = true;
            _forced = true;
        }

        private void ReleaseKinematic()
        {
            if (Rigid == null || !_forced) return;
            Rigid.isKinematic = (Prop != null && Prop.stuck) || _kinBeforeForce;
            _forced = false;
        }

        public void MarkOwnedNow() { _ownedSince = Time.time; _settle = 0f; }

        protected override void OnDestroy()
        {
            // Host: a registered runtime object vanished (e.g. destroyed by a device) → drop it everywhere.
            if (Net.IsHost && IsRegistered && Id.IsDynamic && Time.frameCount - InteractScope.LastLevelForgetFrame > 2
                && gameObject.scene.isLoaded)
            {
                try { NetSpawner.Despawn(Id); } catch (System.Exception e) { CtLog.Warn("Despawn on destroy: " + e.Message); }
            }
            base.OnDestroy();
        }

        public string Describe() => $"{name} {Id} auth={Authority} held={HeldLocally} pend={AuthorityPending} kinForced={_forced}";
    }

    /// <summary>Replicated world item (Item_Object, usually also a CL_Prop).</summary>
    public sealed class NetItem : NetBody
    {
        public Item_Object ItemObject;
        /// <summary>The local player picked it up and we wait for the host's verdict.</summary>
        public bool LocallyTaken;
        public float TakenAt;
        /// <summary>Created/announced by this machine for a local action (drop); adoption leaves it alone.</summary>
        public bool LocalOrigin;

        public override void Setup()
        {
            base.Setup();
            if (ItemObject == null) ItemObject = GetComponent<Item_Object>();
        }

        protected override bool IgnoreState() => LocallyTaken;

        // 'unpurchased' (shop item not yet bought) is world state changed by the host's barterer.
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

    /// <summary>Id-only replicated object (placed pitons): no state, used so events can address it.</summary>
    public sealed class NetAnchor : NetObject
    {
        public override bool ReliableState => true;
        public override float SendRateHz => 1f;
        public override void WriteState(BitWriter w) { w.WriteBool(gameObject.activeSelf); }
        public override void ReadState(BitReader r, double time) { r.ReadBool(); }
        public override bool CanTransferAuthority(byte requester) => false;
    }
}
