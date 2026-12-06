using TMPro;
using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI
{
    [NetMessage(MsgIds.UiBase + 4, RateLimit = 8)]
    public struct PingRequestMsg : INetMessage
    {
        public ushort Level;
        public Vector3 LocalPos;
        public byte Kind;
        public void Write(BitWriter w) { w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteByte(Kind); }
        public void Read(BitReader r) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Kind = r.ReadByte(); }
    }

    [NetMessage(MsgIds.UiBase + 5, HostOnly = true, RateLimit = 40)]
    public struct WorldPingMsg : INetMessage
    {
        public byte Owner;
        public ushort Seq;
        public ushort Level;
        public Vector3 LocalPos;
        public byte Kind;
        public void Write(BitWriter w) { w.WriteByte(Owner); w.WriteVarUInt(Seq); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteByte(Kind); }
        public void Read(BitReader r) { Owner = r.ReadByte(); Seq = (ushort)r.ReadVarUInt(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Kind = r.ReadByte(); }
    }

    internal static class Pings
    {
        public struct Spot { public ushort Level; public Vector3 Local; public byte Kind; }

        private const float Margin = 34f;
        private const float MaxCoord = 1_000_000f;

        private static readonly PingBoard<Spot> _board = new PingBoard<Spot>();
        private static readonly PingRateGate _gate = new PingRateGate();
        private static readonly Dictionary<byte, ushort> _seq = new Dictionary<byte, ushort>();

        private static Texture2D _ring, _dot, _arrow;
        private static AudioClip _blip;
        private static float _lastBlip;

        public static IReadOnlyList<PingEntry<Spot>> Active => _board.Items;

        internal static void Init()
        {
            Net.On<PingRequestMsg>(OnRequest);
            Net.On<WorldPingMsg>(OnPing);
        }

        internal static void Clear() { _board.Clear(); _gate.Clear(); _seq.Clear(); }

        internal static void ForgetPeer(byte peer) { _board.RemoveOwner(peer); _gate.Forget(peer); }


        internal static void Update()
        {
            var key = UiConfig.PingKeyValue;
            if (key == KeyCode.None || !Net.Active) return;
            if (!KeyBinds.Down(key)) return;
            if (!InputAllowed(out string why)) { CtLog.Debug("[UI] ping key ignored: " + why); return; }
            string r = PingFromCamera();
            CtLog.Info($"[Keys] ping key {KeyBinds.Name(key)}: {r}");
        }

        internal static bool InputAllowed(out string why)
        {
            why = null;
            if (ChatFeed.IsTyping) why = "chat";
            else if (MultiplayerMenu.IsOpen || UiInput.Capturing) why = "menu";
            else if (UiInput.GameTextInputActive()) why = "console/computer";
            else if (UiInput.IsGamePaused()) why = "paused";
            else if (UiInput.InMainMenu()) why = "main menu";
            else
            {
                try { if (CL_GameManager.showCursor) why = "cursor (game menu)"; } catch { }
            }
            return why == null;
        }

        internal static Camera WorldCamera()
        {
            try
            {
                var p = ENT_Player.playerObject;
                if (p != null && p.cam != null && p.cam.isActiveAndEnabled) return p.cam;
            }
            catch { }
            return Camera.main;
        }

        internal static string PingFromCamera()
        {
            var cam = WorldCamera();
            if (cam == null) return "no camera";
            var ray = new Ray(cam.transform.position, cam.transform.forward);
            int mask = Physics.DefaultRaycastLayers;
            try
            {
                var p = ENT_Player.playerObject;
                if (p != null) mask &= ~(1 << p.gameObject.layer);
            }
            catch { }
            if (!Physics.Raycast(ray, out var hit, UiConfig.PingRangeValue, mask, QueryTriggerInteraction.Ignore))
                return $"nothing within {UiConfig.PingRangeValue:F0} m";
            return RequestAt(hit.point + hit.normal * 0.05f) + $" (hit {hit.collider.name} at {hit.distance:F1} m)";
        }

        internal static string RequestAt(Vector3 world)
        {
            if (!Net.Active) return "not in a session";
            ushort lvl = LevelSpace.ToLocal(world, out var local);
            Net.Send(new PingRequestMsg { Level = lvl, LocalPos = local, Kind = 0 }, Target.Host, Delivery.Reliable);
            return $"requested at {world} (level {lvl} local {local})";
        }


        private static bool Valid(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z))
            && Mathf.Abs(v.x) < MaxCoord && Mathf.Abs(v.y) < MaxCoord && Mathf.Abs(v.z) < MaxCoord;

        private static void OnRequest(PingRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost) return;
            if (!ctx.IsLocal && Net.GetPeer(ctx.Sender) == null) return;
            if (!Valid(m.LocalPos) || m.Kind > 3) { CtLog.Debug($"[UI] invalid ping request from {ctx.Sender}"); return; }
            if (!_gate.Allow(ctx.Sender, Time.unscaledTimeAsDouble)) { CtLog.Debug($"[UI] ping from {ctx.Sender} rate-limited"); return; }
            _seq.TryGetValue(ctx.Sender, out ushort s);
            s++;
            _seq[ctx.Sender] = s;
            Net.Send(new WorldPingMsg { Owner = ctx.Sender, Seq = s, Level = m.Level, LocalPos = m.LocalPos, Kind = m.Kind }, Target.All, Delivery.Reliable);
        }

        private static void OnPing(WorldPingMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            if (m.Owner >= 16 || !Valid(m.LocalPos)) return;
            _board.MaxPerOwner = UiConfig.PingMaxPerPlayerValue;
            double now = Time.unscaledTimeAsDouble;
            _board.Add(m.Owner, m.Seq, new Spot { Level = m.Level, Local = m.LocalPos, Kind = m.Kind }, now, UiConfig.PingSecondsValue);
            bool here = LevelSpace.TryToWorld(m.Level, m.LocalPos, out var world);
            CtLog.Info($"[UI] ping #{m.Seq} from {OwnerName(m.Owner)} at level {m.Level} {(here ? world.ToString() : "(level not loaded here)")}");
            PlayBlip();
        }

        internal static string OwnerName(byte peer)
        {
            if (Net.Active && peer == Net.LocalPeer) return "You";
            string n = UiStyle.Sanitize(Net.GetPeer(peer)?.Name, 24);
            return n.Length > 0 ? n : "Player " + peer;
        }


        private static void PlayBlip()
        {
            float vol = UiConfig.PingVolumeValue;
            if (vol <= 0f || CtConfig.Quiet) return;
            float now = Time.unscaledTime;
            if (now - _lastBlip < 0.15f) return;
            _lastBlip = now;
            try
            {
                if (_blip == null) _blip = MakeBlip();
                AudioManager.PlayUISound(_blip, vol, 1f);
            }
            catch (Exception e) { CtLog.Debug("[UI] ping sound: " + e.Message); }
        }

        private static AudioClip MakeBlip()
        {
            const int rate = 44100;
            int n = rate * 9 / 100;
            var data = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)rate;
                float f = i < n / 2 ? 1046.5f : 1318.5f;
                float env = Mathf.Min(1f, i / (rate * 0.005f)) * Mathf.Pow(1f - i / (float)n, 2f);
                data[i] = Mathf.Sin(2f * Mathf.PI * f * t) * env * 0.5f;
            }
            var clip = AudioClip.Create("ct_ping", n, 1, rate, false);
            clip.SetData(data, 0);
            clip.hideFlags = HideFlags.DontSave;
            return clip;
        }


        private sealed class Marker
        {
            public RectTransform Root;
            public CanvasGroup Group;
            public Image Pulse, Shadow, Ring, Dot, Arrow, ArrowShadow;
            public TMP_Text Dist, Who;
        }

        private static readonly List<Marker> _markers = new List<Marker>();
        private static RectTransform _layer;

        private static void BuildAssets()
        {
            _ring = Hud.Shape((x, y) => { float r = Mathf.Sqrt(x * x + y * y); return r > 0.66f && r < 0.94f ? 1f : 0f; });
            _dot = Hud.Shape((x, y) => x * x + y * y < 0.26f * 0.26f ? 1f : 0f);
            _arrow = Hud.Shape((x, y) =>
            {
                if (x < -0.6f || x > 0.9f) return 0f;
                float half = (0.9f - x) / 1.5f * 0.75f;
                if (Mathf.Abs(y) > half) return 0f;
                if (x < -0.6f + (0.75f - Mathf.Abs(y)) * 0.45f) return 0f;
                return 1f;
            });
        }

        private static Marker NewMarker()
        {
            var m = new Marker { Root = Hud.Node(_layer, "Ping", Vector2.zero, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(34f, 34f)) };
            m.Group = m.Root.gameObject.AddComponent<CanvasGroup>();
            m.Group.blocksRaycasts = false;
            Image Img(Texture2D t, float size, Vector2 off)
            {
                var i = Hud.Image(m.Root, Hud.Sprite(t), Color.white);
                i.rectTransform.sizeDelta = new Vector2(size, size);
                i.rectTransform.anchoredPosition = off;
                return i;
            }
            m.Pulse = Img(_ring, 30f, Vector2.zero);
            m.Shadow = Img(_ring, 30f, new Vector2(1.5f, -1.5f));
            m.Ring = Img(_ring, 30f, Vector2.zero);
            m.Dot = Img(_dot, 30f, Vector2.zero);
            m.ArrowShadow = Img(_arrow, 34f, new Vector2(1.5f, -1.5f));
            m.Arrow = Img(_arrow, 34f, Vector2.zero);
            m.Dist = Hud.Text(m.Root, 15f, Color.white, TextAlignmentOptions.Center);
            m.Dist.rectTransform.sizeDelta = new Vector2(140f, 18f);
            m.Who = Hud.Text(m.Root, 13f, Color.white, TextAlignmentOptions.Center);
            m.Who.rectTransform.sizeDelta = new Vector2(140f, 16f);
            m.Who.rectTransform.anchoredPosition = new Vector2(0f, 25f);
            _markers.Add(m);
            return m;
        }

        internal static void Draw()
        {
            int used = 0;
            try { used = Place(); }
            finally { for (int i = used; i < _markers.Count; i++) Hud.Show(_markers[i].Root, false); }
        }

        private static int Place()
        {
            if (_board.Count == 0) return 0;
            _board.Prune(Time.unscaledTimeAsDouble);
            if (_board.Count == 0) return 0;
            var cam = WorldCamera();
            if (cam == null || !Hud.Ensure()) return 0;
            if (_ring == null) BuildAssets();
            if (_layer == null)
            {
                _layer = Hud.Node(Hud.Root, "Pings", Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                _layer.anchorMax = Vector2.one;
                _layer.SetAsFirstSibling();
            }

            double now = Time.unscaledTimeAsDouble;
            Vector3 camPos = cam.transform.position;
            float w = Hud.W, h = Hud.H;
            var items = _board.Items;
            int used = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var e = items[i];
                if (!LevelSpace.TryToWorld(e.Payload.Level, e.Payload.Local, out var world)) continue;
                if (!Game.Interact.Areas.SameAsLocal(e.Payload.Level)) continue;
                float alpha = PingScreen.Alpha(now, e.Born, e.Expires);
                if (alpha <= 0f) continue;
                var vp = cam.WorldToViewportPoint(world);
                bool behind = vp.z < 0f;
                var col = PeerPalette.Of(e.Owner);
                string dist = PingScreen.Distance(Vector3.Distance(camPos, world));
                bool on = PingScreen.Place(vp.x * w, (1f - vp.y) * h, behind, w, h, Margin, out float ex, out float ey, out float ang);
                var m = used < _markers.Count ? _markers[used] : NewMarker();
                used++;
                Hud.Show(m.Root, true);
                m.Root.anchoredPosition = new Vector2(ex, h - ey);
                m.Group.alpha = alpha;
                col.a = 1f;
                Hud.Show(m.Ring, on); Hud.Show(m.Dot, on); Hud.Show(m.Shadow, on); Hud.Show(m.Who, on);
                Hud.Show(m.Arrow, !on); Hud.Show(m.ArrowShadow, !on);
                m.Dist.color = col;
                GameUi.Set(m.Dist, dist);
                if (on)
                {
                    float age = (float)(now - e.Born);
                    bool pulse = age < 0.6f;
                    Hud.Show(m.Pulse, pulse);
                    if (pulse)
                    {
                        float k = age / 0.6f;
                        float ps = Mathf.Lerp(30f, 96f, k);
                        m.Pulse.rectTransform.sizeDelta = new Vector2(ps, ps);
                        m.Pulse.color = new Color(col.r, col.g, col.b, (1f - k) * 0.8f);
                    }
                    m.Shadow.color = new Color(0f, 0f, 0f, 0.55f);
                    m.Ring.color = col;
                    m.Dot.color = col;
                    GameUi.Set(m.Who, Hud.NoParse(OwnerName(e.Owner)));
                    m.Who.color = new Color(1f, 1f, 1f, 0.85f);
                    m.Dist.rectTransform.anchoredPosition = new Vector2(0f, -25f);
                }
                else
                {
                    Hud.Show(m.Pulse, false);
                    var rot = Quaternion.Euler(0f, 0f, -ang);
                    m.Arrow.rectTransform.localRotation = rot;
                    m.ArrowShadow.rectTransform.localRotation = rot;
                    m.Arrow.color = col;
                    m.ArrowShadow.color = new Color(0f, 0f, 0f, 0.55f);
                    float rad = ang * Mathf.Deg2Rad;
                    float lx = Mathf.Clamp(ex - Mathf.Cos(rad) * 40f, 40f, w - 40f), ly = Mathf.Clamp(ey - Mathf.Sin(rad) * 28f, 12f, h - 12f);
                    m.Dist.rectTransform.anchoredPosition = new Vector2(lx - ex, ey - ly);
                }
            }
            return used;
        }

        internal static string Describe()
        {
            var cam = WorldCamera();
            var sb = new System.Text.StringBuilder();
            sb.Append(_board.Count).Append(" ping(s)");
            double now = Time.unscaledTimeAsDouble;
            foreach (var e in _board.Items)
            {
                sb.Append(" | #").Append(e.Seq).Append(' ').Append(OwnerName(e.Owner)).Append(" lvl ").Append(e.Payload.Level);
                sb.Append(" ttl ").Append((e.Expires - now).ToString("F1"));
                if (!LevelSpace.TryToWorld(e.Payload.Level, e.Payload.Local, out var world)) { sb.Append(" (level not loaded)"); continue; }
                sb.Append(" at ").Append(world.ToString("F1"));
                if (cam == null) continue;
                var vp = cam.WorldToViewportPoint(world);
                bool on = PingScreen.Place(vp.x * 1000f, (1f - vp.y) * 1000f, vp.z < 0f, 1000f, 1000f, 30f, out _, out _, out float ang);
                sb.Append(on ? " on-screen" : $" edge-arrow {ang:F0}deg").Append(' ').Append(PingScreen.Distance(Vector3.Distance(cam.transform.position, world)));
            }
            return sb.ToString();
        }
    }
}
