using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using TongueState = Barnacle_Tongue_Core.TongueState;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// DEN_Barnacle. The host runs the tongues (reach, latch, grab, pull, bite). Puppets skip DEN_Barnacle.LateUpdate
    /// (so Barnacle_Tongue_Basic.Update never runs there) and are drawn entirely from replicated per-tongue state:
    /// AI state, latched flag, tongue / visual object active flags, reach point (barnacle-local, so it never depends on
    /// which level a floor hit lies in), grabbed player, slack and wiggle. Before the first state arrives (or for a
    /// barnacle the host does not know) the tongues are drawn retracted instead of keeping the prefab's authored pose.
    /// <para>When the replicated grab is the local player, the puppet barnacle is also registered as a grappler on the
    /// real ENT_Player, so vanilla grapple info applies and vanilla self-release paths (ClearGrapple from teleports,
    /// blink eye, spear shots, rewind...) reach DEN_Barnacle.ReleaseGrapple, which is forwarded to the host.</para>
    /// </summary>
    public class BarnacleNet : EntityNet
    {
        internal static readonly AccessTools.FieldRef<Barnacle_Tongue_Basic, Vector3> ReachPoint = AccessTools.FieldRefAccess<Barnacle_Tongue_Basic, Vector3>("reachPoint");
        internal static readonly AccessTools.FieldRef<Barnacle_Tongue_Basic, GameEntity> Grabbed = AccessTools.FieldRefAccess<Barnacle_Tongue_Basic, GameEntity>("grabbedEntity");
        private static readonly AccessTools.FieldRef<Barnacle_Tongue_Basic, Transform> VisualObject = AccessTools.FieldRefAccess<Barnacle_Tongue_Basic, Transform>("visualObject");
        private static readonly AccessTools.FieldRef<Barnacle_Tongue_Basic, Material> TongueMaterial = AccessTools.FieldRefAccess<Barnacle_Tongue_Basic, Material>("tongueMaterial");
        private static readonly AccessTools.FieldRef<Barnacle_Tongue_Basic, TongueState> StateF = AccessTools.FieldRefAccess<Barnacle_Tongue_Basic, TongueState>("state");
        private static readonly AccessTools.FieldRef<Barnacle_Tongue_Basic, bool> HasLatchedF = AccessTools.FieldRefAccess<Barnacle_Tongue_Basic, bool>("hasLatched");
        private static readonly AccessTools.FieldRef<Barnacle_Tongue_Basic, float> SlackF = AccessTools.FieldRefAccess<Barnacle_Tongue_Basic, float>("tongueSlack");
        private static readonly AccessTools.FieldRef<Barnacle_Tongue_Basic, CL_Handhold> HandholdF = AccessTools.FieldRefAccess<Barnacle_Tongue_Basic, CL_Handhold>("tongueHandhold");

        private static readonly int WiggleId = Shader.PropertyToID("_Wiggle");
        private static readonly int LengthId = Shader.PropertyToID("_Length");
        private static readonly int SlackId = Shader.PropertyToID("_Slack");

        private static readonly List<BarnacleNet> _all = new List<BarnacleNet>();
        internal static IReadOnlyList<BarnacleNet> AllBarnacles => _all;

        private const int MaxTongues = 8;
        private DEN_Barnacle _barnacle;
        private List<Barnacle_Tongue_Basic> _tongues;

        private struct Rep
        {
            public TongueState State;
            public bool TongueActive, VisualActive, Latched;
            public Vector3 Reach; // barnacle-local
            public byte Grab;
            public float Slack, Wiggle;
        }

        private readonly Rep[] _rep = new Rep[MaxTongues];
        private readonly bool[] _drawn = new bool[MaxTongues];
        private int _repCount;
        private bool _hasRep;

        /// <summary>Puppet side: this barnacle is registered as a grappler on the local ENT_Player.</summary>
        internal bool GrabbingLocal { get; private set; }
        private float _releaseRequestedUntil;

        public override float SendRateHz => 12f;
        /// <summary>Tongues are long and visible from far away: keep them updated further out than walkers.</summary>
        public override float RelevanceRadius => 250f;

        internal DEN_Barnacle Barnacle => _barnacle;
        internal List<Barnacle_Tongue_Basic> Tongues => _tongues;

        protected override void OnBind()
        {
            _barnacle = Entity as DEN_Barnacle;
            _tongues = (_barnacle != null ? _barnacle.tongueInterface as Barnacle_Tongue_Interface_Module_Basic : null)?.tongues;
            if (!_all.Contains(this)) _all.Add(this);
        }

        protected override void OnDestroy()
        {
            _all.Remove(this);
            SetLocalGrapple(false);
            base.OnDestroy();
        }

        protected override void OnPuppetModeChanged(bool puppet)
        {
            if (!puppet) SetLocalGrapple(false);
        }

        /// <summary>
        /// The tongue's damage parts. Vanilla fills tongueDamage in Barnacle_Tongue_Basic.Initialize (falling back to
        /// the visual child's UT_Damage); on a puppet that never initialized the list can be empty, so resolve the
        /// same fallback here.
        /// </summary>
        internal static List<UT_Damage> Parts(Barnacle_Tongue_Basic t)
        {
            if (t == null) return null;
            if (t.tongueDamage != null && t.tongueDamage.Count > 0 && t.tongueDamage[0] != null) return t.tongueDamage;
            if (t.tongue == null || t.tongue.childCount == 0) return t.tongueDamage;
            var d = t.tongue.GetChild(0).GetComponent<UT_Damage>();
            if (d == null) return t.tongueDamage;
            t.tongueDamage = new List<UT_Damage> { d };
            return t.tongueDamage;
        }

        /// <summary>(tongue index, damage part index) of a tongue UT_Damage of this barnacle.</summary>
        internal bool TryIndex(UT_Damage d, out int tongue, out int part)
        {
            tongue = part = -1;
            if (_tongues == null || d == null) return false;
            for (int i = 0; i < _tongues.Count && i < MaxTongues; i++)
            {
                var list = Parts(_tongues[i]);
                if (list == null) continue;
                int k = list.IndexOf(d);
                if (k < 0) continue;
                tongue = i; part = k;
                return true;
            }
            return false;
        }

        /// <summary>Host: does any tongue hold <paramref name="e"/>?</summary>
        internal bool Holds(GameEntity e)
        {
            if (_tongues == null || e == null) return false;
            foreach (var t in _tongues) if (t != null && Grabbed(t) == e) return true;
            return false;
        }

        // ---------------------------------------------------------------- authority

        protected override void WriteExtra(BitWriter w)
        {
            int n = _tongues == null ? 0 : Mathf.Min(_tongues.Count, MaxTongues);
            w.WriteBits((uint)n, 4);
            var root = Entity != null ? Entity.transform : transform;
            for (int i = 0; i < n; i++)
            {
                var t = _tongues[i];
                var vis = t != null ? VisualObject(t) : null;
                bool ok = t != null && t.tongue != null;
                w.WriteBool(ok);
                if (!ok) continue;
                w.WriteBits((uint)StateF(t) & 3u, 2);
                w.WriteBool(t.tongue.gameObject.activeSelf);
                w.WriteBool(vis == null || vis.gameObject.activeSelf);
                w.WriteBool(HasLatchedF(t));
                w.WritePos(Quantize(root.InverseTransformPoint(ReachPoint(t)), 0.02f));
                w.WriteByte(AIPlayer.PeerOf(Grabbed(t)));
                w.WriteHalf(Mathf.Round(SlackF(t) * 20f) / 20f);
                float wiggle = 0f;
                var mat = TongueMaterial(t);
                if (mat != null) { try { wiggle = mat.GetFloat(WiggleId); } catch { } }
                w.WriteHalf(Mathf.Round(wiggle * 100f) / 100f);
            }
        }

        // ---------------------------------------------------------------- receiver

        protected override void ReadExtra(BitReader r, double time)
        {
            int n = (int)r.ReadBits(4);
            if (n > MaxTongues) n = 0;
            for (int i = 0; i < n; i++)
            {
                if (!r.ReadBool()) { _rep[i].TongueActive = false; continue; }
                _rep[i].State = (TongueState)r.ReadBits(2);
                _rep[i].TongueActive = r.ReadBool();
                _rep[i].VisualActive = r.ReadBool();
                _rep[i].Latched = r.ReadBool();
                _rep[i].Reach = r.ReadPos();
                _rep[i].Grab = r.ReadByte();
                _rep[i].Slack = r.ReadHalf();
                _rep[i].Wiggle = r.ReadHalf();
            }
            if (r.Overflow) return;
            _repCount = n;
            _hasRep = true;
        }

        protected override void PuppetUpdate()
        {
            if (_tongues == null || Entity == null) return;
            var lp = ENT_Player.GetPlayer();
            bool localUsable = lp != null && !lp.dead && lp.cCon != null && !Spectator.Active;
            bool grabsLocal = false;
            var root = Entity.transform;
            float dt = Time.deltaTime;
            int n = Mathf.Min(_tongues.Count, MaxTongues);
            for (int i = 0; i < n; i++)
            {
                var t = _tongues[i];
                if (t == null || t.tongue == null) continue;
                bool has = _hasRep && i < _repCount;
                var rep = has ? _rep[i] : default;
                var vis = VisualObject(t);

                if (has)
                {
                    SetActive(t.tongue.gameObject, rep.TongueActive);
                    if (vis != null) SetActive(vis.gameObject, rep.VisualActive);
                }
                else if (t.hideWhenRetracted) SetActive(t.tongue.gameObject, false);
                if (vis == null || !t.tongue.gameObject.activeInHierarchy) { _drawn[i] = false; continue; }

                TongueState state = has ? rep.State : TongueState.searching;
                byte grab = has && state == TongueState.grabbing ? rep.Grab : NetConst.InvalidPeer;
                bool onLocal = grab != NetConst.InvalidPeer && grab == Net.LocalPeer && localUsable;
                if (onLocal && !Entity.dead) grabsLocal = true;

                Vector3 target;
                if (onLocal) target = lp.cCon.ClosestPoint(vis.position);
                else if (has) target = root.TransformPoint(rep.Reach);
                else target = t.tongue.position;

                ref Vector3 reach = ref ReachPoint(t);
                if (!_drawn[i] || (reach - target).sqrMagnitude > 400f || onLocal) reach = target;
                else reach = Vector3.Lerp(reach, target, Mathf.Clamp01(dt * 15f));
                _drawn[i] = true;

                StateF(t) = state;
                HasLatchedF(t) = has && rep.Latched;

                Vector3 d = reach - vis.position;
                if (d != Vector3.zero) vis.rotation = Quaternion.LookRotation(d);
                vis.localScale = new Vector3(1f, 1f, d.magnitude);
                float slack = has ? rep.Slack : Mathf.Lerp(SlackF(t), 0f, dt);
                SlackF(t) = slack;
                var mat = TongueMaterial(t);
                if (mat != null)
                {
                    mat.SetFloat(LengthId, vis.localScale.z);
                    mat.SetFloat(SlackId, slack);
                    mat.SetFloat(WiggleId, has ? rep.Wiggle : 0f);
                }

                // vanilla handhold rules: reaching = climbable; grabbing = no climbing/jumping past the barnacle
                var hh = HandholdF(t);
                if (hh != null)
                {
                    if (state == TongueState.reaching) hh.climbMult = 1f;
                    else if (state == TongueState.grabbing)
                    {
                        float gy = onLocal ? lp.transform.position.y : (PlayerRegistry.Get(grab)?.Position.y ?? reach.y);
                        bool above = gy > t.tongue.position.y;
                        hh.climbMult = above ? 0f : 1f;
                        hh.jumpMult = above ? 0f : 1f;
                    }
                }
            }

            if (Time.time < _releaseRequestedUntil) grabsLocal = false;
            SetLocalGrapple(grabsLocal);
        }

        private static void SetActive(GameObject go, bool b) { if (go != null && go.activeSelf != b) go.SetActive(b); }

        /// <summary>Puppet: (un)register this barnacle as a grappler of the local player.</summary>
        private void SetLocalGrapple(bool on)
        {
            if (on == GrabbingLocal) return;
            GrabbingLocal = on;
            var lp = ENT_Player.GetPlayer();
            if (lp != null && _barnacle != null)
            {
                try { using (Net.Suppress()) lp.SetGrappled(on, _barnacle); }
                catch (Exception e) { CtLog.Debug("[Entities] barnacle local grapple: " + e.Message); }
            }
            if (!on) BarnacleSync.NoteLocalRelease();
            CtLog.Debug($"[Entities] barnacle {name}: local player {(on ? "grabbed" : "released")}");
        }

        /// <summary>Puppet: the local player asked to be released (vanilla ClearGrapple). Forward to the authority.</summary>
        internal void RequestRelease()
        {
            if (!GrabbingLocal || !IsRegistered) return;
            Net.Send(new TongueReleaseMsg { Id = Id }, Target.ToPeer(Authority), Delivery.Reliable);
            BarnacleSync.ReleasesSent++;
            _releaseRequestedUntil = Time.time + 1f;
            SetLocalGrapple(false);
        }
    }

    /// <summary>Tongue hits / releases across peers and the local grapple watchdog.</summary>
    public static class BarnacleSync
    {
        public static int HitsSent, HitsApplied, HitsRejected, ReleasesSent, ReleasesApplied, WatchdogClears;

        private static readonly AccessTools.FieldRef<GameEntity, bool> GrappledF = AccessTools.FieldRefAccess<GameEntity, bool>("grappled");
        private static readonly FieldInfo GrapplersF = AccessTools.Field(typeof(GameEntity), "grapplers");
        private static float _watchUntil;

        internal static void NoteLocalRelease() { _watchUntil = Time.time + 2f; }

        /// <summary>Barnacle + tongue/part indices owning a tongue UT_Damage, or null.</summary>
        internal static BarnacleNet FindTongue(UT_Damage d, out int tongue, out int part)
        {
            tongue = part = -1;
            if (d == null) return null;
            var b = d.GetComponentInParent<DEN_Barnacle>();
            if (b != null && EntityNet.Of(b) is BarnacleNet bn && bn.TryIndex(d, out tongue, out part)) return bn;
            var all = BarnacleNet.AllBarnacles;
            for (int i = 0; i < all.Count; i++)
                if (all[i] != null && all[i].TryIndex(d, out tongue, out part)) return all[i];
            return null;
        }

        /// <summary>
        /// UT_Damage.Damage prefix body. On a puppet barnacle's tongue the local hit never applies (the tongue is drawn
        /// from host state); the local player's hit is forwarded to the authority instead. True = run vanilla.
        /// </summary>
        internal static bool OnTongueDamage(UT_Damage d, Damageable.DamageInfo info, ref bool result)
        {
            var net = FindTongue(d, out int ti, out int pi);
            if (net == null || !net.IsPuppetNow) return true;
            result = false;
            if (info == null || !net.IsRegistered) return false;
            var lp = ENT_Player.GetPlayer();
            bool own = lp != null && info.sourceEntity != null && info.sourceEntity == (GameEntity)lp;
            if (!own && !Explosions.ForwardingOwned) return false;
            Net.Send(new TongueHitMsg { Tongue = (byte)ti, Part = (byte)pi, Hit = DamageWire.From(net.Id, -1, info) },
                Target.ToPeer(net.Authority), Delivery.Reliable);
            HitsSent++;
            try
            {
                if (!string.IsNullOrEmpty(d.hitParticle))
                    FXManager.PlayParticle(d.hitParticle, info.position, Mathf.Clamp(Mathf.CeilToInt(25f * info.amount * d.hitParticleAmountMult), 1, 60));
                net.Barnacle?.clipHandler?.PlaySound("barnacle:hurt");
            }
            catch { }
            CtLog.Debug($"[Entities] tongue hit forwarded: {net.name} tongue {ti} part {pi} amount {info.amount:0.##}");
            return false;
        }

        internal static void OnTongueHitMsg(TongueHitMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!Replicator.TryGet(m.Hit.Id, out var o) || !(o is BarnacleNet net) || !net.HasAuthority || net.Tongues == null)
            { HitsRejected++; return; }
            var sender = PlayerRegistry.Get(ctx.Sender);
            if (sender == null || !sender.Alive) { HitsRejected++; return; }
            if (m.Tongue >= net.Tongues.Count || net.Tongues[m.Tongue] == null) { HitsRejected++; return; }
            var parts = BarnacleNet.Parts(net.Tongues[m.Tongue]);
            if (parts == null || m.Part >= parts.Count || parts[m.Part] == null) { HitsRejected++; return; }
            if (!(m.Hit.Amount >= 0f) || m.Hit.Amount > 500f) { HitsRejected++; return; }
            if (Vector3.Distance(sender.Position, net.transform.position) > EntityKills.MaxHitDistance)
            {
                HitsRejected++;
                CtLog.Debug($"[Entities] rejected tongue hit on {net.name} from #{ctx.Sender}: too far");
                return;
            }
            var info = DamageWire.ToInfo(m.Hit, sender.Entity);
            var part = parts[m.Part];
            if (info.position == Vector3.zero) info.position = part.transform.position;
            try
            {
                bool killed = part.Damage(info);
                HitsApplied++;
                CtLog.Debug($"[Entities] tongue hit from #{ctx.Sender} on {net.name} tongue {m.Tongue}: {info.amount:0.##} (health {part.health:0.##}{(killed ? ", released" : "")})");
            }
            catch (Exception e) { CtLog.Warn($"[Entities] applying tongue hit on {net.name}: {e.Message}"); }
        }

        internal static void OnReleaseMsg(TongueReleaseMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!Replicator.TryGet(m.Id, out var o) || !(o is BarnacleNet net) || !net.HasAuthority || net.Barnacle == null) return;
            var sender = PlayerRegistry.Get(ctx.Sender);
            if (sender == null || sender.Entity == null || !net.Holds(sender.Entity)) return;
            try
            {
                using (Net.Suppress()) net.Barnacle.ReleaseGrapple();
                ReleasesApplied++;
                CtLog.Info($"[Entities] {net.name} released #{ctx.Sender} on request (ClearGrapple on their machine)");
            }
            catch (Exception e) { CtLog.Warn($"[Entities] barnacle release for #{ctx.Sender}: {e.Message}"); }
        }

        /// <summary>
        /// Client, every frame for 2 s after a barnacle let go of the local player: a TonguePull forwarded from the
        /// host's proxy can arrive after the release and set ENT_Player.grappled again with no grappler behind it.
        /// </summary>
        internal static void Tick()
        {
            if (!Net.IsClient || Time.time > _watchUntil) return;
            var lp = ENT_Player.GetPlayer();
            if (lp == null || !GrappledF(lp)) return;
            var all = BarnacleNet.AllBarnacles;
            for (int i = 0; i < all.Count; i++) if (all[i] != null && all[i].GrabbingLocal) return;
            if (GrapplersF?.GetValue(lp) is ICollection c && c.Count > 0) return;
            using (Net.Suppress()) lp.SetGrappled(false, null);
            WatchdogClears++;
        }

        public static string Describe() =>
            $"tongue hits fwd {HitsSent} applied {HitsApplied} rejected {HitsRejected} | releases fwd {ReleasesSent} applied {ReleasesApplied} | watchdog {WatchdogClears}";
    }

    [HarmonyPatch]
    internal static class BarnaclePatches
    {
        /// <summary>Tongue hits on puppets: forward instead of applying (all other UT_Damage: untouched).</summary>
        [HarmonyPatch(typeof(UT_Damage), nameof(UT_Damage.Damage), new[] { typeof(Damageable.DamageInfo) })]
        [HarmonyPrefix]
        private static bool TongueDamagePrefix(UT_Damage __instance, Damageable.DamageInfo __0, ref bool __result)
        {
            if (!Net.Active || BarnacleNet.AllBarnacles.Count == 0) return true;
            return BarnacleSync.OnTongueDamage(__instance, __0, ref __result);
        }

        /// <summary>ReleaseGrapple on a puppet (ClearGrapple on the grabbed local player): ask the authority.</summary>
        [HarmonyPatch(typeof(DEN_Barnacle), nameof(DEN_Barnacle.ReleaseGrapple))]
        [HarmonyPrefix]
        private static bool ReleasePrefix(DEN_Barnacle __instance)
        {
            if (!Net.Active || !EntityNet.IsPuppet(__instance)) return true;
            if (!Net.Suppressed && EntityNet.Of(__instance) is BarnacleNet net) net.RequestRelease();
            return false;
        }
    }
}
