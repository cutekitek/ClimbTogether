using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using TMPro;
using UnityEngine;

namespace ClimbTogether.UI
{
    public interface INetStatsSource
    {
        string Name { get; }
        long BytesIn { get; }
        long BytesOut { get; }
        long MessagesIn { get; }
        long MessagesOut { get; }
        void GetCounters(List<KeyValuePair<string, long>> into);
    }

    public sealed class DelegateNetStatsSource : INetStatsSource
    {
        public string Name { get; }
        private readonly Func<long> _bin, _bout, _min, _mout;
        private readonly Action<List<KeyValuePair<string, long>>> _counters;

        public DelegateNetStatsSource(string name, Func<long> bytesIn, Func<long> bytesOut, Func<long> msgsIn = null, Func<long> msgsOut = null,
            Action<List<KeyValuePair<string, long>>> counters = null)
        {
            Name = name; _bin = bytesIn; _bout = bytesOut; _min = msgsIn; _mout = msgsOut; _counters = counters;
        }

        public long BytesIn => _bin?.Invoke() ?? 0;
        public long BytesOut => _bout?.Invoke() ?? 0;
        public long MessagesIn => _min?.Invoke() ?? 0;
        public long MessagesOut => _mout?.Invoke() ?? 0;
        public void GetCounters(List<KeyValuePair<string, long>> into) => _counters?.Invoke(into);
    }

    public static class NetOverlay
    {
        private static readonly List<INetStatsSource> _sources = new List<INetStatsSource>();

        public static bool Visible;

        public static void RegisterSource(INetStatsSource src)
        {
            if (src == null) return;
            _sources.RemoveAll(s => s == src || s.Name == src.Name);
            _sources.Add(src);
        }

        private sealed class Rate
        {
            public long BIn, BOut, MIn, MOut;
            public float BInPs, BOutPs, MInPs, MOutPs;
        }

        private static readonly Dictionary<INetStatsSource, Rate> _rates = new Dictionary<INetStatsSource, Rate>();
        private static float _lastSample = -1f;
        private static float _nextText;
        private static string _text = "";
        private static readonly List<KeyValuePair<string, long>> _counterBuf = new List<KeyValuePair<string, long>>();

        private static void Sample()
        {
            float now = Time.unscaledTime;
            float dt = _lastSample < 0 ? 0f : now - _lastSample;
            _lastSample = now;
            foreach (var s in _sources)
            {
                try
                {
                    long bi = s.BytesIn, bo = s.BytesOut, mi = s.MessagesIn, mo = s.MessagesOut;
                    if (!_rates.TryGetValue(s, out var r)) { _rates[s] = new Rate { BIn = bi, BOut = bo, MIn = mi, MOut = mo }; continue; }
                    if (dt > 0.01f)
                    {
                        r.BInPs = Math.Max(0, bi - r.BIn) / dt; r.BOutPs = Math.Max(0, bo - r.BOut) / dt;
                        r.MInPs = Math.Max(0, mi - r.MIn) / dt; r.MOutPs = Math.Max(0, mo - r.MOut) / dt;
                    }
                    r.BIn = bi; r.BOut = bo; r.MIn = mi; r.MOut = mo;
                }
                catch (Exception e) { CtLog.Debug("NetOverlay source " + s.Name + ": " + e.Message); }
            }
        }

        private static string Bytes(float bps) => bps >= 1024f * 1024f ? (bps / (1024f * 1024f)).ToString("0.00") + " MB/s"
            : bps >= 1024f ? (bps / 1024f).ToString("0.0") + " KB/s" : bps.ToString("0") + " B/s";

        private static string BuildText()
        {
            var sb = new StringBuilder(1024);
            sb.Append("ClimbTogether ").Append(Plugin.Version).Append("  |  ").Append(SessionControl.State)
              .Append("  |  ").Append(SessionControl.TransportName);
            if (Net.Active) sb.Append("  |  peer #").Append(Net.LocalPeer).Append("  t=").Append(Net.Time.ToString("0.0"));
            sb.Append('\n');
            if (!PatchVerifier.MultiplayerSafe) sb.Append("!! ").Append(PatchVerifier.FailedCritical.Count).Append(" critical patches failed\n");
            if (PatchVerifier.Failed.Count > 0) sb.Append("patches: ").Append(PatchVerifier.Applied).Append(" ok, ").Append(PatchVerifier.Failed.Count).Append(" failed\n");

            var peers = Net.Peers;
            if (peers.Count > 0)
            {
                sb.Append("\nPEER NAME             RTT     LOSS  STATE\n");
                foreach (var p in peers)
                {
                    var np = PlayerRegistry.Get(p.Id);
                    string state = !p.InGame ? "loading" : np == null ? "-" : np.Alive ? "alive" : "dead";
                    string name = UiStyle.Sanitize(p.Name, 16);
                    sb.Append(('#' + p.Id.ToString()).PadRight(5)).Append(name.PadRight(16)).Append(' ')
                      .Append(p.IsLocal ? "   -   " : (p.RttMs.ToString("0") + "ms").PadLeft(7))
                      .Append((p.IsLocal ? "-" : (p.Loss * 100f).ToString("0.0") + "%").PadLeft(7)).Append("  ")
                      .Append(state).Append(p.IsHost ? " [host]" : "").Append(p.IsLocal ? " [you]" : "").Append('\n');
                }
            }

            if (_sources.Count == 0) sb.Append("\n(no stats sources registered)\n");
            foreach (var s in _sources)
            {
                if (!_rates.TryGetValue(s, out var r)) continue;
                sb.Append('\n').Append(s.Name.ToUpperInvariant()).Append('\n')
                  .Append("  in  ").Append(Bytes(r.BInPs).PadLeft(11)).Append("  ").Append(r.MInPs.ToString("0").PadLeft(5)).Append(" msg/s  total ").Append(r.BIn / 1024).Append(" KB\n")
                  .Append("  out ").Append(Bytes(r.BOutPs).PadLeft(11)).Append("  ").Append(r.MOutPs.ToString("0").PadLeft(5)).Append(" msg/s  total ").Append(r.BOut / 1024).Append(" KB\n");
                _counterBuf.Clear();
                try { s.GetCounters(_counterBuf); } catch (Exception e) { sb.Append("  counters failed: ").Append(e.Message).Append('\n'); }
                int n = 0;
                foreach (var kv in _counterBuf)
                {
                    if (n++ >= 24) { sb.Append("  ...\n"); break; }
                    sb.Append("  ").Append((kv.Key ?? "?").PadRight(26)).Append(kv.Value).Append('\n');
                }
            }

            foreach (var (name, fn) in Diagnostics.All()) AppendSection(sb, name, fn);
            return sb.ToString();
        }

        private static void AppendSection(StringBuilder sb, string name, Func<string> fn)
        {
            string body;
            try { body = fn(); } catch (Exception e) { body = "error: " + e.Message; }
            if (string.IsNullOrEmpty(body)) return;
            if (body.Length > 1500) body = body.Substring(0, 1500) + "...";
            sb.Append('\n').Append(name.ToUpperInvariant()).Append('\n').Append(body.TrimEnd()).Append('\n');
        }

        internal static void Update()
        {
            Show();
            if (!Visible) return;
            float now = Time.unscaledTime;
            if (_lastSample < 0 || now - _lastSample >= 1f) Sample();
            if (now >= _nextText) { _nextText = now + 0.25f; _text = BuildText(); }
        }

        private static RectTransform _panel;
        private static TMP_Text _label;
        private static string _shown;

        private static void Show()
        {
            if (!Visible || string.IsNullOrEmpty(_text))
            {
                Hud.Show(_panel, false);
                return;
            }
            if (_panel == null)
            {
                if (!Hud.Ensure()) return;
                _panel = Hud.Node(Hud.Root, "NetStats", Vector2.one, Vector2.one, new Vector2(-16f, -16f), new Vector2(520f, 200f));
                Hud.Band(_panel, 0.78f);
                _label = Hud.Text(_panel, 12f, new Color(0.86f, 0.86f, 0.86f, 1f), TextAlignmentOptions.TopLeft, false);
                GameUi.Stretch(_label.rectTransform);
                _label.rectTransform.offsetMin = new Vector2(12f, 10f);
                _label.rectTransform.offsetMax = new Vector2(-12f, -10f);
                _label.overflowMode = TextOverflowModes.Truncate;
            }
            Hud.Show(_panel, true);
            if (_shown == _text) return;
            _shown = _text;
            string s = "<mspace=0.62em>" + Hud.NoParse(_text) + "</mspace>";
            _label.text = s;
            float h = Mathf.Min(_label.GetPreferredValues(s, 496f, 0f).y + 22f, Hud.H - 40f);
            _panel.sizeDelta = new Vector2(520f, h);
        }
    }
}
