using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// The local player: PlayerRegistry.Local maintenance, the pose sender (~30 Hz, only on change, keyframe every 2 s),
    /// reliable hand/held-item events, and owner-side application of everything forwarded from remote proxies.
    /// </summary>
    internal static class LocalPlayerSync
    {
        public const float SendInterval = 1f / NetConst.TickRate;
        public const float KeyframeInterval = 2f;

        private static ENT_Player _subscribed;
        private static float _nextSend;
        private static float _lastSentAt = -100f;
        private static PoseState _lastSent;
        private static bool _hasLastSent;
        private static readonly BitWriter _cmpA = new BitWriter(128), _cmpB = new BitWriter(128);
        private static readonly string[] _sentItems = { null, null };
        private static float _ascent;

        /// <summary>Force a keyframe + held-item resend (peer joined, respawn...).</summary>
        public static void ForceResend()
        {
            _hasLastSent = false;
            _sentItems[0] = _sentItems[1] = null;
            _nextSend = 0f;
        }

        public static void ResetRun() { _ascent = 0f; ForceResend(); }

        // ---------------- registry ----------------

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
                e.TargetObject = null; e.Entity = null; e.Alive = false;
                return;
            }
            e.TargetObject = p.gameObject;
            e.Entity = p;
            e.Alive = !p.dead && !Spectator.Active;
            e.Position = p.transform.position; // while spectating the body follows the spectated teammate (see Spectator)
            e.Level = LevelSpace.Locate(e.Position);
            if (!p.dead)
            {
                float h = e.Position.y - LevelSpace.WorldOffset().y;
                if (h > _ascent) _ascent = h;
            }
            e.Ascent = _ascent;

            EnsureSubscribed(p);
        }

        // ---------------- hand events (no patches: the player's own multicast delegates) ----------------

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
                StaticIds.TryGet(hand.holdTarget, out NetId hid);
                var m = new HandEventMsg
                {
                    Hand = (byte)(hand.id == 1 ? 1 : 0),
                    Grab = grab,
                    State = (byte)hand.interactState,
                    Handhold = hid,
                    Level = lvl,
                    LocalPos = local,
                };
                Net.Send(in m, Target.Others, Delivery.Reliable);
            }
            catch (Exception e) { CtLog.Debug("[Players] hand event: " + e.Message); }
        }

        // ---------------- pose sender ----------------

        public static void TickSend()
        {
            var p = ENT_Player.playerObject;
            if (!Net.Active || p == null) return;

            SendHeldItems(p);

            float now = Time.unscaledTime;
            if (now < _nextSend) return;
            _nextSend = Mathf.Max(_nextSend + SendInterval, now - SendInterval);

            var s = Sample(p);
            bool keyframe = !_hasLastSent || now - _lastSentAt >= KeyframeInterval;
            if (!keyframe && PoseState.SameEncoding(_cmpA, _cmpB, in s, in _lastSent)) return;

            Net.Send(new PoseMsg { State = s }, Target.Others, Delivery.Unreliable);
            _lastSent = s; _hasLastSent = true; _lastSentAt = now;
        }

        private static PoseState Sample(ENT_Player p)
        {
            var s = new PoseState();
            Vector3 pos = p.transform.position;
            s.Level = LevelSpace.ToLocal(pos, out s.Pos);
            s.Yaw = p.transform.eulerAngles.y;
            float pitch = GameAccess.CamY(p);
            if (pitch > 180f) pitch -= 360f;
            s.Pitch = pitch;
            s.Vel = p.dead ? Vector3.zero : GameAccess.Velocity(p);
            var f = PoseFlags.None;
            if (p.IsCrouching()) f |= PoseFlags.Crouch;
            if (p.IsSprinting()) f |= PoseFlags.Sprint;
            if (p.IsSwimming()) f |= PoseFlags.Swim;
            if (p.IsGrounded(false)) f |= PoseFlags.Grounded;
            if (p.dead || Spectator.Active) f |= PoseFlags.Dead;
            if (p.IsHanging()) f |= PoseFlags.Hanging;
            if (Spectator.Active) f |= PoseFlags.Spectating;
            if (p.IsLocked()) f |= PoseFlags.Locked;
            s.Flags = f;
            s.Health = p.maxHealth > 0f ? Mathf.Clamp01(p.health / p.maxHealth) : 0f;
            s.Visibility = Mathf.Clamp01(p.GetVisibility());
            s.Ascent = _ascent;
            if (p.hands != null && p.hands.Length >= 2)
            {
                s.H0 = SampleHand(p.hands[0], s.Level, s.Pos);
                s.H1 = SampleHand(p.hands[1], s.Level, s.Pos);
            }
            return s;
        }

        private static HandPose SampleHand(ENT_Player.Hand h, ushort level, Vector3 bodyLocal)
        {
            if (h == null) return default;
            var hp = new HandPose
            {
                State = (byte)h.interactState,
                Pose = GameAccess.PoseId(h),
            };
            try { hp.Grip = Mathf.Clamp01(h.GetGripStrengthPercent()); } catch { hp.Grip = 1f; }
            try { hp.RelPos = LevelSpace.ToLocal(level, h.GetHoldWorldPosition()) - bodyLocal; } catch { hp.RelPos = Vector3.zero; }
            if (float.IsNaN(hp.RelPos.x)) hp.RelPos = Vector3.zero;
            return hp;
        }

        private static void SendHeldItems(ENT_Player p)
        {
            if (p.hands == null) return;
            for (int i = 0; i < 2 && i < p.hands.Length; i++)
            {
                string name = GameAccess.HeldItemName(p.hands[i]);
                if (name == _sentItems[i]) continue;
                _sentItems[i] = name;
                Net.Send(new HeldItemMsg { Hand = (byte)i, PrefabName = name }, Target.Others, Delivery.Reliable);
            }
        }

        // ---------------- owner side: things done to my proxy on other machines ----------------

        private static bool CanApply(MessageContext ctx, out ENT_Player p)
        {
            p = ENT_Player.playerObject;
            return Net.Active && !ctx.IsLocal && p != null && !p.dead && !Spectator.Active;
        }

        public static void OnProxyHit(ProxyHitMsg m, MessageContext ctx)
        {
            if (!CanApply(ctx, out var p)) return;
            if (float.IsNaN(m.Amount) || m.Amount < 0f || m.Amount > 10000f) return;
            var info = Damageable.DamageInfo.CreateDamageInfo(m.Amount, string.IsNullOrEmpty(m.Type) ? "" : m.Type);
            if (m.Tags != null) foreach (var t in m.Tags) if (!string.IsNullOrEmpty(t) && !info.tags.Contains(t)) info.tags.Add(t);
            if (m.HasPosition && LevelSpace.TryToWorld(m.Level, m.Position, out var wp)) info.position = wp;
            info.force = m.Force;
            info.direction = m.Direction;
            info.intensity = float.IsNaN(m.Intensity) ? 1f : m.Intensity;
            info.isLight = m.IsLight;
            if (m.Fire > 0f || m.Shock > 0f || m.Wet > 0f)
                info.hitEffects = new GameEntity.EntityEffects { fire = m.Fire, shock = m.Shock, wet = m.Wet };
            if (!m.Source.IsNone && Replicator.TryGet(m.Source, out var src) && src != null)
            {
                var ge = src.GetComponent<GameEntity>();
                if (ge != null) { info.sourceEntity = ge; if (!m.HasPosition) info.position = ge.transform.position; }
            }
            using (Net.Suppress()) p.Damage(info);
        }

        public static void OnProxyForce(ProxyForceMsg m, MessageContext ctx)
        {
            if (!CanApply(ctx, out var p)) return;
            var v = m.Force;
            if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || v.sqrMagnitude > 1e8f) return;
            using (Net.Suppress())
            {
                switch (m.Kind)
                {
                    case ProxyForceKind.AddForce: p.AddForce(v, m.Source ?? ""); break;
                    case ProxyForceKind.AddForceMaxVel: p.AddForce(v, m.MaxVel, m.Source ?? "", m.MaxVelScale); break;
                    case ProxyForceKind.TonguePull: p.TonguePull(v); break;
                    case ProxyForceKind.SetForce: p.SetForce(v); break;
                    case ProxyForceKind.Acceleration: p.AddAcceleration(v); break;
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
            if (m.Effect != "fire" && m.Effect != "shock" && m.Effect != "wet") return;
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
