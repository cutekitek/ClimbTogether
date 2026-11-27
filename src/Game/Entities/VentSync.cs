using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// DEN_VentThing (the arm that reaches out of a vent, grabs a player and drags them in): replicated state, puppet
    /// presentation and the grab effects on the victim's own machine. The AI itself always runs on the host and
    /// considers every player (<see cref="VentBrain"/>).
    /// <para>History: it was a "local scare" (every peer ran its own copy against its own player), then (0.3.0) its
    /// simulation moved to the one targeted player's machine, which made it ignore everybody else. Now the host runs
    /// the vanilla AI with its target re-chosen among all living players every frame and all player-view checks
    /// evaluated for every player; a remote victim's machine applies the vanilla "local player is held" effects.</para>
    /// <para>State: grab flag + victim peer, retreating, dead, hand pose (vent-local; while grabbing, relative to the
    /// victim so it tracks them on every screen), arm segment chain and hand stamina.</para>
    /// </summary>
    public class VentNet : EntityNet
    {
        internal static readonly AccessTools.FieldRef<DEN_VentThing, Rigidbody> HandRigidbody = AccessTools.FieldRefAccess<DEN_VentThing, Rigidbody>("handRigidbody");
        internal static readonly AccessTools.FieldRef<DEN_VentThing, Animator> BodyAnimator = AccessTools.FieldRefAccess<DEN_VentThing, Animator>("bodyAnimator");
        internal static readonly AccessTools.FieldRef<DEN_VentThing, bool> HasGrabbed = AccessTools.FieldRefAccess<DEN_VentThing, bool>("hasGrabbedTarget");
        internal static readonly AccessTools.FieldRef<DEN_VentThing, bool> Retreating = AccessTools.FieldRefAccess<DEN_VentThing, bool>("retreating");
        internal static readonly AccessTools.FieldRef<DEN_VentThing, float> CurHandStamina = AccessTools.FieldRefAccess<DEN_VentThing, float>("curHandStamina");
        internal static readonly AccessTools.FieldRef<DEN_VentThing, GameEntity> TargetEntity = AccessTools.FieldRefAccess<DEN_VentThing, GameEntity>("targetEntity");
        private static readonly AccessTools.FieldRef<DEN_VentThing, int> LastArmId = AccessTools.FieldRefAccess<DEN_VentThing, int>("lastArmID");
        private static readonly AccessTools.FieldRef<DEN_VentThing, List<Transform>> Arms = AccessTools.FieldRefAccess<DEN_VentThing, List<Transform>>("arms");
        private static readonly AccessTools.FieldRef<DEN_VentThing, List<MeshRenderer>> ArmRenderers = AccessTools.FieldRefAccess<DEN_VentThing, List<MeshRenderer>>("armRenderers");
        private static readonly AccessTools.FieldRef<GameEntity, bool> GrappledF = AccessTools.FieldRefAccess<GameEntity, bool>("grappled");
        private static readonly MethodInfo DropHandSpriteM = AccessTools.Method(typeof(DEN_VentThing), "DropHandSprite");
        private static readonly int SlackId = Shader.PropertyToID("_Slack");
        private static readonly int WiggleId = Shader.PropertyToID("_Wiggle");

        private static readonly List<VentNet> _all = new List<VentNet>();
        internal static IReadOnlyList<VentNet> AllVents => _all;
        public static int GrabsSeen, ReleasesSeen, VictimGrabs, VictimKills, VictimReleasesSent;

        private const int MaxArms = 40;
        private DEN_VentThing _vent;

        // replicated (puppet side)
        private bool _hasRep, _repRetreating;
        private byte _repGrab = NetConst.InvalidPeer;
        private Vector3 _repHand, _repOffset;
        private Quaternion _repHandRot = Quaternion.identity;
        private float _repStamina = 1f;
        private readonly List<Vector3> _repArms = new List<Vector3>();
        private byte _shownGrab = NetConst.InvalidPeer;
        private bool _deathShown;

        // victim side (this machine's player is held by a host-simulated arm)
        private bool _victim;
        private float _grabTime, _shakeTime, _nextReport, _releaseRequestedUntil;
        private Vector3 _handShake;

        // host side
        internal bool VictimHanging;
        internal float VictimReportAt;
        private bool _lastGrabbing;
        private byte _lastVictim = NetConst.InvalidPeer;

        public override float SendRateHz => 15f;
        public override float RelevanceRadius => 150f;
        /// <summary>The host always simulates it.</summary>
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
            EndVictim(false);
            base.OnDestroy();
        }

        /// <summary>The player held by the arm (host: from the AI; puppet: replicated), or InvalidPeer.</summary>
        internal byte GrabbedPeer
        {
            get
            {
                if (!HasAuthority) return _repGrab;
                if (_vent == null || !HasGrabbed(_vent)) return NetConst.InvalidPeer;
                return AIPlayer.PeerOf(TargetEntity(_vent));
            }
        }
        internal bool Grabbing => GrabbedPeer != NetConst.InvalidPeer;

        // ---------------------------------------------------------------- authority: state

        protected override void WriteExtra(BitWriter w)
        {
            var v = _vent;
            bool ok = v != null && v.hand != null;
            w.WriteBool(ok);
            if (!ok) return;
            var root = v.transform;
            byte victim = GrabbedPeer;
            bool grabbing = victim != NetConst.InvalidPeer;
            w.WriteBool(grabbing);
            w.WriteBool(Retreating(v));
            w.WriteBool(v.dead);
            w.WriteByte(victim);
            w.WritePos(Quantize(root.InverseTransformPoint(v.hand.position), 0.01f));
            w.WriteRotation(Quaternion.Inverse(root.rotation) * v.hand.rotation);
            if (grabbing)
            {
                // hand relative to the victim (vanilla PullTarget: victim position + pull direction)
                Vector3 off = v.target != null ? v.hand.position - v.target.position : Vector3.zero;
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
            var lp = ENT_Player.GetPlayer();
            bool localUsable = lp != null && !lp.dead && !Spectator.Active;
            bool onLocal = _hasRep && _repGrab != NetConst.InvalidPeer && _repGrab == Net.LocalPeer && localUsable && !v.dead
                           && Time.time >= _releaseRequestedUntil;

            Vector3 target = _hasRep ? root.TransformPoint(_repHand) : root.position;
            if (_hasRep && _repGrab != NetConst.InvalidPeer)
            {
                if (onLocal) target = lp.transform.position + root.TransformVector(_repOffset);
                else
                {
                    var p = PlayerRegistry.Get(_repGrab);
                    if (p != null && !p.IsLocal) target = p.Position + root.TransformVector(_repOffset);   // track the victim's avatar
                }
            }
            var hand = v.hand;
            if ((hand.position - target).sqrMagnitude > 16f || onLocal) hand.position = target;
            else hand.position = Vector3.Lerp(hand.position, target, 1f - Mathf.Exp(-15f * dt));
            hand.rotation = Quaternion.Slerp(hand.rotation, root.rotation * _repHandRot, 1f - Mathf.Exp(-12f * dt));
            var hrb = HandRigidbody(v);
            if (hrb != null && !hrb.isKinematic) hrb.isKinematic = true;

            DrawArms(v, root, hand.position);

            if (v.handAnimator != null) v.handAnimator.SetBool("retreating", _repRetreating);
            var body = BodyAnimator(v);
            if (body != null) body.SetBool("chomping", _repGrab != NetConst.InvalidPeer);

            if (_repGrab != _shownGrab)
            {
                bool grab = _repGrab != NetConst.InvalidPeer;
                try { v.clipHandler?.PlaySound(grab ? "hand:grabplayer" : "hand:dropplayer", hand.position); } catch { }
                if (grab) GrabsSeen++; else ReleasesSeen++;
                Vector3 victimPos = _repGrab == Net.LocalPeer && lp != null ? lp.transform.position : PlayerRegistry.Get(_repGrab)?.Position ?? hand.position;
                CtLog.Info(grab
                    ? $"[Entities] vent {name}: arm grabbed #{_repGrab}{(_repGrab == Net.LocalPeer ? " (local player)" : "")}, hand {Vector3.Distance(hand.position, victimPos):0.0} m from them"
                    : $"[Entities] vent {name}: arm released #{_shownGrab}");
                _shownGrab = _repGrab;
            }

            if (onLocal) VictimUpdate(v, lp, dt);
            else EndVictim(true);
            if (!_victim)
            {
                if (v.handRenderer != null && !v.handRenderer.activeSelf && !v.dead) v.handRenderer.SetActive(true);
            }
        }

        // ---------------------------------------------------------------- victim side

        /// <summary>
        /// This machine's player is held: the vanilla PullTarget "target is the local player" branch (grapple
        /// registration, gravity off, first-person hand sprite, body turned toward the pull, grip drain while hanging /
        /// recovery otherwise, vignettes, kill at the vent). The pull force itself arrives from the host through the
        /// proxy force forwarding; the hanging flag goes to the host (stamina / stuck logic).
        /// </summary>
        private void VictimUpdate(DEN_VentThing v, ENT_Player lp, float dt)
        {
            if (!_victim)
            {
                _victim = true;
                _grabTime = 0f;
                VictimGrabs++;
                CtLog.Info($"[Entities] vent {name}: local player held by the host's arm (grapple + gravity off)");
            }
            Vector3 pull = _repOffset.sqrMagnitude > 1e-6f ? v.transform.TransformVector(_repOffset).normalized : (v.transform.position - lp.transform.position).normalized;
            try
            {
                using (Net.Suppress()) lp.SetGrappled(true, v);
                lp.SetGravity(false);
                lp.SetGravityMult(0f);
                if (v.handSpriteRenderer != null && !v.handSpriteRenderer.gameObject.activeSelf) v.handSpriteRenderer.gameObject.SetActive(true);
                if (v.handRenderer != null && v.handRenderer.activeSelf) v.handRenderer.SetActive(false);
                var cam = lp.cam != null ? lp.cam.transform : null;
                if (cam != null && v.handSpriteRenderer != null)
                {
                    _grabTime = Mathf.Lerp(_grabTime, 1f, dt * 5f);
                    _shakeTime -= dt;
                    if (_shakeTime <= 0f) { _shakeTime = 0.1f; _handShake = UnityEngine.Random.insideUnitSphere * (1f - _repStamina) * 0.02f; }
                    Vector3 hp = cam.TransformPoint(v.handOffset);
                    v.handSpriteRenderer.transform.position = Vector3.Lerp(hp - cam.up, hp, _grabTime) + _handShake;
                    v.handSpriteRenderer.transform.rotation = cam.rotation;
                    v.handSpriteRenderer.color = Color.Lerp(Color.red, Color.white, _repStamina);
                }
                float fromBody = Vector3.Distance(v.transform.position, lp.transform.position);
                var rot = lp.transform.rotation;
                Vector3 flat = Vector3.Scale(pull, new Vector3(1f, 0f, 1f));
                if (flat.sqrMagnitude > 1e-4f)
                {
                    if (fromBody > 10f) { if (Vector3.Angle(-flat, lp.transform.forward) > 60f) lp.transform.rotation = Quaternion.Lerp(rot, Quaternion.LookRotation(-flat, Vector3.up), dt * 2f); }
                    else if (Vector3.Angle(flat, lp.transform.forward) > 10f) lp.transform.rotation = Quaternion.Lerp(rot, Quaternion.LookRotation(flat, Vector3.up), dt * 2f);
                }
                if (lp.IsHanging())
                {
                    float hard = CL_GameManager.IsHardmode() ? 1.5f : 1f;
                    lp.DamageGripStrength(v.playerStaminaDrainMult * dt * hard, onlyToGrabbingHands: true);
                    CL_CameraControl.Shake(0.05f * dt);
                }
                else lp.AddGripStrength(v.playerStaminaRecoveryMult * dt);
                CL_UIManager.instance?.SetVignetteTarget("bloodied", 0.8f);
                CL_UIManager.instance?.SetVignetteTarget("fade", 0.5f);
                CL_UIManager.instance?.SetVignetteTarget("hurt", 0.5f);

                if (Time.unscaledTime >= _nextReport)
                {
                    _nextReport = Time.unscaledTime + 0.1f;
                    Net.Send(new VentVictimMsg { Id = Id, Hanging = lp.IsHanging() }, Target.ToPeer(Authority), Delivery.Unreliable);
                }
                if (fromBody < 2f)
                {
                    // dragged into the vent: vanilla DropTarget + Kill(objectType) on the victim
                    VictimKills++;
                    CtLog.Info($"[Entities] vent {name}: local player dragged into the vent");
                    EndVictim(true);
                    lp.Kill(v.objectType);
                }
            }
            catch (Exception e) { CtLog.Debug($"[Entities] vent victim update {name}: {e.Message}"); }
        }

        /// <summary>Undo the victim effects (vanilla DropTarget's local-player branch).</summary>
        private void EndVictim(bool animateSprite)
        {
            if (!_victim) return;
            _victim = false;
            var v = _vent;
            var lp = ENT_Player.GetPlayer();
            try
            {
                if (lp != null)
                {
                    lp.SetGravity(true);
                    using (Net.Suppress()) lp.SetGrappled(false, v);
                    lp.SetGravityMult(1f);
                }
                CL_UIManager.instance?.SetVignetteTarget("bloodied", 0f);
                CL_UIManager.instance?.SetVignetteTarget("fade", 0f);
                CL_UIManager.instance?.SetVignetteTarget("hurt", 0f);
                if (v != null)
                {
                    if (v.handRenderer != null && !v.dead) v.handRenderer.SetActive(true);
                    if (animateSprite && v.isActiveAndEnabled && DropHandSpriteM != null && lp != null && lp.cam != null)
                        v.StartCoroutine((IEnumerator)DropHandSpriteM.Invoke(v, null));
                    else if (v.handSpriteRenderer != null) v.handSpriteRenderer.gameObject.SetActive(false);
                }
            }
            catch (Exception e) { CtLog.Debug($"[Entities] vent victim end {name}: {e.Message}"); }
            CtLog.Info($"[Entities] vent {name}: local player released");
        }

        /// <summary>
        /// Victim: vanilla released us locally (ClearGrapple from a teleport, blink eye, rewind... → ReleaseGrapple on
        /// the puppet): ask the host to let go.
        /// </summary>
        internal void RequestRelease()
        {
            if (!_victim || !IsRegistered) return;
            Net.Send(new VentReleaseMsg { Id = Id }, Target.ToPeer(Authority), Delivery.Reliable);
            VictimReleasesSent++;
            _releaseRequestedUntil = Time.time + 1f;
            EndVictim(false);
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

        protected override void OnPuppetModeChanged(bool puppet)
        {
            var v = _vent;
            if (v == null) return;
            var hrb = HandRigidbody(v);
            if (puppet)
            {
                if (hrb != null) { hrb.linearVelocity = Vector3.zero; hrb.isKinematic = true; }
                _shownGrab = NetConst.InvalidPeer;
                return;
            }
            EndVictim(false);
            if (hrb != null) hrb.isKinematic = false;
        }

        // ---------------------------------------------------------------- host bookkeeping

        protected override void Update()
        {
            base.Update();
            if (_vent == null || !Net.Active || !IsRegistered || !HasAuthority) return;
            byte victim = GrabbedPeer;
            if (victim == _lastVictim) return;
            if (victim != NetConst.InvalidPeer)
                CtLog.Info($"[Entities] vent {name}: arm grabbed #{victim}{(victim == Net.LocalPeer ? " (local player)" : " (effects on their machine)")}");
            else
                CtLog.Info($"[Entities] vent {name}: arm let go of #{_lastVictim} (hand stamina {CurHandStamina(_vent):0.0})");
            _lastVictim = victim;
            VictimHanging = false;
        }

        internal string Describe()
        {
            var v = _vent;
            if (v == null) return "?";
            float handD = v.hand != null ? Vector3.Distance(v.hand.position, v.transform.position) : -1f;
            var lp = ENT_Player.GetPlayer();
            byte tgt = HasAuthority && v.target != null ? (AIPlayer.ForTransform(v.target)?.Peer ?? NetConst.InvalidPeer) : NetConst.InvalidPeer;
            return $"target={(tgt == NetConst.InvalidPeer ? "-" : "#" + tgt)} grab={(GrabbedPeer == NetConst.InvalidPeer ? "-" : "#" + GrabbedPeer)} " +
                   $"retreating={(HasAuthority ? Retreating(v) : _repRetreating)} hand {handD:0.0} m out, arms {(HasAuthority ? CountActive(Arms(v)) : _repArms.Count)}, " +
                   $"localGrappled={(lp != null && GrappledF(lp))} victimHere={_victim} | {VentBrain.Describe()}";
        }

        private static int CountActive(List<Transform> arms)
        {
            int n = 0;
            if (arms != null) foreach (var a in arms) if (a != null && a.gameObject.activeSelf) n++;
            return n;
        }
    }
}
