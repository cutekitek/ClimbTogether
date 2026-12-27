using System.Collections.Generic;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public sealed class RemotePlayer
    {
        public byte Peer;
        public string Name = "";
        public readonly SnapshotBuffer<PoseState> Buffer = new SnapshotBuffer<PoseState>(PoseState.Lerp);
        public RemoteAvatar Avatar;
        public RemotePlayerProxy Proxy;
        public PoseState Current;
        public bool HasState;
        public bool Resolved;
        public Vector3 WorldPos;
        public Transform Carrier;
        private Vector3 _carrierPos;
        private Quaternion _carrierRot;
        private Vector3 _slip;
        private const float MaxSlip = 3f, SlipDecay = 12f;
        public double LastPoseTime;
        public readonly HeldSlot[] Held = new HeldSlot[HeldItems.Slots];
        public string Character = "";

        public readonly bool[] EventGrip = new bool[2];
        public readonly ushort[] EventLevel = new ushort[2];
        public readonly Vector3[] EventPos = new Vector3[2];
        public readonly float[] EventUntil = new float[2];

        public bool PoseDead => HasState && Current.Has(PoseFlags.Dead);

        public Vector3 Slip(bool wasPlaced, Transform carrier, float dt, ref Vector3 world)
        {
            if (!wasPlaced) _slip = Vector3.zero;
            else if (carrier != Carrier)
            {
                Vector3 gap = WorldPos - world;
                _slip = gap.sqrMagnitude < MaxSlip * MaxSlip ? gap : Vector3.zero;
            }
            Vector3 before = _slip;
            _slip = _slip.sqrMagnitude > 1e-6f ? _slip * Mathf.Exp(-dt * SlipDecay) : Vector3.zero;
            world += _slip;
            return _slip - before;
        }

        public void DropCarrier() { Carrier = null; _slip = Vector3.zero; }

        public Vector3 FollowCarrier(Transform carrier)
        {
            bool same = carrier != null && carrier == Carrier;
            Carrier = carrier;
            if (carrier == null) return Vector3.zero;
            Vector3 pos = carrier.position - LevelSpace.WorldOffset();
            var rot = carrier.rotation;
            Vector3 carried = same ? pos + rot * Current.CarrierPos - (_carrierPos + _carrierRot * Current.CarrierPos) : Vector3.zero;
            _carrierPos = pos; _carrierRot = rot;
            return carried;
        }
    }

    internal static class RemotePlayers
    {
        public static readonly Dictionary<byte, RemotePlayer> All = new Dictionary<byte, RemotePlayer>();
        public const double StaleSeconds = 3.5;
        private const float MaxCarrierDrift = 6f;

        public static RemotePlayer GetOrAdd(byte peer)
        {
            if (peer == Net.LocalPeer || peer >= NetConst.MaxPlayers * 4) return null;
            var info = Net.GetPeer(peer);
            if (!All.TryGetValue(peer, out var rp))
            {
                if (info == null) return null;
                rp = new RemotePlayer { Peer = peer };
                All[peer] = rp;
                var e = PlayerRegistry.GetOrAdd(peer, false);
                e.Alive = true;
                e.Level = LevelSpace.NoLevel;
            }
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

        public static void OnSceneChanged()
        {
            foreach (var rp in All.Values)
            {
                rp.Avatar?.Destroy();
                rp.Avatar = null; rp.Proxy = null; rp.Buffer.Clear(); rp.DropCarrier(); rp.HasState = false; rp.Resolved = false;
                rp.LastPoseTime = 0;
                var e = PlayerRegistry.Get(rp.Peer);
                if (e != null)
                {
                    if (!e.Alive) CtLog.Info($"[Players] {rp.Name}: new scene, dead state of the previous run dropped");
                    e.TargetObject = null; e.Entity = null; e.Alive = true; e.Level = LevelSpace.NoLevel; e.DeathLevel = LevelSpace.NoLevel;
                }
            }
        }


        private static bool LeftRun(byte peer) => !All.ContainsKey(peer) && Net.GetPeer(peer) is NetPeerInfo info && !info.InRun;

        public static void OnPose(PoseMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || LeftRun(ctx.Sender)) return;
            var rp = GetOrAdd(ctx.Sender);
            if (rp == null) return;
            rp.Buffer.Push(ctx.SentTime, in m.State);
            rp.LastPoseTime = ctx.SentTime;
        }

        public static void OnTeleported(TeleportedMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || LeftRun(ctx.Sender)) return;
            var rp = GetOrAdd(ctx.Sender);
            if (rp == null) return;
            var s = rp.HasState ? rp.Current : default;
            s.Level = m.Level; s.Pos = m.LocalPos; s.Vel = Vector3.zero;
            s.Carrier = NetId.None; s.CarrierPos = Vector3.zero; s.Lead = Vector3.zero;
            rp.DropCarrier();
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


        public static void Tick(float dt)
        {
            var local = ENT_Player.playerObject;
            bool inGame = local != null;
            foreach (var rp in All.Values)
            {
                var entry = PlayerRegistry.GetOrAdd(rp.Peer, false);
                entry.Name = rp.Name;

                if (inGame) EnsureVisuals(rp);

                bool stale = Net.Time - rp.LastPoseTime > StaleSeconds;
                if (stale || !rp.Buffer.SampleNow(out var s))
                {
                    rp.Resolved = false;
                    rp.DropCarrier();
                    entry.InWorld = false;
                    rp.Avatar?.SetVisible(false);
                    SetProxyActive(rp, false);
                    continue;
                }
                rp.Current = s; rp.HasState = true;
                entry.Level = s.Level;
                entry.Ascent = Mathf.Max(entry.Ascent, s.Ascent);

                bool dead = s.Has(PoseFlags.Dead) || !entry.Alive;
                bool wasPlaced = rp.Resolved;
                rp.Resolved = TryPlace(in s, out var world, out var carrier);
                Vector3 carried = rp.Slip(wasPlaced && rp.Resolved, carrier, dt, ref world);
                carried += rp.FollowCarrier(carrier);
                if (rp.Resolved)
                {
                    rp.WorldPos = world;
                    entry.Position = world;
                }

                bool onUnseenDiver = carrier == null && HadalDiverSync.IsSegment(s.Carrier);
                bool show = inGame && rp.Resolved && !dead && !onUnseenDiver && Interact.Areas.SameAsLocal(s.Level);
                entry.InWorld = show && !Interact.Areas.IsAway(entry);
                if (dead && inGame && rp.Avatar != null && rp.Avatar.Visible) Ragdolls.OnRemoteDying(rp);
                if (rp.Avatar != null)
                {
                    rp.Avatar.SetVisible(show);
                    if (show)
                    {
                        rp.Avatar.Carry(carried);
                        Vector3 h0 = HandWorld(rp, 0, in s, in s.H0, world, out bool g0);
                        Vector3 h1 = HandWorld(rp, 1, in s, in s.H1, world, out bool g1);
                        rp.Avatar.SetCharacter(rp.Character);
                        rp.Avatar.Apply(world, s.Yaw, s.Pitch, s.Has(PoseFlags.Crouch), h0, g0, h1, g1, dt, rp.Held, s.Flags, s.Move);
                    }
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

        public static void LateTick()
        {
            foreach (var rp in All.Values)
            {
                if (rp.Carrier != null && rp.Resolved) RideCarrier(rp);
                rp.Avatar?.LateApply();
            }
        }

        private static void RideCarrier(RemotePlayer rp)
        {
            Vector3 carried = rp.FollowCarrier(rp.Carrier);
            if (carried == Vector3.zero) return;
            rp.WorldPos += carried;
            var entry = PlayerRegistry.Get(rp.Peer);
            if (entry != null) entry.Position = rp.WorldPos;
            if (rp.Avatar != null && rp.Avatar.Visible) rp.Avatar.Shift(carried);
            if (rp.Proxy != null && rp.Proxy.gameObject.activeSelf) rp.Proxy.transform.position = rp.WorldPos;
        }

        public static bool TryAhead(RemotePlayer rp, out Vector3 world)
        {
            world = rp.WorldPos;
            return rp.Resolved && rp.Buffer.Sample(Net.Time, out var s) && TryPlace(in s, out world, out _);
        }

        private static bool TryPlace(in PoseState s, out Vector3 world, out Transform carrier)
        {
            carrier = null;
            bool placed = LevelSpace.TryToWorld(s.Level, s.Pos, out world);
            bool onDiver = HadalDiverSync.TryResolveSegment(s.Carrier, out var found);
            if (s.Carrier.IsNone || !onDiver && !StaticIds.TryResolve(s.Carrier, out found)) return placed;
            Vector3 carried = found.position + found.rotation * s.CarrierPos + s.Lead;
            if (!onDiver && placed && (carried - world).sqrMagnitude > MaxCarrierDrift * MaxCarrierDrift) return true;
            carrier = found;
            world = carried;
            return true;
        }

        private static Vector3 HandWorld(RemotePlayer rp, int i, in PoseState s, in HandPose h, Vector3 bodyWorld, out bool gripping)
        {
            bool riding = rp.Carrier != null;
            if (!riding && Time.time < rp.EventUntil[i])
            {
                gripping = rp.EventGrip[i];
                if (gripping && LevelSpace.TryToWorld(rp.EventLevel[i], rp.EventPos[i], out var ew)) return ew;
                if (!gripping) return rp.Avatar.ViewHand(i, bodyWorld, in s, in h);
            }
            gripping = h.IsGripping;
            if (gripping && LevelSpace.TryToWorld(s.Level, s.Pos + h.RelPos, out var hw))
            {
                if (!riding) return hw;
                if (LevelSpace.TryToWorld(s.Level, s.Pos, out var levelBody)) return bodyWorld + hw - levelBody;
            }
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
