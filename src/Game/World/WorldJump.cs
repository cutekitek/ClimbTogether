using ClimbTogether.Game.Entities;
using ClimbTogether.Game.Interact;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    internal static class WorldJump
    {
        private const float RequestRange = 80f;
        private const float HoldSeconds = 20f;
        private const float ArriveSeconds = 5f;

        private static UT_WorldLoaderController _pending;
        private static byte _pendingPeer = NetConst.InvalidPeer;
        private static float _pendingUntil;
        private static byte _actor = NetConst.InvalidPeer;
        private static bool _movesPlayers;

        public static void Init() => Net.On<WorldJumpMsg>(OnRequest);

        public static void Reset()
        {
            _pending = null;
            _pendingPeer = _actor = NetConst.InvalidPeer;
            _movesPlayers = false;
        }

        internal static bool TakeMovesPlayers()
        {
            bool v = _movesPlayers;
            _movesPlayers = false;
            return v;
        }

        internal static bool BeforeSend(UT_WorldLoaderController c)
        {
            if (!Net.Active || c == null || !c.removeCurrentLevels || !c.removePreviousLevels) return true;
            if (Net.IsHost)
            {
                Begin(c, _actor != NetConst.InvalidPeer ? _actor : Net.LocalPeer);
                return true;
            }
            var player = ENT_Player.playerObject;
            if (Net.Suppressed || player == null || player.dead || !IsRift(c) || !StaticIds.TryGet(c.transform, out var id)) return true;
            BranchSync.Hold($"the host opens the world behind rift {c.name}", HoldSeconds);
            Net.Send(new WorldJumpMsg { RunId = RunLifecycle.ClientConfig?.RunId ?? 0, Controller = id }, Target.Host);
            CtLog.Info($"[World] rift {c.name} ({id}): asked the host to take the team through");
            return false;
        }

        private static bool IsRift(UT_WorldLoaderController c) => c.GetComponentInParent<ENV_WarpFissure>(true) != null;

        private static void OnRequest(WorldJumpMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || m.RunId != RunLifecycle.RunId || !RunLifecycle.Followers.Contains(ctx.Sender)) return;
            var c = InteractScope.Resolve<UT_WorldLoaderController>(m.Controller);
            if (c == null || !IsRift(c))
            {
                Refuse(m.Controller.ToString(), ctx.Sender, c == null ? "it is gone" : "not a rift");
                return;
            }
            if (_pending != null) return;
            _pending = c;
            _pendingPeer = ctx.Sender;
            _pendingUntil = Time.realtimeSinceStartup + ArriveSeconds;
        }

        private static void Refuse(string rift, byte peer, string why) => CtLog.Info($"[World] rift {rift} request from #{peer} refused: {why}");

        private static void DropPending()
        {
            _pending = null;
            _pendingPeer = NetConst.InvalidPeer;
        }

        internal static void Tick()
        {
            if (!Net.IsHost || _pendingPeer == NetConst.InvalidPeer) return;
            if (_pending == null || DiskReload.Running) { DropPending(); return; }
            var who = PlayerRegistry.Get(_pendingPeer);
            if (who == null || !who.Alive) { Refuse(_pending.name, _pendingPeer, "the player is not alive"); DropPending(); return; }
            if (!InteractScope.InRange(_pendingPeer, _pending.transform.position, RequestRange))
            {
                if (Time.realtimeSinceStartup > _pendingUntil) { Refuse(_pending.name, _pendingPeer, "the player is too far away"); DropPending(); }
                return;
            }
            var wl = WorldLoader.instance;
            if (!BranchSync.WorldShown() || !WorldLoader.isLoaded || WorldAccess.WorldLoaderLoading(wl)) return;
            var c = _pending;
            _actor = _pendingPeer;
            DropPending();
            try { c.SendToWorldLoader(); }
            finally { _actor = NetConst.InvalidPeer; }
        }

        private static void Begin(UT_WorldLoaderController c, byte peer)
        {
            var p = c.generationParameters;
            _movesPlayers = p != null && (p.setPlayerPositionToStartLevel || p.setPlayerPositionToTargetLevel);
            CtLog.Info($"[World] #{peer} jumps to another world through {c.name}: the whole team goes (moves players {_movesPlayers})");
            MassGate.AdoptForAll(peer);
            if (IsRift(c)) Notices.Broadcast($"{AdminMoves.NameOf(peer)} went through a rift. The team goes with them.");
        }
    }

    [HarmonyPatch(typeof(UT_WorldLoaderController), nameof(UT_WorldLoaderController.SendToWorldLoader))]
    internal static class Patch_UT_WorldLoaderController_SendToWorldLoader
    {
        private static bool Prefix(UT_WorldLoaderController __instance) => WorldJump.BeforeSend(__instance);
    }

    [NetMessage(MsgIds.WorldBase + 21, RateLimit = 4)]
    public struct WorldJumpMsg : INetMessage
    {
        public uint RunId; public NetId Controller;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); Controller.Write(w); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Controller = NetId.Read(r); }
    }
}
