using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    internal sealed class MassTeam : IMassWorld
    {
        public const float RaiseMargin = 3f;
        private const float AdoptSeconds = 5f;

        private sealed class Place
        {
            public WorldLoader.BranchInfo Branch;
            public int GameId = -1;
            public Transform Root;
            public Collider Zone;
            public UT_PlayerTriggerRadius Radius;
        }

        internal static readonly MassTeam World = new MassTeam();
        internal static readonly MassPlan Plan = new MassPlan(World);

        private static readonly MethodInfo MoveSeq = AccessTools.Method(typeof(DEN_DeathFloor), "MoveToHeightSequence");
        private static readonly HashSet<byte> _clientSheltered = new HashSet<byte>();
        private static byte _adopted = NetConst.InvalidPeer;
        private static float _adoptedUntil;

        private readonly List<byte> _present = new List<byte>();
        private readonly Dictionary<MassSource, Place> _places = new Dictionary<MassSource, Place>();
        private int _presentFrame = -1;

        internal static bool Sheltered(byte peer) => Net.IsClient ? _clientSheltered.Contains(peer) : Plan.IsSheltered(peer);
        internal static bool LocalSheltered => Net.Active && Sheltered(Net.LocalPeer);

        internal static void TakeSheltered(byte[] peers)
        {
            _clientSheltered.Clear();
            if (peers != null) foreach (byte p in peers) _clientSheltered.Add(p);
        }

        internal static void Clear()
        {
            Plan.Reset();
            ForgetPlaces();
        }

        private static void ForgetPlaces()
        {
            World._places.Clear();
            World._presentFrame = -1;
            _clientSheltered.Clear();
            _adopted = NetConst.InvalidPeer;
        }

        internal static void OnEvent(byte peer, MassSource source, MassEventFlags flags, MassCall[] calls)
        {
            if (!Net.IsHost || DEN_DeathFloor.instance == null) return;
            foreach (var c in calls)
                if (float.IsNaN(c.Value) || float.IsInfinity(c.Value) || c.Cmd > MassCmd.SetLevelMult || c.Cmd == MassCmd.SetVisual) return;
            var p = PlayerRegistry.Get(peer);
            if (p == null || !p.Alive) return;
            if (peer == _adopted && Time.time < _adoptedUntil)
            {
                CtLog.Info($"[Entities] mass event of #{peer} applied for the whole team: everyone went where they went");
                foreach (var c in calls) Plan.Session(c);
                return;
            }
            World._presentFrame = -1;
            Plan.OnEvent(peer, source, flags, calls);
            Plan.Tick();
            MassGate.Enforce(DEN_DeathFloor.instance);
        }

        internal static void TakeAll(byte from)
        {
            if (!Net.IsHost || DEN_DeathFloor.instance == null) return;
            Plan.TakeAll(from);
            ForgetPlaces();
            _adopted = from;
            _adoptedUntil = Time.time + AdoptSeconds;
            MassGate.Enforce(DEN_DeathFloor.instance);
        }

        internal static void HostTick(DEN_DeathFloor f)
        {
            Plan.Tick();
            MassGate.Enforce(f);
        }

        public IReadOnlyList<byte> Present
        {
            get
            {
                if (_presentFrame == Time.frameCount) return _present;
                _presentFrame = Time.frameCount;
                _present.Clear();
                var all = PlayerRegistry.InRun;
                for (int i = 0; i < all.Count; i++)
                    if (AIPlayer.Placed(all[i]) && !MassRun.Away(all[i])) _present.Add(all[i].Peer);
                return _present;
            }
        }

        private Place Find(MassSource source)
        {
            if (!_places.TryGetValue(source, out var place)) _places[source] = place = new Place();
            if (place.Branch == null && LevelChain.TryGetLevel(source.Level, out var level))
            {
                Streaming.RebuildMaps(WorldLoader.instance);
                var li = Streaming.LevelInfoOf(level);
                if (li != null) { place.Branch = li.branch; place.GameId = WorldAccess.GameId(li); }
            }
            if (place.Root == null && source.Id != 0 && StaticIds.TryResolve(new NetId(source.Id), out var t))
            {
                place.Root = t;
                var zone = t.GetComponent<UT_TriggerZone>();
                if (zone != null) place.Zone = t.GetComponent<Collider>();
                place.Radius = t.GetComponent<UT_PlayerTriggerRadius>();
            }
            return place;
        }

        public MassPath PathOf(MassSource source, byte peer)
        {
            var place = Find(source);
            if (place.Branch == null || place.GameId < 0) return MassPath.NotYet;
            Streaming.RebuildMaps(WorldLoader.instance);
            var li = Streaming.LevelInfoOf(PlayerRegistry.Get(peer));
            if (li == null) return MassPath.NotYet;
            int depth = 0;
            for (; li != null && li.branch != place.Branch && depth < 16; depth++) li = li.branch?.parentLevel;
            if (li == null || li.branch != place.Branch) return MassPath.OffPath;
            int id = WorldAccess.GameId(li);
            if (id > place.GameId) return depth == 0 ? MassPath.BeyondOnSameBranch : MassPath.Beyond;
            return depth > 0 && id == place.GameId ? MassPath.Beyond : MassPath.NotYet;
        }

        public bool StandsIn(MassSource source, byte peer)
        {
            var place = Find(source);
            var p = PlayerRegistry.Get(peer);
            if (place.Root == null || p == null) return false;
            if (place.Radius != null) return (p.Position - place.Root.position).sqrMagnitude <= place.Radius.playerVicinity * place.Radius.playerVicinity;
            return place.Zone != null && place.Zone.enabled && place.Zone.gameObject.activeInHierarchy && place.Zone.bounds.Contains(p.Position);
        }

        public float Height => DEN_DeathFloor.instance != null ? DEN_DeathFloor.instance.transform.position.y - LevelSpace.WorldOffset().y : 0f;
        public float Speed => DEN_DeathFloor.instance != null ? DEN_DeathFloor.instance.speed : 0f;

        public float LevelMult(ushort level)
        {
            var l = GameLevels.ById(level);
            return l != null ? l.massSpeedMult : 1f;
        }

        public void Log(string text) => CtLog.Info("[Entities] " + text);

        public void Do(MassCall c)
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return;
            float v = c.Value;
            using (MassGate.Applying())
            {
                switch (c.Cmd)
                {
                    case MassCmd.SetSpeed: f.SetSpeed(Mathf.Clamp(v, 0f, 1000f)); break;
                    case MassCmd.SetIncrease: f.SetSpeedIncreaseMultiplier(Mathf.Clamp(v, 0f, 100f)); break;
                    case MassCmd.AdjustSpeed: f.AdjustSpeed(Mathf.Clamp(v, -100f, 100f)); break;
                    case MassCmd.Raise: f.RaiseOverTime(Mathf.Clamp(v, -1000f, 1000f)); break;
                    case MassCmd.SetHeight: if (SafeHeight(f, v, out float y)) f.SetHeight(y); break;
                    case MassCmd.MoveToHeight:
                        if (SafeHeight(f, v, out float h) && f.isActiveAndEnabled && MoveSeq?.Invoke(f, new object[] { h }) is IEnumerator it) f.StartCoroutine(it);
                        break;
                    case MassCmd.ResetAffectors: f.StopAllCoroutines(); break;
                    case MassCmd.PushAway: MassGate.PushAway(f, v + LevelSpace.WorldOffset().y); break;
                    case MassCmd.SetLevelMult:
                        var l = GameLevels.ById(c.Level);
                        if (l != null) l.massSpeedMult = Mathf.Clamp(v, 0f, 100f);
                        break;
                }
            }
        }

        private bool SafeHeight(DEN_DeathFloor f, float free, out float world)
        {
            world = free + LevelSpace.WorldOffset().y;
            float now = f.transform.position.y;
            if (world <= now) return true;
            var lowest = PlayerRegistry.Lowest(p => AIPlayer.Placed(p) && !MassRun.Away(p) && !Plan.IsSheltered(p.Peer));
            if (lowest == null || world <= lowest.Position.y - RaiseMargin) return true;
            Log($"mass raise to y {world:0.0} held below {lowest} at y {lowest.Position.y:0.0}");
            world = lowest.Position.y - RaiseMargin;
            return world > now;
        }
    }
}
