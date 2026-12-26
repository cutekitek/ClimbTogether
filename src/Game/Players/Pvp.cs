using System;
using System.Collections.Generic;
using ClimbTogether.Game.Entities;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class Pvp
    {
        private const string HitboxTag = "Hitbox", DamageableTag = "Damageable", PlayerTag = "player", HitLayer = "Creature", HiddenLayer = "Ignore Raycast";
        private const float Inset = 0.03f;
        internal const float Knockback = 0.02f;

        public static readonly RunSetting Setting = new RunSetting("ct_pvp", "PVP",
            "Players can hurt each other with weapons, tools and explosives.",
            ConfigKeys.Rules, "Pvp",
            "Players can damage each other with hammers, rebar, guns, grenades and every other item that damages creatures. The host's setting decides for the run; it can also be switched in the run settings before a run starts.", false);

        public static int Sent, Blocked, Taken, Refused;
        internal static int Attacking;

        public static bool On => Setting.Enabled;

        private static bool IsPlayer(GameEntity e) => e != null && (e is ENT_Player || e is RemotePlayerProxy);

        private static bool FromLocal(Damageable.DamageInfo info) =>
            Attacking > 0 || (info.sourceEntity != null && info.sourceEntity == (GameEntity)ENT_Player.GetPlayer());

        internal static bool IsAttack(Damageable.DamageInfo info) =>
            info != null && (FromLocal(info) || Explosions.Attacker != NetConst.InvalidPeer || IsPlayer(info.sourceEntity) || (info.tags != null && info.tags.Contains(PlayerTag)));

        internal static bool Hits(Projectile p)
        {
            if (!On || p == null || p.GetComponent<ProjectileReplica>() != null) return false;
            var src = GameFields.ProjectileSource(p);
            return src != null && src == (GameEntity)ENT_Player.GetPlayer();
        }

        internal static bool Hit(byte peer, Damageable.DamageInfo info)
        {
            if (info == null || !FromLocal(info) || !RemotePlayers.All.TryGetValue(peer, out var rp) || rp.Proxy == null) return false;
            return rp.Proxy.Damage(info);
        }

        internal static void Exploded(byte attacker, float amount, bool blocked)
        {
            if (blocked) Refused++; else Taken++;
            CtLog.Info($"[Players] pvp: explosion of player {attacker} for {amount:0.##} {(blocked ? "ignored" : "taken")}");
        }

        internal static void SetHittable(PlayerGrabBody body, RemotePlayerProxy proxy)
        {
            bool on = On;
            var hitbox = body.GetComponentInChildren<PvpHitbox>(true);
            if (hitbox != null && on) Fit(hitbox.GetComponent<CapsuleCollider>(), proxy);
            if (hitbox != null == on) return;
            if (on) Create(body, proxy);
            else UnityEngine.Object.DestroyImmediate(hitbox.gameObject);
            CtLog.Info($"[Players] pvp {(on ? "on" : "off")}: player {body.Peer} {(on ? "can" : "can no longer")} be hit by items");
        }

        private static void Create(PlayerGrabBody body, RemotePlayerProxy proxy)
        {
            var go = new GameObject("CT_PvpHitbox_" + body.Peer) { layer = LayerMask.NameToLayer(HitLayer) };
            go.SetActive(false);
            go.transform.SetParent(body.transform, false);
            var col = go.AddComponent<CapsuleCollider>();
            col.direction = 1;
            col.isTrigger = Physics.queriesHitTriggers;
            if (!col.isTrigger) col.excludeLayers = ~0;
            Fit(col, proxy);
            go.AddComponent<ObjectTagger>().tags = new List<string> { HitboxTag };
            go.AddComponent<PvpHitbox>().Peer = body.Peer;
            proxy.GetTagger()?.AddTag(DamageableTag);
            go.SetActive(true);
        }

        internal static void HideFromHands(bool hide)
        {
            if (PvpHitbox.All.Count == 0) return;
            int layer = LayerMask.NameToLayer(hide ? HiddenLayer : HitLayer);
            foreach (var hitbox in PvpHitbox.All) hitbox.gameObject.layer = layer;
        }

        private static void Fit(CapsuleCollider col, RemotePlayerProxy proxy)
        {
            var src = proxy.GetComponent<CapsuleCollider>();
            if (src == null) return;
            col.center = src.center;
            col.radius = src.radius - Inset;
            col.height = Mathf.Max(col.radius * 2f, src.height - Inset * 2f);
        }

        public static string Describe() => $"pvp {(On ? "on" : "off")} hits sent {Sent} blocked {Blocked}, taken {Taken} refused {Refused}";
    }

    internal sealed class PvpHitbox : MonoBehaviour, Hitbox, Damageable
    {
        internal static readonly List<PvpHitbox> All = new List<PvpHitbox>();
        public byte Peer;

        private void OnEnable() => All.Add(this);
        private void OnDisable() => All.Remove(this);

        public GameEntity GetGameEntity() => RemotePlayers.All.TryGetValue(Peer, out var rp) ? rp.Proxy : null;
        public GameObject GetGameObject() => gameObject;
        public bool Damage(Damageable.DamageInfo info) => Pvp.Hit(Peer, info);
    }

    [HarmonyPatch]
    internal static class PvpAttackPatches
    {
        [HarmonyPatch(typeof(HandItem_Shoot), "CreateAttack")]
        [HarmonyPrefix]
        private static void Begin() => Pvp.Attacking++;

        [HarmonyPatch(typeof(HandItem_Shoot), "CreateAttack")]
        [HarmonyFinalizer]
        private static Exception End(Exception __exception) { Pvp.Attacking--; return __exception; }

        [HarmonyPatch(typeof(ENT_Player.Hand), "EnqueueInteractCast")]
        [HarmonyPrefix]
        private static void BeforeReach() => Pvp.HideFromHands(true);

        [HarmonyPatch(typeof(ENT_Player.Hand), "EnqueueInteractCast")]
        [HarmonyFinalizer]
        private static Exception AfterReach(Exception __exception) { Pvp.HideFromHands(false); return __exception; }
    }
}
