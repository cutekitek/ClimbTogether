using System;
using System.Linq;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Which computers carry the RESPAWN icon, and making sure they always do.
    /// <para>Vanilla (decompiled 0.70g): <c>OS_Computer_Interface.Start</c> instantiates its OS (<c>OS_Manager</c>, a
    /// top-level object, <c>worldInterface</c> = the terminal). The desktop is built lazily: <c>OS_Filesystem.Initialize</c>
    /// runs once, on the first <c>ActivateComputer</c> of that terminal, from the terminal's own <c>desktopData</c>
    /// (desktop files with <c>openOnInitialize</c> open their app at once, e.g. the Experimental Perks page).</para>
    /// <para>0.3.12 added the icon in the Initialize postfix only when the terminal's <c>M_Level.safeArea</c> was set.
    /// That flag is a prefab bool vanilla only uses to count safe areas, and many rooms with computers do not set it
    /// (scan: <c>terminalscan</c>), and a desktop built while no session was running never got the icon.</para>
    /// <para>Now (<see cref="RespawnButtonMath.ShowsButton"/>): every OS_Computer_Interface in a session, in every
    /// gamemode, except one inside a per-player chamber (<c>M_Chamber</c>). The icon is added when the desktop is built
    /// and again on every activation if it is missing.</para>
    /// </summary>
    internal static class RespawnTerminals
    {
        public static int Ensured;

        /// <summary>Live terminal check (same rule as the prefab scan).</summary>
        internal static bool ShowsButton(OS_Computer_Interface pc)
        {
            if (pc == null) return false;
            return RespawnButtonMath.ShowsButton(Net.Active, pc.GetComponentInParent<M_Chamber>(true) != null);
        }

        /// <summary>Prefab scan: would this computer show the icon in a session (and why)?</summary>
        internal static bool ShowsButtonPrefab(OS_Computer_Interface pc, M_Level level, M_Chamber chamberRoot, out string why)
        {
            bool inChamber = chamberRoot != null || pc.GetComponentInParent<M_Chamber>(true) != null;
            bool shows = RespawnButtonMath.ShowsButton(true, inChamber);
            why = inChamber ? "per-player chamber" : level == null ? "computer, no level" : level.safeArea ? "computer in a safe area" : "computer (safeArea not set)";
            return shows;
        }

        /// <summary>OS_Computer_Interface.ActivateComputer postfix: a desktop built before the session (or by an older
        /// rule) gets the icon on the next use. A desktop not built yet gets it from the Initialize postfix.</summary>
        internal static void OnActivate(OS_Computer_Interface pc)
        {
            if (!Net.Active || pc == null || !ShowsButton(pc)) return;
            var os = pc.GetComputer();
            EnsureTitleBarButton(os);
            var fs = os != null ? os.GetFilesystem() : null;
            if (fs == null || fs.desktop == null || fs.desktop.file == null) return;   // not built yet: Initialize postfix
            if (HasIcon(fs)) return;
            Ensured++;
            CtLog.Info($"[Respawn] computer '{pc.computerID}' had no RESPAWN icon (desktop built earlier): adding it now");
            RespawnComputer.AddIcon(fs, os);
        }

        public static int TitleButtons;
        private const string TitleButtonName = "CT Respawn";

        /// <summary>
        /// A "Respawn" entry in the OS title bar, right of "Exit" (a copy of the vanilla "Shutdown" label with a Button).
        /// Apps that open on their own when the desktop is built (Experimental Perks, the item printer's Unlocker, the
        /// Hadal Diver scanner, the training console) cover the desktop and its RESPAWN icon; the title bar stays visible.
        /// </summary>
        internal static void EnsureTitleBarButton(OS_Manager os)
        {
            if (os == null) return;
            try
            {
                UnityEngine.UI.Text exit = null;
                foreach (var t in os.GetComponentsInChildren<UnityEngine.UI.Text>(true))
                    if (t != null && t.name == "Shutdown" && t.transform.parent != null && t.transform.parent.name == "Title Bar") { exit = t; break; }
                if (exit == null) { CtLog.Debug($"[Respawn] computer '{os.worldInterface?.computerID}': no title bar 'Shutdown' label"); return; }
                var bar = exit.transform.parent;
                if (bar.Find(TitleButtonName) != null) return;
                var go = UnityEngine.Object.Instantiate(exit.gameObject, bar, false);
                go.name = TitleButtonName;
                foreach (var tip in go.GetComponents<OS_Tooltip>()) UnityEngine.Object.Destroy(tip);
                var text = go.GetComponent<UnityEngine.UI.Text>();
                text.text = "Respawn";
                text.raycastTarget = true;
                var rt = (RectTransform)go.transform;
                var ert = exit.rectTransform;
                // left edge of the copy: just right of the visible "Exit" word (the label is left-aligned in its rect)
                float exitLeft = ert.anchoredPosition.x - ert.rect.width * ert.pivot.x;
                float left = exitLeft + exit.preferredWidth + 12f;
                rt.anchoredPosition = new Vector2(left + rt.rect.width * rt.pivot.x, ert.anchoredPosition.y);
                var button = go.AddComponent<UnityEngine.UI.Button>();
                button.targetGraphic = text;
                button.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
                button.onClick.AddListener(() =>
                {
                    if (OS_Manager.activeComputer == null || (OS_Manager.activeComputer.messageManager != null && OS_Manager.activeComputer.messageManager.showingMessage)) return;
                    RespawnComputer.OpenMenu();
                });
                TitleButtons++;
                CtLog.Info($"[Respawn] 'Respawn' added to the title bar of computer '{os.worldInterface?.computerID}' at x {rt.anchoredPosition.x:0.0} ('Exit' at {ert.anchoredPosition.x:0.0}, text width {exit.preferredWidth:0.0})");
            }
            catch (Exception e) { CtLog.Warn("[Respawn] title bar button: " + e.Message); }
        }

        internal static bool HasTitleButton(OS_Manager os)
            => os != null && os.GetComponentsInChildren<UnityEngine.UI.Text>(true).Any(t => t != null && t.name == TitleButtonName);

        /// <summary>Dev: click the title bar "Respawn" of the active computer (its real Button.onClick).</summary>
        internal static string DevClickTitleButton()
        {
            var os = OS_Manager.activeComputer;
            if (os == null) return "no active computer";
            var b = os.GetComponentsInChildren<UnityEngine.UI.Button>(true).FirstOrDefault(x => x != null && x.name == TitleButtonName);
            if (b == null) return "no title bar Respawn button";
            b.onClick.Invoke();
            var msg = os.messageManager != null ? os.messageManager.GetComponentsInChildren<Message>(false).LastOrDefault() : null;
            return "clicked; message: " + (msg != null && msg.textObject != null ? msg.textObject.text.Replace("\n", " | ") : "(none)");
        }

        internal static bool HasIcon(OS_Filesystem fs)
            => fs?.desktop?.subFiles != null && fs.desktop.subFiles.Any(f => f != null && f.data == RespawnComputer.FileTag);

        /// <summary>Dev <c>terminals</c>: the live computers here.</summary>
        internal static string DevLive(ENT_Player me)
        {
            var sb = new StringBuilder();
            var pos = me != null ? me.transform.position : Vector3.zero;
            var all = UnityEngine.Object.FindObjectsByType<OS_Computer_Interface>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(pc => pc != null).OrderBy(pc => (pc.transform.position - pos).sqrMagnitude).ToList();
            sb.Append(all.Count).Append(" computers");
            foreach (var pc in all.Take(12))
            {
                ushort lvl = LevelSpace.LevelOf(pc.transform);
                var ml = pc.GetComponentInParent<M_Level>(true);
                var os = pc.GetComputer();
                var fs = os != null ? os.GetFilesystem() : null;
                bool built = fs != null && fs.desktop != null && fs.desktop.file != null;
                sb.Append($" | '{pc.computerID}' {Vector3.Distance(pc.transform.position, pos):0} m level {lvl} {(ml != null ? ml.name : "-")} safe={(ml != null && ml.safeArea)} "
                        + $"active={pc.isActiveAndEnabled} terminal={ShowsButton(pc)} desktop={(built ? "built" : "not built")} icon={(built ? HasIcon(fs).ToString() : "-")} titleButton={HasTitleButton(os)}");
            }
            return sb.ToString();
        }
    }

    /// <summary>Host → all: the respawn method in force (clients show the right "how do I come back" line while dead).</summary>
    [NetMessage(MsgIds.EconomyBase + 12, HostOnly = true, RateLimit = 10)]
    public struct RespawnRulesMsg : INetMessage
    {
        public byte Method;
        public void Write(BitWriter w) => w.WriteByte(Method);
        public void Read(BitReader r) => Method = r.ReadByte();
    }

    /// <summary>Sends <see cref="RespawnRulesMsg"/> (on change, to joiners) and keeps the client's copy.</summary>
    public sealed class RespawnRulesModule : CtModule
    {
        public override string Name => "RespawnRules";
        public override int Order => 42;

        private static RespawnMethod? _sent;
        private static RespawnMethod _host = RespawnMethod.ComputerButtonOnly;
        private static float _next;

        /// <summary>The method in force: the host's own setting, or what the host announced.</summary>
        public static RespawnMethod Method => !Net.Active || Net.IsHost ? CtConfig.EffectiveRespawnMethod : _host;

        public override void Init() => Net.On<RespawnRulesMsg>(OnRules);
        public override void OnSessionStarted() { _sent = null; _host = RespawnMethod.ComputerButtonOnly; }
        public override void OnSessionEnded(string reason) { _sent = null; _host = RespawnMethod.ComputerButtonOnly; }
        public override void OnPeerJoined(NetPeerInfo peer) { if (Net.IsHost) _sent = null; }

        public override void Update()
        {
            if (!Net.Active || !Net.IsHost || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            var m = CtConfig.EffectiveRespawnMethod;
            if (_sent == m) return;
            _sent = m;
            Net.Send(new RespawnRulesMsg { Method = (byte)m }, Target.Others, Delivery.Reliable);
            CtLog.Info($"[Respawn] respawn method {m}: automatic break-room respawn {(RespawnButtonMath.AutomaticBreakroomRespawn(m) ? "on" : "off")}, computer button {(RespawnComputer.Enabled ? "on" : "off")}");
        }

        private static void OnRules(RespawnRulesMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            var method = Enum.IsDefined(typeof(RespawnMethod), (int)m.Method) ? (RespawnMethod)m.Method : RespawnMethod.ComputerButtonOnly;
            if (method != _host) CtLog.Info($"[Respawn] host: respawn method {method}");
            _host = method;
        }

        /// <summary>The spectator HUD's line about coming back.</summary>
        public static string WaitingLine()
        {
            if (DeathFlow.HasPendingRespawn) return "Respawning...";
            return RespawnButtonMath.AutomaticBreakroomRespawn(Method)
                ? "Respawn: at the next breakroom, or when a teammate presses RESPAWN on a computer"
                : "Respawn: when a teammate presses RESPAWN on a computer";
        }
    }

    [HarmonyPatch(typeof(OS_Computer_Interface), nameof(OS_Computer_Interface.ActivateComputer))]
    internal static class Patch_OS_Computer_Interface_ActivateComputer_RespawnIcon
    {
        private static void Postfix(OS_Computer_Interface __instance)
        {
            try { RespawnTerminals.OnActivate(__instance); }
            catch (Exception e) { CtLog.Warn("[Respawn] activation icon check: " + e.Message); }
        }
    }
}
