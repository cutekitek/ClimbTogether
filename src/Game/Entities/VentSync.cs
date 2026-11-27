using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// DEN_VentThing (the arm that reaches out of a vent, grabs a player and drags them in).
    /// <para>Play-test bug: it was a "local scare" (every peer ran its own copy, nothing replicated). Each copy targets
    /// ENT_Player.playerObject (set in Awake), so every machine saw a different arm chasing its own player, and an arm
    /// reaching for someone on one screen vanished when it grabbed (that grab only existed on the victim's machine).</para>
    /// <para>Now it is a replicated family. Its AI is player-view dependent (it flees while the victim looks at it,
    /// ENT_Player.camRoot.CanSeeTarget; it drains the victim's grip, shows a first-person hand sprite, turns the
    /// victim's body, disables gravity and kills at the vent), so — like ticks — the simulation runs on the TARGETED
    /// player's machine, where all of that is vanilla: the host decides the target (nearest living player within
    /// activationDistance, switched only while the arm is retracted and not grabbing, or when the current target left
    /// range / died) and hands authority to that peer (<see cref="Replicator.SetAuthority"/>). The authority runs the
    /// vanilla DEN_VentThing against its own ENT_Player; everyone else draws a puppet from replicated state: grab flag
    /// + victim peer, retreating, dead, the hand pose (vent-local; while grabbing it is placed relative to the victim's
    /// avatar so it tracks them), the arm segment chain and hand stamina.</para>
    /// <para>Hits on the arm/body from any peer are forwarded to the authority by the generic puppet damage path
    /// (DEN_VentThing.Damage → DropTarget + retreat; explosions kill), escapes (ClearGrapple → ReleaseGrapple, stamina
    /// running out while hanging) run on the victim's own machine, and the result reaches everyone through the state.</para>
    /// </summary>
    public class VentNet : EntityNet
    {
        private static readonly AccessTools.FieldRef<DEN_VentThing, Rigidbody> HandRigidbody = AccessTools.FieldRefAccess<DEN_VentThing, Rigidbody>("handRigidbody");
        private static readonly AccessTools.FieldRef<DEN_VentThing, Animator> BodyAnimator = AccessTools.FieldRefAccess<DEN_VentThing, Animator>("bodyAnimator");
        private static readonly AccessTools.FieldRef<DEN_VentThing, bool> HasGrabbed = AccessTools.FieldRefAccess<DEN_VentThing, bool>("hasGrabbedTarget");
        private static readonly AccessTools.FieldRef<DEN_VentThing, bool> Retreating = AccessTools.FieldRefAccess<DEN_VentThing, bool>("retreating");
        private static readonly AccessTools.FieldRef<DEN_VentThing, float> RetreatTime = AccessTools.FieldRefAccess<DEN_VentThing, float>("retreatTime");
        private static readonly AccessTools.FieldRef<DEN_VentThing, bool> Repathing = AccessTools.FieldRefAccess<DEN_VentThing, bool>("repathing");
        private static readonly AccessTools.FieldRef<DEN_VentThing, bool> AboutToGrab = AccessTools.FieldRefAccess<DEN_VentThing, bool>("aboutToGrabTarget");
        private static readonly AccessTools.FieldRef<DEN_VentThing, float> StuckTime = AccessTools.FieldRefAccess<DEN_VentThing, float>("stuckTime");
        private static readonly AccessTools.FieldRef<DEN_VentThing, float> UnstickTime = AccessTools.FieldRefAccess<DEN_VentThing, float>("unstickTime");
        private static readonly AccessTools.FieldRef<DEN_VentThing, float> PathCheckTime = AccessTools.FieldRefAccess<DEN_VentThing, float>("pathCheckTime");
        private static readonly AccessTools.FieldRef<DEN_VentThing, float> CurHandStamina = AccessTools.FieldRefAccess<DEN_VentThing, float>("curHandStamina");
        private static readonly AccessTools.FieldRef<DEN_VentThing, int> CurrentWaypoint = AccessTools.FieldRefAccess<DEN_VentThing, int>("currentWaypoint");
        private static readonly AccessTools.FieldRef<DEN_VentThing, int> LastWaypoint = AccessTools.FieldRefAccess<DEN_VentThing, int>("lastWaypoint");
        private static readonly AccessTools.FieldRef<DEN_VentThing, int> TargetWaypointIndex = AccessTools.FieldRefAccess<DEN_VentThing, int>("targetWaypointIndex");
        private static readonly AccessTools.FieldRef<DEN_VentThing, int> RepathTargetIndex = AccessTools.FieldRefAccess<DEN_VentThing, int>("repathTargetIndex");
        private static readonly AccessTools.FieldRef<DEN_VentThing, int> LastArmId = AccessTools.FieldRefAccess<DEN_VentThing, int>("lastArmID");
        private static readonly AccessTools.FieldRef<DEN_VentThing, List<Vector3>> ChasePath = AccessTools.FieldRefAccess<DEN_VentThing, List<Vector3>>("chasePlayerPath");
        private static readonly AccessTools.FieldRef<DEN_VentThing, List<Transform>> Arms = AccessTools.FieldRefAccess<DEN_VentThing, List<Transform>>("arms");
        private static readonly AccessTools.FieldRef<DEN_VentThing, List<MeshRenderer>> ArmRenderers = AccessTools.FieldRefAccess<DEN_VentThing, List<MeshRenderer>>("armRenderers");
        private static readonly FieldInfo ReachPathF = AccessTools.Field(typeof(DEN_VentThing), "reachPath");
        private static readonly FieldInfo TargetPathF = AccessTools.Field(typeof(DEN_VentThing), "targetPath");
        private static readonly AccessTools.FieldRef<GameEntity, bool> GrappledF = AccessTools.FieldRefAccess<GameEntity, bool>("grappled");
        private static readonly int SlackId = Shader.PropertyToID("_Slack");
        private static readonly int WiggleId = Shader.PropertyToID("_Wiggle");

        private static readonly List<VentNet> _all = new List<VentNet>();
        internal static IReadOnlyList<VentNet> AllVents => _all;
        public static int AuthorityMoves, GrabsSeen, ReleasesSeen;

        private const int MaxArms = 40;
        private DEN_VentThing _vent;

        // replicated (puppet side)
        private bool _hasRep, _repRetreating, _repDead;
        private byte _repGrab = NetConst.InvalidPeer;
        private Vector3 _repHand, _repOffset;
        private Quaternion _repHandRot = Quaternion.identity;
        private float _repStamina = 1f;
        private readonly List<Vector3> _repArms = new List<Vector3>();
        private byte _shownGrab = NetConst.InvalidPeer;
        private bool _deathShown;

        // authority side
        private bool _wasPuppet;
        private bool _lastGrabbing;
        private float _nextAssign;

        public override float SendRateHz => 15f;
        public override float RelevanceRadius => 150f;
        /// <summary>Only the host moves the simulation (to the targeted player's machine).</summary>
        public override bool CanTransferAuthority(byte requester) => false;

        internal DEN_VentThing Vent => _vent;

        protected override void OnBind()
        {
            _vent = Entity as DEN_VentThing;
            if (!_all.Contains(this)) _all.Add(this);
        }

        protected override void OnDestroy()
        {
            _all.Remove(this);
            base.OnDestroy();
        }

        /// <summary>The arm holds a player (authority: real flag; puppet: replicated).</summary>
        internal bool Grabbing => HasAuthority ? (_vent != null && HasGrabbed(_vent)) : _repGrab != NetConst.InvalidPeer;
        internal byte GrabbedPeer => HasAuthority ? (Grabbing ? Net.LocalPeer : NetConst.InvalidPeer) : _repGrab;
        private bool IsRetreating => HasAuthority ? (_vent != null && Retreating(_vent)) : _repRetreating;
        private bool HandRetracted =>_vent == null || _vent.hand == null || Vector3.Distance(_vent.hand.position, _vent.transform.position) < 2f;

        // ---------------------------------------------------------------- authority: state

        protected override void WriteExtra(BitWriter w)
        {
            var v = _vent;
            bool ok = v != null && v.hand != null;
            w.WriteBool(ok);
            if (!ok) return;
            var root = v.transform;
            bool grabbing = HasGrabbed(v);
            w.WriteBool(grabbing);
            w.WriteBool(Retreating(v));
            w.WriteBool(v.dead);
            w.WriteByte(grabbing ? Net.LocalPeer : NetConst.InvalidPeer);
            w.WritePos(Quantize(root.InverseTransformPoint(v.hand.position), 0.01f));
            w.WriteRotation(Quaternion.Inverse(root.rotation) * v.hand.rotation);
            if (grabbing)
            {
                var lp = ENT_Player.GetPlayer();
                Vector3 off = lp != null ? v.hand.position - lp.transform.position : Vector3.zero;
                w.WriteHalfVector3(root.InverseTransformVector(off));
            }
            var arms = Arms(v);
            int n = 0;
            if (arms != null) while (n < arms.Count && n < MaxArms && arms[n] != null && arms[n].gameObject.activeSelf) n++;
            w.WriteByte((byte)n);
            for (int i = 0; i < n; i++) w.WritePos(Quantize(root.InverseTransformPoint(arms[i].position), 0.02f));
            w.WriteHalf(v.handStamina > 0f ? Mathf.Clamp01(CurHandStamina(v) / v.handStamina) : 1f);
        }

        // ---------------------------------------------------------------- receiver

        protected override void ReadExtra(BitReader r, double time)
        {
            if (!r.ReadBool()) return;
            bool grabbing = r.ReadBool();
            bool retreating = r.ReadBool();
            bool dead = r.ReadBool();
            byte victim = r.ReadByte();
            Vector3 hand = r.ReadPos();
            Quaternion handRot = r.ReadRotation();
            Vector3 off = grabbing ? r.ReadHalfVector3() : Vector3.zero;
            int n = r.ReadByte();
            if (n > MaxArms) { n = 0; }
            _repArms.Clear();
            for (int i = 0; i < n; i++) _repArms.Add(r.ReadPos());
            float stamina = r.ReadHalf();
            if (r.Overflow || HasAuthority || _vent == null) return;
            _hasRep = true;
            _repGrab = grabbing ? victim : NetConst.InvalidPeer;
            _repRetreating = retreating;
            _repDead = dead;
            _repHand = hand; _repHandRot = handRot; _repOffset = off;
            _repStamina = stamina;
            // the vent never dies through Kill (DEN_VentThing.Damage sets dead directly): show it here so the base
            // class does not replay a generic Kill on the puppet
            if (dead && !_deathShown) ShowDeath();
        }

        private void ShowDeath()
        {
            _deathShown = true;
            if (_vent == null) return;
            _vent.dead = true;
            try
            {
                _vent.onDeath?.Invoke();
                var anim = BodyAnimator(_vent);
                if (anim != null) anim.SetTrigger("die");
            }
            catch (Exception e) { CtLog.Debug("[Entities] vent death fx: " + e.Message); }
        }

        protected override void PuppetUpdate()
        {
            var v = _vent;
            if (v == null || v.hand == null) return;
            var root = v.transform;
            float dt = Time.deltaTime;

            Vector3 target = _hasRep ? root.TransformPoint(_repHand) : root.position;
            if (_hasRep && _repGrab != NetConst.InvalidPeer)
            {
                var p = PlayerRegistry.Get(_repGrab);
                if (p != null && !p.IsLocal) target = p.Position + root.TransformVector(_repOffset);   // track the victim's avatar
            }
            var hand = v.hand;
            if ((hand.position - target).sqrMagnitude > 16f) hand.position = target;
            else hand.position = Vector3.Lerp(hand.position, target, 1f - Mathf.Exp(-15f * dt));
            hand.rotation = Quaternion.Slerp(hand.rotation, root.rotation * _repHandRot, 1f - Mathf.Exp(-12f * dt));
            var hrb = HandRigidbody(v);
            if (hrb != null && !hrb.isKinematic) hrb.isKinematic = true;

            DrawArms(v, root, hand.position);

            if (v.handRenderer != null && !v.handRenderer.activeSelf && !v.dead) v.handRenderer.SetActive(true);
            if (v.handSpriteRenderer != null && v.handSpriteRenderer.gameObject.activeSelf) v.handSpriteRenderer.gameObject.SetActive(false);
            if (v.handAnimator != null) v.handAnimator.SetBool("retreating", _repRetreating);
            var body = BodyAnimator(v);
            if (body != null) body.SetBool("chomping", _repGrab != NetConst.InvalidPeer);

            if (_repGrab != _shownGrab)
            {
                bool grab = _repGrab != NetConst.InvalidPeer;
                try { v.clipHandler?.PlaySound(grab ? "hand:grabplayer" : "hand:dropplayer", hand.position); } catch { }
                if (grab) GrabsSeen++; else ReleasesSeen++;
                CtLog.Info(grab
                    ? $"[Entities] vent {name}: arm grabbed #{_repGrab} (simulated by #{Authority}), hand {Vector3.Distance(hand.position, PlayerRegistry.Get(_repGrab)?.Position ?? hand.position):0.0} m from them"
                    : $"[Entities] vent {name}: arm released #{_shownGrab}");
                _shownGrab = _repGrab;
            }
        }

        /// <summary>Puppet: the arm chain from the replicated segment starts (vanilla CalculateArms layout).</summary>
        private void DrawArms(DEN_VentThing v, Transform root, Vector3 handPos)
        {
            var arms = Arms(v);
            var rends = ArmRenderers(v);
            if (arms == null || rends == null || v.armAsset == null) return;
            int n = _repArms.Count;
            while (arms.Count < Mathf.Max(n, 1) && arms.Count < 50)
            {
                var a = UnityEngine.Object.Instantiate(v.armAsset, root).transform;
                arms.Add(a);
                rends.Add(a.GetComponent<MeshRenderer>());
            }
            for (int k = 0; k < arms.Count; k++)
            {
                var arm = arms[k];
                if (arm == null) continue;
                if (k >= n && k > 0)
                {
                    if (arm.gameObject.activeSelf) arm.gameObject.SetActive(false);
                    continue;
                }
                if (!arm.gameObject.activeSelf) arm.gameObject.SetActive(true);
                Vector3 a = k < n ? root.TransformPoint(_repArms[k]) : root.position;
                Vector3 b = k + 1 < n ? root.TransformPoint(_repArms[k + 1]) : handPos;
                arm.position = a;
                if (b - a != Vector3.zero) arm.rotation = Quaternion.LookRotation(b - a, Vector3.up);
                arm.localScale = new Vector3(1f, 1f, Vector3.Distance(a, b));
                var rend = k < rends.Count ? rends[k] : null;
                if (rend != null)
                {
                    float s = Mathf.Clamp01(arm.localScale.z) * 0.1f;
                    rend.material.SetFloat(SlackId, s);
                    rend.material.SetFloat(WiggleId, s);
                }
            }
            LastArmId(v) = Mathf.Max(0, n - 1);
        }

        // ---------------------------------------------------------------- authority moves

        protected override void OnPuppetModeChanged(bool puppet)
        {
            var v = _vent;
            if (v == null) return;
            var hrb = HandRigidbody(v);
            if (puppet)
            {
                _wasPuppet = true;
                if (HasGrabbed(v))
                {
                    // the simulation moves away while this machine's arm holds the local player: let go here
                    try { v.DropTarget(false); } catch (Exception e) { CtLog.Debug("[Entities] vent drop on authority loss: " + e.Message); }
                }
                if (hrb != null) { hrb.linearVelocity = Vector3.zero; hrb.isKinematic = true; }
                _shownGrab = NetConst.InvalidPeer;
                return;
            }
            if (hrb != null) hrb.isKinematic = false;
            if (_wasPuppet) ResetForAuthority();
            _wasPuppet = false;
            _lastGrabbing = false;
        }

        /// <summary>This machine starts simulating: target our own player and restart the path search from the vent.</summary>
        private void ResetForAuthority()
        {
            var v = _vent;
            var lp = ENT_Player.GetPlayer();
            try
            {
                if (lp != null) v.SetTarget(lp.transform);
                ReachPathF?.SetValue(v, null);
                TargetPathF?.SetValue(v, null);
                ChasePath(v) = new List<Vector3>();
                CurrentWaypoint(v) = 0; LastWaypoint(v) = 0; TargetWaypointIndex(v) = 0; RepathTargetIndex(v) = -1;
                PathCheckTime(v) = 0f;
                HasGrabbed(v) = false; Retreating(v) = false; RetreatTime(v) = 0f; Repathing(v) = false;
                AboutToGrab(v) = false; StuckTime(v) = 0f; UnstickTime(v) = 0f;
                if (!HandRetracted) v.hand.position = v.transform.position;
                var hrb = HandRigidbody(v);
                if (hrb != null) hrb.linearVelocity = Vector3.zero;
            }
            catch (Exception e) { CtLog.Debug("[Entities] vent reset: " + e.Message); }
            CtLog.Info($"[Entities] vent {name}: now simulated here (target = local player)");
        }

        protected override void Update()
        {
            base.Update();
            if (_vent == null || !Net.Active || !IsRegistered) return;
            if (HasAuthority)
            {
                bool g = HasGrabbed(_vent);
                if (g != _lastGrabbing)
                {
                    _lastGrabbing = g;
                    var lp = ENT_Player.GetPlayer();
                    CtLog.Info(g
                        ? $"[Entities] vent {name}: arm grabbed the local player (#{Net.LocalPeer}); pulling (grappled={lp != null && GrappledF(lp)})"
                        : $"[Entities] vent {name}: arm let go of the local player (stamina {CurHandStamina(_vent):0.0})");
                }
            }
            if (Net.IsHost) HostAssign();
        }

        /// <summary>Host: give the simulation to the nearest living player's machine (sticky while the arm is out).</summary>
        private void HostAssign()
        {
            if (Time.time < _nextAssign || _vent.dead) return;
            _nextAssign = Time.time + 0.25f;
            Vector3 body = _vent.transform.position;
            float range = _vent.activationDistance;
            var cur = PlayerRegistry.Get(Authority);
            bool curOk = cur != null && cur.Alive && (cur.IsLocal || cur.TargetObject != null);
            float curD = curOk ? Vector3.Distance(cur.Position, body) : float.MaxValue;

            NetPlayer best = null; float bestD = float.MaxValue;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == null || !p.Alive || (!p.IsLocal && p.TargetObject == null)) continue;
                float d = Vector3.Distance(p.Position, body);
                if (d < bestD) { bestD = d; best = p; }
            }
            byte want;
            if (best == null || bestD > range)
            {
                if (curOk) return;                                   // nobody near: leave it where it is
                want = NetConst.HostPeer;                            // the simulating player died / left
            }
            else want = best.Peer;
            if (want == Authority) return;

            bool free = !curOk || curD > range;                      // current target gone or out of reach
            // otherwise only between reaches: not holding anyone, arm home or heading home, clearly closer target
            bool between = !Grabbing && (HandRetracted || IsRetreating);
            if (!free && (!between || bestD > curD * 0.7f)) return;
            if (want != NetConst.HostPeer && Net.GetPeer(want) == null) return;
            CtLog.Info($"[Entities] vent {name} {Id}: target #{want} ({bestD:0.0} m) instead of #{Authority} ({(curOk ? curD.ToString("0.0") + " m" : "gone")}): moving the simulation");
            AuthorityMoves++;
            Replicator.SetAuthority(Id, want);
        }

        internal string Describe()
        {
            var v = _vent;
            if (v == null) return "?";
            float handD = v.hand != null ? Vector3.Distance(v.hand.position, v.transform.position) : -1f;
            var lp = ENT_Player.GetPlayer();
            return $"grab={(GrabbedPeer == NetConst.InvalidPeer ? "-" : "#" + GrabbedPeer)} retreating={(HasAuthority ? Retreating(v) : _repRetreating)} hand {handD:0.0} m out, arms {(HasAuthority ? CountActive(Arms(v)) : _repArms.Count)}, " +
                   $"localGrappled={(lp != null && GrappledF(lp))} moves {AuthorityMoves} grabsSeen {GrabsSeen} releasesSeen {ReleasesSeen}";
        }

        private static int CountActive(List<Transform> arms)
        {
            int n = 0;
            if (arms != null) foreach (var a in arms) if (a != null && a.gameObject.activeSelf) n++;
            return n;
        }
    }
}
