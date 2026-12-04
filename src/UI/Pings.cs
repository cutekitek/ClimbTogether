using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>Any peer → host: "put a ping here" (level-local position). The host validates, rate-limits and relays.</summary>
    [NetMessage(MsgIds.UiBase + 4, RateLimit = 8)]
    public struct PingRequestMsg : INetMessage
    {
        public ushort Level;
        public Vector3 LocalPos;
        public byte Kind; // 0 = point (reserved for future kinds)
        public void Write(BitWriter w) { w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteByte(Kind); }
        public void Read(BitReader r) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Kind = r.ReadByte(); }
    }

    /// <summary>Host → all: a validated ping of <see cref="Owner"/> (host-assigned sequence per owner).</summary>
    [NetMessage(MsgIds.UiBase + 5, HostOnly = true, RateLimit = 40)]
    public struct PingMsg : INetMessage
    {
        public byte Owner;
        public ushort Seq;
        public ushort Level;
        public Vector3 LocalPos;
        public byte Kind;
        public void Write(BitWriter w) { w.WriteByte(Owner); w.WriteVarUInt(Seq); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteByte(Kind); }
        public void Read(BitReader r) { Owner = r.ReadByte(); Seq = (ushort)r.ReadVarUInt(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Kind = r.ReadByte(); }
    }

    /// <summary>
    /// Ping markers (key <see cref="UiConfig.PingKey"/>, default V: the middle mouse button is the vanilla Hand-Swap alt
    /// binding, see docs/STATUS.md). The camera ray's hit point is
    /// sent level-local to the host (<see cref="PingRequestMsg"/>), which relays it to everyone (<see cref="PingMsg"/>).
    /// Every peer keeps a <see cref="PingBoard{T}"/> (max N per player, oldest replaced, expiry) and draws each ping
    /// with IMGUI: a ring icon in the owner's colour (<see cref="Game.Players.RemoteAvatar.PeerColors"/>) plus the
    /// distance, or an arrow at the screen edge when it is off screen / behind. Works while spectating (the main camera
    /// is the spectator camera). A short quiet blip plays for new pings (never with -ct-quiet).
    /// </summary>
    internal static class Pings
    {
        public struct Spot { public ushort Level; public Vector3 Local; public byte Kind; }

        private const float Margin = 34f;
        private const float MaxCoord = 1_000_000f;

        private static readonly PingBoard<Spot> _board = new PingBoard<Spot>();
        private static readonly PingRateGate _gate = new PingRateGate();
        private static readonly Dictionary<byte, ushort> _seq = new Dictionary<byte, ushort>();

        private static Texture2D _ring, _dot, _arrow;
        private static GUIStyle _dist, _name;
        private static AudioClip _blip;
        private static float _lastBlip;

        public static IReadOnlyList<PingEntry<Spot>> Active => _board.Items;

        internal static void Init()
        {
            Net.On<PingRequestMsg>(OnRequest);
            Net.On<PingMsg>(OnPing);
        }

        internal static void Clear() { _board.Clear(); _gate.Clear(); _seq.Clear(); }

        internal static void ForgetPeer(byte peer) { _board.RemoveOwner(peer); _gate.Forget(peer); }

        // ---------------------------------------------------------------- input

        /// <summary>Per frame (UiModule.Update): the ping key places a ping where the camera looks.</summary>
        internal static void Update()
        {
            var key = UiConfig.PingKeyValue;
            if (key == KeyCode.None || !Net.Active) return;
            if (!KeyBinds.Down(key)) return;   // quiet while a key binding is captured
            if (!InputAllowed(out string why)) { CtLog.Debug("[UI] ping key ignored: " + why); return; }
            string r = PingFromCamera();
            CtLog.Info($"[Keys] ping key {KeyBinds.Name(key)}: {r}");
        }

        /// <summary>No pings while the mod's window / chat or a game menu, console or computer has the input, or paused.</summary>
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

        /// <summary>The camera that renders the world: the player camera (also the spectator camera), else Camera.main.</summary>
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

        /// <summary>Raycast from the camera and request a ping at the hit point. Returns a short status (dev / log).</summary>
        internal static string PingFromCamera()
        {
            var cam = WorldCamera();
            if (cam == null) return "no camera";
            var ray = new Ray(cam.transform.position, cam.transform.forward);
            int mask = Physics.DefaultRaycastLayers;
            try
            {
                var p = ENT_Player.playerObject;
                if (p != null) mask &= ~(1 << p.gameObject.layer); // own body (and teammates' proxies on the same layer)
            }
            catch { }
            if (!Physics.Raycast(ray, out var hit, UiConfig.PingRangeValue, mask, QueryTriggerInteraction.Ignore))
                return $"nothing within {UiConfig.PingRangeValue:F0} m";
            return RequestAt(hit.point + hit.normal * 0.05f) + $" (hit {hit.collider.name} at {hit.distance:F1} m)";
        }

        /// <summary>Request a ping at a world position (converted to level-local for the wire).</summary>
        internal static string RequestAt(Vector3 world)
        {
            if (!Net.Active) return "not in a session";
            ushort lvl = LevelSpace.ToLocal(world, out var local);
            Net.Send(new PingRequestMsg { Level = lvl, LocalPos = local, Kind = 0 }, Target.Host, Delivery.Reliable);
            return $"requested at {world} (level {lvl} local {local})";
        }

        // ---------------------------------------------------------------- network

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
            Net.Send(new PingMsg { Owner = ctx.Sender, Seq = s, Level = m.Level, LocalPos = m.LocalPos, Kind = m.Kind }, Target.All, Delivery.Reliable);
        }

        private static void OnPing(PingMsg m, MessageContext ctx)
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

        internal static Color OwnerColor(byte peer)
        {
            var pal = Game.Players.RemoteAvatar.PeerColors;
            return pal[peer % pal.Length];
        }

        // ---------------------------------------------------------------- sound

        private static void PlayBlip()
        {
            float vol = UiConfig.PingVolumeValue;
            if (vol <= 0f || Dev.QuietTest.Enabled) return;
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

        /// <summary>A soft 90 ms two-tone sine blip (no assets needed).</summary>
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

        // ---------------------------------------------------------------- drawing

        private static Texture2D Shape(Func<float, float, float> coverage, int size = 64)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    // 4x4 supersampling, coordinates in -1..1
                    float a = 0f;
                    for (int sy = 0; sy < 4; sy++)
                        for (int sx = 0; sx < 4; sx++)
                            a += coverage((x + (sx + 0.5f) / 4f) / size * 2f - 1f, (y + (sy + 0.5f) / 4f) / size * 2f - 1f);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.Clamp(a / 16f * 255f, 0f, 255f));
                }
            t.SetPixels32(px);
            t.Apply();
            return t;
        }

        private static void BuildAssets()
        {
            _ring = Shape((x, y) => { float r = Mathf.Sqrt(x * x + y * y); return r > 0.66f && r < 0.94f ? 1f : 0f; });
            _dot = Shape((x, y) => x * x + y * y < 0.26f * 0.26f ? 1f : 0f);
            // arrow pointing right (+x): triangle (0.9,0) (-0.6,0.75) (-0.6,-0.75) with a V notch at the back
            _arrow = Shape((x, y) =>
            {
                if (x < -0.6f || x > 0.9f) return 0f;
                float half = (0.9f - x) / 1.5f * 0.75f;
                if (Mathf.Abs(y) > half) return 0f;
                if (x < -0.6f + (0.75f - Mathf.Abs(y)) * 0.45f) return 0f; // notch
                return 1f;
            });
            _dist = new GUIStyle(UiStyle.Label) { alignment = TextAnchor.MiddleCenter, fontSize = 14, fontStyle = FontStyle.Bold };
            _name = new GUIStyle(UiStyle.Label) { alignment = TextAnchor.MiddleCenter, fontSize = 12 };
        }

        /// <summary>IMGUI pass (inside UiStyle.Begin/End). Repaint only; a handful of pings at most.</summary>
        internal static void Draw()
        {
            if (_board.Count == 0) return;
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            _board.Prune(Time.unscaledTimeAsDouble);
            if (_board.Count == 0) return;
            var cam = WorldCamera();
            if (cam == null) return;
            if (_ring == null) BuildAssets();

            double now = Time.unscaledTimeAsDouble;
            Vector3 camPos = cam.transform.position;
            float w = UiStyle.Width, h = UiStyle.Height;
            var items = _board.Items;
            for (int i = 0; i < items.Count; i++)
            {
                var e = items[i];
                if (!LevelSpace.TryToWorld(e.Payload.Level, e.Payload.Local, out var world)) continue; // level not loaded here
                if (!Game.Interact.Areas.SameAsLocal(e.Payload.Level)) continue;                       // pinged in another area (chamber)
                float alpha = PingScreen.Alpha(now, e.Born, e.Expires);
                if (alpha <= 0f) continue;
                var vp = cam.WorldToViewportPoint(world);
                bool behind = vp.z < 0f;
                float gx = vp.x * w, gy = (1f - vp.y) * h;
                var col = OwnerColor(e.Owner);
                string dist = PingScreen.Distance(Vector3.Distance(camPos, world));
                bool on = PingScreen.Place(gx, gy, behind, w, h, Margin, out float ex, out float ey, out float ang);
                if (on) DrawMarker(ex, ey, col, alpha, dist, OwnerName(e.Owner), (float)(now - e.Born));
                else DrawArrow(ex, ey, ang, col, alpha, dist, w, h);
            }
        }

        private static void DrawTinted(Rect r, Texture2D tex, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, tex);
            GUI.color = old;
        }

        private static void DrawMarker(float x, float y, Color col, float alpha, string dist, string who, float age)
        {
            const float size = 30f;
            // spawn pulse: one expanding ring over 0.6 s
            if (age < 0.6f)
            {
                float k = age / 0.6f;
                float ps = Mathf.Lerp(size, size * 3.2f, k);
                DrawTinted(new Rect(x - ps / 2f, y - ps / 2f, ps, ps), _ring, new Color(col.r, col.g, col.b, alpha * (1f - k) * 0.8f));
            }
            var shadow = new Color(0f, 0f, 0f, alpha * 0.55f);
            DrawTinted(new Rect(x - size / 2f + 1.5f, y - size / 2f + 1.5f, size, size), _ring, shadow);
            DrawTinted(new Rect(x - size / 2f, y - size / 2f, size, size), _ring, new Color(col.r, col.g, col.b, alpha));
            DrawTinted(new Rect(x - size / 2f, y - size / 2f, size, size), _dot, new Color(col.r, col.g, col.b, alpha));
            UiStyle.ShadowLabel(new Rect(x - 70f, y + size / 2f + 1f, 140f, 18f), dist, _dist, new Color(col.r, col.g, col.b, alpha));
            UiStyle.ShadowLabel(new Rect(x - 70f, y - size / 2f - 18f, 140f, 16f), who, _name, new Color(1f, 1f, 1f, alpha * 0.8f));
        }

        private static void DrawArrow(float x, float y, float angle, Color col, float alpha, string dist, float w, float h)
        {
            const float size = 34f;
            var old = GUI.matrix;
            var pivot = new Vector3(x, y, 0f);
            GUI.matrix = old * Matrix4x4.TRS(pivot, Quaternion.Euler(0f, 0f, angle), Vector3.one) * Matrix4x4.TRS(-pivot, Quaternion.identity, Vector3.one);
            DrawTinted(new Rect(x - size / 2f + 1.5f, y - size / 2f + 1.5f, size, size), _arrow, new Color(0f, 0f, 0f, alpha * 0.55f));
            DrawTinted(new Rect(x - size / 2f, y - size / 2f, size, size), _arrow, new Color(col.r, col.g, col.b, alpha));
            GUI.matrix = old;
            // distance label pulled toward the screen centre so it stays readable at the edge
            float rad = angle * Mathf.Deg2Rad;
            float lx = x - Mathf.Cos(rad) * 40f, ly = y - Mathf.Sin(rad) * 28f;
            lx = Mathf.Clamp(lx, 40f, w - 40f); ly = Mathf.Clamp(ly, 12f, h - 12f);
            UiStyle.ShadowLabel(new Rect(lx - 50f, ly - 9f, 100f, 18f), dist, _dist, new Color(col.r, col.g, col.b, alpha));
        }

        /// <summary>Dev: one line per active ping (owner, world pos, screen placement).</summary>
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
