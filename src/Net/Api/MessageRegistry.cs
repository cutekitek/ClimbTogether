using System;
using System.Collections.Generic;
using System.Reflection;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Wire-id allocation. Each module owns a range; never reuse or renumber an id once shipped
    /// (bump <see cref="NetConst.ProtocolVersion"/> instead).
    /// </summary>
    public static class MsgIds
    {
        public const ushort CoreBase = 0;       // 0..63    session: hello/welcome/ping/kick/chat/relay
        public const ushort ReplBase = 64;      // 64..127  replication: snapshots, spawn/despawn, ownership, join-sync
        public const ushort WorldBase = 128;    // 128..191 session config, level chain, flags, lifecycle, pause, offset
        public const ushort PlayersBase = 192;  // 192..255 poses, hands, damage/death/respawn, proxies
        public const ushort EntitiesBase = 256; // 256..319 denizens, damage, projectiles, death mass
        public const ushort InteractBase = 320; // 320..383 handholds, props, devices, vehicles, items
        public const ushort EconomyBase = 384;  // 384..415 roaches, perks, purchases
        public const ushort EventsBase = 416;   // 416..447 session events, announcements, console
        public const ushort UiBase = 448;       // 448..479 lobby UI, chat, pings
        public const ushort ExternalBase = 1024;// 1024+    other mods (register via MessageRegistry.Register)
    }

    /// <summary>Maps message ids ↔ struct types and decodes/dispatches without reflection on the hot path.</summary>
    public static class MessageRegistry
    {
        private abstract class Entry
        {
            public ushort Id; public Type Type; public NetMessageAttribute Attr;
            public abstract void DecodeAndDispatch(BitReader r, MessageContext ctx, out bool overflow);
        }

        private sealed class Entry<T> : Entry where T : struct, INetMessage
        {
            public override void DecodeAndDispatch(BitReader r, MessageContext ctx, out bool overflow)
            {
                var m = default(T);
                m.Read(r);
                overflow = r.Overflow;
                if (!overflow) MessageBus.Dispatch(in m, ctx);
            }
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

        /// <summary>Registers every [NetMessage] struct in an assembly (called once at plugin start).</summary>
        public static int ScanAssembly(Assembly asm)
        {
            int n = 0;
            Type[] types;
            try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = Array.FindAll(e.Types, t => t != null); }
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

        /// <summary>Decodes the payload for <paramref name="id"/> and dispatches it. False if unknown or malformed.</summary>
        public static bool DecodeAndDispatch(ushort id, BitReader r, MessageContext ctx)
        {
            if (!_byId.TryGetValue(id, out var e)) return false;
            e.DecodeAndDispatch(r, ctx, out bool overflow);
            if (overflow) CtLog.Warn($"Malformed {e.Type.Name} from peer {ctx.Sender} (read past end)");
            return !overflow;
        }

        /// <summary>Stable hash of the registered id→type-name table, exchanged at handshake to detect mismatched builds.</summary>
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
