using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// One replicated "held item" slot of a player. Slots 0/1 are the hands; slot 2 is the body lamp: a flashlight
    /// carried in the bag still lights the world from the camera in vanilla (Item_Object_Flashlight.Execute, bag branch).
    /// </summary>
    public struct HeldSlot
    {
        public const float MaxIntensity = 4f;

        /// <summary>Item.prefabName (asset id, resolvable with CL_AssetManager on every machine); "" = empty.</summary>
        public string Prefab;
        /// <summary>The item's light is on (flashlight lamp active with charge, or a lamp on the held item).</summary>
        public bool LampOn;
        /// <summary>CL_Lamp.intensity of the item's lamp (flashlight brightness follows its charge).</summary>
        public float Intensity;

        public bool IsEmpty => string.IsNullOrEmpty(Prefab);

        public static int Quant(float v) => Mathf.RoundToInt(Mathf.Clamp(v, 0f, MaxIntensity) / MaxIntensity * 63f);

        public bool SameIdentity(in HeldSlot o) => (Prefab ?? "") == (o.Prefab ?? "") && LampOn == o.LampOn;
        public bool Same(in HeldSlot o) => SameIdentity(in o) && Quant(Intensity) == Quant(o.Intensity);

        public void Write(BitWriter w)
        {
            w.WriteString(Prefab ?? "", 64);
            w.WriteBool(LampOn);
            w.WriteRanged(Mathf.Clamp(Intensity, 0f, MaxIntensity), 0f, MaxIntensity, 6);
        }

        public static HeldSlot Read(BitReader r)
        {
            var s = new HeldSlot { Prefab = r.ReadString(64), LampOn = r.ReadBool(), Intensity = r.ReadRanged(0f, MaxIntensity, 6) };
            if (float.IsNaN(s.Intensity)) s.Intensity = 0f;
            return s;
        }
    }

    /// <summary>Owner → others, reliable, on change (+10 s refresh): what one hand (or the body lamp) holds.</summary>
    [NetMessage(PlayerMsgIds.HeldVisual, RateLimit = 40)]
    public struct HeldVisualMsg : INetMessage
    {
        public byte Slot;          // 0/1 = hand, 2 = body lamp
        public HeldSlot State;
        public void Write(BitWriter w) { w.WriteBits(Slot, 2); State.Write(w); }
        public void Read(BitReader r) { Slot = (byte)r.ReadBits(2); State = HeldSlot.Read(r); }
    }

    /// <summary>
    /// Held-item replication. The local player samples what each hand holds (prefab + lamp state) every frame and sends
    /// a reliable <see cref="HeldVisualMsg"/> per slot when it changes (identity changes at once, brightness drift at
    /// most every 0.5 s, everything again every 10 s). Not part of the 30 Hz pose stream. Joiners also get every
    /// player's slots in the "players" JoinSync blob. Remote avatars render them with <see cref="HeldItemVisual"/>.
    /// </summary>
    internal static class HeldItems
    {
        public const int Slots = 3;
        public const int BodySlot = 2;
        private const float DriftInterval = 0.5f, RefreshInterval = 10f, BagScanInterval = 0.5f;

        /// <summary>The local player's current slots (also written into the join sync by the host).</summary>
        public static readonly HeldSlot[] Local = new HeldSlot[Slots];

        private static readonly HeldSlot[] _sent = new HeldSlot[Slots];
        private static readonly bool[] _hasSent = new bool[Slots];
        private static readonly float[] _sentAt = new float[Slots];
        private static readonly Item[] _cacheItem = new Item[2];
        private static readonly CL_Lamp[] _cacheLamp = new CL_Lamp[2];
        private static float _nextBagScan, _nextRefresh;
        private static HeldSlot _bag;

        public static void ForceResend()
        {
            for (int i = 0; i < Slots; i++) _hasSent[i] = false;
            _nextBagScan = 0f;
        }

        // ---------------- local sampling + send ----------------

        public static void TickSend(ENT_Player p)
        {
            float now = Time.unscaledTime;
            bool alive = p != null && !p.dead && !Spectator.Active;
            for (int i = 0; i < 2; i++)
                Local[i] = alive && p.hands != null && i < p.hands.Length ? SampleHand(i, p.hands[i]) : default;
            if (!alive) _bag = default;
            else if (now >= _nextBagScan) { _nextBagScan = now + BagScanInterval; _bag = SampleBag(); }
            Local[BodySlot] = _bag;

            bool refresh = now >= _nextRefresh;
            if (refresh) _nextRefresh = now + RefreshInterval;
            for (int i = 0; i < Slots; i++)
            {
                var s = Local[i];
                if (_hasSent[i] && !refresh)
                {
                    if (s.Same(in _sent[i])) continue;
                    if (s.SameIdentity(in _sent[i]) && now - _sentAt[i] < DriftInterval) continue; // brightness drift: throttle
                }
                _sent[i] = s; _hasSent[i] = true; _sentAt[i] = now;
                Net.Send(new HeldVisualMsg { Slot = (byte)i, State = s }, Target.Others, Delivery.Reliable);
            }
        }

        private static HeldSlot SampleHand(int i, ENT_Player.Hand hand)
        {
            Item item = null;
            try { item = hand?.inventoryHand?.currentItem; } catch { }
            if (item == null || item.hasBeenDestroyed) { _cacheItem[i] = null; _cacheLamp[i] = null; return default; }
            var s = new HeldSlot { Prefab = item.prefabName ?? "" };
            try
            {
                var fl = item.GetDropObject(false) as Item_Object_Flashlight;
                if (fl != null && fl.lamp != null)
                {
                    // The flashlight's world lamp follows the hand while held (Item_Object_Flashlight.Execute).
                    s.LampOn = fl.lamp.gameObject.activeSelf && fl.lamp.enabled && fl.lamp.intensity > 0.01f;
                    s.Intensity = fl.lamp.intensity;
                    return s;
                }
                if (_cacheItem[i] != item)
                {
                    _cacheItem[i] = item;
                    _cacheLamp[i] = null;
                    var hi = item.GetHandItem();
                    if (hi != null) _cacheLamp[i] = hi.GetComponentInChildren<CL_Lamp>(false);
                }
                var l = _cacheLamp[i];
                if (l != null && l.enabled && l.gameObject.activeInHierarchy)
                {
                    s.LampOn = l.intensity > 0.01f;
                    s.Intensity = l.intensity;
                }
            }
            catch (Exception e) { CtLog.Debug("[Players] held lamp sample: " + e.Message); }
            return s;
        }

        /// <summary>Brightest flashlight carried in the bag (its lamp lights from the camera in vanilla).</summary>
        private static HeldSlot SampleBag()
        {
            var best = default(HeldSlot);
            try
            {
                var inv = Inventory.instance;
                if (inv?.bagItems == null) return best;
                foreach (var item in inv.bagItems)
                {
                    if (item == null || item.hasBeenDestroyed) continue;
                    var fl = item.GetDropObject(false) as Item_Object_Flashlight;
                    if (fl == null || fl.lamp == null || !fl.lamp.gameObject.activeSelf || !fl.lamp.enabled) continue;
                    if (fl.lamp.intensity <= 0.01f || fl.lamp.intensity <= best.Intensity) continue;
                    best = new HeldSlot { Prefab = item.prefabName ?? "", LampOn = true, Intensity = fl.lamp.intensity };
                }
            }
            catch (Exception e) { CtLog.Debug("[Players] bag lamp sample: " + e.Message); }
            return best;
        }

        // ---------------- receive ----------------

        public static void OnHeldVisual(HeldVisualMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.Slot >= Slots) return;
            var rp = RemotePlayers.GetOrAdd(ctx.Sender);
            if (rp != null) rp.Held[m.Slot] = m.State;
        }

        // ---------------- join sync (appended to the "players" blob) ----------------

        public static void WriteJoin(BitWriter w)
        {
            int n = Mathf.Min(1 + RemotePlayers.All.Count, NetConst.MaxPlayers);
            w.WriteBits((uint)n, 3);
            w.WriteByte(Net.LocalPeer);
            for (int i = 0; i < Slots; i++) Local[i].Write(w);
            int written = 1;
            foreach (var rp in RemotePlayers.All.Values)
            {
                if (written >= n) break;
                w.WriteByte(rp.Peer);
                for (int i = 0; i < Slots; i++) rp.Held[i].Write(w);
                written++;
            }
        }

        public static void ReadJoin(BitReader r)
        {
            if (r.Overflow) return;
            int n = (int)r.ReadBits(3);
            if (n > NetConst.MaxPlayers) n = NetConst.MaxPlayers;
            for (int k = 0; k < n && !r.Overflow; k++)
            {
                byte peer = r.ReadByte();
                var slots = new HeldSlot[Slots];
                for (int i = 0; i < Slots; i++) slots[i] = HeldSlot.Read(r);
                if (r.Overflow || peer == Net.LocalPeer) continue;
                var rp = RemotePlayers.GetOrAdd(peer);
                if (rp == null) continue;
                for (int i = 0; i < Slots; i++) rp.Held[i] = slots[i];
            }
        }

        public static string Label(RemotePlayer rp)
        {
            string a = rp.Held[0].Prefab, b = rp.Held[1].Prefab;
            bool ea = string.IsNullOrEmpty(a), eb = string.IsNullOrEmpty(b);
            if (ea && eb) return "";
            if (ea) return b;
            if (eb) return a;
            return a + " | " + b;
        }
    }
}
