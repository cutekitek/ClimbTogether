using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Stand-in for a remote player that the local game (denizens, projectiles, hazards) can target and hit.
    ///
    /// How denizens find it (verified in DarkMachine.AI.AITargetComponent.CheckForTarget + AISightComponent.CanSeeTarget):
    /// <c>Physics.OverlapSphereNonAlloc(pos, r, buf, targetScanMask)</c> → the collider's GameObject must carry an
    /// <c>ObjectTagger</c> with a tag in <c>targetScanTags</c> (and none of <c>targetIgnoreTags</c>, not "Dead"), a
    /// <c>GameEntity</c> on the same object (not dead), and the sight raycast (<c>sightMask</c>) toward
    /// <c>transform.position</c> must hit this collider. So the proxy copies the local ENT_Player's layer and
    /// ObjectTagger tags (both come from the player prefab, not from code) and has a capsule whose volume contains
    /// its pivot.
    ///
    /// Collider choice: a trigger capsule when <c>Physics.queriesHitTriggers</c> is on (Unity default) — overlap and sight
    /// queries see it, the local CharacterController never collides with it, props don't bounce off it, and static
    /// level triggers get no OnTrigger events from it (no Rigidbody). If the game turned queriesHitTriggers off, a solid
    /// capsule is used instead and Physics.IgnoreCollision keeps it from blocking the local player's controller.
    ///
    /// Everything applied to it (Damage, AddForce, TonguePull, SetGrappled, AddEffect, buffs, Kill) is forwarded to the
    /// owning peer, which applies it to its real ENT_Player. The proxy itself never takes damage, burns, or dies locally.
    /// It is never assigned to ENT_Player.playerObject and contains no script that calls ENT_Player.GetPlayer().
    /// </summary>
    public sealed class RemotePlayerProxy : GameEntity
    {
        public byte OwnerPeer { get; private set; }
        public ushort CurrentLevel;
        public float ReplicatedVisibility = 1f;

        private CapsuleCollider _col;
        private Vector3 _pendingForce;
        private string _pendingForceSource = "";
        private Vector3 _pendingTongue;
        private int _maxVelSendsThisFrame;

        public static RemotePlayerProxy Create(byte owner, string name)
        {
            var go = new GameObject("CT_RemotePlayerProxy_" + owner + "_" + name);
            go.SetActive(false); // configure before OnEnable/Start
            var tagger = go.AddComponent<ObjectTagger>();
            tagger.tags = new List<string>();
            var proxy = go.AddComponent<RemotePlayerProxy>();
            proxy.OwnerPeer = owner;
            proxy.Configure(tagger);
            go.SetActive(true);
            return proxy;
        }

        private void Configure(ObjectTagger tagger)
        {
            var local = ENT_Player.playerObject;
            // Tags: same as the player prefab (minus transient ones), plus "Replaced" so replacement scopes never swap us.
            if (local != null)
            {
                var lt = local.GetComponent<ObjectTagger>();
                if (lt != null && lt.tags != null)
                    foreach (var t in lt.tags)
                        if (t != "Dead" && !tagger.tags.Contains(t)) tagger.tags.Add(t);
                gameObject.layer = local.gameObject.layer;
            }
            else
            {
                int layer = LayerMask.NameToLayer("Player");
                if (layer >= 0) gameObject.layer = layer;
            }
            if (!tagger.tags.Contains("Player")) tagger.tags.Add("Player");
            if (!tagger.tags.Contains("Replaced")) tagger.tags.Add("Replaced");

            // AI reads target.curBuffs (e.g. "massResist") possibly before our Start runs.
            curBuffs = new EntityBuff();
            curBuffs.Initialize();
            curBuffs.gameEntity = this;

            objectType = "player";
            entityPrefabID = "ct_remote_player";
            canSave = false;
            damageable = true;
            canCatchFire = false;
            maxHealth = 100f; health = 100f;
            sightVisibility = 1f;
            hitParticle = "";

            _col = gameObject.AddComponent<CapsuleCollider>();
            float h = 1.8f, r = 0.3f; Vector3 c = Vector3.zero;
            if (local != null && local.cCon != null) { h = local.cCon.height; r = local.cCon.radius; c = local.cCon.center; }
            _col.height = h; _col.radius = Mathf.Max(0.25f, r); _col.center = c; _col.direction = 1;
            _col.isTrigger = Physics.queriesHitTriggers;
            IgnoreLocalPlayerCollision();
        }

        /// <summary>Re-run when the local player (re)spawns (scene reload).</summary>
        public void IgnoreLocalPlayerCollision()
        {
            var local = ENT_Player.playerObject;
            if (local == null || _col == null || _col.isTrigger) return;
            foreach (var c in local.GetComponentsInChildren<Collider>(true))
                if (c != null) Physics.IgnoreCollision(_col, c, true);
        }

        // ---------------- lifecycle: keep the GameEntity bookkeeping, skip all simulation ----------------

        public override void Start()
        {
            // Deliberately not base.Start(): no CL_GameTracker spawn event, no gameEntityOnStart callbacks, no replacement.
            if (curBuffs == null)
            {
                curBuffs = new EntityBuff();
                curBuffs.Initialize();
                curBuffs.gameEntity = this;
            }
        }

        public override void Update()
        {
            // Not base.Update(): no fire ticks (they would forward damage the owner already takes), no water checks.
            // Buffs added to us (non-virtual GameEntity.Buff/AddNewBuff) are forwarded and dropped here.
            if (curBuffs?.currentBuffs != null && curBuffs.currentBuffs.Count > 0)
            {
                foreach (var b in curBuffs.currentBuffs)
                {
                    if (b == null) continue;
                    string json = null;
                    try { json = JsonUtility.ToJson(b); } catch { }
                    if (!string.IsNullOrEmpty(json)) Forward(new ProxyBuffMsg { Json = json });
                }
                curBuffs.currentBuffs.Clear();
            }
        }

        private void LateUpdate()
        {
            if (_pendingForce != Vector3.zero)
            {
                Forward(new ProxyForceMsg { Kind = ProxyForceKind.AddForce, Force = _pendingForce, Source = _pendingForceSource ?? "" });
                _pendingForce = Vector3.zero;
            }
            if (_pendingTongue != Vector3.zero)
            {
                Forward(new ProxyForceMsg { Kind = ProxyForceKind.TonguePull, Force = _pendingTongue, Source = "" });
                _pendingTongue = Vector3.zero;
            }
            _maxVelSendsThisFrame = 0;
        }

        public override float GetVisibility() => sightVisibility * Mathf.Clamp01(ReplicatedVisibility);

        public override bool IsDead() => dead;

        // ---------------- forwarding ----------------

        private void Forward<T>(in T msg) where T : struct, INetMessage
        {
            if (!Net.Active || OwnerPeer == Net.LocalPeer) return;
            Net.Send(in msg, Target.ToPeer(OwnerPeer), Delivery.Reliable);
        }

        public override bool Damage(Damageable.DamageInfo info)
        {
            if (info == null || dead || !damageable) return false;
            var m = new ProxyHitMsg
            {
                Amount = info.amount,
                Type = info.type ?? "",
                Tags = info.tags,
                Level = CurrentLevel,
                HasPosition = info.position != Vector3.zero,
                Force = info.force,
                Direction = info.direction,
                Intensity = info.intensity,
                IsLight = info.isLight,
                Fire = info.hitEffects?.fire ?? 0f,
                Shock = info.hitEffects?.shock ?? 0f,
                Wet = info.hitEffects?.wet ?? 0f,
                Source = NetId.None,
            };
            if (m.HasPosition) m.Position = LevelSpace.ToLocal(CurrentLevel, info.position);
            if (info.sourceEntity != null)
            {
                var no = info.sourceEntity.GetComponent<NetObject>();
                if (no != null && no.IsRegistered) m.Source = no.Id;
            }
            Forward(m);
            _OnDamage?.Invoke(info);
            // The owner decides whether this was lethal; we can't know (buffs, godmode, perks are theirs).
            return false;
        }

        public override void Kill(string type = "", Damageable.DamageInfo damageInfo = null)
        {
            if (dead) return;
            Forward(new ProxyKillMsg { Type = type ?? "" });
        }

        public override void AddForce(Vector3 v, string source = "")
        {
            _pendingForce += v;
            if (!string.IsNullOrEmpty(source)) _pendingForceSource = source;
        }

        public override void AddForce(Vector3 v, float maxVel, string source = "", float maxVelScale = 0f)
        {
            if (_maxVelSendsThisFrame++ > 8) return;
            Forward(new ProxyForceMsg { Kind = ProxyForceKind.AddForceMaxVel, Force = v, MaxVel = maxVel, MaxVelScale = maxVelScale, Source = source ?? "" });
        }

        public override void AddForceAtPosition(Vector3 v, Vector3 p, string source = "") => AddForce(v, source);

        public override void TonguePull(Vector3 v) { _pendingTongue += v; }

        public override void SetForce(Vector3 v)
        {
            Forward(new ProxyForceMsg { Kind = ProxyForceKind.SetForce, Force = v, Source = "" });
        }

        public override void AddAcceleration(Vector3 v)
        {
            Forward(new ProxyForceMsg { Kind = ProxyForceKind.Acceleration, Force = v, Source = "" });
        }

        public override void SetGrappled(bool b, AIGameEntity.Grappler grappler = null)
        {
            bool before = GameAccess.EntityGrappled(this);
            base.SetGrappled(b, grappler); // keep local grappler bookkeeping for the AI that grabbed us
            bool after = GameAccess.EntityGrappled(this);
            if (before != after || b) Forward(new ProxyGrappleMsg { Grappled = after });
        }

        public override void AddEffect(string effect, float amount)
        {
            if (string.IsNullOrEmpty(effect) || amount <= 0f) return;
            Forward(new ProxyEffectMsg { Effect = effect, Amount = amount });
        }

        public override void Teleport(Vector3 pos) { /* position is driven by the owner's pose stream */ }
        public override void Teleport(Vector3 pos, Quaternion rot, bool keepVelocity = false) { }
        public override void OffsetEntity(float amount) { /* re-placed from level-local state every frame */ }

        /// <summary>Set by the Players module from replicated state.</summary>
        public void SetDead(bool isDead)
        {
            if (dead == isDead) return;
            dead = isDead;
            var tg = GetTagger();
            if (tg != null) { if (isDead) tg.AddTag("Dead"); else tg.RemoveTag("Dead"); }
            if (isDead) ClearGrapple();
        }
    }
}
