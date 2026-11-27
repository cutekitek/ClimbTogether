using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>Host → one client: the per-player items this client may not pick up right now (left for teammates).</summary>
    [NetMessage(MsgIds.InteractBase + 32, HostOnly = true)]
    public struct PerPlayerBlocked : INetMessage
    {
        public List<NetId> Ids;
        public void Write(BitWriter w)
        {
            int n = Ids != null ? Math.Min(Ids.Count, 256) : 0;
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) Ids[i].Write(w);
        }
        public void Read(BitReader r)
        {
            Ids = new List<NetId>();
            uint n = r.ReadVarUInt();
            if (n > 256) return;
            for (uint i = 0; i < n && !r.Overflow; i++) Ids.Add(NetId.Read(r));
        }
    }

    /// <summary>
    /// "One each": once a player holds their share of a per-player cluster (one handgun; one kit's worth of its ammo),
    /// the items still lying in the world are reserved for the players who have not taken theirs yet. Extra stock (more
    /// items than players need) stays free. The host computes the reservation from its pickup ledger
    /// (<see cref="Items.TryGetTaker"/>), validates client pickups with it (<see cref="Items.PickupFilter"/>) and tells
    /// each client which ids are reserved for others, so <c>Item_Object.CanPickup</c> refuses them locally (no
    /// optimistic pickup that would be undone).
    /// </summary>
    public static class PerPlayerReserve
    {
        private static readonly HashSet<NetId> _blockedLocal = new HashSet<NetId>();
        private static readonly Dictionary<byte, int> _sentHash = new Dictionary<byte, int>();
        private static readonly Dictionary<byte, int> _takenBy = new Dictionary<byte, int>();
        private static readonly List<NetId> _inWorld = new List<NetId>();
        private static float _lastToast = -10f;
        public static int Denials, LocalRefusals;

        public static int BlockedLocalCount => _blockedLocal.Count;

        internal static void Init()
        {
            Net.On<PerPlayerBlocked>(OnBlocked);
            Items.PickupFilter = HostAllows;
        }

        internal static void Reset() { _blockedLocal.Clear(); _sentHash.Clear(); }

        private static void OnBlocked(PerPlayerBlocked m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal || Net.IsHost) return;
            _blockedLocal.Clear();
            if (m.Ids != null) foreach (var id in m.Ids) _blockedLocal.Add(id);
        }

        // ------------------------------------------------------------------ host

        /// <summary>Host, after the cluster tick: recompute every peer's reserved set and send the changed ones.</summary>
        internal static void TickHost()
        {
            if (!Net.Active || !Net.IsHost) return;
            var peers = Net.Peers;
            var sets = new Dictionary<byte, List<NetId>>();
            foreach (var p in peers) sets[p.Id] = new List<NetId>();
            if (PerPlayerItems.ReserveEnabled)
                foreach (var c in PerPlayerItems.Clusters)
                {
                    if (!c.Settled || c.Present == 0) continue;
                    Evaluate(c);
                    foreach (var p in peers)
                        if (IsReservedForOthers(c, p.Id)) sets[p.Id].AddRange(_inWorld);
                }
            foreach (var kv in sets)
            {
                int h = kv.Value.Count;
                unchecked { foreach (var id in kv.Value) h += id.GetHashCode() * 31; }
                if (kv.Key == Net.LocalPeer)
                {
                    _blockedLocal.Clear();
                    foreach (var id in kv.Value) _blockedLocal.Add(id);
                    continue;
                }
                if (_sentHash.TryGetValue(kv.Key, out var old) && old == h) continue;
                _sentHash[kv.Key] = h;
                Net.Send(new PerPlayerBlocked { Ids = kv.Value }, Target.ToPeer(kv.Key));
            }
        }

        internal static void OnPeerLeft(byte peer) => _sentHash.Remove(peer);
        internal static void OnPeerJoined(byte peer) => _sentHash.Remove(peer);

        /// <summary>Fills <see cref="_takenBy"/> (items of the cluster each peer took) and <see cref="_inWorld"/>.</summary>
        private static void Evaluate(PerPlayerItems.Cluster c)
        {
            _takenBy.Clear(); _inWorld.Clear();
            PerPlayerItems.CaptureCopyIds(c);
            for (int i = 0; i < c.OriginalIds.Count; i++)
                Count(c.OriginalIds[i], c.Originals[i] != null ? c.Originals[i].gameObject : null);
            for (int i = 0; i < c.CopyIds.Count; i++)
            {
                GameObject go = null;
                foreach (var g in c.Copies) { var ni = g != null ? g.GetComponent<NetItem>() : null; if (ni != null && ni.Id == c.CopyIds[i]) { go = g; break; } }
                Count(c.CopyIds[i], go);
            }
        }

        private static void Count(NetId id, GameObject go)
        {
            if (id.IsNone) return;
            if (Items.TryGetTaker(id, out var peer)) { _takenBy.TryGetValue(peer, out int n); _takenBy[peer] = n + 1; return; }
            if (go == null || !go.activeInHierarchy) return;
            var io = go.GetComponent<Item_Object>();
            if (io != null && io.itemData != null && io.itemData.inventory != null) return;
            _inWorld.Add(id);
        }

        /// <summary>The peer has its share and what is left is needed by the players who have not.</summary>
        private static bool IsReservedForOthers(PerPlayerItems.Cluster c, byte peer)
        {
            int share = c.Share;
            _takenBy.TryGetValue(peer, out int mine);
            if (mine < share || _inWorld.Count == 0) return false;
            int owed = 0;
            foreach (var p in Net.Peers)
            {
                if (p.Id == peer) continue;
                _takenBy.TryGetValue(p.Id, out int theirs);
                owed += Mathf.Max(0, share - theirs);
            }
            return _inWorld.Count <= owed;
        }

        /// <summary>Host pickup validation for a client request (fresh evaluation, not the last tick's sets).</summary>
        private static bool HostAllows(NetId id, byte peer)
        {
            if (!PerPlayerItems.ReserveEnabled) return true;
            foreach (var c in PerPlayerItems.Clusters)
            {
                if (!c.OriginalIds.Contains(id) && !c.CopyIds.Contains(id)) continue;
                if (!c.Settled || c.Present == 0) return true;
                Evaluate(c);
                _takenBy.TryGetValue(peer, out int mineDbg);
                CtLog.Debug($"[PerPlayer] pickup check {c.Prefab} {id} by peer {peer}: share {c.Share} mine {mineDbg} inWorld {_inWorld.Count}");
                if (!IsReservedForOthers(c, peer)) return true;
                Denials++;
                CtLog.Info($"[PerPlayer] pickup of {c.Prefab} {id} by peer {peer} refused: left for the other players");
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ local

        internal static bool LocalBlocked(Item_Object io)
        {
            if (io == null) return false;
            if (!Net.IsHost && _blockedLocal.Count == 0) return false;
            var ni = io.GetComponent<NetItem>();
            if (ni == null || !ni.IsRegistered) return false;
            // the host decides with its live ledger (its own pickups count at once); clients use the host's last list
            if (Net.IsHost ? HostAllows(ni.Id, Net.LocalPeer) : !_blockedLocal.Contains(ni.Id)) return false;
            LocalRefusals++;
            if (Time.unscaledTime - _lastToast > 3f)
            {
                _lastToast = Time.unscaledTime;
                try { UI.Toasts.Show("That one is left for a teammate"); } catch { }
            }
            return true;
        }
    }

    /// <summary>Item_Object.CanPickup: refuse per-player items reserved for teammates (session only).</summary>
    [HarmonyPatch(typeof(Item_Object), nameof(Item_Object.CanPickup))]
    internal static class Patch_Item_Object_CanPickup_PerPlayer
    {
        private static void Postfix(Item_Object __instance, ref bool __result)
        {
            if (__result && Net.Active && PerPlayerReserve.LocalBlocked(__instance)) __result = false;
        }
    }
}
