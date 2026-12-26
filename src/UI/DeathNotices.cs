using ClimbTogether.Game.Players;
using ClimbTogether.Networking;

namespace ClimbTogether.UI
{
    [NetMessage(MsgIds.UiBase + 6, RateLimit = 5)]
    public struct DeathNoticeMsg : INetMessage
    {
        public string Type;
        public string Killer;
        public void Write(BitWriter w) { w.WriteString(Type, 32); w.WriteString(Killer, 48); }
        public void Read(BitReader r) { Type = r.ReadString(32); Killer = r.ReadString(48); }
    }

    internal static class DeathNotices
    {
        internal static void Init()
        {
            Net.On<DiedMsg>(OnDied);
            Net.On<DeathNoticeMsg>(OnNotice);
        }

        private static void OnDied(DiedMsg m, MessageContext ctx)
        {
            if (!ctx.IsLocal) return;
            string killer = null;
            string type = m.Type;
            try { killer = Killcam.KillerName; if (Killcam.KilledByPlayer) type = ""; } catch { }
            Net.Send(new DeathNoticeMsg { Type = UiStyle.Sanitize(type, 32), Killer = UiStyle.Sanitize(killer, 48) }, Target.All, Delivery.Reliable);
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
