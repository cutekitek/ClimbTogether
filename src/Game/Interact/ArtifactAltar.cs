using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Artifact altar (ENV_ArtifactDevice, the Rho device in M3_Habitation_Lab_Ending before the Abyss and the Endless
    /// Abyss start): every player gets their own pair of artifacts to choose from.
    /// <para>Vanilla Start rolls one artifact per spawner from the level-seeded rng (perk / Iron Knuckle dependent) and
    /// the first pickup zaps the others. In a session every machine now runs that roll itself for its own player and
    /// the rolled artifacts stay local to that machine: they are never announced, so each player only sees their own
    /// pair on the altar and picking one only zaps their own other choice. The host keeps the vanilla seed (same pair
    /// as single player); peers 1-3 use their own rng stream, so each player gets their own pair. Once picked up the
    /// artifact is an ordinary item: dropping it announces it like any other item.</para>
    /// </summary>
    public static class ArtifactAltar
    {
        [ThreadStatic] private static int _rolling;
        private static readonly AccessTools.FieldRef<ENV_ArtifactDevice, List<Item_Object>> Spawned =
            AccessTools.FieldRefAccess<ENV_ArtifactDevice, List<Item_Object>>("spawnedArtifacts");

        public static int Rolled;

        /// <summary>True for an artifact rolled on this machine that is still lying on the altar (never replicated).</summary>
        internal static bool IsLocalOnly(GameObject go) => go != null && go.GetComponent<LocalAltarItem>() != null;

        internal static void BeginRoll() { if (Net.Active) _rolling++; }
        internal static void EndRoll() { if (_rolling > 0) _rolling--; }

        /// <summary>CL_GameManager.GetSeededRandom postfix: the altar's rng gets a per-peer stream on clients.</summary>
        internal static void AdjustSeed(ref PcgRandom rng)
        {
            if (_rolling <= 0 || !Net.Active) return;
            byte peer = Net.LocalPeer;
            if (peer == NetConst.HostPeer) return;
            rng.inc ^= 0x9E3779B97F4A7C15UL * (ulong)(peer + 1);
            rng.inc |= 1UL;
        }

        internal static void AfterRoll(ENV_ArtifactDevice dev)
        {
            if (!Net.Active || dev == null) return;
            var list = Spawned(dev);
            if (list == null) return;
            var names = new List<string>();
            foreach (var io in list)
            {
                if (io == null) continue;
                if (io.GetComponent<LocalAltarItem>() == null) io.gameObject.AddComponent<LocalAltarItem>();
                // picked up: it becomes an ordinary item of this player (dropping it later announces it)
                io.onFirstPickup = (Action<Item_Object>)Delegate.Combine(io.onFirstPickup, new Action<Item_Object>(o =>
                {
                    var m = o != null ? o.GetComponent<LocalAltarItem>() : null;
                    if (m != null) UnityEngine.Object.Destroy(m);
                    CtLog.Info($"[Altar] local player took artifact {o?.itemData?.prefabName}");
                }));
                names.Add(io.itemData?.prefabName ?? io.name);
                Rolled++;
            }
            CtLog.Info($"[Altar] rolled own artifacts at {dev.name} (peer {Net.LocalPeer}): {string.Join(", ", names)}");
        }

        public static string Describe(Vector3 near)
        {
            var sb = new StringBuilder();
            foreach (var dev in UnityEngine.Object.FindObjectsByType<ENV_ArtifactDevice>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var list = Spawned(dev);
                sb.Append($" {dev.name}@{Vector3.Distance(near, dev.transform.position):0}m active={dev.isActiveAndEnabled} ts={Time.timeScale:0.##} [");
                if (list != null)
                    foreach (var io in list)
                        sb.Append(io == null ? "gone " : $"{io.itemData?.prefabName}{(IsLocalOnly(io.gameObject) ? "(local)" : "")}{(io.canPickup ? "" : "(locked)")} ");
                sb.Append(']');
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }

        /// <summary>Dev: teleport next to the nearest altar.</summary>
        public static string TeleportTo(ENT_Player player)
        {
            ENV_ArtifactDevice best = null; float bd = float.MaxValue;
            foreach (var dev in UnityEngine.Object.FindObjectsByType<ENV_ArtifactDevice>(FindObjectsSortMode.None))
            {
                float d = Vector3.Distance(player.transform.position, dev.transform.position);
                if (d < bd) { bd = d; best = dev; }
            }
            if (best == null) return "no altar loaded";
            // stand on the floor in front of the first artifact spawner
            var anchor = best.artifactSpawners != null && best.artifactSpawners.Count > 0 && best.artifactSpawners[0] != null ? best.artifactSpawners[0] : best.transform;
            var pos = anchor.position;
            foreach (var dir in new[] { best.transform.forward, -best.transform.forward, best.transform.right, -best.transform.right })
            {
                var probe = anchor.position + dir * 1.2f;
                if (Physics.Linecast(anchor.position, probe, out _, ~0, QueryTriggerInteraction.Ignore)) continue;
                if (Physics.Raycast(probe, Vector3.down, out var hit, 3f, ~0, QueryTriggerInteraction.Ignore)) { pos = hit.point + Vector3.up * 0.2f; break; }
            }
            player.Teleport(pos);
            return $"teleported to {best.name} ({bd:0} m)";
        }

        /// <summary>Dev: pick the artifact on spawner <paramref name="index"/> of the nearest altar into the local hand.</summary>
        public static string Take(ENT_Player player, int index)
        {
            ENV_ArtifactDevice best = null; float bd = float.MaxValue;
            foreach (var dev in UnityEngine.Object.FindObjectsByType<ENV_ArtifactDevice>(FindObjectsSortMode.None))
            {
                float d = Vector3.Distance(player.transform.position, dev.transform.position);
                if (d < bd) { bd = d; best = dev; }
            }
            if (best == null) return "no altar loaded";
            var list = Spawned(best);
            if (list == null || index < 0 || index >= list.Count || list[index] == null) return "no artifact at slot " + index;
            var io = list[index];
            if (!io.canPickup) return io.itemData?.prefabName + " is locked";
            string name = io.itemData?.prefabName;
            Inventory.instance.AddItemToHand(io.itemData, player.hands[0]);
            return "took " + name;
        }
    }

    /// <summary>Marker: an artifact rolled locally on the altar (not replicated while it lies there).</summary>
    public sealed class LocalAltarItem : MonoBehaviour { }

    [HarmonyPatch(typeof(ENV_ArtifactDevice), "Start")]
    internal static class Patch_ENV_ArtifactDevice_Start
    {
        // every machine rolls its own player's artifacts (replaces the old "host rolls and replicates")
        private static void Prefix() => ArtifactAltar.BeginRoll();

        private static void Postfix(ENV_ArtifactDevice __instance)
        {
            try { ArtifactAltar.AfterRoll(__instance); } catch (Exception e) { CtLog.Error("[Altar] roll", e); }
        }

        private static Exception Finalizer(Exception __exception) { ArtifactAltar.EndRoll(); return __exception; }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.GetSeededRandom))]
    internal static class Patch_CL_GameManager_GetSeededRandom_Altar
    {
        private static void Postfix(ref PcgRandom __result) => ArtifactAltar.AdjustSeed(ref __result);
    }
}
