using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public sealed class RemotePlayerProxy : GameEntity
    {
        public byte OwnerPeer { get; private set; }
        public ushort CurrentLevel;
        public float ReplicatedVisibility = 1f;

        private CapsuleCollider _col;
        private Vector3 _pendingForce, _forceBeforeBlock, _carriedForce;
        private bool _attacked;
        private string _pendingForceSource = "";
        private Vector3 _pendingTongue;
        private int _maxVelSendsThisFrame;
        private int _ownHitFrame = -1, _blockedFrame = -1;
        private float _nextForceSend;
        private const float ForceSendInterval = 1f / 60f;

        public static RemotePlayerProxy Create(byte owner, string name)
        {
            var go = new GameObject("CT_RemotePlayerProxy_" + owner + "_" + name);
            go.SetActive(false);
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

            curBuffs = new EntityBuff();
            curBuffs.Initialize();
            curBuffs.gameEntity = this;

            objectType = "player";
            entityPrefabID = "ct_remote_player";
            canSave = false;
            damageable = true;
            canCatchFire = false;
            skewerable = false;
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

        public void IgnoreLocalPlayerCollision()
        {
            var local = ENT_Player.playerObject;
            if (local == null || _col == null || _col.isTrigger) return;
            foreach (var c in local.GetComponentsInChildren<Collider>(true))
                if (c != null) Physics.IgnoreCollision(_col, c, true);
        }


        public override void Start()
        {
            if (curBuffs == null)
            {
                curBuffs = new EntityBuff();
                curBuffs.Initialize();
                curBuffs.gameEntity = this;
            }
        }

        public override void Update()
        {
            if (curBuffs?.currentBuffs != null && curBuffs.currentBuffs.Count > 0)
            {
                foreach (var b in curBuffs.currentBuffs)
                {
                    if (b == null) continue;
                    string json = null;
                    try { json = JsonUtility.ToJson(b); } catch { }
                    if (!string.IsNullOrEmpty(json)) ForwardHost(new ProxyBuffMsg { Json = json });
                }
                curBuffs.currentBuffs.Clear();
            }
        }

        private void LateUpdate()
        {
            _maxVelSendsThisFrame = 0;
            if (_blockedFrame == Time.frameCount) _pendingForce = _forceBeforeBlock;
            if (_attacked) _pendingForce = Vector3.LerpUnclamped(_carriedForce, _pendingForce, Pvp.Knockback);
            _attacked = false;
            _carriedForce = _pendingForce;
            if (Time.unscaledTime < _nextForceSend) return;
            if (_pendingForce != Vector3.zero || _pendingTongue != Vector3.zero) _nextForceSend = Time.unscaledTime + ForceSendInterval;
            if (_pendingForce != Vector3.zero)
            {
                if (MayForward()) Forward(new ProxyForceMsg { Kind = ProxyForceKind.AddForce, Force = _pendingForce, Source = _pendingForceSource ?? "" });
                _pendingForce = _carriedForce = Vector3.zero;
            }
            if (_pendingTongue != Vector3.zero)
            {
                if (MayForward()) Forward(new ProxyForceMsg { Kind = ProxyForceKind.TonguePull, Force = _pendingTongue, Source = "" });
                _pendingTongue = Vector3.zero;
            }
        }

        public override float GetVisibility() => sightVisibility * Mathf.Clamp01(ReplicatedVisibility);

        public override bool IsDead() => dead;


        private void Forward<T>(in T msg) where T : struct, INetMessage
        {
            if (!Net.Active || OwnerPeer == Net.LocalPeer) return;
            Net.Send(in msg, Target.ToPeer(OwnerPeer), Delivery.Reliable);
        }

        private void ForwardHost<T>(in T msg) where T : struct, INetMessage
        {
            if (Net.IsHost) Forward(in msg);
        }

        private bool MayForward(Damageable.DamageInfo info = null)
        {
            if (!Net.Active) return false;
            if (Net.IsHost || Game.Entities.Explosions.ForwardingOwned) return true;
            var lp = ENT_Player.GetPlayer();
            if (info != null && lp != null && info.sourceEntity != null && info.sourceEntity == (GameEntity)lp) { _ownHitFrame = Time.frameCount; return true; }
            return _ownHitFrame == Time.frameCount;
        }

        public override bool Damage(Damageable.DamageInfo info)
        {
            if (info == null || dead || !damageable || !isActiveAndEnabled) return false;
            bool attack = Pvp.IsAttack(info);
            if (attack && !Pvp.On)
            {
                if (_blockedFrame != Time.frameCount) _forceBeforeBlock = _pendingForce;
                _blockedFrame = Time.frameCount;
                Pvp.Blocked++;
                return false;
            }
            if (attack) { _ownHitFrame = Time.frameCount; _attacked = true; }
            if (!MayForward(info)) { _OnDamage?.Invoke(info); return false; }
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
                PlayerAttack = attack,
            };
            if (m.HasPosition) m.Position = LevelSpace.ToLocal(CurrentLevel, info.position);
            if (info.sourceEntity != null)
            {
                var no = info.sourceEntity.GetComponent<NetObject>();
                if (no != null && no.IsRegistered) m.Source = no.Id;
            }
            Forward(m);
            if (attack)
            {
                Pvp.Sent++;
                CtLog.Info($"[Players] pvp: hit player {OwnerPeer} for {info.amount:0.##} ({info.type})");
            }
            _OnDamage?.Invoke(info);
            return false;
        }

        public override void Kill(string type = "", Damageable.DamageInfo damageInfo = null)
        {
            if (dead || !isActiveAndEnabled) return;
            ForwardHost(new ProxyKillMsg { Type = type ?? "" });
        }

        public override void AddForce(Vector3 v, string source = "")
        {
            if (!isActiveAndEnabled) return;
            _pendingForce += v;
            if (!string.IsNullOrEmpty(source)) _pendingForceSource = source;
        }

        public override void AddForce(Vector3 v, float maxVel, string source = "", float maxVelScale = 0f)
        {
            if (_maxVelSendsThisFrame++ > 8 || !MayForward()) return;
            Forward(new ProxyForceMsg { Kind = ProxyForceKind.AddForceMaxVel, Force = v, MaxVel = maxVel, MaxVelScale = maxVelScale, Source = source ?? "" });
        }

        public override void AddForceAtPosition(Vector3 v, Vector3 p, string source = "") => AddForce(v, source);

        public override void TonguePull(Vector3 v) { if (isActiveAndEnabled) _pendingTongue += v; }

        public override void SetForce(Vector3 v)
        {
            if (MayForward()) Forward(new ProxyForceMsg { Kind = ProxyForceKind.SetForce, Force = v, Source = "" });
        }

        internal void ClampToAxis(Vector3 axis)
        {
            if (isActiveAndEnabled && MayForward()) Forward(new ProxyForceMsg { Kind = ProxyForceKind.ClampToAxis, Force = axis, Source = "" });
        }

        public override void AddAcceleration(Vector3 v)
        {
            if (MayForward()) Forward(new ProxyForceMsg { Kind = ProxyForceKind.Acceleration, Force = v, Source = "" });
        }

        public override void SetGrappled(bool b, AIGameEntity.Grappler grappler = null)
        {
            bool before = PlayerAccess.EntityGrappled(this);
            base.SetGrappled(b, grappler);
            bool after = PlayerAccess.EntityGrappled(this);
            if (before != after || b) ForwardHost(new ProxyGrappleMsg { Grappled = after });
        }

        public override void AddEffect(string effect, float amount)
        {
            if (string.IsNullOrEmpty(effect) || amount <= 0f || _blockedFrame == Time.frameCount || !MayForward()) return;
            Forward(new ProxyEffectMsg { Effect = effect, Amount = amount });
        }

        public override void Teleport(Vector3 pos) {  }
        public override void Teleport(Vector3 pos, Quaternion rot, bool keepVelocity = false) { }
        public override void OffsetEntity(float amount) {  }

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
