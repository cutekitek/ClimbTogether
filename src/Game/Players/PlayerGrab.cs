using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Players
{
    internal static class GrabConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> ImpulseGain;
        public static ConfigEntry<float> LoadDrain;
        public static ConfigEntry<bool> LoadSlowsClimbing;

        public static void Bind()
        {
            if (Enabled != null) return;
            Enabled = ConfigKeys.Bind(ConfigKeys.Players, "PlayerGrabbing", true,
                "Players can grab each other's bodies like a handhold and form chains (the host's setting decides for the session). " +
                "A grabber is carried by the player they hold; the held player carries the chain's weight (faster grip drain, slower climbing) " +
                "and feels the grabbers' jerks, jumps and swings.");
            ImpulseGain = ConfigKeys.Bind(ConfigKeys.Players, "PlayerGrabImpulseGain", 0.8f, new ConfigDescription(
                "How much of a grabber's momentum change is passed to the held player (1 = full momentum conservation; " +
                "below 1 keeps the network-delayed link stable).", new AcceptableValueRange<float>(0f, 1f)));
            LoadDrain = ConfigKeys.Bind(ConfigKeys.Players, "PlayerGrabLoadDrain", 1f, new ConfigDescription(
                "Grip drain per extra player of weight hanging from you (1: two players' weight drains twice as fast).",
                new AcceptableValueRange<float>(0f, 3f)));
            LoadSlowsClimbing = ConfigKeys.Bind(ConfigKeys.Players, "PlayerGrabLoadSlowsClimbing", true,
                "Climbing speed is divided by the square root of the weight you carry.");
        }

        public static bool Local => Enabled == null || Enabled.Value;
        public static float Gain => ImpulseGain != null ? Mathf.Clamp01(ImpulseGain.Value) : 0.8f;
        public static float Drain => LoadDrain != null ? Mathf.Max(0f, LoadDrain.Value) : 1f;
        public static bool ClimbSlow => LoadSlowsClimbing == null || LoadSlowsClimbing.Value;
    }

    internal sealed class PlayerGrabBody : MonoBehaviour
    {
        public byte Peer;
        public CL_Handhold Hold;
        public CapsuleCollider Col;
        public Vector3 FrameVel;
        public Vector3 LastPos;
        public bool HasLast;
        public int Teleports;
    }

    [Serializable]
    internal sealed class PlayerHoldRule : HandholdModule
    {
        public byte Peer;
        public override bool CanInteract(ENT_Player p, ENT_Player.Hand hand) => PlayerGrab.CanGrab(Peer, out _);
        public override void OnGrab(ENT_Player p, ENT_Player.Hand hand, Clickable.InteractionInfo info = null) => PlayerGrab.OnHandChanged(Peer, hand, true);
        public override void OnRelease(ENT_Player p, ENT_Player.Hand hand) => PlayerGrab.OnHandChanged(Peer, hand, false);
    }

    public sealed class PlayerGrabModule : CtModule
    {
        public override string Name => "PlayerGrab";
        public override int Order => 11;

        public override void Init() => PlayerGrab.Init();
        public override void Update() => PlayerGrab.Update();
        public override void OnSceneLoaded(string sceneName) => PlayerGrab.OnSceneLoaded();
        public override void OnSessionStarted() => PlayerGrab.OnSessionStarted();
        public override void OnSessionEnded(string reason) => PlayerGrab.Reset(true);
        public override void OnPeerJoined(NetPeerInfo peer) => PlayerGrab.OnPeerJoined(peer);
        public override void OnPeerLeftRun(NetPeerInfo peer) => PlayerGrab.OnPeerLeft(peer);
    }

    internal static class PlayerGrab
    {
        public const float MaxImpulsePerMessage = 0.12f;
        public const float VelScale = 175f;
        public const float TeleportJump = 1.5f;
        public const float MaxFrameSpeed = 40f;
        public const float ImpulseSendInterval = 0.05f;
        public const float LinkGrace = 0.6f;

        public static readonly Dictionary<byte, PlayerGrabBody> Bodies = new Dictionary<byte, PlayerGrabBody>();

        private static readonly List<GrabLinks> _table = new List<GrabLinks>();
        private static readonly Dictionary<byte, GrabLinks> _host = new Dictionary<byte, GrabLinks>();
        private static readonly Dictionary<int, float> _hostLinkEnded = new Dictionary<int, float>();
        private static bool _hostDirty;
        private static bool _hostEnabled = true;

        private static GrabLinks _local, _lastSent;
        private static bool _hasSent;
        private static float _lastSentAt = -100f;
        private static bool _localDirty;
        private static float _load = 1f;
        private static readonly List<GrabLinks> _scratch = new List<GrabLinks>();

        private static readonly Vector3[] _react = new Vector3[16];
        private static readonly int[] _reactSteps = new int[16];
        private static float _lastImpulseSend;
        internal static Vector3 PendingImpulse;

        private static int _layer = -1;
        private static ENT_Player _layerFor;

        public static int GrabsLocal, Rejected, Drops, ImpulsesSent, ImpulsesApplied, ImpulsesForwarded, ImpulsesRefused, Teleports;
        public static float MaxApplied, LastAppliedY, CarrySteps, WindowMax;
        public static Vector3 LastSupport, LastFrame;

        public static bool Enabled => GrabConfig.Local && _hostEnabled && Net.Active;
        public static float LocalLoad => _load + Chained.RopeWeight.Carried;
        public static GrabLinks LocalLinks => _local;
        public static IReadOnlyList<GrabLinks> Table => _table;

        public static void Init()
        {
            try { GrabConfig.Bind(); }
            catch (Exception e) { CtLog.Warn("[Grab] config: " + e.Message); }
            Net.On<GrabReportMsg>(OnReport);
            Net.On<GrabTableMsg>(OnTable);
            Net.On<GrabDropMsg>(OnDrop);
            Net.On<GrabImpulseMsg>(OnImpulse);
            PlayerReach.Init();
        }


        public static void Update()
        {
            if (!Net.Active) { if (Bodies.Count > 0) DestroyBodies(); return; }
            var p = ENT_Player.playerObject;
            if (Net.IsHost && _hostEnabled != GrabConfig.Local)
            {
                _hostEnabled = GrabConfig.Local;
                _hostDirty = true;
                CtLog.Info("[Grab] player grabbing " + (_hostEnabled ? "enabled" : "disabled") + " for the session");
            }
            UpdateBodies(p);
            UpdateLocal(p);
            PlayerReach.Update(p);
            FlushImpulses(false);
            SendReport();
            if (Net.IsHost && _hostDirty) BroadcastTable();
            _load = ComputeLocalLoad();
        }

        private static void UpdateBodies(ENT_Player p)
        {
            if (Bodies.Count > 0)
            {
                _gone.Clear();
                foreach (var kv in Bodies) if (kv.Value == null || !RemotePlayers.All.ContainsKey(kv.Key)) _gone.Add(kv.Key);
                foreach (var k in _gone) { if (Bodies.TryGetValue(k, out var b) && b != null) UnityEngine.Object.Destroy(b.gameObject); Bodies.Remove(k); }
            }
            if (p == null) return;
            float offset = LevelSpace.WorldOffset().y;
            if (offset != _bodyOffset)
            {
                float shift = offset - _bodyOffset;
                _bodyOffset = offset;
                foreach (var b in Bodies.Values) if (b != null) b.LastPos.y += shift;
            }
            if (_layerFor != p) { _layerFor = p; _layer = PickLayer(p); foreach (var b in Bodies.Values) if (b != null) Configure(b, p); }
            bool on = Enabled || Pvp.On;
            float dt = Time.deltaTime;
            foreach (var rp in RemotePlayers.All.Values)
            {
                Bodies.TryGetValue(rp.Peer, out var body);
                var proxy = rp.Proxy;
                bool show = on && proxy != null && proxy.gameObject.activeInHierarchy && !rp.PoseDead && rp.Resolved;
                if (body == null)
                {
                    if (!show) continue;
                    body = Create(rp.Peer, p);
                    if (body == null) continue;
                    Bodies[rp.Peer] = body;
                }
                if (!show)
                {
                    if (body.gameObject.activeSelf) body.gameObject.SetActive(false);
                    body.HasLast = false; body.FrameVel = Vector3.zero;
                    continue;
                }
                Vector3 pos = proxy.transform.position;
                if (body.HasLast && (pos - body.LastPos).sqrMagnitude > TeleportJump * TeleportJump)
                {
                    body.Teleports++; Teleports++;
                    if (body.Hold != null && body.Hold.GetInUse())
                    {
                        CtLog.Info($"[Grab] {rp.Name} teleported {(pos - body.LastPos).magnitude:0.0} m: letting go");
                        body.Hold.ForceDropHands();
                    }
                    body.HasLast = false;
                }
                if (body.HasLast && dt > 1e-5f)
                {
                    Vector3 raw = (pos - body.LastPos) / dt;
                    body.FrameVel = Vector3.ClampMagnitude(Vector3.Lerp(body.FrameVel, raw, 1f - Mathf.Exp(-dt / 0.06f)), MaxFrameSpeed);
                }
                else body.FrameVel = Vector3.zero;
                body.LastPos = pos; body.HasLast = true;
                body.transform.SetPositionAndRotation(pos, Quaternion.identity);
                FitCapsule(body, proxy);
                Pvp.SetHittable(body, proxy);
                if (!body.gameObject.activeSelf) { body.gameObject.SetActive(true); Configure(body, p); }
            }
        }

        private static readonly List<byte> _gone = new List<byte>();
        private static float _bodyOffset;

        private static PlayerGrabBody Create(byte peer, ENT_Player p)
        {
            try
            {
                var go = new GameObject("CT_PlayerGrabBody_" + peer);
                go.SetActive(false);
                var tagger = go.AddComponent<ObjectTagger>();
                tagger.tags = new List<string> { "Handhold" };
                var col = go.AddComponent<CapsuleCollider>();
                col.direction = 1;
                col.isTrigger = Physics.queriesHitTriggers;
                var hold = go.AddComponent<CL_Handhold>();
                hold.activeEvent = new UnityEvent();
                hold.stopEvent = new UnityEvent();
                hold.hammerEvent = new UnityEvent();
                hold.active = true;
                hold.secure = true;
                hold.secureAmount = 1f;
                hold.canHammer = false;
                hold.dropOnInactive = true;
                hold.useSharedHandholdMaterial = false;
                hold.velocityMult = 0f;
                hold.climbMult = 0.8f;
                hold.strainRate = ChainMath.BodyHoldDrain;
                hold.dropOnJump = true;
                hold.allowAirbornJump = true;
                hold.modules = new List<HandholdModule> { new PlayerHoldRule { Peer = peer, id = "ct_player" } };
                var body = go.AddComponent<PlayerGrabBody>();
                body.Peer = peer; body.Hold = hold; body.Col = col;
                Configure(body, p);
                CtLog.Info($"[Grab] grab body for peer {peer} on layer {LayerMask.LayerToName(go.layer)} ({go.layer})");
                return body;
            }
            catch (Exception e) { CtLog.Error("[Grab] creating grab body", e); return null; }
        }

        private static void Configure(PlayerGrabBody b, ENT_Player p)
        {
            if (b == null) return;
            if (_layer >= 0) b.gameObject.layer = _layer;
            if (b.Col != null && !b.Col.isTrigger)
            {
                b.Col.excludeLayers = ~0;
                if (p != null)
                    foreach (var c in p.GetComponentsInChildren<Collider>(true))
                        if (c != null) Physics.IgnoreCollision(b.Col, c, true);
            }
        }

        private static void FitCapsule(PlayerGrabBody b, RemotePlayerProxy proxy)
        {
            var src = proxy.GetComponent<CapsuleCollider>();
            float h = 1.8f, r = 0.3f; Vector3 c = Vector3.zero;
            if (src != null) { h = src.height; r = src.radius; c = src.center; }
            float inner = Mathf.Max(0.15f, r - 0.06f);
            b.Col.radius = inner;
            b.Col.height = Mathf.Max(inner * 2f, h - 0.12f);
            b.Col.center = c;
        }

        private static int PickLayer(ENT_Player p)
        {
            int mask = p.interactMask.value;
            var counts = new Dictionary<int, int>();
            int seen = 0;
            foreach (var hh in UnityEngine.Object.FindObjectsByType<CL_Handhold>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (hh == null || hh.GetComponent<PlayerGrabBody>() != null || hh.GetComponent<Chained.ChainHold>() != null) continue;
                int l = hh.gameObject.layer;
                if ((mask & (1 << l)) == 0) continue;
                counts.TryGetValue(l, out int n); counts[l] = n + 1;
                if (++seen > 200) break;
            }
            int best = -1, bestN = 0;
            foreach (var kv in counts) if (kv.Value > bestN) { best = kv.Key; bestN = kv.Value; }
            if (best < 0)
                for (int i = 0; i < 32; i++)
                    if ((mask & (1 << i)) != 0 && i != p.gameObject.layer) { best = i; break; }
            var names = new StringBuilder();
            for (int i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) names.Append(LayerMask.LayerToName(i)).Append(',');
            CtLog.Info($"[Grab] interact mask {names}; player layer {LayerMask.LayerToName(p.gameObject.layer)}; grab bodies on {(best >= 0 ? LayerMask.LayerToName(best) : "?")} ({bestN} level handholds there)");
            return best;
        }

        private static void DestroyBodies()
        {
            foreach (var b in Bodies.Values) if (b != null) UnityEngine.Object.Destroy(b.gameObject);
            Bodies.Clear();
        }


        internal static byte HeldPeer(ENT_Player.Hand h)
        {
            if (h == null || h.interactState != ENT_Player.InteractType.hanging) return NetConst.InvalidPeer;
            var hh = h.handhold;
            if (hh == null) return NetConst.InvalidPeer;
            var b = hh.GetComponent<PlayerGrabBody>();
            return b != null ? b.Peer : NetConst.InvalidPeer;
        }

        internal static bool Holding(ENT_Player.Hand h) =>
            h != null && (h.interactState == ENT_Player.InteractType.hanging || h.interactState == ENT_Player.InteractType.hold)
            && h.currentInteract != null && !(h.currentInteract is UnityEngine.Object o && o == null);

        private static void UpdateLocal(ENT_Player p)
        {
            var l = new GrabLinks { Peer = Net.LocalPeer };
            if (!Spectator.IsOutOfPlay(p) && p.hands != null && p.hands.Length >= 2)
            {
                for (int i = 0; i < 2; i++)
                {
                    var h = p.hands[i];
                    byte peer = HeldPeer(h);
                    var g = peer != NetConst.InvalidPeer ? GrabHand.OnPlayer(peer) : Chained.ChainHold.Of(h) != null ? GrabHand.Rope : Holding(h) ? GrabHand.World : GrabHand.None;
                    if (i == 0) l.H0 = g; else l.H1 = g;
                }
                if (l.HoldsAnyPlayer) { try { l.Grounded = p.IsGrounded(false); } catch { } }
            }
            _local = l;
        }

        public static void OnHandChanged(byte peer, ENT_Player.Hand hand, bool grab)
        {
            _localDirty = true;
            if (grab) { GrabsLocal++; CtLog.Info($"[Grab] hand {hand?.id} grabbed {NameOf(peer)}"); }
            else CtLog.Info($"[Grab] hand {hand?.id} let go of {NameOf(peer)}");
        }

        private static void SendReport()
        {
            if (!Net.Active) return;
            bool changed = !_hasSent || !_local.SameAs(in _lastSent);
            if (!changed && !_localDirty) return;
            bool linksChanged = !_hasSent || !_local.H0.Equals(_lastSent.H0) || !_local.H1.Equals(_lastSent.H1);
            if (!linksChanged && Time.unscaledTime - _lastSentAt < 0.15f) return;
            _localDirty = false;
            _lastSent = _local; _hasSent = true; _lastSentAt = Time.unscaledTime;
            if (Net.IsHost) HostAccept(Net.LocalPeer, _local);
            else Net.Send(new GrabReportMsg { Links = _local }, Target.Host, Delivery.Reliable);
        }


        private static void OnReport(GrabReportMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            HostAccept(ctx.Sender, m.Links);
        }

        private static void HostAccept(byte sender, GrabLinks l)
        {
            l.Peer = sender;
            byte rejectMask = 0; GrabDropReason reason = 0;
            _scratch.Clear();
            foreach (var kv in _host) if (kv.Key != sender) _scratch.Add(kv.Value);
            _host.TryGetValue(sender, out var before);
            for (int i = 0; i < 2; i++)
            {
                var h = l.Hand(i);
                if (!h.IsPlayer) continue;
                GrabDropReason why = 0;
                var target = PlayerRegistry.Get(h.Peer);
                if (!_hostEnabled) why = GrabDropReason.Disabled;
                else if (h.Peer == sender) why = GrabDropReason.Self;
                else if (target == null || !target.Alive) why = GrabDropReason.TargetGone;
                else if (!before.Hand(i).Equals(h) && !PlayerReach.HostAcceptsNewLink(h.Peer)) why = GrabDropReason.NotReaching;
                else
                {
                    var trial = l; if (i == 0) trial.H1 = GrabHand.None; else trial.H0 = GrabHand.None;
                    _scratch.Add(trial);
                    bool loop = ChainMath.WouldCycle(_scratch, sender, h.Peer) || ChainMath.HasCycle(_scratch);
                    _scratch.RemoveAt(_scratch.Count - 1);
                    if (loop) why = GrabDropReason.Loop;
                }
                if (why == 0) continue;
                rejectMask |= (byte)(1 << i);
                reason = why;
                if (i == 0) l.H0 = GrabHand.None; else l.H1 = GrabHand.None;
            }
            if (!l.HoldsAnyPlayer) l.Grounded = false;
            if (_host.TryGetValue(sender, out var old))
            {
                for (int i = 0; i < 2; i++)
                {
                    var oh = old.Hand(i);
                    if (oh.IsPlayer && l.HandsOn(oh.Peer) == 0) _hostLinkEnded[LinkKey(sender, oh.Peer)] = Time.unscaledTime;
                }
            }
            if (!_host.TryGetValue(sender, out var prev) || !prev.SameAs(in l)) _hostDirty = true;
            _host[sender] = l;
            if (rejectMask != 0)
            {
                Rejected++;
                CtLog.Info($"[Grab] host: refused {NameOf(sender)} holding a player (hands {rejectMask}, {reason})");
                HostSendDrop(sender, rejectMask, reason);
            }
        }

        internal static void HostSendDrop(byte grabber, byte mask, GrabDropReason reason)
        {
            var drop = new GrabDropMsg { HandMask = mask, Reason = (byte)reason };
            if (grabber == Net.LocalPeer) ApplyDrop(drop);
            else Net.Send(drop, Target.ToPeer(grabber), Delivery.Reliable);
        }

        internal static IEnumerable<GrabLinks> HostEntries => _host.Values;

        private static int LinkKey(byte grabber, byte supporter) => grabber * 32 + supporter;

        private static bool HostLinked(byte grabber, byte supporter)
        {
            if (_host.TryGetValue(grabber, out var l) && l.HandsOn(supporter) > 0) return true;
            return _hostLinkEnded.TryGetValue(LinkKey(grabber, supporter), out float t) && Time.unscaledTime - t < LinkGrace;
        }

        private static void BroadcastTable()
        {
            _hostDirty = false;
            var list = new List<GrabLinks>(_host.Values);
            _table.Clear(); _table.AddRange(list);
            var m = new GrabTableMsg { Enabled = _hostEnabled, Entries = list };
            Net.Send(m, Target.Others, Delivery.Reliable);
            CtLog.Debug("[Grab] table: " + DescribeTable(_table));
        }

        private static void OnTable(GrabTableMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || Net.IsHost || !ctx.FromHost) return;
            bool wasEnabled = _hostEnabled;
            _hostEnabled = m.Enabled;
            _table.Clear();
            if (m.Entries != null) _table.AddRange(m.Entries);
            if (wasEnabled != _hostEnabled) CtLog.Info("[Grab] host " + (_hostEnabled ? "enabled" : "disabled") + " player grabbing");
            _load = ComputeLocalLoad();
        }

        private static void OnDrop(GrabDropMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !ctx.FromHost) return;
            ApplyDrop(m);
        }

        private static void ApplyDrop(GrabDropMsg m)
        {
            var p = ENT_Player.playerObject;
            if (p == null || p.hands == null) return;
            for (int i = 0; i < 2 && i < p.hands.Length; i++)
            {
                if ((m.HandMask & (1 << i)) == 0) continue;
                var h = p.hands[i];
                if (HeldPeer(h) == NetConst.InvalidPeer) continue;
                Drops++;
                CtLog.Info($"[Grab] host made hand {i} let go ({(GrabDropReason)m.Reason})");
                try { h.DropHand(); } catch (Exception e) { CtLog.Debug("[Grab] drop: " + e.Message); }
            }
            _localDirty = true;
        }


        internal static List<GrabLinks> TableWithLocal()
        {
            _scratch.Clear();
            foreach (var l in _table) if (l.Peer != Net.LocalPeer) _scratch.Add(l);
            _scratch.Add(_local);
            return _scratch;
        }

        private static float ComputeLocalLoad()
        {
            if (!Enabled) return 1f;
            var t = TableWithLocal();
            return ChainMath.Load(t, Net.LocalPeer);
        }

        public static bool CanGrab(byte peer, out string why)
        {
            why = null;
            if (!Enabled) { why = "disabled"; return false; }
            var p = ENT_Player.playerObject;
            if (Spectator.IsOutOfPlay(p)) { why = "dead"; return false; }
            if (peer == Net.LocalPeer) { why = "self"; return false; }
            var e = PlayerRegistry.Get(peer);
            if (e == null || !e.Alive) { why = "target dead"; return false; }
            if (ChainMath.WouldCycle(TableWithLocal(), Net.LocalPeer, peer)) { why = "loop"; return false; }
            if (!PlayerReach.Table.Reaching(peer)) { why = "no free reaching hand"; return false; }
            return true;
        }


        private static readonly float[] _quietUntil = new float[16];

        internal static void Quiet(byte supporter, float seconds)
        {
            if (supporter >= _react.Length) return;
            _quietUntil[supporter] = Mathf.Max(_quietUntil[supporter], Time.time + seconds);
            _react[supporter] = Vector3.zero;
            _reactSteps[supporter] = 0;
        }

        internal static void AddReaction(byte supporter, Vector3 r)
        {
            if (supporter >= _react.Length || float.IsNaN(r.x) || float.IsNaN(r.y) || float.IsNaN(r.z)) return;
            if (Time.time < _quietUntil[supporter]) return;
            _react[supporter] += r;
            _reactSteps[supporter]++;
        }

        internal static void FlushImpulses(bool force)
        {
            if (!Net.Active) return;
            float now = Time.unscaledTime;
            bool due = force || now - _lastImpulseSend >= ImpulseSendInterval;
            for (byte s = 0; s < _react.Length; s++)
            {
                if (_reactSteps[s] == 0) continue;
                var v = _react[s];
                if (!due && v.magnitude < 0.03f) continue;
                _react[s] = Vector3.zero;
                int steps = _reactSteps[s]; _reactSteps[s] = 0;
                if (v.sqrMagnitude < 1e-12f) continue;
                var m = new GrabImpulseMsg { Grabber = Net.LocalPeer, Supporter = s, Impulse = Vector3.ClampMagnitude(v, MaxImpulsePerMessage), Steps = (byte)Mathf.Min(255, steps) };
                ImpulsesSent++;
                if (Net.IsHost) HostRoute(m, Net.LocalPeer);
                else Net.Send(m, Target.Host, Delivery.Reliable);
            }
            if (due) _lastImpulseSend = now;
        }

        private static void OnImpulse(GrabImpulseMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (Net.IsHost) { HostRoute(m, ctx.Sender); return; }
            if (!ctx.FromHost || m.Supporter != Net.LocalPeer) return;
            ApplyImpulse(m);
        }

        private static void HostRoute(GrabImpulseMsg m, byte sender)
        {
            m.Grabber = sender;
            if (!HostLinked(sender, m.Supporter) || m.Supporter == sender) { ImpulsesRefused++; return; }
            if (m.Supporter == Net.LocalPeer) { ApplyImpulse(m); return; }
            ImpulsesForwarded++;
            Net.Send(m, Target.ToPeer(m.Supporter), Delivery.Reliable);
        }

        private static void ApplyImpulse(GrabImpulseMsg m)
        {
            var p = ENT_Player.playerObject;
            if (!Enabled || Spectator.IsOutOfPlay(p)) return;
            var v = m.Impulse;
            if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.sqrMagnitude)) return;
            v = Vector3.ClampMagnitude(v, MaxImpulsePerMessage);
            PendingImpulse = Vector3.ClampMagnitude(PendingImpulse + v, MaxImpulsePerMessage * 2f);
            ImpulsesApplied++;
            LastAppliedY = v.y;
            if (v.magnitude > MaxApplied) MaxApplied = v.magnitude;
            if (v.magnitude > WindowMax) WindowMax = v.magnitude;
        }


        public static void OnSessionStarted() { Reset(false); _localDirty = true; }

        public static void OnSceneLoaded()
        {
            _table.Clear(); _host.Clear(); _hostLinkEnded.Clear();
            _hostDirty = Net.IsHost;
            _hasSent = false; _local = default; _lastSent = default; _load = 1f;
            PlayerReach.Reset();
            Bodies.Clear();
            _layerFor = null;
            ClearImpulses();
            _localDirty = true;
            PlayerReach.Resend();
        }

        public static void OnPeerJoined(NetPeerInfo peer)
        {
            if (Net.IsHost) _hostDirty = true;
            PlayerReach.Resend();
        }

        public static void OnPeerLeft(NetPeerInfo peer)
        {
            if (peer == null) return;
            if (Bodies.TryGetValue(peer.Id, out var b)) { if (b != null) UnityEngine.Object.Destroy(b.gameObject); Bodies.Remove(peer.Id); }
            PlayerReach.OnPeerLeft(peer.Id);
            if (!Net.IsHost) return;
            _host.Remove(peer.Id);
            var keys = new List<byte>(_host.Keys);
            foreach (var k in keys)
            {
                var l = _host[k];
                bool changed = false;
                if (l.H0.IsPlayer && l.H0.Peer == peer.Id) { l.H0 = GrabHand.None; changed = true; }
                if (l.H1.IsPlayer && l.H1.Peer == peer.Id) { l.H1 = GrabHand.None; changed = true; }
                if (changed) _host[k] = l;
            }
            _hostDirty = true;
        }

        public static void Reset(bool sessionEnded)
        {
            if (sessionEnded) DestroyBodies();
            _table.Clear(); _host.Clear(); _hostLinkEnded.Clear();
            _hostDirty = false; _hostEnabled = true;
            _hasSent = false; _local = default; _lastSent = default; _load = 1f;
            PlayerReach.Reset();
            ClearImpulses();
        }

        private static void ClearImpulses()
        {
            PendingImpulse = Vector3.zero;
            for (int i = 0; i < _react.Length; i++) { _react[i] = Vector3.zero; _reactSteps[i] = 0; _quietUntil[i] = 0f; }
        }


        internal static string NameOf(byte peer)
        {
            var e = PlayerRegistry.Get(peer);
            return e != null ? $"{e.Name}#{peer}" : "#" + peer;
        }

        internal static string DescribeTable(IReadOnlyList<GrabLinks> t)
        {
            var sb = new StringBuilder();
            foreach (var l in t) sb.Append(l.ToString()).Append(' ');
            return sb.Length == 0 ? "-" : sb.ToString().TrimEnd();
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append(Enabled ? "on" : "off").Append(" me=").Append(_local.ToString()).Append(" load=").Append(_load.ToString("0.00"));
            sb.Append(" table=[").Append(DescribeTable(_table)).Append(']');
            sb.Append($" grabs={GrabsLocal} refused={Rejected} drops={Drops} imp sent/applied/fwd/refused={ImpulsesSent}/{ImpulsesApplied}/{ImpulsesForwarded}/{ImpulsesRefused} maxjerk={MaxApplied:0.000}");
            sb.Append(' ').Append(PlayerReach.Describe());
            return sb.ToString();
        }
    }

    public static class PlayerGrabDebug
    {
        public static string Describe() => PlayerGrab.Describe();
    }
}
