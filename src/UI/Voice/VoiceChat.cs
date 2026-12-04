using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI.Voice
{
    /// <summary>
    /// Proximity voice chat: capture → encode → client→host (<see cref="VoiceUpMsg"/>, unreliable) → the host routes
    /// each frame to every listener that may hear it (<see cref="VoiceRouting"/>: range, dead/alive, mutes, voice off)
    /// as <see cref="VoiceFrameMsg"/> → decode → per-speaker jitter buffer → 3D AudioSource (<see cref="VoiceSpeaker"/>).
    /// The host's settings (<see cref="VoiceSettingsMsg"/>) decide whether anyone may capture at all.
    /// <para>Codec: every frame names its codec. The host allows Steam voice only while every listening peer reports
    /// that it can decode it (Steam running); otherwise, and for the synthetic test source, senders use the built-in
    /// ADPCM codec, which every peer decodes. A Steam frame is never forwarded to a peer that cannot decode it.</para>
    /// <para>Privacy: the microphone (Unity or Steam) is opened only in a session whose host enabled voice, with voice
    /// enabled locally, input mode not Off and the mic not muted; it is closed as soon as any of that changes and when
    /// the session ends. With -ct-quiet the real microphone is never opened (only the synthetic dev source).</para>
    /// </summary>
    internal static class VoiceChat
    {
        // ---------------------------------------------------------------- session settings
        public static VoiceSessionSettings Settings;
        public static bool SettingsKnown;

        // ---------------------------------------------------------------- capture
        private enum SrcKind { None, Mic, Steam, Synthetic }
        private static IVoiceSource _src;
        private static SrcKind _srcKind;
        private static float _retryAt;
        public static SyntheticSource Synthetic; // dev: replaces the microphone when set
        public static bool? PttOverride;          // dev: simulated push-to-talk key
        private static readonly List<float> _pending = new List<float>(4096);
        private static readonly short[] _frame = new short[VoiceFormat.FrameSamples];
        private static readonly ImaAdpcm _enc = new ImaAdpcm();
        private static readonly byte[] _payload = new byte[VoiceFormat.MaxPayload];
        private static readonly VoiceGate _gate = new VoiceGate();
        private static ushort _seq;
        private static bool _pttWas;
        private static double _lastSent = -10, _nextSteamPoll;
        public static float LocalLevelDb = -120f;
        public static long FramesSent;
        private static bool _toastShown;
        public static string CaptureName => _src != null ? _src.Name : "off";
        public static string CaptureWhyOff = "";
        public static bool Transmitting => Time.realtimeSinceStartupAsDouble - _lastSent < 0.2;
        public static bool Capturing => _src != null;
        /// <summary>Capture open for the settings page's mic test only (nothing is sent).</summary>
        public static bool TestOnly => _src != null && _testOnly;
        /// <summary>The activation gate (or push-to-talk) passed a frame recently: what the meter shows as "talking".</summary>
        public static bool GateOpen => _src != null && Time.realtimeSinceStartupAsDouble - _lastGateOpen < 0.15;
        /// <summary>The device the open source records from ("" = default; also the synthetic/Steam source's config).</summary>
        public static string CaptureDevice => _srcDevice ?? "";
        private static string _srcDevice;
        private static bool _testOnly;
        private static double _lastGateOpen = -10;
        private static float _nextTestLog;
        // loopback ("Hear Myself"): your own frames, after the gate and the codec, played back locally
        private static VoiceSpeaker _loop;
        private static ushort _loopSeq;
        private static readonly float[] _loopDec = new float[8192];

        // ---------------------------------------------------------------- playback
        public static readonly Dictionary<byte, VoiceSpeaker> Speakers = new Dictionary<byte, VoiceSpeaker>();
        private static readonly float[] _dec = new float[8192];

        // ---------------------------------------------------------------- host state
        private static readonly Dictionary<byte, VoiceClientStateMsg> _states = new Dictionary<byte, VoiceClientStateMsg>();
        private static readonly Dictionary<byte, double> _lastUp = new Dictionary<byte, double>();
        private static readonly Dictionary<int, long> _routeStats = new Dictionary<int, long>(); // (speaker<<16 | listener<<8 | route)
        private static uint _talkSent = uint.MaxValue, _listenSent, _micSent;
        private static double _talkSentAt;
        private static uint _hostRevision;

        /// <summary>Masks for the player list (host-computed, replicated).</summary>
        public static uint SpeakingMask, ListeningMask, MicOnMask;

        // ---------------------------------------------------------------- local state report
        private static VoiceClientStateMsg _lastState;
        private static bool _stateSent;
        private static float _nextStateCheck, _nextStatsLog;

        internal static void Init()
        {
            Net.On<VoiceUpMsg>(OnUp);
            Net.On<VoiceFrameMsg>(OnFrame);
            Net.On<VoiceSettingsMsg>(OnSettings);
            Net.On<VoiceClientStateMsg>(OnClientState);
            Net.On<VoiceTalkMsg>(OnTalk);
        }

        // ================================================================ lifecycle

        internal static void SessionStarted()
        {
            // state was cleared when the last session ended; a client may already hold the host's settings here
            if (Net.IsHost) HostRecomputeSettings(true);
        }

        internal static void SessionEnded()
        {
            StopCapture("session ended");
            ResetAll();
        }

        private static void ResetAll()
        {
            foreach (var s in Speakers.Values) s.Destroy();
            Speakers.Clear();
            _states.Clear(); _lastUp.Clear(); _routeStats.Clear();
            SettingsKnown = false; Settings = default;
            SpeakingMask = ListeningMask = MicOnMask = 0;
            _talkSent = uint.MaxValue; _stateSent = false; _toastShown = false;
            _pending.Clear(); _gate.Reset();
        }

        internal static void PeerJoined(NetPeerInfo p)
        {
            if (!Net.IsHost || p == null || p.IsLocal) return;
            Net.Send(new VoiceSettingsMsg { Settings = Settings }, Target.ToPeer(p.Id));
            Net.Send(new VoiceTalkMsg { Speaking = SpeakingMask, Listening = ListeningMask, MicOn = MicOnMask }, Target.ToPeer(p.Id));
            CtLog.Info($"[Voice] settings sent to joining {p.Name}#{p.Id}: {Describe(Settings)}");
        }

        internal static void PeerLeft(NetPeerInfo p)
        {
            if (p == null) return;
            if (Speakers.TryGetValue(p.Id, out var s)) { s.Destroy(); Speakers.Remove(p.Id); }
            _states.Remove(p.Id); _lastUp.Remove(p.Id);
            if (Net.IsHost) HostRecomputeSettings(false);
        }

        internal static string Describe(VoiceSessionSettings s) =>
            $"voice {(s.Enabled ? "ON" : "OFF")} range {s.Range:0} m codec {(s.SteamCodec ? "Steam allowed" : "ADPCM")} rev {s.Revision}";

        // ================================================================ per frame

        internal static void Update()
        {
            VoiceSpeaker.OutputRate = AudioSettings.outputSampleRate;
            if (!Net.Active)
            {
                UpdateCapture(); // closed outside a session, except for the settings page's mic test
                UpdateLoopback();
                if (_testOnly && _src != null && Time.unscaledTime >= _nextTestLog) { _nextTestLog = Time.unscaledTime + 5f; LogTest(); }
                return;
            }
            if (Net.IsHost) HostTick();
            float now = Time.unscaledTime;
            if (now >= _nextStateCheck) { _nextStateCheck = now + 0.25f; ReportLocalState(); }
            UpdateCapture();
            UpdateLoopback();
            if (now >= _nextStatsLog) { _nextStatsLog = now + 5f; LogStats(); }
        }

        // ================================================================ capture

        /// <summary>Why the microphone may (not) be open right now.</summary>
        internal static bool WantCapture(out string why)
        {
            why = null;
            if (!Net.Active) why = "not in a session";
            else if (!SettingsKnown) why = "waiting for the host's voice settings";
            else if (!Settings.Enabled) why = "voice chat disabled by the host";
            else if (!VoiceConfig.EnabledValue) why = "voice chat disabled locally";
            else if (VoiceConfig.ModeValue == VoiceInputMode.Off) why = "input mode Off";
            else if (VoiceConfig.MicMutedValue) why = "microphone muted";
            else if (Net.Peers.Count < 2) why = "nobody else in the session";
            return why == null;
        }

        private static SrcKind DesiredSource()
        {
            if (Synthetic != null) return SrcKind.Synthetic;
            if (Dev.QuietTest.Enabled) return SrcKind.None; // automated tests never open a real microphone
            // Steam voice always records the system default device: a chosen device means Unity capture (+ ADPCM)
            if (VoiceConfig.MicDeviceValue.Length == 0 && Settings.SteamCodec && VoiceConfig.Codec?.Value != VoiceCodecChoice.Fallback && SteamVoice.Available) return SrcKind.Steam;
            return SrcKind.Mic;
        }

        /// <summary>The settings page's mic test needs PCM for the meter: Unity capture of the chosen (or default) device.</summary>
        private static SrcKind DesiredTestSource()
        {
            if (Synthetic != null) return SrcKind.Synthetic;
            if (Dev.QuietTest.Enabled) return SrcKind.None;
            return SrcKind.Mic;
        }

        private static string DeviceLabel(string d) => string.IsNullOrEmpty(d) ? "default" : "'" + d + "'";

        private static void UpdateCapture()
        {
            bool want = WantCapture(out string why);
            // the only exception to "no microphone outside a session with voice on": the audio settings page's mic test
            bool test = !want && VoiceSettingsPage.TestRequested;
            var kind = want ? DesiredSource() : test ? DesiredTestSource() : SrcKind.None;
            if (want && kind == SrcKind.None) why = "-ct-quiet (real microphone never opened; use the synthetic source)";
            if (test && kind == SrcKind.None) why = "mic test: -ct-quiet (real microphone never opened; use the synthetic source)";
            CaptureWhyOff = kind == SrcKind.None ? why ?? "" : "";
            if (kind == SrcKind.None) { if (_src != null) StopCapture(_testOnly && !test ? "mic test ended (audio settings page closed or test off)" : why ?? "off"); return; }
            string dev = VoiceConfig.MicDeviceValue;
            if (_src != null && _srcKind != kind) StopCapture("switching to " + kind);
            else if (_src != null && dev != (_srcDevice ?? ""))
            {
                StopCapture($"input device changed from {DeviceLabel(_srcDevice)} to {DeviceLabel(dev)}" +
                            (kind == SrcKind.Mic ? "" : $" ({kind} source: no device reopened)"));
                _retryAt = 0f;
            }
            if (_src == null)
            {
                if (Time.unscaledTime < _retryAt) return;
                StartCapture(kind, dev, !want);
                if (_src == null) { _retryAt = Time.unscaledTime + 5f; return; }
            }
            if (_testOnly == want)
            {
                _testOnly = !want;
                CtLog.Info($"[Voice] capture {CaptureName} now {(want ? "live (session)" : "mic test only (nothing sent)")}");
            }
            try { Pump(); }
            catch (Exception e) { CtLog.Warn("[Voice] capture failed: " + e.Message); StopCapture("error"); _retryAt = Time.unscaledTime + 5f; }
        }

        private static void StartCapture(SrcKind kind, string device, bool testOnly)
        {
            IVoiceSource s = kind == SrcKind.Synthetic ? Synthetic : kind == SrcKind.Steam ? new SteamVoiceSource() : (IVoiceSource)new MicSource(device);
            bool ok;
            try { ok = s.Start(); }
            catch (Exception e) { CtLog.Warn($"[Voice] could not open {s.Name}: {e.Message}"); ok = false; }
            if (!ok) { CtLog.Warn("[Voice] capture not started: " + s.Name); return; }
            _src = s; _srcKind = kind; _srcDevice = device ?? ""; _testOnly = testOnly;
            _pending.Clear(); _gate.Reset(); _enc.Reset(); _pttWas = false;
            CtLog.Info($"[Voice] capture started{(testOnly ? " for the mic test (nothing sent)" : "")}: {s.Name} (codec {s.Codec}, device {DeviceLabel(device)}, " +
                       $"gain {VoiceConfig.MicGainValue:0.00} ({VoiceMicGain.ToDb(VoiceConfig.MicGainValue):+0.0;-0.0} dB), mode {VoiceConfig.ModeValue}, threshold {VoiceConfig.ThresholdValue:0} dB)");
            if (!_toastShown && kind != SrcKind.Synthetic && !testOnly)
            {
                _toastShown = true;
                string how = VoiceConfig.ModeValue == VoiceInputMode.PushToTalk ? "hold " + VoiceConfig.PttKeyValue + " to talk" : "voice activity";
                Toasts.Show($"Proximity voice chat: microphone on ({how}). Mute or change volumes in the pause menu.");
            }
        }

        internal static void StopCapture(string why)
        {
            if (_src == null) return;
            var s = _src;
            string dev = _srcDevice;
            _src = null; _srcKind = SrcKind.None; _srcDevice = null; _testOnly = false;
            try { s.Stop(); } catch (Exception e) { CtLog.Debug("[Voice] stop: " + e.Message); }
            _pending.Clear(); _gate.Reset();
            LocalLevelDb = -120f;
            CtLog.Info($"[Voice] capture stopped ({why}): {s.Name} released; unity mic recording={MicSource.Recording(dev)} steam recording={SteamVoice.Recording}");
        }

        private static bool PttHeld()
        {
            if (PttOverride.HasValue) return PttOverride.Value;
            var key = VoiceConfig.PttKeyValue;
            if (key == KeyCode.None || ChatFeed.IsTyping || UiInput.GameTextInputActive()) return false;
            return KeyBinds.Held(key);   // quiet while a key binding is captured
        }

        /// <summary>Gate decision for one captured frame.</summary>
        private static bool Decide(float levelDb, out bool spurt)
        {
            LocalLevelDb = levelDb;
            bool open;
            if (VoiceConfig.ModeValue == VoiceInputMode.PushToTalk)
            {
                bool held = PttHeld();
                spurt = held && !_pttWas;
                _pttWas = held;
                open = held;
            }
            else
            {
                _gate.ThresholdDb = VoiceConfig.ThresholdValue;
                open = _gate.Feed(levelDb, out spurt);
            }
            if (open) _lastGateOpen = Time.realtimeSinceStartupAsDouble;
            return open;
        }

        /// <summary>Level of the last frame before the gain (diagnostics: the gain effect in the log).</summary>
        public static float LocalRawDb = -120f;

        private static void Pump()
        {
            float gain = VoiceConfig.MicGainValue;
            if (_src is SteamVoiceSource steam)
            {
                double t = Time.realtimeSinceStartupAsDouble;
                if (t < _nextSteamPoll) return;
                _nextSteamPoll = t + 0.04;
                var pkt = steam.ReadPacket();
                if (pkt == null || pkt.Length == 0) { LocalRawDb = -120f; Decide(-120f, out _); return; }
                int n = SteamVoice.Decode(pkt, pkt.Length, _dec);
                // Steam packets can't be re-encoded here (no Opus encoder): the mic gain travels in the frame header
                // and every receiver applies it to the decoded PCM (VoiceRxGain); here it moves the gate level
                float raw = VoiceDsp.Rms(_dec, 0, n);
                LocalRawDb = VoiceDsp.ToDb(raw);
                float db = VoiceDsp.ToDb(Math.Min(1f, raw * gain));
                if (!Decide(db, out bool sp)) return;
                if (pkt.Length > VoiceFormat.MaxPayload) { CtLog.Debug($"[Voice] Steam packet of {pkt.Length} B dropped (too big)"); return; }
                byte rxSteam = VoiceRxGain.Encode(gain);
                if (!_testOnly) SendFrame(VoiceCodecId.Steam, pkt, pkt.Length, sp, rxSteam);
                if (_loop != null && n > 0) LoopbackPcm(_dec, n, sp, rxSteam);
                return;
            }
            _src.Poll(_pending);
            int frames = 0;
            // ADPCM: the sender amplifies before encoding (RxGain 1.0). Dev: DevReceiverGain sends unamplified ADPCM
            // with the gain in the header, exercising the receiver path Steam frames use.
            bool rxPath = DevReceiverGain;
            float sendGain = rxPath ? 1f : gain;
            byte rx = rxPath ? VoiceRxGain.Encode(gain) : VoiceRxGain.Unity;
            while (_pending.Count >= VoiceFormat.FrameSamples)
            {
                double rawSq = 0;
                for (int i = 0; i < VoiceFormat.FrameSamples; i++)
                {
                    float x = _pending[i];
                    rawSq += x * x;
                    _frame[i] = VoiceDsp.ToPcm16(VoiceMicGain.Apply(x, sendGain)); // gain + soft clip, before the gate and the encoder
                }
                _pending.RemoveRange(0, VoiceFormat.FrameSamples);
                float rawRms = (float)Math.Sqrt(rawSq / VoiceFormat.FrameSamples);
                LocalRawDb = VoiceDsp.ToDb(rawRms);
                float db = rxPath ? VoiceDsp.ToDb(Math.Min(1f, rawRms * gain)) : VoiceDsp.ToDb(VoiceDsp.Rms(_frame, 0, VoiceFormat.FrameSamples));
                if (++frames > 6) continue; // a long hitch: drop the backlog rather than burst it
                if (!Decide(db, out bool sp)) continue;
                int len = _enc.Encode(_frame, 0, VoiceFormat.FrameSamples, _payload);
                if (!_testOnly) SendFrame(VoiceCodecId.Adpcm16k, _payload, len, sp, rx);
                if (_loop != null)
                {
                    int m = ImaAdpcm.Decode(_payload, 0, len, _loopDec); // what the others hear: after the gate and the codec
                    if (m > 0) LoopbackPcm(_loopDec, m, sp, rx);
                }
            }
        }

        /// <summary>Dev: ADPCM frames carry the mic gain for the receiver instead of being amplified (the Steam path).</summary>
        public static bool DevReceiverGain;

        // ================================================================ loopback (settings page "Hear Myself")

        /// <summary>Loopback plays while the audio settings page is open with Hear Myself on and the capture runs.</summary>
        private static void UpdateLoopback()
        {
            bool want = _src != null && VoiceConfig.TestLoopbackValue && VoiceSettingsPage.PageVisible;
            if (want == (_loop != null)) return;
            if (want)
            {
                _loop = new VoiceSpeaker(254);
                _loop.Source.spatialBlend = 0f;
                _loop.SetGain(VoicePlayback.Gain(1f, 1f, VoiceConfig.OutputVolumeValue, VoiceConfig.PlaybackBoostValue));
                _loopSeq = 0;
                CtLog.Info("[Voice] mic test loopback on (your own voice after the gate and the codec, played locally)");
            }
            else
            {
                CtLog.Info($"[Voice] mic test loopback off (frames {_loop.Frames}, {_loop.OutputStats()})");
                _loop.Destroy();
                _loop = null;
            }
        }

        private static void LoopbackPcm(float[] pcm, int n, bool spurt, byte rxGain)
        {
            _loop.Frames++;
            _loop.SetGain(VoicePlayback.Gain(1f, 1f, VoiceConfig.OutputVolumeValue, VoiceConfig.PlaybackBoostValue));
            Level(_loop, pcm, n, rxGain); // the receivers' processing: header gain, auto gain, limiter
            _loop.Push(++_loopSeq, pcm, n, spurt);
        }

        internal static string LoopbackStats() => _loop == null ? "loopback off" : $"loopback frames {_loop.Frames} | {_loop.BufferStats()} | {_loop.OutputStats()}";

        private static void LogTest() =>
            CtLog.Info($"[Voice] mic test {CaptureName}: level {LocalLevelDb:0.0} dB (raw {LocalRawDb:0.0} dB, gain {VoiceConfig.MicGainValue:0.00}) " +
                       $"threshold {VoiceConfig.ThresholdValue:0} dB gateOpen={GateOpen} | {LoopbackStats()}");

        private static void SendFrame(VoiceCodecId codec, byte[] payload, int len, bool spurt, byte rxGain)
        {
            _seq++;
            _lastSent = Time.realtimeSinceStartupAsDouble;
            FramesSent++;
            if (Net.IsHost)
            {
                _lastUp[Net.LocalPeer] = _lastSent;
                HostRoute(Net.LocalPeer, _seq, codec, spurt, rxGain, payload, len);
            }
            else Net.Send(new VoiceUpMsg { Seq = _seq, Codec = codec, SpurtStart = spurt, RxGain = rxGain, Payload = payload, Length = len }, Target.Host, Delivery.Unreliable);
        }

        // ================================================================ local state → host

        private static uint LocalMutedMask()
        {
            uint m = 0;
            foreach (var p in Net.Peers)
                if (p != null && !p.IsLocal && p.Id < 32 && VoiceConfig.Prefs.Get(KeyOf(p)).Muted) m |= 1u << p.Id;
            return m;
        }

        internal static string KeyOf(NetPeerInfo p) => VoicePlayerPrefs.KeyFor(p.SteamId, p.Name);

        private static void ReportLocalState()
        {
            var s = new VoiceClientStateMsg
            {
                Listening = VoiceConfig.EnabledValue,
                CanSteam = SteamVoice.Available,
                MicOn = _src != null && !_testOnly,
                Mode = VoiceConfig.ModeValue,
                MutedMask = LocalMutedMask(),
            };
            if (_stateSent && s.Listening == _lastState.Listening && s.CanSteam == _lastState.CanSteam && s.MicOn == _lastState.MicOn
                && s.Mode == _lastState.Mode && s.MutedMask == _lastState.MutedMask) return;
            _lastState = s; _stateSent = true;
            if (Net.IsHost) ApplyClientState(Net.LocalPeer, s);
            else Net.Send(s, Target.Host);
        }

        private static void OnClientState(VoiceClientStateMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || Net.GetPeer(ctx.Sender) == null) return;
            ApplyClientState(ctx.Sender, m);
        }

        private static void ApplyClientState(byte peer, VoiceClientStateMsg m)
        {
            _states[peer] = m;
            CtLog.Info($"[Voice] state of peer {peer}: listening={m.Listening} steam={m.CanSteam} mic={m.MicOn} mode={m.Mode} muted=0x{m.MutedMask:X}");
            HostRecomputeSettings(false);
        }

        // ================================================================ host

        private static void HostRecomputeSettings(bool force)
        {
            if (!Net.IsHost) return;
            bool steam = VoiceConfig.Codec?.Value != VoiceCodecChoice.Fallback;
            foreach (var p in Net.Peers)
            {
                if (p == null) continue;
                if (!_states.TryGetValue(p.Id, out var st)) { if (!p.IsLocal) steam = false; else if (!SteamVoice.Available) steam = false; continue; }
                if (st.Listening && !st.CanSteam) steam = false;
            }
            var s = new VoiceSessionSettings { Enabled = VoiceConfig.HostEnabledValue, Range = VoiceConfig.HostRangeValue, SteamCodec = steam, Revision = Settings.Revision };
            if (!force && SettingsKnown && s.Enabled == Settings.Enabled && Mathf.Abs(s.Range - Settings.Range) < 0.01f && s.SteamCodec == Settings.SteamCodec) return;
            s.Revision = ++_hostRevision;
            ApplySettings(s, "host");
            Net.Send(new VoiceSettingsMsg { Settings = s }, Target.Others);
        }

        private static void HostTick()
        {
            HostRecomputeSettings(false); // config changes (lobby row, F7, dev) are picked up here
            double now = Time.realtimeSinceStartupAsDouble;
            uint speaking = 0, listening = 0, mic = 0;
            foreach (var p in Net.Peers)
            {
                if (p == null || p.Id >= 32) continue;
                if (_lastUp.TryGetValue(p.Id, out double t) && now - t < 0.35) speaking |= 1u << p.Id;
                if (_states.TryGetValue(p.Id, out var st)) { if (st.Listening) listening |= 1u << p.Id; if (st.MicOn) mic |= 1u << p.Id; }
            }
            if ((speaking != _talkSent || listening != _listenSent || mic != _micSent) && now - _talkSentAt >= 0.1)
            {
                _talkSent = speaking; _listenSent = listening; _micSent = mic; _talkSentAt = now;
                SpeakingMask = speaking; ListeningMask = listening; MicOnMask = mic;
                Net.Send(new VoiceTalkMsg { Speaking = speaking, Listening = listening, MicOn = mic }, Target.Others);
            }
        }

        private static void OnUp(VoiceUpMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            if (Net.GetPeer(ctx.Sender) == null || !Settings.Enabled) return;
            if (m.Length <= 0 || m.Length > VoiceFormat.MaxPayload || (m.Codec != VoiceCodecId.Adpcm16k && m.Codec != VoiceCodecId.Steam)) return;
            _lastUp[ctx.Sender] = Time.realtimeSinceStartupAsDouble;
            HostRoute(ctx.Sender, m.Seq, m.Codec, m.SpurtStart, m.RxGain, m.Payload, m.Length);
        }

        private static VoicePeerState PeerState(NetPeerInfo p)
        {
            var st = new VoicePeerState { Peer = p.Id, InRun = p.InGame };
            st.Listening = p.IsLocal ? VoiceConfig.EnabledValue : _states.TryGetValue(p.Id, out var cs) && cs.Listening;
            if (_states.TryGetValue(p.Id, out var s2)) st.MutedMask = s2.MutedMask;
            if (p.IsLocal) st.MutedMask = LocalMutedMask();
            var np = PlayerRegistry.Get(p.Id);
            if (np != null)
            {
                st.Alive = np.Alive;
                st.HasPos = np.IsLocal || np.TargetObject != null;
                st.X = np.Position.x; st.Y = np.Position.y; st.Z = np.Position.z;
            }
            return st;
        }

        private static void HostRoute(byte speaker, ushort seq, VoiceCodecId codec, bool spurt, byte rxGain, byte[] payload, int len)
        {
            var sp = Net.GetPeer(speaker);
            if (sp == null || !Settings.Enabled) return;
            var ss = PeerState(sp);
            foreach (var p in Net.Peers)
            {
                if (p == null || p.Id == speaker) continue;
                var ls = PeerState(p);
                var route = VoiceRouting.Decide(Settings.Enabled, Settings.Range, ss, ls);
                if (route != VoiceRoute.Skip && codec == VoiceCodecId.Steam)
                {
                    bool can = p.IsLocal ? SteamVoice.Available : _states.TryGetValue(p.Id, out var cs) && cs.CanSteam;
                    if (!can) route = VoiceRoute.Skip;
                }
                int key = (speaker << 16) | (p.Id << 8) | (int)route;
                _routeStats.TryGetValue(key, out long c); _routeStats[key] = c + 1;
                if (route == VoiceRoute.Skip) continue;
                var m = new VoiceFrameMsg { Speaker = speaker, Seq = seq, Codec = codec, SpurtStart = spurt, RxGain = rxGain, Route = route, Payload = payload, Length = len };
                if (p.IsLocal) Receive(in m);
                else Net.Send(m, Target.ToPeer(p.Id), Delivery.Unreliable);
            }
        }

        // ================================================================ settings / masks (all peers)

        private static void OnSettings(VoiceSettingsMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            ApplySettings(m.Settings, "from host");
        }

        private static void ApplySettings(VoiceSessionSettings s, string src)
        {
            bool wasOn = SettingsKnown && Settings.Enabled;
            Settings = s; SettingsKnown = true;
            CtLog.Info($"[Voice] session settings ({src}): {Describe(s)}");
            if (!s.Enabled)
            {
                foreach (var sp in Speakers.Values) sp.ResetBuffer();
                if (wasOn) Toasts.Show(Net.IsHost ? "Proximity voice chat disabled for everyone" : "Proximity voice chat disabled by the host");
            }
            else if (!wasOn && !Net.IsHost) ChatFeed.System($"Proximity voice chat is on (range {s.Range:0} m)");
        }

        private static void OnTalk(VoiceTalkMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            SpeakingMask = m.Speaking; ListeningMask = m.Listening; MicOnMask = m.MicOn;
        }

        // ================================================================ receive / playback

        private static void OnFrame(VoiceFrameMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            Receive(in m);
        }

        private static void Receive(in VoiceFrameMsg m)
        {
            if (!SettingsKnown || !Settings.Enabled || !VoiceConfig.EnabledValue) return;
            if (m.Speaker == Net.LocalPeer || m.Speaker >= 32 || Net.GetPeer(m.Speaker) == null) return;
            if (!Speakers.TryGetValue(m.Speaker, out var sp)) { sp = new VoiceSpeaker(m.Speaker); Speakers[m.Speaker] = sp; CtLog.Info($"[Voice] speaker created for peer {m.Speaker} (output {VoiceSpeaker.OutputRate} Hz)"); }
            int n = m.Codec == VoiceCodecId.Adpcm16k ? ImaAdpcm.Decode(m.Payload, 0, m.Length, _dec)
                  : m.Codec == VoiceCodecId.Steam ? SteamVoice.Decode(m.Payload, m.Length, _dec) : 0;
            if (n <= 0) { sp.Undecodable++; return; }
            double now = Time.realtimeSinceStartupAsDouble;
            sp.Frames++;
            sp.LastFrameTime = now;
            Level(sp, _dec, n, m.RxGain);
            if (sp.LastDb > -50f) sp.LastAudibleTime = now;
            sp.Route = m.Route;
            sp.Push(m.Seq, _dec, n, m.SpurtStart);
        }

        /// <summary>
        /// Receiver processing of one decoded frame: the sender's header gain (Steam frames: the mic gain), then the
        /// per-speaker auto gain (levelling to [Voice] AutoGainTargetDb) and the limiter. Stats: received level
        /// (<c>LastDb</c>, after the header gain) and levelled output (<c>Agc.LastOutDb</c>).
        /// </summary>
        private static void Level(VoiceSpeaker sp, float[] pcm, int n, byte rxGain)
        {
            float g = VoiceRxGain.Decode(rxGain);
            sp.RxGain = g;
            sp.RawDb = VoiceDsp.ToDb(VoiceDsp.Rms(pcm, 0, n));
            VoiceRxGain.Apply(pcm, 0, n, g);
            sp.LastRms = VoiceDsp.Rms(pcm, 0, n);
            sp.LastDb = VoiceDsp.ToDb(sp.LastRms);
            var agc = sp.Agc;
            agc.Enabled = VoiceConfig.AutoGainValue;
            agc.TargetDb = VoiceConfig.AutoGainTargetValue;
            agc.MaxBoostDb = VoiceConfig.AutoGainMaxBoostValue;
            agc.Process(pcm, 0, n, n / (float)VoiceFormat.SampleRate);
        }

        /// <summary>Per frame after the avatars moved: place each speaker at its player's head and set its gain.</summary>
        internal static void LateUpdate()
        {
            if (Speakers.Count == 0) return;
            var cam = Pings.WorldCamera();
            Vector3 ear = cam != null ? cam.transform.position : Vector3.zero;
            List<byte> gone = null;
            foreach (var kv in Speakers)
            {
                var sp = kv.Value;
                var peer = Net.GetPeer(kv.Key);
                if (peer == null || sp.Go == null) { (gone ?? (gone = new List<byte>())).Add(kv.Key); continue; }
                var pref = VoiceConfig.Prefs.Get(KeyOf(peer));
                sp.UserGain = pref.Muted ? 0f : pref.Volume;
                float dist = 1f;
                bool spatial = sp.Route == VoiceRoute.Spatial;
                if (spatial && TryHead(kv.Key, out var head, out sp.Where))
                {
                    sp.Go.transform.position = head;
                    sp.Distance = Vector3.Distance(head, ear);
                    dist = VoiceGain.Distance(sp.Distance, Settings.Range, VoiceConfig.RolloffValue);
                    if (sp.Source.spatialBlend != 1f) sp.Source.spatialBlend = 1f;
                }
                else
                {
                    if (spatial) sp.Where = "no position (flat)";
                    else sp.Where = "flat";
                    sp.Distance = -1f;
                    if (sp.Source.spatialBlend != 0f) sp.Source.spatialBlend = 0f;
                }
                sp.DistanceGain = dist;
                sp.SetGain(VoicePlayback.Gain(dist, sp.UserGain, VoiceConfig.OutputVolumeValue, VoiceConfig.PlaybackBoostValue));
                sp.UpdateMixer();
                if (!sp.Source.isPlaying) sp.Source.Play();
            }
            if (gone != null) foreach (var id in gone) { Speakers[id].Destroy(); Speakers.Remove(id); }
        }

        private static bool TryHead(byte peer, out Vector3 pos, out string where)
        {
            if (Game.Players.RemotePlayers.All.TryGetValue(peer, out var rp) && rp?.Avatar != null && rp.Avatar.Visible)
            {
                pos = rp.Avatar.HeadPosition; where = "avatar head"; return true;
            }
            var np = PlayerRegistry.Get(peer);
            if (np != null && np.TargetObject != null) { pos = np.Position + Vector3.up * 1.6f; where = "player position"; return true; }
            pos = default; where = ""; return false;
        }

        /// <summary>Speaking right now (player list / head icons): own transmission, or recent audible frames / host mask.</summary>
        internal static bool IsSpeaking(byte peer)
        {
            if (Net.Active && peer == Net.LocalPeer) return Transmitting;
            if (Speakers.TryGetValue(peer, out var sp) && Time.realtimeSinceStartupAsDouble - sp.LastAudibleTime < 0.25) return true;
            return peer < 32 && (SpeakingMask & (1u << peer)) != 0;
        }

        /// <summary>Audible here right now (head icon: only players you actually hear).</summary>
        internal static bool HeardNow(byte peer) =>
            Speakers.TryGetValue(peer, out var sp) && Time.realtimeSinceStartupAsDouble - sp.LastAudibleTime < 0.25 && sp.UserGain > 0f;

        // ================================================================ diagnostics

        private static readonly Dictionary<byte, long> _loggedFrames = new Dictionary<byte, long>();

        private static void LogStats()
        {
            if (_src != null && _testOnly) LogTest();
            else if (_src != null && FramesSent > 0) CtLog.Info($"[Voice] capture {CaptureName}: sent {FramesSent} frames, level {LocalLevelDb:0.0} dB (raw {LocalRawDb:0.0} dB, gain {VoiceConfig.MicGainValue:0.00}), transmitting={Transmitting}");
            foreach (var kv in Speakers)
            {
                _loggedFrames.TryGetValue(kv.Key, out long last);
                if (kv.Value.Frames == last) continue;
                _loggedFrames[kv.Key] = kv.Value.Frames;
                CtLog.Info("[Voice] rx " + SpeakerLine(kv.Key, kv.Value));
            }
            if (Net.IsHost && _routeStats.Count > 0) CtLog.Info("[Voice] host routes: " + RouteStats());
        }

        internal static string SpeakerLine(byte peer, VoiceSpeaker sp)
        {
            string name = Net.GetPeer(peer)?.Name ?? ("#" + peer);
            return $"{name}#{peer}: frames {sp.Frames} undecodable {sp.Undecodable} decoded {sp.RawDb:0.0} dB x rxGain {sp.RxGain:0.00} = rms {sp.LastDb:0.0} dB" +
                   $" | agc {(sp.Agc.Enabled ? "on" : "off")} gain {sp.Agc.GainDb:+0.0;-0.0} dB applied {sp.Agc.AppliedDb:+0.0;-0.0} dB out {sp.Agc.LastOutDb:0.0} dB limited {sp.Agc.Limited} gated {sp.Agc.Gated}" +
                   $" | {sp.BufferStats()} | route {sp.Route} at {sp.Where}" +
                   $" dist {(sp.Distance < 0 ? "-" : sp.Distance.ToString("0.0") + " m")} distGain {sp.DistanceGain:0.00} user {sp.UserGain:0.00} gain {sp.TargetGain:0.00}" +
                   $" | source playing={sp.Source.isPlaying} spatial={sp.Source.spatialBlend:0} pausedListener={AudioListener.pause} listenerVol={AudioListener.volume:0.00} mixer {(sp.Source.outputAudioMixerGroup != null ? sp.Source.outputAudioMixerGroup.name : "none")} {sp.OutputStats()}";
        }

        internal static string RouteStats()
        {
            var sb = new StringBuilder();
            var keys = new List<int>(_routeStats.Keys); keys.Sort();
            foreach (var k in keys) sb.Append($" {(k >> 16) & 0xFF}->{(k >> 8) & 0xFF} {(VoiceRoute)(k & 0xFF)}={_routeStats[k]}");
            return sb.ToString();
        }

        internal static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append(SettingsKnown ? Describe(Settings) : "settings unknown");
            sb.Append($" | capture {CaptureName}{(Capturing ? "" : " (" + CaptureWhyOff + ")")} sent {FramesSent} level {LocalLevelDb:0} dB tx={Transmitting}");
            sb.Append($" | masks speaking 0x{SpeakingMask:X} listening 0x{ListeningMask:X} mic 0x{MicOnMask:X}");
            foreach (var kv in Speakers) sb.Append("\n  ").Append(SpeakerLine(kv.Key, kv.Value));
            if (Net.IsHost) sb.Append("\n  routes:").Append(RouteStats());
            return sb.ToString();
        }
    }
}
