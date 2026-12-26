using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class LocalPlayerSync
    {
        public const float SendInterval = 1f / NetConst.TickRate;
        public const float KeyframeInterval = 1f;

        private static ENT_Player _subscribed;
        private static float _nextSend;
        private static float _lastSentAt = -100f;
        private static PoseState _lastSent;
        private static bool _hasLastSent, _settled;
        private static readonly BitWriter _cmpA = new BitWriter(128), _cmpB = new BitWriter(128);
        private static float _ascent;

        public static void ForceResend()
        {
            _hasLastSent = false;
            HeldItems.ForceResend();
            CharacterChoice.ForceResend();
            _nextSend = 0f;
        }

        public static void ResetRun() { _ascent = 0f; LocalCarrier.Reset(); ForceResend(); }

        public static int PosesSent;


        public static void UpdateRegistry()
        {
            byte me = Net.LocalPeer;
            var cur = PlayerRegistry.Local;
            if (cur != null && cur.Peer != me) { PlayerRegistry.Remove(cur.Peer); cur = null; }
            var e = cur ?? PlayerRegistry.GetOrAdd(me, true);

            var info = Net.Active ? Net.GetPeer(me) : null;
            string name = info?.Name;
            if (string.IsNullOrEmpty(name)) { try { name = CtConfig.EffectiveName; } catch { } }
            e.Name = string.IsNullOrEmpty(name) ? "Player" : name;

            var p = ENT_Player.playerObject;
            if (p == null)
            {
                e.TargetObject = null; e.Entity = null; e.Alive = false; e.InWorld = false;
                return;
            }
            e.TargetObject = p.gameObject;
            e.Entity = p;
            e.Alive = !Spectator.IsOutOfPlay(p);
            e.Position = p.transform.position;
            e.Level = World.ScriptedUnload.OwnLevel(LevelSpace.Locate(e.Position));
            e.InWorld = !Interact.Areas.IsAway(e);
            if (!p.dead)
            {
                float h = e.Position.y - LevelSpace.WorldOffset().y;
                if (h > _ascent) _ascent = h;
            }
            e.Ascent = _ascent;

            EnsureSubscribed(p);
        }


        private static void EnsureSubscribed(ENT_Player p)
        {
            if (_subscribed == p) return;
            if (_subscribed != null)
            {
                try { _subscribed._OnHandGrab -= OnHandGrab; _subscribed._OnHandRelease -= OnHandRelease; } catch { }
            }
            _subscribed = p;
            p._OnHandGrab += OnHandGrab;
            p._OnHandRelease += OnHandRelease;
            ForceResend();
        }

        private static void OnHandGrab(ENT_Player.Hand hand) => SendHandEvent(hand, true);
        private static void OnHandRelease(ENT_Player.Hand hand) => SendHandEvent(hand, false);

        private static void SendHandEvent(ENT_Player.Hand hand, bool grab)
        {
            if (!Net.Active || hand == null) return;
            try
            {
                Vector3 w = hand.GetHoldWorldPosition();
                ushort lvl = LevelSpace.ToLocal(w, out var local);
                var m = new HandEventMsg
                {
                    Hand = (byte)(hand.id == 1 ? 1 : 0),
                    Grab = grab,
                    Level = lvl,
                    LocalPos = local,
                };
                Net.Send(in m, Target.Others, Delivery.Reliable);
            }
            catch (Exception e) { CtLog.Debug("[Players] hand event: " + e.Message); }
        }


        public static void TickSend()
        {
            var p = ENT_Player.playerObject;
            if (!Net.Active || p == null) return;

            HeldItems.TickSend(p);
            CharacterChoice.TickSend();

            float now = Time.unscaledTime;
            if (now < _nextSend) return;
            _nextSend = Mathf.Max(_nextSend + SendInterval, now - SendInterval);

            var s = Sample(p);
            bool keyframe = !_hasLastSent || now - _lastSentAt >= KeyframeInterval;
            bool same = _hasLastSent && PoseState.SameEncoding(_cmpA, _cmpB, in s, in _lastSent);
            if (same && _settled && !keyframe) return;

            Net.Send(new PoseMsg { State = s }, Target.Others, Delivery.Unreliable);
            PosesSent++;
            _settled = same;
            _lastSent = s; _hasLastSent = true; _lastSentAt = now;
        }

        private static PoseState Sample(ENT_Player p)
        {
            var s = new PoseState();
            Vector3 pos = p.transform.position + PendingCarry(p);
            s.Level = World.ScriptedUnload.OwnLevel(LevelSpace.Locate(pos));
            s.Pos = LevelSpace.ToLocal(s.Level, pos);
            if (LocalCarrier.TryGet(p, out s.Carrier, out var carrier))
                s.CarrierPos = Quaternion.Inverse(carrier.rotation) * (pos - carrier.position);
            s.Yaw = p.transform.eulerAngles.y;
            float pitch = PlayerAccess.CamY(p);
            if (pitch > 180f) pitch -= 360f;
            s.Pitch = pitch;
            s.Vel = p.dead ? Vector3.zero : PlayerAccess.Velocity(p);
            s.Move = p.dead || p.IsLocked() ? Vector2.zero : PlayerAccess.LocalMove(p);
            var f = PoseFlags.None;
            if (p.IsCrouching()) f |= PoseFlags.Crouch;
            if (p.IsSprinting()) f |= PoseFlags.Sprint;
            if (p.IsSwimming()) f |= PoseFlags.Swim;
            if (p.IsGrounded(false)) f |= PoseFlags.Grounded;
            if (Spectator.IsOutOfPlay(p)) f |= PoseFlags.Dead;
            if (p.IsHanging()) f |= PoseFlags.Hanging;
            if (Spectator.Active) f |= PoseFlags.Spectating;
            if (p.IsLocked()) f |= PoseFlags.Locked;
            s.Flags = f;
            s.Health = p.maxHealth > 0f ? Mathf.Clamp01(p.health / p.maxHealth) : 0f;
            s.Visibility = Mathf.Clamp01(p.GetVisibility());
            s.Ascent = _ascent;
            if (p.hands != null && p.hands.Length >= 2)
            {
                s.H0 = SampleHand(p, p.hands[0], s.Level, s.Pos);
                s.H1 = SampleHand(p, p.hands[1], s.Level, s.Pos);
            }
            return s;
        }

        private static Vector3 PendingCarry(ENT_Player p)
        {
            var attached = p.GetSoftParent();
            return attached != null && attached.IsParented() ? attached.GetPositionDeltaWorldDifference() : Vector3.zero;
        }

        private static HandPose SampleHand(ENT_Player p, ENT_Player.Hand h, ushort level, Vector3 bodyLocal)
        {
            if (h == null) return default;
            var hp = new HandPose { State = (byte)h.interactState };
            try { hp.Grip = Mathf.Clamp01(h.GetGripStrengthPercent()); } catch { hp.Grip = 1f; }
            try { hp.RelPos = LevelSpace.ToLocal(level, h.GetHoldWorldPosition()) - bodyLocal; } catch { hp.RelPos = Vector3.zero; }
            if (float.IsNaN(hp.RelPos.x)) hp.RelPos = Vector3.zero;
            try
            {
                var hi = h.GetHandItem();
                Transform vis = hi != null ? hi.transform : h.handModel;
                var cam = p.cam != null ? p.cam.transform : null;
                if (vis != null && cam != null)
                {
                    Vector3 c = cam.InverseTransformPoint(vis.position);
                    if (c.z > 0.05f) hp.View = new Vector2(c.x / c.z, c.y / c.z);
                }
            }
            catch (Exception e) { CtLog.Debug("[Players] hand view sample: " + e.Message); }
            return hp;
        }


        private static bool CanApply(MessageContext ctx, out ENT_Player p)
        {
            p = ENT_Player.playerObject;
            return Net.Active && !ctx.IsLocal && !Spectator.IsOutOfPlay(p);
        }

        public static void OnProxyHit(ProxyHitMsg m, MessageContext ctx)
        {
            if (!CanApply(ctx, out var p)) return;
            if (m.PlayerAttack && !Pvp.On) { Pvp.Refused++; return; }
            if (!Finite.Ok(m.Amount) || m.Amount < 0f || m.Amount > 10000f) return;
            if (!Finite.Ok(m.Force) || !Finite.Ok(m.Direction) || (m.HasPosition && !Finite.Ok(m.Position))) return;
            var info = Damageable.DamageInfo.CreateDamageInfo(m.Amount, string.IsNullOrEmpty(m.Type) ? "" : m.Type);
            if (m.Tags != null) foreach (var t in m.Tags) if (!string.IsNullOrEmpty(t) && !info.tags.Contains(t)) info.tags.Add(t);
            if (m.HasPosition && LevelSpace.TryToWorld(m.Level, m.Position, out var wp)) info.position = wp;
            info.force = m.Force;
            info.direction = m.Direction;
            info.intensity = Finite.Ok(m.Intensity) ? m.Intensity : 1f;
            info.isLight = m.IsLight;
            float fire = Effect(m.Fire), shock = Effect(m.Shock), wet = Effect(m.Wet);
            if (fire > 0f || shock > 0f || wet > 0f)
                info.hitEffects = new GameEntity.EntityEffects { fire = fire, shock = shock, wet = wet };
            if (!m.Source.IsNone && Replicator.TryGet(m.Source, out var src) && src != null)
            {
                var ge = src.GetComponent<GameEntity>();
                if (ge != null) { info.sourceEntity = ge; if (!m.HasPosition) info.position = ge.transform.position; }
            }
            if (m.PlayerAttack)
            {
                var attacker = PlayerRegistry.Get(ctx.Sender)?.Entity;
                if (attacker != null) info.sourceEntity = attacker;
                Pvp.Taken++;
                CtLog.Info($"[Players] pvp: hit by player {ctx.Sender} for {m.Amount:0.##} ({m.Type}), health {p.health:0.##}");
            }
            bool fatal;
            using (Net.Suppress()) fatal = p.Damage(info);
            if (!fatal || p.dead || !KilledByCutscene(info.type)) return;
            CtLog.Info($"[Players] killed remotely ({info.type}) by a hit from peer {ctx.Sender}");
            p.Kill(info.type, info);
        }

        private static bool KilledByCutscene(string type) => type == "teeth" || type == "phage";

        private static float Effect(float v) => Finite.Ok(v) ? Mathf.Clamp(v, 0f, 60f) : 0f;

        public static void OnProxyForce(ProxyForceMsg m, MessageContext ctx)
        {
            if (!CanApply(ctx, out var p)) return;
            var v = m.Force;
            if (!Finite.Ok(v) || v.sqrMagnitude > 1e8f) return;
            if (m.Kind == ProxyForceKind.AddForceMaxVel && (!Finite.Ok(m.MaxVel) || !Finite.Ok(m.MaxVelScale))) return;
            using (Net.Suppress())
            {
                switch (m.Kind)
                {
                    case ProxyForceKind.AddForce: p.AddForce(v, m.Source ?? ""); break;
                    case ProxyForceKind.AddForceMaxVel: p.AddForce(v, m.MaxVel, m.Source ?? "", m.MaxVelScale); break;
                    case ProxyForceKind.TonguePull: p.TonguePull(v); break;
                    case ProxyForceKind.SetForce: p.SetForce(v); break;
                    case ProxyForceKind.Acceleration: p.AddAcceleration(v); break;
                    case ProxyForceKind.ClampToAxis: ProxyClamp.Apply(p, v); break;
                }
            }
        }

        public static void OnProxyGrapple(ProxyGrappleMsg m, MessageContext ctx)
        {
            if (!CanApply(ctx, out var p)) return;
            using (Net.Suppress()) p.SetGrappled(m.Grappled, null);
        }

        public static void OnProxyEffect(ProxyEffectMsg m, MessageContext ctx)
        {
            if (!CanApply(ctx, out var p)) return;
            if (m.Effect != "fire" && m.Effect != "shock" && m.Effect != "wet" || !Finite.Ok(m.Amount)) return;
            using (Net.Suppress()) p.AddEffect(m.Effect, Mathf.Clamp(m.Amount, 0f, 60f));
        }

        public static void OnProxyBuff(ProxyBuffMsg m, MessageContext ctx)
        {
            if (!CanApply(ctx, out var p) || string.IsNullOrEmpty(m.Json)) return;
            BuffContainer b = null;
            try { b = JsonUtility.FromJson<BuffContainer>(m.Json); } catch { }
            if (b == null || b.buffs == null) return;
            using (Net.Suppress()) p.AddNewBuff(b);
        }

        public static void OnProxyKill(ProxyKillMsg m, MessageContext ctx)
        {
            if (!CanApply(ctx, out var p)) return;
            CtLog.Info($"[Players] killed remotely ({m.Type}) by an effect on peer {ctx.Sender}");
            p.Kill(m.Type ?? "");
        }
    }
}
