using ClimbTogether.Game.Players;
using ClimbTogether.Networking;

namespace ClimbTogether.UI
{
    /// <summary>
    /// Dying peer → all (relayed by the host): the cause of its death as the dying machine knows it (the game's death
    /// type, plus the killer its killcam resolved). Sent right after <see cref="DiedMsg"/>; the name comes from the
    /// sender context, never the payload.
    /// </summary>
    [NetMessage(MsgIds.UiBase + 6, RateLimit = 5)]
    public struct DeathNoticeMsg : INetMessage
    {
        public string Type;
        public string Killer;
        public void Write(BitWriter w) { w.WriteString(Type, 32); w.WriteString(Killer, 48); }
        public void Read(BitReader r) { Type = r.ReadString(32); Killer = r.ReadString(48); }
    }

    /// <summary>
    /// "Alex was killed by Spitter": a toast + chat line on every other peer, and a chat line "You ..." on the dying
    /// machine (its killcam already shows the death). Listens to the Players module's <see cref="DiedMsg"/> (the local
    /// dispatch on the dying machine) instead of patching the death flow; wording in <see cref="DeathText"/>.
    /// </summary>
    internal static class DeathNotices
    {
        internal static void Init()
        {
            Net.On<DiedMsg>(OnDied);
            Net.On<DeathNoticeMsg>(OnNotice);
        }

        private static void OnDied(DiedMsg m, MessageContext ctx)
        {
            if (!ctx.IsLocal) return; // only the dying machine knows the killer
            string killer = null;
            try { killer = Killcam.KillerName; } catch { }
            Net.Send(new DeathNoticeMsg { Type = UiStyle.Sanitize(m.Type, 32), Killer = UiStyle.Sanitize(killer, 48) }, Target.All, Delivery.Reliable);
        }

        private static void OnNotice(DeathNoticeMsg m, MessageContext ctx)
        {
            var peer = Net.GetPeer(ctx.Sender);
            if (peer == null && !ctx.IsLocal) return;
            string type = UiStyle.Sanitize(m.Type, 32).ToLowerInvariant();
            string killer = UiStyle.Sanitize(m.Killer, 48);
            if (ctx.IsLocal)
            {
                ChatFeed.System(DeathText.Compose(null, type, killer));
                return;
            }
            string who = UiStyle.Sanitize(peer?.Name, 24);
            if (who.Length == 0) who = "Player " + ctx.Sender;
            string text = DeathText.Compose(who, type, killer);
            ChatFeed.System(text);
            if (UiConfig.DeathToastsValue) Toasts.Show(text, ToastKind.Alert);
        }
    }
}
