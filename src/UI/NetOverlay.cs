using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>
    /// A traffic statistics provider shown by the net overlay. Session (NetStats) and replication (ReplStats) plug in
    /// through <see cref="NetOverlay.RegisterSource"/>; the overlay never references their types.
    /// All counters are cumulative since the source started; the overlay derives per-second rates itself.
    /// </summary>
    public interface INetStatsSource
    {
        string Name { get; }
        long BytesIn { get; }
        long BytesOut { get; }
        long MessagesIn { get; }
        long MessagesOut { get; }
        /// <summary>Optional extra cumulative counters (per message type, drops, resends...). Append to <paramref name="into"/>.</summary>
        void GetCounters(List<KeyValuePair<string, long>> into);
    }

    /// <summary>Adapter so a module can register stats with lambdas instead of implementing the interface.</summary>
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

    /// <summary>
    /// F8 overlay: session state, per-peer RTT/loss, bytes/messages per second from registered <see cref="INetStatsSource"/>s,
    /// and debug text sections. Debug sections come from <see cref="RegisterDebugSection"/> and, automatically, from every
    /// static <c>Describe()</c> on a <c>ClimbTogether.*</c> type whose name ends in "Debug" (same convention as the Dev module).
    /// </summary>
    public static class NetOverlay
    {
        private static readonly List<INetStatsSource> _sources = new List<INetStatsSource>();
        private static readonly List<KeyValuePair<string, Func<string>>> _sections = new List<KeyValuePair<string, Func<string>>>();

        public static IReadOnlyList<INetStatsSource> Sources => _sources;

        public static bool Visible;

        public static void RegisterSource(INetStatsSource src)
        {
            if (src == null) return;
            _sources.RemoveAll(s => s == src || s.Name == src.Name);
            _sources.Add(src);
        }

        public static void UnregisterSource(INetStatsSource src) { _sources.Remove(src); _rates.Remove(src); }

        /// <summary>Adds (or replaces, by name) a text block shown under the stats. Keep the text short; it is polled 4×/s.</summary>
        public static void RegisterDebugSection(string name, Func<string> describe)
        {
            if (string.IsNullOrEmpty(name) || describe == null) return;
            _sections.RemoveAll(kv => kv.Key == name);
            _sections.Add(new KeyValuePair<string, Func<string>>(name, describe));
        }

        public static void UnregisterDebugSection(string name) => _sections.RemoveAll(kv => kv.Key == name);

        // ------------------------------------------------------------- sampling

        private sealed class Rate
        {
            public long BIn, BOut, MIn, MOut;   // last sample
            public float BInPs, BOutPs, MInPs, MOutPs;
        }

        private static readonly Dictionary<INetStatsSource, Rate> _rates = new Dictionary<INetStatsSource, Rate>();
        private static float _lastSample = -1f;
        private static float _nextText;
        private static string _text = "";
        private static (string, Func<string>)[] _autoSections;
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
                        // Counters may be reset on a new session: clamp negative deltas to 0.
                        r.BInPs = Math.Max(0, bi - r.BIn) / dt; r.BOutPs = Math.Max(0, bo - r.BOut) / dt;
                        r.MInPs = Math.Max(0, mi - r.MIn) / dt; r.MOutPs = Math.Max(0, mo - r.MOut) / dt;
                    }
                    r.BIn = bi; r.BOut = bo; r.MIn = mi; r.MOut = mo;
                }
                catch (Exception e) { CtLog.Debug("NetOverlay source " + s.Name + ": " + e.Message); }
            }
        }

        private static (string, Func<string>)[] AutoSections()
        {
            if (_autoSections != null) return _autoSections;
            try
            {
                Type[] types;
                try { types = typeof(NetOverlay).Assembly.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                _autoSections = types
                    .Where(t => t.Name.EndsWith("Debug") && t.Namespace != null && t.Namespace.StartsWith("ClimbTogether"))
                    .Select(t => (t, m: t.GetMethod("Describe", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)))
                    .Where(x => x.m != null && x.m.ReturnType == typeof(string))
                    .Select(x => (x.t.Name, (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), x.m)))
                    .ToArray();
            }
            catch (Exception e) { CtLog.Warn("NetOverlay: debug discovery failed: " + e.Message); _autoSections = Array.Empty<(string, Func<string>)>(); }
            return _autoSections;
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

            foreach (var kv in _sections) AppendSection(sb, kv.Key, kv.Value);
            foreach (var (name, fn) in AutoSections())
                if (!_sections.Any(kv => kv.Key == name)) AppendSection(sb, name, fn);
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
            if (!Visible) return;
            float now = Time.unscaledTime;
            if (_lastSample < 0 || now - _lastSample >= 1f) Sample();
            if (now >= _nextText) { _nextText = now + 0.25f; _text = BuildText(); }
        }

        internal static void Draw()
        {
            if (!Visible || string.IsNullOrEmpty(_text)) return;
            var style = UiStyle.Box;
            float w = 520f;
            float h = Mathf.Min(style.CalcHeight(new GUIContent(_text), w), UiStyle.Height - 40f);
            var r = new Rect(UiStyle.Width - w - 16f, 16f, w, h);
            var oldC = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.92f);
            GUI.Box(r, _text, style);
            GUI.color = oldC;
        }
    }
}
