using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy
{
    [NetMessage(MsgIds.EconomyBase + 2, RateLimit = 4)]
    public struct PerkList : INetMessage
    {
        public string[] Ids; public byte[] Stacks;
        public void Write(BitWriter w)
        {
            int n = Ids == null ? 0 : Math.Min(Ids.Length, 64);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) { w.WriteString(Ids[i] ?? "", 96); w.WriteByte(Stacks[i]); }
        }
        public void Read(BitReader r)
        {
            uint n = Math.Min(r.ReadVarUInt(), 64u);
            Ids = new string[n]; Stacks = new byte[n];
            for (int i = 0; i < n && !r.Overflow; i++) { Ids[i] = r.ReadString(96); Stacks[i] = r.ReadByte(); }
        }
    }

    public static class Perks
    {
        private sealed class RemotePerk
        {
            public string Id; public int Stack; public Perk Proxy;
            public Denizen Hunted; public float NextHuntCheck;
        }

        private static readonly Dictionary<byte, Dictionary<string, RemotePerk>> _remote = new Dictionary<byte, Dictionary<string, RemotePerk>>();
        private static readonly Dictionary<byte, string> _remoteSummary = new Dictionary<byte, string>();
        private static readonly Dictionary<byte, HashSet<string>> _remoteSets = new Dictionary<byte, HashSet<string>>();
        private static readonly Dictionary<byte, Dictionary<string, int>> _remoteStacks = new Dictionary<byte, Dictionary<string, int>>();
        private static string _lastSentSig = "";
        private static float _nextPoll;
        internal static readonly AccessTools.FieldRef<PerkModule, Perk> ModulePerk = AccessTools.FieldRefAccess<PerkModule, Perk>("perk");

        public static void Init()
        {
            Net.On<PerkList>(OnList);
            JoinSync.Register("perks", 22, WriteJoin, ReadJoin);
        }

        private static string LocalSummary()
        {
            var p = ENT_Player.GetPlayer();
            if (p == null || p.perks == null) return "";
            var sb = new StringBuilder();
            foreach (var perk in p.perks)
            {
                if (perk == null || string.IsNullOrEmpty(perk.id)) continue;
                if (sb.Length > 0) sb.Append(',');
                sb.Append(perk.id);
            }
            return sb.ToString();
        }

        private static void WriteJoin(BitWriter w)
        {
            var list = new List<KeyValuePair<byte, string>>(_remoteSummary) { new KeyValuePair<byte, string>(Net.LocalPeer, LocalSummary()) };
            w.WriteVarUInt((uint)list.Count);
            foreach (var kv in list) { w.WriteByte(kv.Key); w.WriteString(kv.Value ?? "", 4096); WriteStacks(w, kv.Key == Net.LocalPeer ? LocalStacks() : _remoteStacks.TryGetValue(kv.Key, out var st) ? st : null); }
            SharedPerkEffects.WriteJoin(w);
        }

        private static Dictionary<string, int> LocalStacks()
        {
            var stacks = new Dictionary<string, int>();
            var p = ENT_Player.GetPlayer();
            if (p == null || p.perks == null) return stacks;
            foreach (var perk in p.perks) if (perk != null && !string.IsNullOrEmpty(perk.id)) stacks[perk.id] = perk.stackAmount;
            return stacks;
        }

        private const int MaxStacks = 256;

        private static void WriteStacks(BitWriter w, Dictionary<string, int> stacks)
        {
            int n = stacks == null ? 0 : Math.Min(stacks.Count, MaxStacks);
            w.WriteVarUInt((uint)n);
            if (n == 0) return;
            foreach (var kv in stacks) { if (n-- <= 0) break; w.WriteString(kv.Key, 96); w.WriteByte((byte)Mathf.Clamp(kv.Value, 0, 255)); }
        }

        private static Dictionary<string, int> ReadStacks(BitReader r)
        {
            var stacks = new Dictionary<string, int>();
            uint n = r.ReadVarUInt();
            if (n > MaxStacks) { r.MarkOverflow(); return stacks; }
            for (uint i = 0; i < n && !r.Overflow; i++) { string id = r.ReadString(96); byte s = r.ReadByte(); if (!string.IsNullOrEmpty(id)) stacks[id] = s; }
            return stacks;
        }

        private static void ReadJoin(BitReader r)
        {
            uint n = Math.Min(r.ReadVarUInt(), (uint)NetConst.MaxPlayers + 1);
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                byte peer = r.ReadByte();
                string s = r.ReadString(4096);
                var stacks = ReadStacks(r);
                if (r.Overflow) return;
                if (peer == Net.LocalPeer || peer >= NetConst.MaxPlayers) continue;
                SetSummary(peer, s);
                _remoteStacks[peer] = stacks;
            }
            if (r.Overflow) return;
            SharedPerkEffects.ReadJoin(r);
        }

        public static void Reset()
        {
            foreach (var peer in new List<byte>(_remote.Keys)) OnPeerLeft(peer);
            _remote.Clear(); _remoteSummary.Clear(); _remoteSets.Clear(); _remoteStacks.Clear(); _lastSentSig = "";
        }

        public static string RemoteSummary(byte peer) => _remoteSummary.TryGetValue(peer, out var s) ? s : "";

        public static bool RemoteHas(byte peer, string id) => !string.IsNullOrEmpty(id) && _remoteSets.TryGetValue(peer, out var set) && set.Contains(id);

        public static bool HasPitonEnthusiast(byte peer)
        {
            if (!_remoteSets.TryGetValue(peer, out var set)) return false;
            foreach (var id in set) if (SharedPerkEffects.IsPersonal(id)) return true;
            return false;
        }

        private static void SetSummary(byte peer, string s)
        {
            if (string.IsNullOrEmpty(s)) { _remoteSummary.Remove(peer); _remoteSets.Remove(peer); return; }
            _remoteSummary[peer] = s;
            _remoteSets[peer] = new HashSet<string>(s.Split(','));
        }

        public static int RemoteStack(byte peer, string id)
        {
            if (!RemoteHas(peer, id)) return 0;
            return _remoteStacks.TryGetValue(peer, out var st) && st.TryGetValue(id, out int n) ? Mathf.Max(1, n) : 1;
        }


        internal static void MarkDirty() => _nextPoll = 0f;

        internal static void Republish() { _lastSentSig = ""; _nextPoll = 0f; }

        public static void Update()
        {
            if (!Net.Active) return;
            if (Time.time >= _nextPoll)
            {
                _nextPoll = Time.time + 1f;
                PublishIfChanged();
            }
            if (Net.IsHost) TickHostProxies();
        }

        private static void PublishIfChanged()
        {
            var p = ENT_Player.GetPlayer();
            if (p == null || p.perks == null) return;
            var ids = new List<string>(); var stacks = new List<byte>();
            var sb = new StringBuilder();
            foreach (var perk in p.perks)
            {
                if (perk == null || string.IsNullOrEmpty(perk.id)) continue;
                ids.Add(perk.id); stacks.Add((byte)Mathf.Clamp(perk.stackAmount, 0, 255));
                sb.Append(perk.id).Append('x').Append(perk.stackAmount).Append(';');
            }
            string sig = sb.ToString();
            if (sig == _lastSentSig) return;
            _lastSentSig = sig;
            Net.Send(new PerkList { Ids = ids.ToArray(), Stacks = stacks.ToArray() }, Target.Others);
        }


        private static void OnList(PerkList m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.Ids == null) return;
            SetSummary(ctx.Sender, string.Join(",", m.Ids));
            var stacks = new Dictionary<string, int>();
            for (int i = 0; i < m.Ids.Length; i++) if (!string.IsNullOrEmpty(m.Ids[i])) stacks[m.Ids[i]] = m.Stacks[i];
            _remoteStacks[ctx.Sender] = stacks;
            if (!Net.IsHost) return;
            if (!_remote.TryGetValue(ctx.Sender, out var set)) _remote[ctx.Sender] = set = new Dictionary<string, RemotePerk>();
            var seen = new HashSet<string>();
            for (int i = 0; i < m.Ids.Length; i++)
            {
                string id = m.Ids[i];
                if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
                if (set.TryGetValue(id, out var rp))
                {
                    rp.Stack = m.Stacks[i];
                    if (rp.Proxy != null) rp.Proxy.stackAmount = Mathf.Max(1, rp.Stack);
                    continue;
                }
                set[id] = rp = new RemotePerk { Id = id, Stack = m.Stacks[i] };
                CreateProxy(rp);
            }
            foreach (var id in new List<string>(set.Keys))
                if (!seen.Contains(id)) { DestroyProxy(set[id]); set.Remove(id); }
        }

        private static void CreateProxy(RemotePerk rp)
        {
            try
            {
                var asset = CL_AssetManager.GetPerkAsset(rp.Id);
                if (asset == null) return;
                if (SessionBans.IsBannedPerk(asset)) { CtLog.Info($"[Perks] {rp.Id} of a remote player is disabled in multiplayer: no host proxy"); return; }
                if (asset.flags != null && !SharedPerkEffects.IsPersonal(rp.Id)) foreach (var f in asset.flags) CL_GameManager.SetGameFlag(f, true);
                if (!HasWorldModule(asset)) return;
                rp.Proxy = UnityEngine.Object.Instantiate(asset);
                rp.Proxy.stackAmount = Mathf.Max(1, rp.Stack);
                foreach (var mod in rp.Proxy.modules)
                {
                    if (mod is PerkModule_WorldEntityReplacer wer) { wer.Initialize(rp.Proxy, true); }
                    else if (mod != null) ModulePerk(mod) = rp.Proxy;
                }
            }
            catch (Exception e) { CtLog.Warn("[Perks] proxy " + rp.Id + ": " + e.Message); }
        }

        private static bool HasWorldModule(Perk p)
        {
            if (p.modules == null) return false;
            foreach (var m in p.modules)
                if (m is PerkModule_MassController || m is PerkModule_WorldEntityReplacer || m is PerkModule_Hunted) return true;
            return false;
        }

        private static void DestroyProxy(RemotePerk rp)
        {
            if (rp.Proxy == null) return;
            try
            {
                foreach (var mod in rp.Proxy.modules)
                    if (mod is PerkModule_WorldEntityReplacer wer) wer.OnDestroy(rp.Proxy);
                if (rp.Hunted != null) UnityEngine.Object.Destroy(rp.Hunted.gameObject);
                UnityEngine.Object.Destroy(rp.Proxy);
            }
            catch (Exception e) { CtLog.Warn("[Perks] destroy proxy: " + e.Message); }
            rp.Proxy = null;
        }

        public static void OnPeerLeft(byte peer)
        {
            _remoteSummary.Remove(peer);
            _remoteSets.Remove(peer);
            _remoteStacks.Remove(peer);
            if (!_remote.TryGetValue(peer, out var set)) return;
            foreach (var rp in set.Values) DestroyProxy(rp);
            _remote.Remove(peer);
        }

        internal static bool LocalWorldPerksRun => !Net.Active || Net.IsHost && PlayerRegistry.Local != null && PlayerRegistry.Local.Alive;

        private static void TickHostProxies()
        {
            foreach (var kv in _remote)
            {
                var pl = PlayerRegistry.Get(kv.Key);
                foreach (var rp in kv.Value.Values)
                {
                    if (rp.Proxy == null || rp.Proxy.modules == null) continue;
                    foreach (var mod in rp.Proxy.modules)
                    {
                        if (mod is PerkModule_MassController mc) { if (pl != null && pl.Alive) MassSpeed.Apply(mc.massMult); }
                        else if (mod is PerkModule_Hunted h && pl != null && pl.Alive && pl.TargetObject != null && !ClimbTogether.Game.Interact.Areas.IsAway(pl) && Time.time >= rp.NextHuntCheck)
                        {
                            rp.NextHuntCheck = Time.time + 1f;
                            if ((rp.Hunted == null || rp.Hunted.IsDead()) && h.huntEntity != null)
                            {
                                if (rp.Hunted != null) UnityEngine.Object.Destroy(rp.Hunted.gameObject);
                                rp.Hunted = UnityEngine.Object.Instantiate(h.huntEntity, pl.Position + h.spawnOffset, Quaternion.identity);
                                SpawnRouting.Announce(rp.Hunted.gameObject);
                            }
                        }
                    }
                }
            }
        }

        public static string Describe()
        {
            int proxies = 0;
            foreach (var s in _remote.Values) foreach (var rp in s.Values) if (rp.Proxy != null) proxies++;
            return $"perks remotePlayers={_remoteSummary.Count} worldProxies={proxies}";
        }
    }

    public static class MassSpeed
    {
        public static Action<float> Apply = _ => { };
    }


    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.AddPerk))]
    internal static class Patch_ENT_Player_AddPerk
    {
        private static bool Prefix(ref Perk __result)
        {
            if (!Net.Active || !ClimbTogether.Game.Interact.InteractScope.LocalEffectsBlocked) return true;
            __result = null;
            return false;
        }

        private static void Postfix() { if (Net.Active) Perks.MarkDirty(); }
    }

    [HarmonyPatch(typeof(PerkModule_MassController), nameof(PerkModule_MassController.Update))]
    internal static class Patch_PerkModule_MassController_Update
    {
        private static bool Prefix() => Perks.LocalWorldPerksRun;
    }

    [HarmonyPatch(typeof(PerkModule_WorldEntityReplacer), nameof(PerkModule_WorldEntityReplacer.Initialize))]
    internal static class Patch_PerkModule_WorldEntityReplacer_Initialize
    {
        private static bool Prefix(PerkModule_WorldEntityReplacer __instance, Perk p)
        {
            if (!Net.IsClient) return true;
            Perks.ModulePerk(__instance) = p;
            return false;
        }
    }

    [HarmonyPatch(typeof(PerkModule_WorldEntityReplacer), nameof(PerkModule_WorldEntityReplacer.OnDestroy))]
    internal static class Patch_PerkModule_WorldEntityReplacer_OnDestroy
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(PerkModule_Hunted), nameof(PerkModule_Hunted.Update))]
    internal static class Patch_PerkModule_Hunted_Update
    {
        private static bool Prefix() => Perks.LocalWorldPerksRun;
    }

    [HarmonyPatch(typeof(PerkModule_MassProximityEffect), nameof(PerkModule_MassProximityEffect.Update))]
    internal static class Patch_PerkModule_MassProximityEffect_Update
    {
        private static readonly AccessTools.FieldRef<PerkModule_MassProximityEffect, List<ParticleSystem>> Effects =
            AccessTools.FieldRefAccess<PerkModule_MassProximityEffect, List<ParticleSystem>>("spawnedEffects");
        private static readonly AccessTools.FieldRef<PerkModule_MassProximityEffect, AudioSource> Loop =
            AccessTools.FieldRefAccess<PerkModule_MassProximityEffect, AudioSource>("proximityAudioSourceObject");

        private static bool Prefix(PerkModule_MassProximityEffect __instance)
        {
            if (!Net.Active || PlayerRegistry.Local == null || PlayerRegistry.Local.Alive) return true;
            var effects = Effects(__instance);
            if (effects != null)
                foreach (var effect in effects)
                    if (effect != null && effect.isPlaying) effect.Stop();
            var loop = Loop(__instance);
            if (loop != null) loop.volume = 0f;
            return false;
        }
    }
}
