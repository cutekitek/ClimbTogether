using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>Everything this machine knows about one remote player.</summary>
    public sealed class RemotePlayer
    {
        public byte Peer;
        public string Name = "";
        public readonly SnapshotBuffer<PoseState> Buffer = new SnapshotBuffer<PoseState>(PoseState.Lerp);
        public RemoteAvatar Avatar;
        public RemotePlayerProxy Proxy;
        public PoseState Current;
        public bool HasState;
        public bool Resolved;              // Current level is loaded here and the puppet is placed
        public Vector3 WorldPos;
        public double LastPoseTime;
        /// <summary>Replicated held items: 0/1 = hands, 2 = body lamp (see <see cref="HeldItems"/>).</summary>
        public readonly HeldSlot[] Held = new HeldSlot[HeldItems.Slots];
        /// <summary>Replicated hand cosmetics and held-item animator state (see <see cref="HandLook"/>).</summary>
        public readonly HandSkin Skin = new HandSkin();
        public readonly HandAnimState[] Anim = { new HandAnimState(), new HandAnimState() };

        // Reliable hand events override the interpolated hand briefly (they arrive before the pose that shows them).
        public readonly bool[] EventGrip = new bool[2];
        public readonly ushort[] EventLevel = new ushort[2];
        public readonly Vector3[] EventPos = new Vector3[2];
        public readonly float[] EventUntil = new float[2];

        public bool PoseDead => HasState && Current.Has(PoseFlags.Dead);
    }

    /// <summary>Remote player bookkeeping: puppets, proxies, interpolation, PlayerRegistry entries for remotes.</summary>
    internal static class RemotePlayers
    {
        public static readonly Dictionary<byte, RemotePlayer> All = new Dictionary<byte, RemotePlayer>();
        public const double StaleSeconds = 3.5;

        public static RemotePlayer GetOrAdd(byte peer)
        {
            if (peer == Net.LocalPeer || peer >= NetConst.MaxPlayers * 4) return null;
            if (!All.TryGetValue(peer, out var rp))
            {
                rp = new RemotePlayer { Peer = peer };
                All[peer] = rp;
                var e = PlayerRegistry.GetOrAdd(peer, false);
                e.Alive = true;
                e.Level = LevelSpace.NoLevel;
            }
            var info = Net.GetPeer(peer);
            if (info != null && !string.IsNullOrEmpty(info.Name)) rp.Name = info.Name;
            if (string.IsNullOrEmpty(rp.Name)) rp.Name = "Player " + (peer + 1);
            var entry = PlayerRegistry.Get(peer);
            if (entry != null) entry.Name = rp.Name;
            return rp;
        }

        public static void Remove(byte peer)
        {
            if (All.TryGetValue(peer, out var rp)) DestroyVisuals(rp);
            All.Remove(peer);
            PlayerRegistry.Remove(peer);
        }

        public static void Clear()
        {
            foreach (var rp in All.Values) DestroyVisuals(rp);
            All.Clear();
            PlayerRegistry.ClearRemotes();
        }

        public static void DestroyVisuals(RemotePlayer rp)
        {
            rp.Avatar?.Destroy();
            rp.Avatar = null;
            if (rp.Proxy != null) Object.Destroy(rp.Proxy.gameObject);
            rp.Proxy = null;
            var e = PlayerRegistry.Get(rp.Peer);
            if (e != null) { e.TargetObject = null; e.Entity = null; }
        }

        /// <summary>
        /// Scene changed: Unity already destroyed the scene objects; forget them and the stale interpolation. A new scene
        /// is a new run (host restart, run start, menu): nobody is dead in it, so the previous run's deaths are dropped
        /// (DeathFlow.ResetRun clears the host's dead set at the same moment; a join-in-progress roster corrects this
        /// afterwards). Keeping them hid the avatar of a player who had died before the restart (most restarts follow a
        /// game over) and made the lift gate, AI and the mass ignore them for the whole new run.
        /// </summary>
        public static void OnSceneChanged()
        {
            foreach (var rp in All.Values)
            {
                rp.Avatar = null; rp.Proxy = null; rp.Buffer.Clear(); rp.HasState = false; rp.Resolved = false;
                rp.LastPoseTime = 0;
                var e = PlayerRegistry.Get(rp.Peer);
                if (e != null)
                {
                    if (!e.Alive) CtLog.Info($"[Players] {rp.Name}: new scene, dead state of the previous run dropped");
                    e.TargetObject = null; e.Entity = null; e.Alive = true; e.Level = LevelSpace.NoLevel;
                }
            }
        }

        // ---------------- message handlers ----------------

        public static void OnPose(PoseMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var rp = GetOrAdd(ctx.Sender);
            if (rp == null) return;
            rp.Buffer.Push(ctx.SentTime, in m.State);
            rp.LastPoseTime = ctx.SentTime;
        }

        public static void OnTeleported(TeleportedMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var rp = GetOrAdd(ctx.Sender);
            if (rp == null) return;
            // Snap: drop the interpolation history and seed it with the new spot.
            var s = rp.HasState ? rp.Current : default;
            s.Level = m.Level; s.Pos = m.LocalPos; s.Vel = Vector3.zero;
            rp.Buffer.Clear();
            rp.Buffer.Push(ctx.SentTime, in s);
        }

        public static void OnHandEvent(HandEventMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.Hand > 1) return;
            var rp = GetOrAdd(ctx.Sender);
            if (rp == null) return;
            rp.EventGrip[m.Hand] = m.Grab;
            rp.EventLevel[m.Hand] = m.Level;
            rp.EventPos[m.Hand] = m.LocalPos;
            rp.EventUntil[m.Hand] = Time.time + 0.3f;
        }

        public static void OnDamageTaken(DamageTakenMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var rp = GetOrAdd(ctx.Sender);
            rp?.Avatar?.Flash();
            CtLog.Debug($"[Players] {rp?.Name} took {m.Amount:0.0} {m.Type} ({m.HealthAfter * 100f:0}%)");
        }

        // ---------------- per frame ----------------

        public static void Tick(float dt)
        {
            var local = ENT_Player.playerObject;
            bool inGame = local != null;
            foreach (var rp in All.Values)
            {
                var entry = PlayerRegistry.GetOrAdd(rp.Peer, false);
                entry.Name = rp.Name;

                if (inGame) EnsureVisuals(rp);

                // Keyframes come every 2 s even when idle: silence means the peer is loading / in a menu / gone.
                bool stale = Net.Time - rp.LastPoseTime > StaleSeconds;
                if (stale || !rp.Buffer.SampleNow(out var s))
                {
                    rp.Resolved = false;
                    rp.Avatar?.SetVisible(false);
                    SetProxyActive(rp, false);
                    continue;
                }
                rp.Current = s; rp.HasState = true;
                entry.Level = s.Level;
                entry.Ascent = Mathf.Max(entry.Ascent, s.Ascent);

                bool dead = s.Has(PoseFlags.Dead) || !entry.Alive;
                rp.Resolved = LevelSpace.TryToWorld(s.Level, s.Pos, out var world);
                if (rp.Resolved)
                {
                    rp.WorldPos = world;
                    entry.Position = world;
                }

                bool show = inGame && rp.Resolved && !dead && Interact.Areas.SameAsLocal(s.Level);   // not in another area (chamber)
                if (rp.Avatar != null)
                {
                    rp.Avatar.SetVisible(show);
                    if (show)
                    {
                        Vector3 h0 = HandWorld(rp, 0, in s, in s.H0, world, out bool g0);
                        Vector3 h1 = HandWorld(rp, 1, in s, in s.H1, world, out bool g1);
                        rp.Avatar.Apply(world, s.Yaw, s.Pitch, s.Has(PoseFlags.Crouch), h0, g0, h1, g1, dt, rp.Held);
                        rp.Avatar.ApplyHands(rp, in s);
                    }
                    else rp.Avatar.HandsHidden(dead && rp.Resolved, rp.Resolved ? s.Vel : Vector3.zero, dt);
                }

                if (rp.Proxy != null)
                {
                    rp.Proxy.SetDead(dead);
                    SetProxyActive(rp, show);
                    if (show)
                    {
                        rp.Proxy.transform.SetPositionAndRotation(world, Quaternion.Euler(0f, s.Yaw, 0f));
                        rp.Proxy.CurrentLevel = s.Level;
                        rp.Proxy.ReplicatedVisibility = s.Visibility;
                        rp.Proxy.health = Mathf.Max(0.01f, s.Health) * rp.Proxy.maxHealth;
                    }
                    entry.TargetObject = rp.Proxy.gameObject;
                    entry.Entity = rp.Proxy;
                }
            }
        }

        private static Vector3 HandWorld(RemotePlayer rp, int i, in PoseState s, in HandPose h, Vector3 bodyWorld, out bool gripping)
        {
            if (Time.time < rp.EventUntil[i])
            {
                gripping = rp.EventGrip[i];
                if (gripping && LevelSpace.TryToWorld(rp.EventLevel[i], rp.EventPos[i], out var ew)) return ew;
                if (!gripping) return rp.Avatar.ViewHand(i, bodyWorld, in s, in h);
            }
            gripping = h.IsGripping;
            if (gripping && LevelSpace.TryToWorld(s.Level, s.Pos + h.RelPos, out var hw)) return hw;
            gripping = false;
            return rp.Avatar.ViewHand(i, bodyWorld, in s, in h);
        }

        private static void EnsureVisuals(RemotePlayer rp)
        {
            if (rp.Avatar == null || rp.Avatar.Root == null) rp.Avatar = new RemoteAvatar(rp.Peer, rp.Name);
            if (rp.Proxy == null)
            {
                try { rp.Proxy = RemotePlayerProxy.Create(rp.Peer, rp.Name); }
                catch (System.Exception e) { CtLog.Error("[Players] creating proxy for " + rp.Name, e); }
            }
        }

        private static void SetProxyActive(RemotePlayer rp, bool active)
        {
            if (rp.Proxy == null) return;
            if (rp.Proxy.gameObject.activeSelf != active) rp.Proxy.gameObject.SetActive(active);
        }

        /// <summary>Living remote players whose puppet is placed on this machine (spectate candidates).</summary>
        public static void CollectSpectatable(List<RemotePlayer> into)
        {
            into.Clear();
            foreach (var rp in All.Values)
            {
                var e = PlayerRegistry.Get(rp.Peer);
                if (e != null && e.Alive && rp.HasState && !rp.PoseDead && Interact.Areas.SameAsLocal(rp.Current.Level)) into.Add(rp);
            }
            into.Sort((a, b) => a.Peer.CompareTo(b.Peer));
        }
    }
}
