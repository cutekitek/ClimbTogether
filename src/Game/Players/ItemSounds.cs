using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [NetMessage(MsgIds.PlayersBase + 53, RateLimit = 40)]
    public struct ItemSoundMsg : INetMessage
    {
        public byte Hand;
        public bool Inventory;
        public float Volume;
        public string Prefab;
        public string Sound;

        public void Write(BitWriter w)
        {
            w.WriteBits(Hand, 1); w.WriteBool(Inventory); w.WriteRanged(Mathf.Clamp(Volume, 0f, 2f), 0f, 2f, 7);
            w.WriteString(Prefab ?? "", 96); w.WriteString(Sound ?? "", 64);
        }

        public void Read(BitReader r)
        {
            Hand = (byte)r.ReadBits(1); Inventory = r.ReadBool(); Volume = r.ReadRanged(0f, 2f, 7);
            Prefab = r.ReadString(96); Sound = r.ReadString(64);
        }
    }

    internal static class ItemSounds
    {
        public const string InventoryDrop = "inventory:inventory-drop";

        private static readonly AccessTools.FieldRef<Inventory, UT_AudioClipHandler> InventoryAud = AccessTools.FieldRefAccess<Inventory, UT_AudioClipHandler>("aud");
        private static readonly Dictionary<string, (UT_AudioClipHandler handler, UT_AudioClipHandler.AudioSet set)> _sets =
            new Dictionary<string, (UT_AudioClipHandler, UT_AudioClipHandler.AudioSet)>();

        public static int Sent, Played, Unresolved;

        internal static void AfterHandlerSound(UT_AudioClipHandler h, string sound, float volume)
        {
            if (!Net.Active || Net.Suppressed || h == null || string.IsNullOrEmpty(sound)) return;
            var inv = Inventory.instance;
            if (inv?.itemHands == null) return;
            for (int i = 0; i < inv.itemHands.Length && i < 2; i++)
            {
                var item = inv.itemHands[i]?.currentItem;
                var hi = item?.GetHandItem();
                if (hi == null || !h.transform.IsChildOf(hi.transform)) continue;
                if (!h.HasSound(sound)) return;
                Send(new ItemSoundMsg { Hand = (byte)i, Volume = volume, Prefab = item.prefabName, Sound = sound });
                return;
            }
        }

        internal static void AfterLocalDrop(Inventory inv, Item item)
        {
            if (!Net.Active || Net.Suppressed || item == null || inv != Inventory.instance) return;
            int hand = 0;
            if (inv.itemHands != null)
                for (int i = 0; i < inv.itemHands.Length && i < 2; i++) if (inv.itemHands[i]?.currentItem == item) hand = i;
            Send(new ItemSoundMsg { Hand = (byte)hand, Inventory = true, Volume = 1f, Prefab = "", Sound = InventoryDrop });
        }

        private static void Send(ItemSoundMsg m)
        {
            Net.Send(m, Target.Others, Delivery.Unreliable);
            Sent++;
        }

        public static void OnItemSound(ItemSoundMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            try
            {
                if (!RemotePlayers.All.TryGetValue(ctx.Sender, out var rp) || !SourcePos(rp, m.Hand, out var pos)) return;
                var handler = m.Inventory ? (Inventory.instance != null ? InventoryAud(Inventory.instance) : null) : AssetHandler(m.Prefab);
                if (!Resolve(m.Inventory ? "inventory" : m.Prefab, handler, m.Sound, out var h, out var set)) { Unresolved++; return; }
                if (set.loop || set.clips == null || set.clips.Count == 0) return;
                var clip = set.clips[UnityEngine.Random.Range(0, set.clips.Count)];
                if (clip == null) return;
                float vol = UnityEngine.Random.Range(set.minVolume, set.maxVolume) * h.globalVolume * m.Volume;
                AudioManager.PlaySound(clip, pos, vol, UnityEngine.Random.Range(set.minPitch, set.maxPitch), 1f, false, set.reverbZoneMix,
                    set.useCustomMixerGroup ? set.customMixerGroup : null);
                Played++;
            }
            catch (Exception e) { CtLog.Debug("[Players] item sound: " + e.Message); }
        }

        private static bool SourcePos(RemotePlayer rp, int hand, out Vector3 pos)
        {
            pos = default;
            var av = rp.Avatar;
            if (av != null && av.Hands != null && hand < av.Hands.Length && av.Hands[hand].Shown && av.Hands[hand].Root != null)
            {
                pos = av.Hands[hand].Root.transform.position;
                return true;
            }
            if (av != null && av.Visible) { pos = av.HeadPosition; return true; }
            if (!rp.Resolved) return false;
            pos = rp.WorldPos;
            return true;
        }

        private static UT_AudioClipHandler AssetHandler(string prefab)
        {
            if (string.IsNullOrEmpty(prefab)) return null;
            try { return CL_AssetManager.GetItemObjectPrefab(prefab)?.itemData?.handItemAsset?.GetComponentInChildren<UT_AudioClipHandler>(true); }
            catch { return null; }
        }

        private static bool Resolve(string owner, UT_AudioClipHandler handler, string sound, out UT_AudioClipHandler h, out UT_AudioClipHandler.AudioSet set)
        {
            h = null; set = null;
            if (string.IsNullOrEmpty(sound)) return false;
            string key = owner + "|" + sound;
            if (_sets.TryGetValue(key, out var hit) && hit.handler != null) { h = hit.handler; set = hit.set; return set != null; }
            if (handler == null) return false;
            int c = sound.IndexOf(':');
            if (c <= 0) return false;
            string group = sound.Substring(0, c), name = sound.Substring(c + 1);
            foreach (var other in handler.GetComponentsInChildren<UT_AudioClipHandler>(true))
            {
                if (other.groups == null) continue;
                foreach (var g in other.groups)
                {
                    if (g?.audioSets == null || g.name != group) continue;
                    foreach (var s in g.audioSets)
                        if (s != null && s.name == name) { h = other; set = s; _sets[key] = (h, set); return true; }
                }
            }
            _sets[key] = (handler, null);
            return false;
        }

        public static string Describe() => $"item sounds sent {Sent}, played {Played}, unresolved {Unresolved}";
    }

    [HarmonyPatch]
    internal static class ItemSoundPatches
    {
        [HarmonyPatch(typeof(UT_AudioClipHandler), nameof(UT_AudioClipHandler.PlaySound), new[] { typeof(string) })]
        [HarmonyPostfix]
        private static void PlayPostfix(UT_AudioClipHandler __instance, string sound)
        {
            try { ItemSounds.AfterHandlerSound(__instance, sound, 1f); } catch (Exception e) { CtLog.Debug("[Players] item sound send: " + e.Message); }
        }

        [HarmonyPatch(typeof(UT_AudioClipHandler), nameof(UT_AudioClipHandler.PlaySound), new[] { typeof(string), typeof(float) })]
        [HarmonyPostfix]
        private static void PlayVolumePostfix(UT_AudioClipHandler __instance, string sound, float volume)
        {
            try { ItemSounds.AfterHandlerSound(__instance, sound, volume); } catch (Exception e) { CtLog.Debug("[Players] item sound send: " + e.Message); }
        }

        [HarmonyPatch(typeof(Inventory), nameof(Inventory.DropItemIntoWorld))]
        [HarmonyPostfix]
        private static void DropPostfix(Inventory __instance, Item item)
        {
            try { ItemSounds.AfterLocalDrop(__instance, item); } catch (Exception e) { CtLog.Debug("[Players] drop sound send: " + e.Message); }
        }
    }
}
