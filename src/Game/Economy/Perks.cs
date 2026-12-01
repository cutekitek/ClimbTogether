using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy
{
    /// <summary>Peer → others: the sender's current perks (id + stack). Sent on change.</summary>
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

    /// <summary>
    /// Perks are per player (ENT_Player.perks / curBuffs). World-affecting perk modules run once, on the host:
    /// <list type="bullet">
    /// <item>Clients skip PerkModule_MassController.Update, PerkModule_WorldEntityReplacer.Initialize/OnDestroy and
    /// PerkModule_Hunted.Update.</item>
    /// <item>Clients publish their perk list; the host keeps a proxy instance per remote perk and runs those world
    /// modules for it (mass speed via <see cref="MassSpeed"/>, entity replacer scopes, a hunter spawned at the remote
    /// player and announced through SpawnRouting) and sets the perk's flags with CL_GameManager.SetGameFlag (WS-C
    /// replicates flags).</item>
    /// <item>ENT_Player.AddPerk during a remote apply is skipped: a remotely triggered event never gives OUR player
    /// a perk.</item>
    /// </list>
    /// PerkModule_ObjectSpawner stays on the owner's machine; its spawns are replicated by Interact's runtime-spawn
    /// adoption (client-owned) when they are items/props.
    /// </summary>
    public static class Perks
    {
        private sealed class RemotePerk
        {
            public string Id; public int Stack; public Perk Proxy;
            public Denizen Hunted; public float NextHuntCheck;
        }

        private static readonly Dictionary<byte, Dictionary<string, RemotePerk>> _remote = new Dictionary<byte, Dictionary<string, RemotePerk>>();
        private static readonly Dictionary<byte, string> _remoteSummary = new Dictionary<byte, string>();
        private static string _lastSentSig = "";
        private static float _nextPoll;
        internal static readonly AccessTools.FieldRef<PerkModule, Perk> ModulePerk = AccessTools.FieldRefAccess<PerkModule, Perk>("perk");

        public static void Init()
        {
            Net.On<PerkList>(OnList);
        }

        public static void Reset()
        {
            foreach (var peer in new List<byte>(_remote.Keys)) OnPeerLeft(peer);
            _remote.Clear(); _remoteSummary.Clear(); _lastSentSig = "";
        }

        public static string RemoteSummary(byte peer) => _remoteSummary.TryGetValue(peer, out var s) ? s : "";

        // ---------------- publish own perks ----------------

        internal static void MarkDirty() => _nextPoll = 0f;

        /// <summary>Resend the own perk list (a peer joined and has none of it yet).</summary>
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

        // ---------------- host proxies ----------------

        private static void OnList(PerkList m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.Ids == null) return;
            _remoteSummary[ctx.Sender] = string.Join(",", m.Ids);
            if (!Net.IsHost) return;
            if (!_remote.TryGetValue(ctx.Sender, out var set)) _remote[ctx.Sender] = set = new Dictionary<string, RemotePerk>();
            var seen = new HashSet<string>();
            for (int i = 0; i < m.Ids.Length; i++)
            {
                string id = m.Ids[i];
                if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
                if (set.TryGetValue(id, out var rp)) { rp.Stack = m.Stacks[i]; continue; }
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
                // flags are world state: the host sets them once (flag sync replicates)
                if (asset.flags != null) foreach (var f in asset.flags) CL_GameManager.SetGameFlag(f, true);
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
            if (!_remote.TryGetValue(peer, out var set)) return;
            foreach (var rp in set.Values) DestroyProxy(rp);
            _remote.Remove(peer);
        }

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
                        if (mod is PerkModule_MassController mc) MassSpeed.Apply(mc.massMult);
                        else if (mod is PerkModule_Hunted h && pl != null && pl.Alive && Time.time >= rp.NextHuntCheck)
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

    /// <summary>
    /// Death-mass speed multiplier sink. Default: the game's own per-frame multipliers (what PerkModule_MassController
    /// does). WS-E may replace <see cref="Apply"/> to route through its MassControl service.
    /// </summary>
    public static class MassSpeed
    {
        private static readonly System.Reflection.MethodInfo FaceGlobal = AccessTools.Method(typeof(DEN_Face), "SetGlobalUpdateSpeedMultiplier");

        public static Action<float> Apply = mult =>
        {
            if (DEN_DeathFloor.instance != null) DEN_DeathFloor.instance.SetUpdateSpeedMultiplier(mult);
            try { FaceGlobal?.Invoke(null, new object[] { mult }); } catch { }
        };
    }

    // ======================= patches =======================

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.AddPerk))]
    internal static class Patch_ENT_Player_AddPerk
    {
        private static bool Prefix(ref Perk __result)
        {
            if (!Net.Active || !ClimbTogether.Game.Interact.InteractScope.LocalEffectsBlocked) return true;
            __result = null;       // re-running another player's interaction never grants OUR player a perk
            return false;
        }

        private static void Postfix() { if (Net.Active) Perks.MarkDirty(); }
    }

    [HarmonyPatch(typeof(PerkModule_MassController), nameof(PerkModule_MassController.Update))]
    internal static class Patch_PerkModule_MassController_Update
    {
        private static bool Prefix() => !Net.IsClient;   // the host simulates the mass (and applies remote mass perks)
    }

    [HarmonyPatch(typeof(PerkModule_WorldEntityReplacer), nameof(PerkModule_WorldEntityReplacer.Initialize))]
    internal static class Patch_PerkModule_WorldEntityReplacer_Initialize
    {
        private static bool Prefix(PerkModule_WorldEntityReplacer __instance, Perk p)
        {
            if (!Net.IsClient) return true;
            Perks.ModulePerk(__instance) = p;   // keep base bookkeeping; replacement runs on the host proxy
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
        private static bool Prefix() => !Net.IsClient;   // host spawns the hunter at this player's position
    }
}
