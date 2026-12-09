using System.Text;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Audio;

namespace ClimbTogether.Dev
{
    internal static class ShotAudioProbe
    {
        public static bool On;

        public static string Toggle(string arg)
        {
            On = arg != "off";
            if (arg == "stats") return Game.Players.ItemSounds.Describe();
            if (arg == "dump")
            {
                var sb = new StringBuilder();
                foreach (var p in Resources.FindObjectsOfTypeAll<Projectile>())
                {
                    if (p == null || p.gameObject.scene.IsValid()) continue;
                    sb.Append($"\n  {p.name} dmgSpatial={p.hitDamageSoundSpacial:F2} spawn={p.spawnSound?.Count ?? 0} hit={p.hitSound?.Count ?? 0} dmg={p.hitDamageSounds?.Count ?? 0} kill={p.hitKillSounds?.Count ?? 0} weak={p.hitWeakSpotSounds?.Count ?? 0} handler={p.GetComponent<UT_AudioClipHandler>() != null}");
                    foreach (var a in p.GetComponentsInChildren<AudioSource>(true))
                        sb.Append($" [{a.name} clip={(a.clip != null ? a.clip.name : "-")} awake={a.playOnAwake} spatial={a.spatialBlend:F2} min={a.minDistance:F1} max={a.maxDistance:F1} {a.rolloffMode}]");
                }
                return "projectile prefabs:" + sb;
            }
            return "shot audio probe " + (On ? "on" : "off");
        }

        private static float ListenerDist(Vector3 p)
        {
            var l = Object.FindAnyObjectByType<AudioListener>();
            return l != null ? Vector3.Distance(l.transform.position, p) : -1f;
        }

        internal static void Played(AudioClip clip, Vector3 pos, float volume, float spatial, AudioMixerGroup mixer, string how)
        {
            if (!On || clip == null) return;
            CtLog.Info($"[Dev] audio {how} clip={clip.name} pos={pos} dist={ListenerDist(pos):F1} vol={volume:F2} spatial={spatial:F2} mixer={(mixer != null ? mixer.name : "game")}");
        }

        [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.PlaySound), new[] { typeof(AudioClip), typeof(Vector3), typeof(float), typeof(float), typeof(float), typeof(bool), typeof(float), typeof(AudioMixerGroup), typeof(string) })]
        private static class AtPoint
        {
            private static void Prefix(AudioClip clip, Vector3 position, float volume, float spatial, AudioMixerGroup mixerGroup) =>
                Played(clip, position, volume, spatial, mixerGroup, "point");
        }

        [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.PlaySound), new[] { typeof(AudioClip), typeof(Transform), typeof(float), typeof(float), typeof(float), typeof(bool), typeof(float), typeof(AudioMixerGroup), typeof(string) })]
        private static class FromTransform
        {
            private static void Prefix(AudioClip clip, Transform from, float volume, float spatial, AudioMixerGroup mixerGroup)
            {
                if (!On) return;
                Played(clip, from != null ? from.position : Vector3.zero, volume, spatial, mixerGroup, "follow " + (from != null ? from.name : "-"));
            }
        }
    }
}
