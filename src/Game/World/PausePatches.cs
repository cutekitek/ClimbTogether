using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Pause in a session is shared: opening the pause menu on any machine freezes the world for everybody
    /// (<see cref="SessionPause"/>: Time.timeScale 0 and audio paused on every peer) until every player who paused has
    /// closed their menu. isPaused is not set (the pause key keeps toggling this machine's own menu).
    /// <para>Time scale policy while Net.Active (RefreshTimescale):</para>
    /// <list type="bullet">
    /// <item>start gate holding or session paused → 0;</item>
    /// <item>run ended (vanilla game-over / win sequence, runHasEnded) → vanilla (end-screen slow motion is local and the
    /// shared simulation is over anyway);</item>
    /// <item>host → 1 always: the host simulates the world for everybody, so console timescale, the player's slow-time
    /// buff and hit-stop (FreezeForTime is skipped on the host) are ignored;</item>
    /// <item>client → only the short hit-stop (tempTimeScaleMult) is kept: it is local feedback lasting ~0.1 s and the
    /// client only renders host-driven puppets, so nobody else is affected.</item>
    /// </list>
    /// Vanilla behaviour is untouched when not in a session.
    /// </summary>
    public static class WorldPause
    {
        /// <summary>True while this machine shows the pause menu in a session (game input should be blocked: WS-H).</summary>
        public static bool MenuOpen { get; internal set; }
        internal static int LastUnpauseFrame = -1;
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Pause))]
    internal static class Patch_CL_GameManager_Pause
    {
        private static bool Prefix(CL_GameManager __instance)
        {
            if (!Net.Active) return true;
            if (Time.frameCount == WorldPause.LastUnpauseFrame) return false; // the key that closed the menu
            if (WorldPause.MenuOpen) { __instance.UnPause(); return false; } // pause key toggles
            Cursor.lockState = CursorLockMode.None;
            GameAccess.SetShowCursor(true);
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
                GameAccess.SetShowCursor(false);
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
            else ts = Mathf.Clamp01(GameAccess.TempTimeScaleMult);
            Time.timeScale = ts;
            GameAccess.SetPlayerPerceivedTimeScale(1f);
            return false;
        }
    }

    /// <summary>Hit-stop would freeze the host's simulation for everyone: skipped on the host, kept local on clients.</summary>
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.FreezeForTime))]
    internal static class Patch_CL_GameManager_FreezeForTime
    {
        private static bool Prefix() => !Net.IsHost;
    }

    /// <summary>
    /// Shared pause. Every peer reports whether its pause menu is open; the host keeps the set of pausing peers and
    /// broadcasts it. While the set is not empty, every machine runs at timeScale 0 with audio paused, and players
    /// without the menu open see who paused.
    /// </summary>
    public static class SessionPause
    {
        private static uint _hostMask;
        /// <summary>Peers (bit per peer id) that currently have the pause menu open.</summary>
        public static uint Mask { get; private set; }
        public static bool Active => Net.Active && Mask != 0 && !CL_GameManager.runHasEnded;

        internal static void Init()
        {
            Net.On<PauseRequestMsg>(OnRequest);
            Net.On<PauseStateMsg>(OnState);
        }

        internal static void SetLocal(bool open)
        {
            if (!Net.Active) return;
            if (Net.IsHost) HostSet(Net.LocalPeer, open);
            else Net.Send(new PauseRequestMsg { Open = open }, Target.Host);
        }

        private static void HostSet(byte peer, bool open)
        {
            if (peer >= 32) return;
            uint bit = 1u << peer;
            uint m = open ? (_hostMask | bit) : (_hostMask & ~bit);
            if (m == _hostMask) return;
            _hostMask = m;
            CtLog.Info($"[World] pause: peer {peer} {(open ? "paused" : "resumed")} (mask {m:X})");
            Net.Send(new PauseStateMsg { Mask = m }, Target.Others);
            Apply(m);
        }

        private static void OnRequest(PauseRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost) return;
            HostSet(ctx.Sender, m.Open);
        }

        private static void OnState(PauseStateMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            Apply(m.Mask);
        }

        private static void Apply(uint mask)
        {
            bool was = Mask != 0;
            Mask = mask;
            bool now = mask != 0;
            if (was == now) return;
            AudioListener.pause = now;
            if (CL_GameManager.gMan != null) CL_GameManager.RefreshTimescale();
        }

        internal static void PeerLeft(byte peer) { if (Net.IsHost) HostSet(peer, false); }

        /// <summary>Joiners get the current state.</summary>
        internal static void PeerJoined(byte peer)
        {
            if (Net.IsHost && _hostMask != 0) Net.Send(new PauseStateMsg { Mask = _hostMask }, Target.ToPeer(peer));
        }

        internal static void Reset()
        {
            bool was = Mask != 0;
            _hostMask = 0; Mask = 0;
            if (was) AudioListener.pause = false;
        }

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

    /// <summary>Client → host: this player's pause menu opened/closed.</summary>
    [NetMessage(MsgIds.WorldBase + 16, RateLimit = 10)]
    public struct PauseRequestMsg : INetMessage
    {
        public bool Open;
        public void Write(BitWriter w) => w.WriteBool(Open);
        public void Read(BitReader r) => Open = r.ReadBool();
    }

    /// <summary>Host → all: peers with the pause menu open (world frozen while non-zero).</summary>
    [NetMessage(MsgIds.WorldBase + 17, HostOnly = true)]
    public struct PauseStateMsg : INetMessage
    {
        public uint Mask;
        public void Write(BitWriter w) => w.WriteUInt(Mask);
        public void Read(BitReader r) => Mask = r.ReadUInt();
    }
}
