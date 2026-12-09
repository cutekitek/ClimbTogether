using System.Collections.Generic;
using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI
{
    internal static class PlayerHud
    {
        private static RectTransform _plates, _death, _pause;
        private sealed class PlateText { public string Name, A, B; }

        private static readonly List<TMP_Text> _names = new List<TMP_Text>();
        private static readonly List<PlateText> _plateText = new List<PlateText>();
        private static readonly StringBuilder _sb = new StringBuilder();
        private static float _nextText;
        private static bool _textShown;
        private static TMP_Text _deathTitle, _deathBody, _pauseTitle, _pauseBy;

        internal static void LateUpdate()
        {
            bool session = Net.Active && ENT_Player.playerObject != null;
            bool killcam = session && Spectator.InKillcam;
            bool spectating = session && !killcam && Spectator.Active && !DeathFlow.GameOverRan;
            bool paused = SessionPause.Active && !WorldPause.MenuOpen;
            bool anyPlate = session && RemotePlayers.All.Count > 0;
            if (_plates == null && !anyPlate && !killcam && !spectating && !paused) return;
            if (!Hud.Ensure()) return;
            if (_plates == null) Build();

            Plates(session);
            bool anyText = killcam || spectating || paused;
            float now = Time.unscaledTime;
            bool refresh = anyText && (!_textShown || now >= _nextText);
            _textShown = anyText;
            if (refresh) _nextText = now + 0.25f;
            Hud.Show(_death, killcam || spectating);
            if (killcam && refresh) Killed();
            else if (spectating && refresh) Spectate();
            Hud.Show(_pause, paused);
            if (paused && refresh) Paused();
        }

        private static void Build()
        {
            _plates = Hud.Node(Hud.Root, "Nameplates", Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            _plates.anchorMax = Vector2.one;
            _plates.SetAsFirstSibling();

            _death = Hud.Node(Hud.Root, "Death", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -22f), new Vector2(620f, 124f));
            Hud.Band(_death, 0.72f);
            _deathTitle = Hud.Text(_death, 34f, GameUi.Bad, TextAlignmentOptions.Top);
            GameUi.Stretch(_deathTitle.rectTransform);
            _deathTitle.rectTransform.offsetMax = new Vector2(0f, -8f);
            _deathBody = Hud.Text(_death, 18f, GameUi.White, TextAlignmentOptions.Bottom);
            _deathBody.textWrappingMode = TextWrappingModes.Normal;
            GameUi.Stretch(_deathBody.rectTransform);
            _deathBody.rectTransform.offsetMin = new Vector2(16f, 10f);
            _deathBody.rectTransform.offsetMax = new Vector2(-16f, -50f);
            _death.gameObject.SetActive(false);

            _pause = Hud.Node(Hud.Root, "Paused", new Vector2(0.5f, 0.62f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0f, 104f));
            _pause.anchorMin = new Vector2(0f, 0.62f);
            _pause.anchorMax = new Vector2(1f, 0.62f);
            Hud.Image(_pause, null, new Color(0f, 0f, 0f, 0.6f), "Band").rectTransform.anchorMax = Vector2.one;
            var band = _pause.GetChild(0) as RectTransform;
            band.anchorMin = Vector2.zero;
            band.offsetMin = band.offsetMax = Vector2.zero;
            _pauseTitle = Hud.Text(_pause, 46f, GameUi.White, TextAlignmentOptions.Center);
            GameUi.Stretch(_pauseTitle.rectTransform);
            _pauseTitle.rectTransform.offsetMin = new Vector2(0f, 34f);
            _pauseTitle.text = "PAUSED";
            _pauseBy = Hud.Text(_pause, 20f, new Color(0.8f, 0.8f, 0.8f, 1f), TextAlignmentOptions.Center);
            GameUi.Stretch(_pauseBy.rectTransform);
            _pauseBy.rectTransform.offsetMax = new Vector2(0f, -66f);
            _pause.gameObject.SetActive(false);
        }

        private static void Plates(bool session)
        {
            var cam = session ? Camera.main : null;
            int used = 0;
            if (cam != null)
            {
                foreach (var rp in RemotePlayers.All.Values)
                {
                    if (rp.Avatar == null || !rp.Avatar.Visible) continue;
                    var sp = cam.WorldToScreenPoint(rp.Avatar.HeadPosition + Vector3.up * 0.45f);
                    if (sp.z <= 0.1f || sp.z > 120f) continue;
                    if (used >= _names.Count)
                    {
                        var t = Hud.Text(_plates, 18f, GameUi.White, TextAlignmentOptions.Bottom);
                        t.rectTransform.anchorMin = t.rectTransform.anchorMax = Vector2.zero;
                        t.rectTransform.pivot = new Vector2(0.5f, 0f);
                        t.rectTransform.sizeDelta = new Vector2(320f, 60f);
                        _names.Add(t);
                        _plateText.Add(new PlateText());
                    }
                    var cache = _plateText[used];
                    var label = _names[used++];
                    Hud.Show(label, true);
                    string a = rp.Held[0].Prefab, b = rp.Held[1].Prefab;
                    if (!ReferenceEquals(cache.Name, rp.Name) || !ReferenceEquals(cache.A, a) || !ReferenceEquals(cache.B, b))
                    {
                        cache.Name = rp.Name; cache.A = a; cache.B = b;
                        string items = HeldItems.Label(rp);
                        string s = Hud.NoParse(rp.Name) + (items.Length > 0 ? "\n<size=65%><color=#DDDDDD>" + Hud.NoParse(items) + "</color></size>" : "");
                        GameUi.Set(label, s);
                    }
                    var col = PeerPalette.Of(rp.Peer);
                    if (label.color != col) label.color = col;
                    label.rectTransform.anchoredPosition = Hud.FromScreen(sp);
                }
            }
            for (int i = used; i < _names.Count; i++) Hud.Show(_names[i], false);
        }

        private static string Key(string id)
        {
            var a = KeyBinds.Find(id);
            return a == null || a.Get(0) == KeyCode.None ? "" : KeyBinds.Name(a.Get(0));
        }

        private static void Killed()
        {
            GameUi.Set(_deathTitle, "YOU DIED");
            string cause = Killcam.DeathMessage ?? "";
            string by = Killcam.KillerName != null ? "Killed by " + Killcam.KillerName : "";
            var sb = _sb.Clear();
            if (cause.Length > 0) sb.Append(Hud.NoParse(cause));
            if (by.Length > 0) sb.Append(sb.Length > 0 ? "  -  " : "").Append(Hud.NoParse(by));
            string skip = Key("skip");
            if (skip.Length > 0) sb.Append("\n<size=80%><color=#999999>").Append(Hud.NoParse(skip)).Append(" to skip</color></size>");
            GameUi.Set(_deathBody, sb.ToString());
        }

        private static void Spectate()
        {
            GameUi.Set(_deathTitle, $"YOU DIED  {DeathFlow.DeadSeconds:0}s");
            var sb = _sb.Clear();
            if (Spectator.TargetName != null)
            {
                sb.Append("Spectating ").Append(Hud.NoParse(Spectator.TargetName));
                string prev = Key("prev"), next = Key("next");
                sb.Append("\n<size=80%><color=#999999>").Append(Hud.NoParse(prev)).Append("  |  ").Append(Hud.NoParse(next)).Append(" to switch</color></size>");
            }
            else sb.Append("No living teammate to watch");
            string respawn = RespawnRulesModule.WaitingLine();
            if (!string.IsNullOrEmpty(respawn)) sb.Append('\n').Append(Hud.NoParse(respawn));
            GameUi.Set(_deathBody, sb.ToString());
        }

        private static void Paused()
        {
            var names = _sb.Clear();
            uint mask = SessionPause.Mask;
            foreach (var p in PlayerRegistry.All)
                if (p != null && p.Peer < 32 && (mask & (1u << p.Peer)) != 0) { if (names.Length > 0) names.Append(", "); names.Append(p.Name); }
            GameUi.Set(_pauseBy, names.Length > 0 ? Hud.NoParse("by " + names) : "");
        }
    }
}
