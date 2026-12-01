using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// The Nest mother (<c>DEN_Mother</c>, I4 prison <c>Campaign_Interlude_Abyss_To_Nest_01_Prison</c>).
    /// <para>She is a grub trader, not a fighter: no spawns, no health (Damage always returns false, Kill only enrages
    /// her). Her only attack is the "crush": <c>Enrage(crush)</c> → angerEvent (psychic look-at, the hot zone lever's
    /// branch generator off), 6 s later the "Crush" animation, whose event calls <c>KillPlayer()</c> →
    /// <c>ENT_Player.GetPlayer().Kill("mother")</c>. She is a per-peer local scare (EntityFamily.LocalScare): every machine
    /// runs its own copy against its own player, the level's UnityEvents drive her focus, and trades are per player.</para>
    /// <para>Desync: her anger was per machine. A client who hit her three times, killed a grub near her or ate one
    /// enraged only its own copy (she stayed calm and kept trading for everyone else). Worse, a grub a client killed
    /// dies on the host (DamageRequest), whose <c>DEN_SlugGrub.Kill</c> enraged the HOST's copy, which then crushed the
    /// host player for the client's deed.</para>
    /// <para>Fix: anger is shared. Whoever's copy becomes angry announces it (<see cref="MotherAngerMsg"/>, with the
    /// offender: the local player, or the player whose hit killed the grub) and every other peer enrages its copy the
    /// same way (vanilla Enrage, so the angry pose / crush animation play everywhere). The crush's
    /// <c>KillPlayer</c> only kills the offender (on the offender's own machine), never the bystanders.</para>
    /// </summary>
    public static class MotherSync
    {
        public static int Sent, Applied, Ignored, CrushSkipped, CrushApplied;
        public static bool Disabled;

        /// <summary>Player whose deed enraged the mother (InvalidPeer: none / unknown, vanilla kill).</summary>
        private static byte _offender = NetConst.InvalidPeer;
        [ThreadStatic] private static bool _applying;
        /// <summary>Set while DEN_SlugGrub.Kill runs: the player whose hit killed the grub.</summary>
        [ThreadStatic] private static byte _grubKiller;
        [ThreadStatic] private static bool _inGrubKill;

        public static void Init()
        {
            Net.On<MotherAngerMsg>(OnAnger);
            foreach (var a in Environment.GetCommandLineArgs())
                if (string.Equals(a, "-ct-no-mothersync", StringComparison.OrdinalIgnoreCase)) Disabled = true;
        }

        internal static void Clear() => _offender = NetConst.InvalidPeer;

        internal static void BeforeGrubKill(DEN_SlugGrub grub, string type, Damageable.DamageInfo info)
        {
            _inGrubKill = true;
            _grubKiller = info != null && info.sourceEntity != null ? AIPlayer.PeerOf(info.sourceEntity) : NetConst.InvalidPeer;
            if (_grubKiller == NetConst.InvalidPeer && (type == "player" || (info != null && info.HasTag("player")))) _grubKiller = Net.LocalPeer;
        }

        internal static void AfterGrubKill() { _inGrubKill = false; _grubKiller = NetConst.InvalidPeer; }

        /// <summary>DEN_Mother.Enrage postfix: she just became angry here.</summary>
        internal static void OnEnraged(DEN_Mother m, bool crush)
        {
            if (!Net.Active || Disabled || _applying) return;
            byte offender = _inGrubKill && _grubKiller != NetConst.InvalidPeer ? _grubKiller : Net.LocalPeer;
            _offender = crush ? offender : NetConst.InvalidPeer;
            if (!StaticIds.TryGet(m.transform, out var id) || id.IsNone)
            {
                CtLog.Warn("[Entities] mother enraged but has no static id: not shared");
                return;
            }
            Net.Send(new MotherAngerMsg { Id = id, Crush = crush, Offender = offender }, Target.Others, Delivery.Reliable);
            Sent++;
            CtLog.Info($"[Entities] mother enraged here (crush={crush}, offender #{offender}): shared");
        }

        private static void OnAnger(MotherAngerMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || Disabled) return;
            if (!StaticIds.TryResolve(m.Id, out var t) || t == null) { Ignored++; return; }
            var mother = t.GetComponent<DEN_Mother>();
            if (mother == null || mother.angry) { Ignored++; return; }
            Applied++;
            _offender = m.Crush ? m.Offender : NetConst.InvalidPeer;
            _applying = true;
            try
            {
                mother.Enrage(m.Crush);
                if (!mother.angry)
                {
                    // her copy here was still focused / not angerable (level events differ per player): same end state
                    mother.EndFocus();
                    bool could = mother.canAnger;
                    mother.canAnger = true;
                    mother.Enrage(m.Crush);
                    mother.canAnger = could || mother.canAnger;
                }
            }
            catch (Exception e) { CtLog.Warn("[Entities] mother anger: " + e.Message); }
            finally { _applying = false; }
            CtLog.Info($"[Entities] mother enraged by #{m.Offender} on #{ctx.Sender} (crush={m.Crush}): angry here too = {mother.angry}");
        }

        /// <summary>DEN_Mother.KillPlayer prefix (the crush animation event): only the offender dies.</summary>
        internal static bool AllowCrush()
        {
            if (!Net.Active || Disabled || _offender == NetConst.InvalidPeer || _offender == Net.LocalPeer)
            {
                CrushApplied++;
                CtLog.Info($"[Entities] mother crush: kills the local player (offender #{_offender})");
                return true;
            }
            CrushSkipped++;
            CtLog.Info($"[Entities] mother crush: offender #{_offender}, the local player is spared");
            return false;
        }

        public static string Describe() =>
            $"mothersync{(Disabled ? " OFF" : "")} sent {Sent} applied {Applied} ignored {Ignored} crush kills {CrushApplied} spared {CrushSkipped} offender #{_offender}";
    }

    [HarmonyPatch]
    internal static class MotherPatches
    {
        [HarmonyPatch(typeof(DEN_Mother), nameof(DEN_Mother.Enrage))]
        [HarmonyPrefix]
        private static void EnragePrefix(DEN_Mother __instance, out bool __state) => __state = __instance != null && __instance.angry;

        [HarmonyPatch(typeof(DEN_Mother), nameof(DEN_Mother.Enrage))]
        [HarmonyPostfix]
        private static void EnragePostfix(DEN_Mother __instance, bool __0, bool __state)
        {
            if (__instance == null || __state || !__instance.angry) return;
            try { MotherSync.OnEnraged(__instance, __0); }
            catch (Exception e) { CtLog.Warn("[Entities] mother enrage: " + e.Message); }
        }

        [HarmonyPatch(typeof(DEN_Mother), nameof(DEN_Mother.KillPlayer))]
        [HarmonyPrefix]
        private static bool KillPlayerPrefix() => MotherSync.AllowCrush();

        [HarmonyPatch(typeof(DEN_SlugGrub), nameof(DEN_SlugGrub.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
        [HarmonyPrefix]
        private static void GrubKillPrefix(DEN_SlugGrub __instance, string __0, Damageable.DamageInfo __1) => MotherSync.BeforeGrubKill(__instance, __0, __1);

        [HarmonyPatch(typeof(DEN_SlugGrub), nameof(DEN_SlugGrub.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
        [HarmonyFinalizer]
        private static void GrubKillFinalizer() => MotherSync.AfterGrubKill();
    }
}
