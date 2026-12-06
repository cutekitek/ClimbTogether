using UnityEngine;

namespace ClimbTogether.Networking
{
    public abstract class NetObject : MonoBehaviour
    {
        public NetId Id { get; internal set; }

        public byte Authority { get; internal set; } = NetConst.HostPeer;

        public bool HasAuthority => !Net.Active || Authority == Net.LocalPeer;

        public bool IsRegistered { get; internal set; }

        public virtual float SendRateHz => 15f;

        public virtual float RelevanceRadius => 150f;

        public virtual bool AlwaysRelevant => false;

        public virtual bool ReliableState => false;

        public virtual Vector3 RelevancePosition => transform.position;

        public abstract void WriteState(BitWriter w);

        public abstract void ReadState(BitReader r, double time);

        public virtual void OnAuthorityChanged(byte oldPeer, byte newPeer) { }

        public virtual bool CanTransferAuthority(byte requester) => Authority == NetConst.HostPeer;

        public virtual void OnNetRegistered() { }
        public virtual void OnNetUnregistered() { }

        protected virtual void OnDestroy()
        {
            if (IsRegistered) Replicator.Unregister(this);
        }
    }
}
