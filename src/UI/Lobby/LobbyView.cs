using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI.Lobby
{
    internal static class LobbyView
    {
        private const string LabelName = "ClimbTogether.LobbyStatus";
        private const string TagName = "ClimbTogether.HostTag";
        private static readonly List<GameObject> _tags = new List<GameObject>();
        private static TextMeshProUGUI _label;
        private static TMP_Text _playText;
        private static string _playOrig;
        private static readonly List<CanvasGroup> _lockers = new List<CanvasGroup>();
        private static float _next;
        private const int NamesPerLine = 3;
        private const float BaseHeight = 56f, NameLineHeight = 20f;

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
            var panel = NetScene.InMenu ? GmScreen.CurrentPanel() : null;
            var picker = panel != null ? GmScreen.Picker(panel) : null;
            var mode = GmScreen.CurrentMode();
            bool show = Net.Active && Net.Peers.Count > 1 && st != null && picker != null && picker.playButton != null
                        && GmScreen.IsOpen() && GmScreen.SetupPageShown(panel) && mode != null && mode.name == st.ModeAsset
                        && (st.Screen == LobbyScreen.Setup || st.Screen == LobbyScreen.Starting);
            if (!show) { Restore(); return; }

            EnsureLabel(picker.playButton.transform.parent as RectTransform, picker.playButton, LabelHeight(st.Members.Count));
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
                foreach (var c in panel.GetComponentsInChildren<UI_Competitive_Settings>(true))
                {
                    var g = c.GetComponent<CanvasGroup>();
                    if (g == null || !g.interactable) continue;
                    g.interactable = false;
                    _lockers.Add(g);
                }
            }
        }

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
            bool columns = st.Members.Count > NamesPerLine;
            for (int i = 0; i < st.Members.Count; i++)
            {
                var m = st.Members[i];
                int column = i % NamesPerLine;
                if (i > 0 && column == 0) sb.Append('\n');
                else if (column > 0) sb.Append(columns ? $"<pos={column * 100 / NamesPerLine}%>" : "   ");
                string name = PeerName(m.Peer);
                if (m.Peer == NetConst.HostPeer) sb.Append($"<color=#FFFFFF>{name} (HOST)</color>");
                else if (m.Ready) sb.Append($"<color=#7CFF6B>{name}: READY</color>");
                else if (!m.InScreen) sb.Append($"<color=#6E6E6E>{name}: AWAY</color>");
                else sb.Append($"<color=#B0B0B0>{name}: NOT READY</color>");
            }
            sb.Append("</size>");
            return sb.ToString();
        }

        private static float LabelHeight(int members) =>
            BaseHeight + NameLineHeight * Mathf.Max(0, (members - 1) / NamesPerLine);

        private static string PeerName(byte peer)
        {
            var p = Net.GetPeer(peer);
            string n = UiStyle.Sanitize(p != null ? p.Name : null, 16).Replace("<", "").Replace(">", "").ToUpperInvariant();
            return n.Length > 0 ? n : "PLAYER " + peer;
        }

        private static void EnsureLabel(RectTransform row, Button template, float height)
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
                    CtLog.Info($"[Lobby] status label added to '{row.name}' (font {(_label.font != null ? _label.font.name : "default")})");
                }
            }
            if (!_label.gameObject.activeSelf) _label.gameObject.SetActive(true);
            _label.transform.SetAsLastSibling();
            Fit(row, height);
        }

        private static void Fit(RectTransform row, float height)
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
            if (Mathf.Abs(lrt.sizeDelta.x - w) > 1f || Mathf.Abs(lrt.sizeDelta.y - height) > 1f) lrt.sizeDelta = new Vector2(w, height);
            var le = _label.GetComponent<LayoutElement>();
            if (le != null) { le.preferredWidth = w; le.minHeight = height; }
            _label.margin = new Vector4(12f, 0f, 0f, 0f);
        }

        private static TMP_Text FindStyle(RectTransform row, Button play)
        {
            foreach (Transform c in row)
            {
                if (c == play.transform) continue;
                var t = c.GetComponentInChildren<TMP_Text>(true);
                if (t != null) return t;
            }
            return play.GetComponentInChildren<TMP_Text>(true);
        }

        internal static void Restore()
        {
            if (_label != null && _label.gameObject.activeSelf) _label.gameObject.SetActive(false);
            foreach (var g in _tags) if (g != null && g.activeSelf) g.SetActive(false);
            _tags.Clear();
            if (_playText != null && _playOrig != null) _playText.text = _playOrig;
            _playText = null; _playOrig = null;
            foreach (var g in _lockers) if (g != null) g.interactable = true;
            _lockers.Clear();
        }
    }
}
