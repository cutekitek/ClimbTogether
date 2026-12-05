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
    /// <summary>Config of player grabbing (section [Players]); applies live.</summary>
    internal static class GrabConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> ImpulseGain;
        public static ConfigEntry<float> LoadDrain;
        public static ConfigEntry<bool> LoadSlowsClimbing;

        public static void Bind(ConfigFile cfg)
        {
            if (cfg == null || Enabled != null) return;
            Enabled = cfg.Bind("Players", "PlayerGrabbing", true,
                "Players can grab each other's bodies like a handhold and form chains (the host's setting decides for the session). " +
                "A grabber is carried by the player they hold; the held player carries the chain's weight (faster grip drain, slower climbing) " +
                "and feels the grabbers' jerks, jumps and swings.");
            ImpulseGain = cfg.Bind("Players", "PlayerGrabImpulseGain", 0.8f, new ConfigDescription(
                "How much of a grabber's momentum change is passed to the held player (1 = full momentum conservation; " +
                "below 1 keeps the network-delayed link stable).", new AcceptableValueRange<float>(0f, 1f)));
            LoadDrain = cfg.Bind("Players", "PlayerGrabLoadDrain", 1f, new ConfigDescription(
                "Grip drain per extra player of weight hanging from you (1: two players' weight drains twice as fast).",
                new AcceptableValueRange<float>(0f, 3f)));
            LoadSlowsClimbing = cfg.Bind("Players", "PlayerGrabLoadSlowsClimbing", true,
                "Climbing speed is divided by the square root of the weight you carry.");
        }

        public static bool Local => Enabled == null || Enabled.Value;
        public static float Gain => ImpulseGain != null ? Mathf.Clamp01(ImpulseGain.Value) : 0.8f;
        public static float Drain => LoadDrain != null ? Mathf.Max(0f, LoadDrain.Value) : 1f;
        public static bool ClimbSlow => LoadSlowsClimbing == null || LoadSlowsClimbing.Value;
    }

    /// <summary>
    /// The grabbable body of a remote player: a capsule (slightly inside the proxy's capsule, on a handhold layer of
    /// the local player's interact mask) with an ObjectTagger "Handhold" and a CL_Handhold, following the remote player's
    /// position (not its yaw). Like the proxy it is a trigger while physics queries hit triggers (the grab casts see it,
    /// nothing is ever pushed by it). Otherwise it is solid, touches nothing (excludeLayers = everything) and the local
    /// controller ignores it (re-applied whenever it is activated: Unity drops IgnoreCollision on deactivation).
    /// Seen in game with a solid body: the grabber's body below the supporter pushed the supporter's controller up, which
    /// carried the grabber up again (a runaway lift).
    /// </summary>
    internal sealed class PlayerGrabBody : MonoBehaviour
    {
        public byte Peer;
        public CL_Handhold Hold;
        public CapsuleCollider Col;
        /// <summary>Observed velocity of the body here (m/s, smoothed): the frame the grabbers hang in.</summary>
        public Vector3 FrameVel;
        public Vector3 LastPos;
        public bool HasLast;
        public int Teleports;
    }

    /// <summary>
    /// The body's handhold rules: who may grab it (no loops, alive, enabled, and the player has a free hand reaching out:
    /// <see cref="PlayerReach"/>) and grab / release notifications. The whole body is the handhold: the grabber does not
    /// have to aim at the reaching hand.
    /// </summary>
    [Serializable]
    internal sealed class PlayerHoldRule : HandholdModule
    {
        public byte Peer;
        public override bool CanInteract(ENT_Player p, ENT_Player.Hand hand) => PlayerGrab.CanGrab(Peer, out _);
        public override void OnGrab(ENT_Player p, ENT_Player.Hand hand, Clickable.InteractionInfo info = null) => PlayerGrab.OnHandChanged(Peer, hand, true);
        public override void OnRelease(ENT_Player p, ENT_Player.Hand hand) => PlayerGrab.OnHandChanged(Peer, hand, false);
    }

    /// <summary>Unity callbacks for player grabbing (after the Players module, which places the remote players).</summary>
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
        public override void OnPeerLeft(NetPeerInfo peer) => PlayerGrab.OnPeerLeft(peer);
    }

    /// <summary>
    /// Player-to-player grabbing with shared physics (see docs/STATUS.md "Player grabbing").
    /// <list type="bullet">
    /// <item>Grabbing: every remote player has a <see cref="PlayerGrabBody"/>; the local player grabs it with the normal grab
    /// input exactly like a handhold (vanilla <c>Hand.GrabHold</c>: the hold point is stored in the body's local space).</item>
    /// <item>Carry (grabber's machine, <see cref="PlayerGrabPatches"/>): while hanging from players and not standing, the
    /// player's own <c>Movement</c> step runs in the frame of the held bodies (their observed velocity is subtracted before
    /// and added back after, and the player is moved along by it), so the vanilla hang damping, drag and spring act
    /// relative to the moving supporter. Letting go keeps the absolute velocity (velocity inheritance).</item>
    /// <item>Momentum (grabber → host → supporter): what the holds did to the grabber in a step (velocity change minus
    /// gravity) is sent back as the reaction, shared by the hands on each supporter and scaled by
    /// <see cref="GrabConfig.Gain"/>; the supporter's machine adds it to its own player's velocity. Hanging still this is
    /// the grabber's weight; a caught fall is a jerk; a supporter's jump or swing is shared with the chain.</item>
    /// <item>Load (graph, every machine): the host validates every player's reported hands (no self grab, no loop, target
    /// alive) and broadcasts the table; <see cref="ChainMath.Load"/> gives the weight hanging from the local player, which
    /// multiplies its grip drain and slows its climbing.</item>
    /// </list>
    /// </summary>
    internal static class PlayerGrab
    {
        public const float MaxImpulsePerMessage = 0.12f;   // player velocity units (1 unit = 175 m/s of motion)
        public const float VelScale = 175f;                // ENT_Player.Movement: cCon.Move(vel * fixedDeltaTime * 175)
        public const float TeleportJump = 1.5f;            // body moved more than this in one frame (90 m/s at 60 fps): a teleport
        public const float MaxFrameSpeed = 40f;            // m/s
        public const float ImpulseSendInterval = 0.05f;
        public const float LinkGrace = 0.6f;               // host still forwards impulses this long after a link ended

        public static readonly Dictionary<byte, PlayerGrabBody> Bodies = new Dictionary<byte, PlayerGrabBody>();

        // table (host-validated, received) and the host's own store
        private static readonly List<GrabLinks> _table = new List<GrabLinks>();
        private static readonly Dictionary<byte, GrabLinks> _host = new Dictionary<byte, GrabLinks>();
        private static readonly Dictionary<int, float> _hostLinkEnded = new Dictionary<int, float>();
        private static bool _hostDirty;
        private static bool _hostEnabled = true;

        // local
        private static GrabLinks _local, _lastSent;
        private static bool _hasSent;
        private static float _lastSentAt = -100f;
        private static bool _localDirty;
        private static float _load = 1f;
        private static readonly List<GrabLinks> _scratch = new List<GrabLinks>();

        // impulses: accumulated reactions per supporter (grabber side) and the pending one for the local player
        private static readonly Vector3[] _react = new Vector3[16];
        private static readonly int[] _reactSteps = new int[16];
        private static float _lastImpulseSend;
        internal static Vector3 PendingImpulse;

        // the body layer (picked per scene from the interact mask)
        private static int _layer = -1;
        private static ENT_Player _layerFor;

        // debug counters
        public static int GrabsLocal, Rejected, Drops, ImpulsesSent, ImpulsesApplied, ImpulsesForwarded, ImpulsesRefused, Teleports;
        public static float MaxApplied, LastAppliedY, CarrySteps, WindowMax;
        public static Vector3 LastSupport, LastFrame;

        public static bool Enabled => GrabConfig.Local && _hostEnabled && Net.Active;
        public static float LocalLoad => _load;
        public static GrabLinks LocalLinks => _local;
        public static IReadOnlyList<GrabLinks> Table => _table;

        public static void Init()
        {
            try { GrabConfig.Bind(Plugin.Instance != null ? Plugin.Instance.Config : null); }
            catch (Exception e) { CtLog.Warn("[Grab] config: " + e.Message); }
            Net.On<GrabReportMsg>(OnReport);
            Net.On<GrabTableMsg>(OnTable);
            Net.On<GrabDropMsg>(OnDrop);
            Net.On<GrabImpulseMsg>(OnImpulse);
            PlayerReach.Init();
        }

        // ================= per frame =================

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
            // forget bodies of players that are gone
            if (Bodies.Count > 0)
            {
                _gone.Clear();
                foreach (var kv in Bodies) if (kv.Value == null || !RemotePlayers.All.ContainsKey(kv.Key)) _gone.Add(kv.Key);
                foreach (var k in _gone) { if (Bodies.TryGetValue(k, out var b) && b != null) UnityEngine.Object.Destroy(b.gameObject); Bodies.Remove(k); }
            }
            if (p == null) return;
            if (_layerFor != p) { _layerFor = p; _layer = PickLayer(p); foreach (var b in Bodies.Values) if (b != null) Configure(b, p); }
            bool on = Enabled;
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
                    if (body.gameObject.activeSelf) body.gameObject.SetActive(false); // dropOnInactive: grabbers let go
                    body.HasLast = false; body.FrameVel = Vector3.zero;
                    continue;
                }
                Vector3 pos = proxy.transform.position;
                if (body.HasLast && (pos - body.LastPos).sqrMagnitude > TeleportJump * TeleportJump)
                {
                    // respawn / teleport: whoever holds this player lets go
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
                if (!body.gameObject.activeSelf) { body.gameObject.SetActive(true); Configure(body, p); }
            }
        }

        private static readonly List<byte> _gone = new List<byte>();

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
                hold.velocityMult = 0f;   // the carry is done in the held body's frame (PlayerGrabPatches), not by the vanilla hold-velocity drag
                hold.climbMult = 0.8f;    // climbing up a person is a little slower than a wall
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
                b.Col.excludeLayers = ~0;   // contacts with nothing: only queries (the grab casts) see it
                if (p != null)
                    foreach (var c in p.GetComponentsInChildren<Collider>(true))
                        if (c != null) Physics.IgnoreCollision(b.Col, c, true);
            }
        }

        /// <summary>Slightly inside the proxy capsule, so hits on the remote player from outside still find the proxy first.</summary>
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

        /// <summary>A layer the local player's grab casts see: the most common layer of the level's handholds, else the lowest mask layer.</summary>
        private static int PickLayer(ENT_Player p)
        {
            int mask = p.interactMask.value;
            var counts = new Dictionary<int, int>();
            int seen = 0;
            foreach (var hh in UnityEngine.Object.FindObjectsByType<CL_Handhold>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (hh == null || hh.GetComponent<PlayerGrabBody>() != null) continue;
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

        // ================= local links / reports =================

        /// <summary>Supporter peer held by this hand, or 255.</summary>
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
            if (p != null && !p.dead && !Spectator.Active && p.hands != null && p.hands.Length >= 2)
            {
                for (int i = 0; i < 2; i++)
                {
                    var h = p.hands[i];
                    byte peer = HeldPeer(h);
                    var g = peer != NetConst.InvalidPeer ? GrabHand.OnPlayer(peer) : Holding(h) ? GrabHand.World : GrabHand.None;
                    if (i == 0) l.H0 = g; else l.H1 = g;
                }
                // standing only matters while holding a player (keeps the report quiet while walking around)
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
            // a grounded flicker is throttled; link changes go at once
            if (!linksChanged && Time.unscaledTime - _lastSentAt < 0.15f) return;
            _localDirty = false;
            _lastSent = _local; _hasSent = true; _lastSentAt = Time.unscaledTime;
            if (Net.IsHost) HostAccept(Net.LocalPeer, _local);
            else Net.Send(new GrabReportMsg { Links = _local }, Target.Host, Delivery.Reliable);
        }

        // ================= host: validation and the table =================

        private static void OnReport(GrabReportMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            HostAccept(ctx.Sender, m.Links);
        }

        private static void HostAccept(byte sender, GrabLinks l)
        {
            l.Peer = sender;
            byte rejectMask = 0; GrabDropReason reason = 0;
            // the table without the sender's old entry, for the loop check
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
                // reach rule: a new hold needs a supporter with a free reaching hand (or one that just stopped reaching)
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

        /// <summary>Host: make <paramref name="grabber"/>'s hands in <paramref name="mask"/> let go of the players they hold.</summary>
        internal static void HostSendDrop(byte grabber, byte mask, GrabDropReason reason)
        {
            var drop = new GrabDropMsg { HandMask = mask, Reason = (byte)reason };
            if (grabber == Net.LocalPeer) ApplyDrop(drop);
            else Net.Send(drop, Target.ToPeer(grabber), Delivery.Reliable);
        }

        /// <summary>Host: the validated entries (every player's hands).</summary>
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

        // ================= load =================

        /// <summary>The table with the local player's live entry (the host's copy of us may be a frame old).</summary>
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

        /// <summary>May the local player grab <paramref name="peer"/>'s body now?</summary>
        public static bool CanGrab(byte peer, out string why)
        {
            why = null;
            if (!Enabled) { why = "disabled"; return false; }
            var p = ENT_Player.playerObject;
            if (p == null || p.dead || Spectator.Active) { why = "dead"; return false; }
            if (peer == Net.LocalPeer) { why = "self"; return false; }
            var e = PlayerRegistry.Get(peer);
            if (e == null || !e.Alive) { why = "target dead"; return false; }
            if (ChainMath.WouldCycle(TableWithLocal(), Net.LocalPeer, peer)) { why = "loop"; return false; }
            // reach rule: only a player with a free hand that is reaching out (empty, grab input held) can be grabbed
            if (!PlayerReach.Table.Reaching(peer)) { why = "no free reaching hand"; return false; }
            return true;
        }

        // ================= impulses =================

        /// <summary>Grabber side (Movement postfix): the reaction of one step on a supporter.</summary>
        internal static void AddReaction(byte supporter, Vector3 r)
        {
            if (supporter >= _react.Length || float.IsNaN(r.x) || float.IsNaN(r.y) || float.IsNaN(r.z)) return;
            _react[supporter] += r;
            _reactSteps[supporter]++;
        }

        /// <summary>Sends the accumulated reactions (every 50 ms, or at once for a big jerk or <paramref name="force"/>).</summary>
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
            if (!Enabled || p == null || p.dead || Spectator.Active) return;
            var v = m.Impulse;
            if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.sqrMagnitude)) return;
            v = Vector3.ClampMagnitude(v, MaxImpulsePerMessage);
            PendingImpulse = Vector3.ClampMagnitude(PendingImpulse + v, MaxImpulsePerMessage * 2f);
            ImpulsesApplied++;
            LastAppliedY = v.y;
            if (v.magnitude > MaxApplied) MaxApplied = v.magnitude;
            if (v.magnitude > WindowMax) WindowMax = v.magnitude;
        }

        // ================= life cycle =================

        public static void OnSessionStarted() { Reset(false); _localDirty = true; }

        public static void OnSceneLoaded()
        {
            Bodies.Clear();            // scene objects are gone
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
            // nobody holds a player who left (their hands drop with the destroyed body and re-report anyway)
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
            for (int i = 0; i < _react.Length; i++) { _react[i] = Vector3.zero; _reactSteps[i] = 0; }
        }

        // ================= debug =================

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

    /// <summary>Picked up by the self-test status line and the F8 overlay.</summary>
    public static class PlayerGrabDebug
    {
        public static string Describe() => PlayerGrab.Describe();
    }
}
