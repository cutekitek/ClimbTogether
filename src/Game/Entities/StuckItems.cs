using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    [NetMessage(MsgIds.EntitiesBase + 51, RateLimit = 30)]
    public struct ItemStuckMsg : INetMessage
    {
        public NetId Id;
        public byte Peer;
        public Vector3 Offset;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Peer); w.WriteVector3(Offset); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Peer = r.ReadByte(); Offset = r.ReadVector3(); }
    }

    public sealed class StuckItem : MonoBehaviour
    {
        public byte Peer;
        public Vector3 Offset;
        public bool Announce;

        private Item_Object _item;

        private void Awake() => _item = GetComponent<Item_Object>();

        private void LateUpdate()
        {
            var player = PlayerRegistry.Get(Peer);
            bool carried = _item != null && _item.itemData != null && _item.itemData.inventory != null;
            if (carried || player == null || !player.Alive || player.TargetObject == null) { Destroy(this); return; }
            transform.position = player.TargetObject.transform.position + Offset;
            if (!Announce) return;
            var net = GetComponent<NetObject>();
            if (net == null || !net.IsRegistered) return;
            Announce = false;
            Net.Send(new ItemStuckMsg { Id = net.Id, Peer = Peer, Offset = Offset }, Target.Others, Delivery.Reliable);
            CtLog.Info($"[Entities] {name} {net.Id} stuck to {player}");
        }
    }

    internal static class StuckItems
    {
        private const float MaxOffset = 4f;

        internal static void OnItemPlaced(GameObject go, Collider hit)
        {
            if (ProjectilePlayerHits.PlayerOf(hit, out var root) == null) return;
            var softParent = go.GetComponent<UT_SoftParent>();
            if (softParent == null) return;
            byte peer = ProjectilePlayerHits.PeerOf(root);
            var player = PlayerRegistry.Get(peer);
            if (player == null || player.TargetObject == null) return;
            softParent.ClearParent();
            softParent.enabled = false;
            Object.Destroy(softParent);
            Attach(go, peer, go.transform.position - player.TargetObject.transform.position).Announce = true;
        }

        internal static void OnMessage(ItemStuckMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Players.Finite.Ok(m.Offset) || m.Offset.sqrMagnitude > MaxOffset * MaxOffset) return;
            if (!Replicator.TryGet(m.Id, out var net) || net == null || net.Authority != ctx.Sender || net.GetComponent<Item_Object>() == null) return;
            Attach(net.gameObject, m.Peer, m.Offset);
        }

        private static StuckItem Attach(GameObject go, byte peer, Vector3 offset)
        {
            var stuck = go.GetComponent<StuckItem>();
            if (stuck == null) stuck = go.AddComponent<StuckItem>();
            stuck.Peer = peer;
            stuck.Offset = offset;
            return stuck;
        }
    }
}
