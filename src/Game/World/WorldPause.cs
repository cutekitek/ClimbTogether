using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    public static class WorldPause
    {
        public static bool MenuOpen { get; internal set; }
        internal static int LastUnpauseFrame = -1;
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Pause))]
    internal static class Patch_CL_GameManager_Pause
    {
        private static bool Prefix(CL_GameManager __instance)
        {
            if (!Net.Active) return true;
            if (Time.frameCount == WorldPause.LastUnpauseFrame) return false;
            if (WorldPause.MenuOpen) { __instance.UnPause(); return false; }
            Cursor.lockState = CursorLockMode.None;
            WorldAccess.SetShowCursor(true);
            if (__instance.pauseMenu != null) __instance.pauseMenu.SetActive(true);
            WorldPause.MenuOpen = true;
            SessionPause.SetLocal(true);
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.UnPause))]
    internal static class Patch_CL_GameManager_UnPause
    {
        private static bool Prefix(CL_GameManager __instance)
        {
            if (!Net.Active) return true;
            if (!CL_GameManager.isDead())
            {
                Cursor.lockState = CursorLockMode.Locked;
                WorldAccess.SetShowCursor(false);
            }
            if (__instance.pauseMenu != null) __instance.pauseMenu.SetActive(false);
            CommandConsole.HideConsole();
            WorldPause.MenuOpen = false;
            SessionPause.SetLocal(false);
            WorldPause.LastUnpauseFrame = Time.frameCount;
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.RefreshTimescale))]
    internal static class Patch_CL_GameManager_RefreshTimescale
    {
        private static bool Prefix()
        {
            if (!Net.Active || CL_GameManager.runHasEnded) return true;
            float ts;
            if (StartGate.Holding || SessionPause.Active) ts = 0f;
            else if (Net.IsHost) ts = 1f;
            else ts = Mathf.Clamp01(WorldAccess.TempTimeScaleMult);
            Time.timeScale = ts;
            WorldAccess.SetPlayerPerceivedTimeScale(1f);
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.FreezeForTime))]
    internal static class Patch_CL_GameManager_FreezeForTime
    {
        private static bool Prefix() => !Net.IsHost;
    }

    public static class SessionPause
    {
        public const float HeartbeatSeconds = 2f;
        public const float StaleSeconds = 7f;

        private static uint _hostRaw;
        private static readonly float[] _lastReport = new float[32];
        private static float _nextHostTick, _nextHeartbeat, _nextReport, _lastStateAt;
        private static bool _audioPausedByUs, _wasDead;

        public static uint Mask { get; private set; }
        public static bool Active => Net.Active && Mask != 0 && !CL_GameManager.runHasEnded && CL_GameManager.gMan != null;
        public static int Broadcasts, Dropped, Healed;
        internal static float DevMuteUntil;

        internal static void Init()
        {
            Net.On<PauseRequestMsg>(OnRequest);
            Net.On<PauseStateMsg>(OnState);
        }

        internal static void SetLocal(bool open)
        {
            if (!Net.Active) return;
            _nextReport = Time.unscaledTime + HeartbeatSeconds;
            if (Net.IsHost) HostReport(Net.LocalPeer, open);
            else Net.Send(new PauseRequestMsg { Open = open }, Target.Host);
        }

        private static void HostReport(byte peer, bool open)
        {
            if (peer >= 32) return;
            _lastReport[peer] = Time.unscaledTime;
            uint bit = 1u << peer;
            uint m = open ? (_hostRaw | bit) : (_hostRaw & ~bit);
            if (m != _hostRaw) CtLog.Info($"[World] pause: peer {peer} {(open ? "paused" : "resumed")}");
            _hostRaw = m;
            HostRecompute(false);
        }

        private static bool Eligible(byte peer, float now)
        {
            var info = Net.GetPeer(peer);
            if (info == null) return false;
            if (peer == Net.LocalPeer) return WorldPause.MenuOpen && CL_GameManager.gMan != null;
            return info.InGame && now - _lastReport[peer] <= StaleSeconds;
        }

        private static void HostRecompute(bool heartbeat)
        {
            if (!Net.IsHost) return;
            float now = Time.unscaledTime;
            uint eff = 0;
            for (int i = 0; i < 32; i++)
            {
                uint bit = 1u << i;
                if ((_hostRaw & bit) == 0) continue;
                if (Eligible((byte)i, now)) { eff |= bit; continue; }
                _hostRaw &= ~bit;
                Dropped++;
                CtLog.Info($"[World] pause: peer {i} no longer counts (left / not in the run / no report for {StaleSeconds:0} s): dropped");
            }
            bool changed = eff != Mask;
            if (changed) CtLog.Info($"[World] pause: set {Mask:X} -> {eff:X}");
            if ((changed || (heartbeat && eff != 0)) && Time.unscaledTime >= DevMuteUntil)
            {
                Broadcasts++;
                Net.Send(new PauseStateMsg { Mask = eff }, Target.Others);
            }
            Apply(eff);
        }

        private static void OnRequest(PauseRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            HostReport(ctx.Sender, m.Open);
        }

        private static void OnState(PauseStateMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            _lastStateAt = Time.unscaledTime;
            Apply(m.Mask);
        }

        private static void Apply(uint mask)
        {
            bool was = Mask != 0;
            Mask = mask;
            if (was != (mask != 0) && CL_GameManager.gMan != null) CL_GameManager.RefreshTimescale();
            SyncAudio();
        }

        private static void SyncAudio()
        {
            bool want = Active;
            if (want && !AudioListener.pause) { AudioListener.pause = true; _audioPausedByUs = true; }
            else if (!want && _audioPausedByUs) { AudioListener.pause = false; _audioPausedByUs = false; }
        }

        internal static void Tick()
        {
            if (!Net.Active) return;
            float now = Time.unscaledTime;
            var gm = CL_GameManager.gMan;
            if (WorldPause.MenuOpen)
            {
                var menu = gm != null ? gm.pauseMenu : null;
                if (gm == null || menu == null || !menu.activeInHierarchy || CL_GameManager.runHasEnded)
                {
                    CtLog.Info($"[World] pause: local pause menu {(gm == null || menu == null ? "is gone" : CL_GameManager.runHasEnded ? "outlived the run" : "was hidden")} without UnPause: resuming");
                    Healed++;
                    WorldPause.MenuOpen = false;
                    SetLocal(false);
                }
            }
            var me = ENT_Player.playerObject;
            bool dead = me != null && me.dead;
            if (dead && !_wasDead && WorldPause.MenuOpen && gm != null)
            {
                CtLog.Info("[World] pause: the local player died with the pause menu open: closing it");
                Healed++;
                gm.UnPause();
            }
            _wasDead = dead;
            if (now >= _nextReport) SetLocal(WorldPause.MenuOpen);
            if (Net.IsHost)
            {
                if (now >= _nextHostTick)
                {
                    _nextHostTick = now + 0.25f;
                    bool beat = now >= _nextHeartbeat;
                    if (beat) _nextHeartbeat = now + HeartbeatSeconds;
                    HostRecompute(beat);
                }
            }
            else if (Mask != 0 && now - _lastStateAt > StaleSeconds)
            {
                CtLog.Warn($"[World] pause: no word from the host for {StaleSeconds:0} s while paused: resuming here");
                Healed++;
                Apply(0);
            }
            SyncAudio();
        }

        internal static void OnSceneLoaded()
        {
            WorldPause.MenuOpen = false;
            _wasDead = false;
            if (!Net.Active) { Reset(); return; }
            SetLocal(false);
            SyncAudio();
        }

        internal static void HostRunStarted()
        {
            if (!Net.IsHost) return;
            _hostRaw = WorldPause.MenuOpen && Net.LocalPeer < 32 ? 1u << Net.LocalPeer : 0u;
            HostRecompute(true);
        }

        internal static void PeerLeft(byte peer)
        {
            if (!Net.IsHost || peer >= 32) return;
            _hostRaw &= ~(1u << peer);
            HostRecompute(false);
        }

        internal static void PeerJoined(byte peer)
        {
            if (Net.IsHost && Mask != 0) Net.Send(new PauseStateMsg { Mask = Mask }, Target.ToPeer(peer));
        }

        internal static void Reset()
        {
            _hostRaw = 0; Mask = 0; _wasDead = false;
            if (_audioPausedByUs) { AudioListener.pause = false; _audioPausedByUs = false; }
        }

        public static string Describe() => $"pause mask={Mask:X} raw={_hostRaw:X} menu={WorldPause.MenuOpen} active={Active} ts={Time.timeScale:0.##} audioPaused={AudioListener.pause} broadcasts={Broadcasts} dropped={Dropped} healed={Healed}";

        private static GUIStyle _big, _small;

        internal static void OnGUI()
        {
            if (!Active || WorldPause.MenuOpen) return;
            var names = new System.Text.StringBuilder();
            foreach (var p in PlayerRegistry.All)
                if (p != null && p.Peer < 32 && (Mask & (1u << p.Peer)) != 0) { if (names.Length > 0) names.Append(", "); names.Append(p.Name); }
            float k = Screen.height / 1080f;
            if (_big == null)
            {
                _big = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                _small = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
                _big.normal.textColor = Color.white; _small.normal.textColor = Color.white;
            }
            _big.fontSize = Mathf.RoundToInt(42 * k);
            _small.fontSize = Mathf.RoundToInt(24 * k);
            float y = Screen.height * 0.38f;
            GUI.color = new Color(0, 0, 0, 0.6f);
            GUI.DrawTexture(new Rect(0, y - 10 * k, Screen.width, 110 * k), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(0, y, Screen.width, 50 * k), "PAUSED", _big);
            GUI.Label(new Rect(0, y + 52 * k, Screen.width, 40 * k), names.Length > 0 ? "by " + names : "", _small);
        }
    }

    [NetMessage(MsgIds.WorldBase + 16, RateLimit = 10)]
    public struct PauseRequestMsg : INetMessage
    {
        public bool Open;
        public void Write(BitWriter w) => w.WriteBool(Open);
        public void Read(BitReader r) => Open = r.ReadBool();
    }

    [NetMessage(MsgIds.WorldBase + 17, HostOnly = true)]
    public struct PauseStateMsg : INetMessage
    {
        public uint Mask;
        public void Write(BitWriter w) => w.WriteUInt(Mask);
        public void Read(BitReader r) => Mask = r.ReadUInt();
    }
}
