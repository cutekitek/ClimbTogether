using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI.Lobby
{
    /// <summary>
    /// The lobby's additions to the vanilla setup page, in the game's own uGUI and fonts:
    /// <list type="bullet">
    /// <item>a status block in the PLAY / BACK row ("Tab Selection Hor"), right of BACK: "READY 1/2" and the player
    /// names with their state, or the host's start-anyway warning. It is a child of the row's layout group, so it
    /// scales with the page at every resolution;</item>
    /// <item>clients: PLAY reads READY / UNREADY, the Settings tab title says the host sets them, the competitive
    /// locker editor is not interactable;</item>
    /// <item>host: PLAY reads START ANYWAY while the warning is armed.</item>
    /// </list>
    /// Everything is restored as soon as the lobby does not apply (single player, no other player, other screens).
    /// </summary>
    internal static class LobbyView
    {
        private const string LabelName = "ClimbTogether.LobbyStatus";
        private const string TagName = "ClimbTogether.HostTag";
        private static readonly List<GameObject> _tags = new List<GameObject>();
        private static TextMeshProUGUI _label;
        private static TMP_Text _playText, _settingsTitle;
        private static string _playOrig, _settingsOrig;
        private static readonly List<CanvasGroup> _lockers = new List<CanvasGroup>();
        private static float _next;

        internal static void Update()
        {
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + 0.1f;
            try { Refresh(); }
            catch (System.Exception e) { CtLog.Debug("[Lobby] view: " + e.Message); }
        }

        private static void Refresh()
        {
            var st = Net.IsHost ? LobbyHost.State : LobbyClient.Remote;
            var panel = GmScreen.InMenu ? GmScreen.CurrentPanel() : null;
            var picker = panel != null ? GmScreen.Picker(panel) : null;
            var mode = GmScreen.CurrentMode();
            bool show = Net.Active && Net.Peers.Count > 1 && st != null && picker != null && picker.playButton != null
                        && GmScreen.IsOpen() && GmScreen.SetupPageShown(panel) && mode != null && mode.name == st.ModeAsset
                        && (st.Screen == LobbyScreen.Setup || st.Screen == LobbyScreen.Starting);
            if (!show) { Restore(); return; }

            EnsureLabel(picker.playButton.transform.parent as RectTransform, picker.playButton);
            TagHostOnly(picker);
            if (_label != null) _label.text = StatusText(st);

            var pt = picker.playButton.GetComponentInChildren<TMP_Text>(true);
            if (pt != _playText) { Restore(); _playText = pt; _playOrig = pt != null ? pt.text : null; }
            if (_playText != null)
            {
                string want = Net.IsClient ? (LobbyClient.Ready ? "Unready" : "Ready")
                            : LobbyHost.WarningArmed ? "Start anyway" : _playOrig;
                if (_playText.text != want) _playText.text = want;
            }

            if (Net.IsClient)
            {
                var title = SettingsTitle(panel);
                if (title != _settingsTitle) { RestoreTitle(); _settingsTitle = title; _settingsOrig = title != null ? title.text : null; }
                if (_settingsTitle != null)
                {
                    string want = _settingsOrig + " <size=70%><color=#FF9E00>(SET BY THE HOST)</color></size>";
                    if (_settingsTitle.text != want) _settingsTitle.text = want;
                }
                foreach (var c in panel.GetComponentsInChildren<UI_Competitive_Settings>(true))
                {
                    var g = c.GetComponent<CanvasGroup>();
                    if (g == null || !g.interactable) continue;
                    g.interactable = false;
                    _lockers.Add(g);
                }
            }
        }

        /// <summary>A small "HOST" tag on every host-only binding icon (the host's choice applies to every player).</summary>
        private static void TagHostOnly(UI_TrinketPicker picker)
        {
            foreach (var icon in picker.trinketIcons)
            {
                if (icon == null || icon.trinket == null || !LoadoutRules.IsHostOnly(icon.trinket)) continue;
                var t = icon.transform.Find(TagName);
                if (t == null)
                {
                    var go = new GameObject(TagName, typeof(RectTransform));
                    go.transform.SetParent(icon.transform, false);
                    var rt = (RectTransform)go.transform;
                    rt.anchorMin = new Vector2(0f, 0f); rt.anchorMax = new Vector2(1f, 0f);
                    rt.pivot = new Vector2(0.5f, 0f);
                    rt.anchoredPosition = new Vector2(0f, -2f);
                    rt.sizeDelta = new Vector2(0f, 16f);
                    var tmp = go.AddComponent<TextMeshProUGUI>();
                    if (_label != null) { tmp.font = _label.font; tmp.fontSharedMaterial = _label.fontSharedMaterial; }
                    tmp.text = "HOST";
                    tmp.fontSize = 13;
                    tmp.alignment = TextAlignmentOptions.Bottom;
                    tmp.color = new Color(1f, 0.62f, 0f, 1f);
                    tmp.raycastTarget = false;
                    tmp.textWrappingMode = TextWrappingModes.NoWrap;
                    t = go.transform;
                }
                if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
                if (!_tags.Contains(t.gameObject)) _tags.Add(t.gameObject);
            }
        }

        private static string StatusText(LobbyState st)
        {
            LobbyRules.Count(st.Members, NetConst.HostPeer, out int ready, out int clients);
            var sb = new StringBuilder();
            sb.Append("<size=24>");
            if (st.Screen == LobbyScreen.Starting) sb.Append("<color=#FF9E00>STARTING...</color>");
            else if (Net.IsHost && LobbyHost.WarningArmed)
                sb.Append($"<color=#FF3B3B>{ready}/{clients} READY - PRESS AGAIN TO START ANYWAY</color>");
            else
            {
                sb.Append($"<color=#FF9E00>READY {ready}/{clients}</color>");
                if (Net.IsClient) sb.Append(LobbyClient.Ready ? "  <color=#7CFF6B>YOU ARE READY</color>" : "  <color=#9A9A9A>PRESS READY</color>");
                else if (ready >= clients) sb.Append("  <color=#7CFF6B>ALL READY</color>");
            }
            sb.Append("</size>\n<size=17>");
            bool first = true;
            foreach (var m in st.Members)
            {
                if (!first) sb.Append("   ");
                first = false;
                string name = PeerName(m.Peer);
                if (m.Peer == NetConst.HostPeer) sb.Append($"<color=#FFFFFF>{name} (HOST)</color>");
                else if (m.Ready) sb.Append($"<color=#7CFF6B>{name}: READY</color>");
                else if (!m.InScreen) sb.Append($"<color=#6E6E6E>{name}: AWAY</color>");
                else sb.Append($"<color=#B0B0B0>{name}: NOT READY</color>");
            }
            sb.Append("</size>");
            return sb.ToString();
        }

        private static string PeerName(byte peer)
        {
            var p = Net.GetPeer(peer);
            string n = UiStyle.Sanitize(p != null ? p.Name : null, 16).Replace("<", "").Replace(">", "").ToUpperInvariant();
            return n.Length > 0 ? n : "PLAYER " + peer;
        }

        private static void EnsureLabel(RectTransform row, Button template)
        {
            if (row == null) return;
            if (_label == null || _label.transform.parent != row)
            {
                var existing = row.Find(LabelName);
                if (existing != null) _label = existing.GetComponent<TextMeshProUGUI>();
                if (_label == null)
                {
                    var go = new GameObject(LabelName, typeof(RectTransform));
                    go.transform.SetParent(row, false);
                    _label = go.AddComponent<TextMeshProUGUI>();
                    var style = FindStyle(row, template);
                    if (style != null)
                    {
                        _label.font = style.font;
                        _label.fontSharedMaterial = style.fontSharedMaterial;
                    }
                    _label.fontSize = 24;
                    _label.enableAutoSizing = false;
                    _label.alignment = TextAlignmentOptions.Left;
                    _label.textWrappingMode = TextWrappingModes.NoWrap;
                    _label.overflowMode = TextOverflowModes.Ellipsis;
                    _label.richText = true;
                    _label.raycastTarget = false;
                    _label.color = Color.white;
                    var le = go.AddComponent<LayoutElement>();
                    le.flexibleWidth = 1f;
                    le.minHeight = 56f;
                    CtLog.Info($"[Lobby] status label added to '{row.name}' (font {(_label.font != null ? _label.font.name : "default")})");
                }
            }
            if (!_label.gameObject.activeSelf) _label.gameObject.SetActive(true);
            _label.transform.SetAsLastSibling();
            FitWidth(row);
        }

        /// <summary>The row's layout group may not control child sizes: size the label to the space right of BACK.</summary>
        private static void FitWidth(RectTransform row)
        {
            var lg = row.GetComponent<HorizontalLayoutGroup>();
            float used = 0f, spacing = lg != null ? lg.spacing : 20f;
            int n = 0;
            foreach (Transform c in row)
            {
                if (c == _label.transform || !c.gameObject.activeSelf || !(c is RectTransform rt)) continue;
                used += rt.rect.width; n++;
            }
            float pad = lg != null ? lg.padding.left + lg.padding.right : 0f;
            float w = Mathf.Max(120f, row.rect.width - used - spacing * n - pad - 8f);
            var lrt = (RectTransform)_label.transform;
            if (Mathf.Abs(lrt.sizeDelta.x - w) > 1f || Mathf.Abs(lrt.sizeDelta.y - 56f) > 1f) lrt.sizeDelta = new Vector2(w, 56f);
            lrt.anchoredPosition = new Vector2(lrt.anchoredPosition.x, lrt.anchoredPosition.y);
            var le = _label.GetComponent<LayoutElement>();
            if (le != null) le.preferredWidth = w;
            _label.margin = new Vector4(12f, 0f, 0f, 0f);
        }

        /// <summary>The BACK button's label (Ticketing SDF GreyGlow), else any TMP text in the row.</summary>
        private static TMP_Text FindStyle(RectTransform row, Button play)
        {
            TMP_Text best = null;
            foreach (Transform c in row)
            {
                if (c == play.transform) continue;
                var t = c.GetComponentInChildren<TMP_Text>(true);
                if (t != null) return t;
            }
            if (best == null) best = play.GetComponentInChildren<TMP_Text>(true);
            return best;
        }

        private static TMP_Text SettingsTitle(UI_GamemodeScreen_Panel panel)
        {
            var tab = panel.settingRoot != null ? panel.settingRoot.parent : null;
            if (tab == null) return null;
            foreach (var t in tab.GetComponentsInChildren<TMP_Text>(true))
                if (t.name == "Tab Title") return t;
            return null;
        }

        private static void RestoreTitle()
        {
            if (_settingsTitle != null && _settingsOrig != null) _settingsTitle.text = _settingsOrig;
            _settingsTitle = null; _settingsOrig = null;
        }

        internal static void Restore()
        {
            if (_label != null && _label.gameObject.activeSelf) _label.gameObject.SetActive(false);
            foreach (var g in _tags) if (g != null && g.activeSelf) g.SetActive(false);
            _tags.Clear();
            if (_playText != null && _playOrig != null) _playText.text = _playOrig;
            _playText = null; _playOrig = null;
            RestoreTitle();
            foreach (var g in _lockers) if (g != null) g.interactable = true;
            _lockers.Clear();
        }
    }
}
