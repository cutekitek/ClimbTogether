using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Base for every replicated thing (denizen, prop, item, vehicle, rope, mass...). Add a subclass component to the
    /// game object at runtime and call <see cref="Replicator.Register"/>.
    ///
    /// The authority peer writes state at <see cref="SendRateHz"/>; the replicator only transmits it when the bytes
    /// differ from what each receiver last acknowledged (object-granularity delta), prioritised by distance to the
    /// receiver's player and dropped beyond <see cref="RelevanceRadius"/>. Non-authority peers get
    /// <see cref="ReadState"/> with the host time the state was sampled and should interpolate (see SnapshotBuffer).
    /// </summary>
    public abstract class NetObject : MonoBehaviour
    {
        public NetId Id { get; internal set; }

        /// <summary>Peer that simulates this object and sends its state (host unless ownership was transferred).</summary>
        public byte Authority { get; internal set; } = NetConst.HostPeer;

        /// <summary>True when this machine simulates the object (always true in single player).</summary>
        public bool HasAuthority => !Net.Active || Authority == Net.LocalPeer;

        /// <summary>True once registered with the replicator.</summary>
        public bool IsRegistered { get; internal set; }

        /// <summary>Max state sends per second for nearby receivers. Far receivers get a fraction (relevance LOD).</summary>
        public virtual float SendRateHz => 15f;

        /// <summary>Beyond this distance from a receiver's player the object is not updated for that receiver.</summary>
        public virtual float RelevanceRadius => 150f;

        /// <summary>Always send regardless of distance (death mass, global machines).</summary>
        public virtual bool AlwaysRelevant => false;

        /// <summary>Send state reliably instead of unreliably (rarely-changing objects: doors, machines).</summary>
        public virtual bool ReliableState => false;

        public virtual Vector3 RelevancePosition => transform.position;

        /// <summary>
        /// Authority side: write the full current state. Must be deterministic (same state → same bytes) because the
        /// replicator compares bytes to decide whether anything changed. Quantize before writing.
        /// </summary>
        public abstract void WriteState(BitWriter w);

        /// <summary>Non-authority side: apply a state written by <see cref="WriteState"/>, sampled at host time <paramref name="time"/>.</summary>
        public abstract void ReadState(BitReader r, double time);

        /// <summary>Called on every peer when authority moves (e.g. a prop is grabbed). Toggle physics/AI here.</summary>
        public virtual void OnAuthorityChanged(byte oldPeer, byte newPeer) { }

        /// <summary>Host only: may <paramref name="requester"/> take authority? Default: only if the host currently has it.</summary>
        public virtual bool CanTransferAuthority(byte requester) => Authority == NetConst.HostPeer;

        public virtual void OnNetRegistered() { }
        public virtual void OnNetUnregistered() { }

        protected virtual void OnDestroy()
        {
            if (IsRegistered) Replicator.Unregister(this);
        }
    }
}
