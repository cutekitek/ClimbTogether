using System;
using System.Globalization;
using System.Text;
using ClimbTogether.Networking;

using ClimbTogether.UI.Voice;

using ClimbTogether.UI;

namespace ClimbTogether.Dev
{
    internal static class VoiceDev
    {
        private static float F(string[] p, int i, float def) =>
            p.Length > i && float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        private static NetPeerInfo Peer(string s)
        {
            if (byte.TryParse(s, out byte id)) return Net.GetPeer(id);
            foreach (var p in Net.Peers) if (p != null && string.Equals(p.Name, s, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        internal static bool Run(string[] p)
        {
            string r;
            switch (p[0])
            {
                case "voicesynth":
                {
                    string kind = p.Length > 1 ? p[1] : "tone";
                    if (kind == "off") { VoiceChat.Synthetic = null; r = "synthetic source off"; break; }
                    var s = new SyntheticSource
                    {
                        Kind = kind == "beeps" ? SyntheticSource.Pattern.Beeps : kind == "silence" ? SyntheticSource.Pattern.Silence : SyntheticSource.Pattern.Tone,
                        Freq = F(p, 2, 440f), Amp = F(p, 3, 0.3f),
                    };
                    VoiceChat.Synthetic = s;
                    r = "synthetic source: " + s.Name;
                    break;
                }
                case "voiceptt":
                    VoiceChat.PttOverride = p.Length > 1 && p[1] == "clear" ? (bool?)null : p.Length > 1 && p[1] == "on";
                    r = "ptt override " + (VoiceChat.PttOverride?.ToString() ?? "cleared");
                    break;
                case "voicemode":
                    VoiceConfig.InputMode.Value = p.Length > 1 && p[1] == "ptt" ? VoiceInputMode.PushToTalk : p.Length > 1 && p[1] == "off" ? VoiceInputMode.Off : VoiceInputMode.VoiceActivity;
                    r = "input mode " + VoiceConfig.InputMode.Value;
                    break;
                case "voicethreshold":
                    VoiceConfig.ThresholdDb.Value = F(p, 1, -42f);
                    r = "threshold " + VoiceConfig.ThresholdValue + " dB";
                    break;
                case "voicemic":
                    VoiceConfig.MicMuted.Value = p.Length > 1 && p[1] == "mute";
                    r = "mic muted=" + VoiceConfig.MicMuted.Value;
                    break;
                case "voicelocal":
                    VoiceConfig.Enabled.Value = !(p.Length > 1 && p[1] == "off");
                    r = "local voice enabled=" + VoiceConfig.Enabled.Value;
                    break;
                case "voicevol":
                case "voicemute":
                {
                    var peer = p.Length > 1 ? Peer(p[1]) : null;
                    if (peer == null) { r = "no such peer"; break; }
                    var e = VoiceConfig.Prefs.Get(VoiceChat.KeyOf(peer));
                    if (p[0] == "voicevol") VoiceUi.SetPlayer(peer, F(p, 2, 100f) / 100f, e.Muted);
                    else VoiceUi.SetPlayer(peer, e.Volume, !(p.Length > 2 && p[2] == "off"));
                    var n = VoiceConfig.Prefs.Get(VoiceChat.KeyOf(peer));
                    r = $"{peer.Name}#{peer.Id} key {VoiceChat.KeyOf(peer)}: volume {n.Volume * 100f:0}% muted={n.Muted}; config '{VoiceConfig.PlayerSettings.Value}'";
                    break;
                }
                case "voicehost":
                    if (!Net.IsHost) { r = "not the host"; break; }
                    VoiceConfig.HostEnabled.Value = !(p.Length > 1 && p[1] == "off");
                    if (p.Length > 2) VoiceConfig.HostRange.Value = VoiceSessionSettings.ClampRange(F(p, 2, 40f));
                    r = $"host voice {(VoiceConfig.HostEnabled.Value ? "on" : "off")} range {VoiceConfig.HostRangeValue:0}";
                    break;
                case "voicepausebtn":
                {
                    var pause = CL_GameManager.gMan != null ? CL_GameManager.gMan.pauseMenu : null;
                    var b = pause != null ? VoiceUi.FindPauseButton(pause, p.Length > 1 ? p[1] : "settings") : null;
                    if (b == null) { r = "no such pause button"; break; }
                    b.onClick.Invoke();
                    r = "pressed '" + b.name + "'";
                    break;
                }
                case "voicesetdump": r = VoiceSettingsPage.Dump(); break;
                case "voicesettings": r = VoiceSettingsPage.Open(p.Length > 1 ? p[1] : "audio"); break;
                case "voicetab": r = VoiceSettingsPage.SelectTab(p.Length > 1 ? p[1] : "audio"); break;
                case "voicetest": r = VoiceSettingsPage.SetTest(!(p.Length > 1 && p[1] == "off")); break;
                case "voiceloop": r = VoiceSettingsPage.SetLoop(!(p.Length > 1 && p[1] == "off")); break;
                case "voicegain": r = VoiceSettingsPage.SetGain(F(p, 1, VoiceMicGain.Default * 100f) / 100f); break;
                case "voicethresholdui": r = VoiceSettingsPage.SetThreshold(F(p, 1, VoiceMeter.DefaultThresholdDb)); break;
                case "voicedevice": r = VoiceSettingsPage.Device(p.Length > 1 ? string.Join(" ", p, 1, p.Length - 1) : "list"); break;
                case "voicemeter": r = VoiceSettingsPage.Describe(); break;
                case "voicemixprobe":
                    r = VoiceMixProbe.Start(F(p, 1, 2f), (int)F(p, 2, 3f));
                    break;
                case "voicemixsplit": r = VoiceMixProbe.StartSplit(F(p, 1, 2f), (int)F(p, 2, 1f)); break;
                case "voicelevels": r = VoiceMixProbe.Levels(); break;
                case "voicemixer":
                    VoiceConfig.OutputMixer.Value = p.Length > 1 && p[1] == "ui" ? VoiceOutputMixer.UI : p.Length > 1 && p[1] == "game" ? VoiceOutputMixer.Game : VoiceOutputMixer.None;
                    r = "output mixer " + VoiceConfig.OutputMixer.Value;
                    break;
                case "voiceagc":
                    VoiceConfig.AutoGain.Value = !(p.Length > 1 && p[1] == "off");
                    if (p.Length > 2) VoiceConfig.AutoGainTargetDb.Value = F(p, 2, -16f);
                    if (p.Length > 3) VoiceConfig.AutoGainMaxBoostDb.Value = F(p, 3, 18f);
                    r = $"auto gain {VoiceConfig.AutoGainValue} target {VoiceConfig.AutoGainTargetValue:0} dB max boost {VoiceConfig.AutoGainMaxBoostValue:0} dB";
                    break;
                case "voiceboost":
                    VoiceConfig.PlaybackBoostDb.Value = F(p, 1, VoicePlayback.DefaultBoostDb);
                    r = $"playback boost {VoiceConfig.PlaybackBoostValue:0} dB";
                    break;
                case "voicerxgain":
                    VoiceChat.DevReceiverGain = !(p.Length > 1 && p[1] == "off");
                    r = "receiver-applied mic gain on ADPCM frames: " + VoiceChat.DevReceiverGain;
                    break;
                case "voicebtn":
                {
                    var b = VoiceSettingsPage.FindButtonByLabel(p.Length > 1 ? string.Join(" ", p, 1, p.Length - 1) : "settings");
                    if (b == null) { r = "no such button"; break; }
                    b.onClick.Invoke();
                    r = "pressed '" + VoiceSettingsPage.PathOf(b.transform) + "'";
                    break;
                }
                case "voicerow": r = VoiceLobbyRow.Describe(); break;
                case "voicerowpress": r = VoiceLobbyRow.Press(); break;
                case "voicestats": r = VoiceChat.Describe(); break;
                case "voicepanel":
                {
                    if (p.Length > 1) VoiceUi.ForceShow = p[1] == "show";
                    bool vis = VoiceUi.PauseListVisible(out string why);
                    var sb = new StringBuilder();
                    sb.Append(vis ? "visible" : "hidden: " + why).Append(" | ").Append(VoiceUi.StatusLine());
                    foreach (var peer in Net.Peers)
                    {
                        var e = VoiceConfig.Prefs.Get(VoiceChat.KeyOf(peer));
                        sb.Append($" | {peer.Name}#{peer.Id}{(peer.IsLocal ? "(you)" : "")} speaking={VoiceChat.IsSpeaking(peer.Id)} vol {e.Volume * 100f:0}% muted={e.Muted}");
                    }
                    sb.Append($" | mic muted={VoiceConfig.MicMutedValue} mode={VoiceConfig.ModeValue} capturing={VoiceChat.Capturing}");
                    r = sb.ToString();
                    break;
                }
                case "voicereset":
                    VoiceChat.Synthetic = null; VoiceChat.PttOverride = null; VoiceUi.ForceShow = false;
                    VoiceConfig.InputMode.Value = VoiceInputMode.VoiceActivity; VoiceConfig.MicMuted.Value = false; VoiceConfig.Enabled.Value = true;
                    VoiceConfig.ThresholdDb.Value = -42f; VoiceConfig.PlayerSettings.Value = "";
                    VoiceConfig.MicGain.Value = VoiceMicGain.Default; VoiceConfig.MicDevice.Value = ""; VoiceConfig.TestLoopback.Value = false;
                    VoiceConfig.AutoGain.Value = true; VoiceConfig.AutoGainTargetDb.Value = -16f; VoiceConfig.PlaybackBoostDb.Value = VoicePlayback.DefaultBoostDb; VoiceConfig.AutoGainMaxBoostDb.Value = 18f;
                    VoiceConfig.OutputMixer.Value = VoiceOutputMixer.None; VoiceChat.DevReceiverGain = false;
                    VoiceConfig.HostEnabled.Value = true; VoiceConfig.HostRange.Value = VoiceSessionSettings.DefaultRange;
                    VoiceConfig.ReloadPrefs();
                    r = "voice dev state and config reset";
                    break;
                default:
                    return false;
            }
            CtLog.Info("[Dev] " + p[0] + ": " + r);
            return true;
        }
    }
}
