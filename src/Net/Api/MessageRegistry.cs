using System;
using System.Collections.Generic;
using System.Reflection;

namespace ClimbTogether.Networking
{
    public static class MsgIds
    {
        public const ushort CoreBase = 0;
        public const ushort ReplBase = 64;
        public const ushort WorldBase = 128;
        public const ushort PlayersBase = 256;
        public const ushort EntitiesBase = 384;
        public const ushort InteractBase = 512;
        public const ushort EconomyBase = 640;
        public const ushort EventsBase = 704;
        public const ushort UiBase = 768;
        public const ushort VoiceBase = 832;
        public const ushort IntegrationBase = 896;
        public const ushort ExternalBase = 1024;
    }

    public static class MessageRegistry
    {
        private abstract class Entry
        {
            public ushort Id; public Type Type; public NetMessageAttribute Attr;
            public abstract void DecodeAndDispatch(BitReader r, MessageContext ctx, out bool overflow);
            public abstract bool Decode(BitReader r);
            public abstract void DispatchDecoded(MessageContext ctx);
            public abstract void DiscardDecoded();
        }

        private sealed class Entry<T> : Entry where T : struct, INetMessage
        {
            private T _decoded;

            public override void DecodeAndDispatch(BitReader r, MessageContext ctx, out bool overflow)
            {
                var m = default(T);
                m.Read(r);
                overflow = r.Overflow;
                if (!overflow) MessageBus.Dispatch(in m, ctx);
            }

            public override bool Decode(BitReader r)
            {
                var m = default(T);
                m.Read(r);
                if (r.Overflow) { _decoded = default; return false; }
                _decoded = m;
                return true;
            }

            public override void DispatchDecoded(MessageContext ctx)
            {
                var m = _decoded;
                _decoded = default;
                MessageBus.Dispatch(in m, ctx);
            }

            public override void DiscardDecoded() => _decoded = default;
        }

        private static readonly Dictionary<ushort, Entry> _byId = new Dictionary<ushort, Entry>();
        private static readonly Dictionary<Type, Entry> _byType = new Dictionary<Type, Entry>();

        public static void Ensure<T>() where T : struct, INetMessage
        {
            if (_byType.ContainsKey(typeof(T))) return;
            var attr = typeof(T).GetCustomAttribute<NetMessageAttribute>();
            if (attr == null) throw new InvalidOperationException($"{typeof(T).FullName} lacks [NetMessage(id)]");
            Register<T>(attr);
        }

        public static void Register<T>(NetMessageAttribute attr) where T : struct, INetMessage
        {
            if (_byType.ContainsKey(typeof(T))) return;
            if (_byId.TryGetValue(attr.Id, out var existing))
                throw new InvalidOperationException($"Message id {attr.Id} used by both {existing.Type.FullName} and {typeof(T).FullName}");
            var e = new Entry<T> { Id = attr.Id, Type = typeof(T), Attr = attr };
            _byId[attr.Id] = e; _byType[typeof(T)] = e;
        }

        public static int ScanAssembly(Assembly asm)
        {
            int n = 0;
            var types = LoadableTypes.Of(asm);
            var m = typeof(MessageRegistry).GetMethod(nameof(Register), BindingFlags.Public | BindingFlags.Static);
            foreach (var t in types)
            {
                var attr = t.GetCustomAttribute<NetMessageAttribute>();
                if (attr == null || !t.IsValueType || !typeof(INetMessage).IsAssignableFrom(t) || _byType.ContainsKey(t)) continue;
                m.MakeGenericMethod(t).Invoke(null, new object[] { attr });
                n++;
            }
            return n;
        }

        public static ushort GetId<T>() where T : struct, INetMessage
        {
            if (!_byType.TryGetValue(typeof(T), out var e)) { Ensure<T>(); e = _byType[typeof(T)]; }
            return e.Id;
        }

        public static bool TryGetAttribute(ushort id, out NetMessageAttribute attr)
        {
            if (_byId.TryGetValue(id, out var e)) { attr = e.Attr; return true; }
            attr = null; return false;
        }

        public static string NameOf(ushort id) => _byId.TryGetValue(id, out var e) ? e.Type.Name : "#" + id;

        public static bool DecodeAndDispatch(ushort id, BitReader r, MessageContext ctx)
        {
            if (!_byId.TryGetValue(id, out var e)) return false;
            e.DecodeAndDispatch(r, ctx, out bool overflow);
            if (overflow) CtLog.Warn($"Malformed {e.Type.Name} from peer {ctx.Sender} (read past end)");
            return !overflow;
        }

        internal static bool Decode(ushort id, BitReader r)
        {
            if (!_byId.TryGetValue(id, out var e)) return false;
            if (e.Decode(r)) return true;
            CtLog.Warn($"Malformed {e.Type.Name} (read past end)");
            return false;
        }

        internal static void DispatchDecoded(ushort id, MessageContext ctx)
        {
            if (_byId.TryGetValue(id, out var e)) e.DispatchDecoded(ctx);
        }

        internal static void DiscardDecoded(ushort id)
        {
            if (_byId.TryGetValue(id, out var e)) e.DiscardDecoded();
        }

        public static uint SchemaHash()
        {
            var ids = new List<ushort>(_byId.Keys); ids.Sort();
            uint h = 2166136261;
            foreach (var id in ids)
            {
                h = (h ^ id) * 16777619;
                foreach (char c in _byId[id].Type.FullName) h = (h ^ c) * 16777619;
            }
            return h;
        }
    }
}
