using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    [NetMessage(MsgIds.InteractBase + 33, RateLimit = 10)]
    public struct ChamberLoadRequest : INetMessage
    {
        public NetId Loader;
        public void Write(BitWriter w) => Loader.Write(w);
        public void Read(BitReader r) => Loader = NetId.Read(r);
    }

    public static class Chambers
    {
        private sealed class Rec
        {
            public UT_ChamberLoader Loader;
            public NetId LoaderId;
            public M_Chamber Chamber;
            public ushort Level;
            public Bounds Local;
            public bool LocalInside;
            public bool HostShadow;
        }

        private static readonly Vector3 HostOffset = new Vector3(2000f, 0f, 0f);

        private static readonly AccessTools.FieldRef<UT_ChamberLoader, PcgRandom> LoaderRng = AccessTools.FieldRefAccess<UT_ChamberLoader, PcgRandom>("rng");
        private static readonly AccessTools.FieldRef<UT_ChamberLoader, Vector3> ExitPos = AccessTools.FieldRefAccess<UT_ChamberLoader, Vector3>("exitPlayerPosition");
        private static readonly AccessTools.FieldRef<UT_ChamberLoader, Quaternion> ExitRot = AccessTools.FieldRefAccess<UT_ChamberLoader, Quaternion>("exitPlayerRotation");

        private static readonly Dictionary<ushort, Rec> _byLevel = new Dictionary<ushort, Rec>();
        private static readonly Dictionary<UT_ChamberLoader, Rec> _byLoader = new Dictionary<UT_ChamberLoader, Rec>();
        private static Func<Vector3, ushort> _innerLocate, _myLocate;
        private static UT_ChamberLoader _entering;
        public static int Registered, Requests, HostLoads;

        internal static void Init()
        {
            Net.On<ChamberLoadRequest>(OnRequest);
        }

        internal static void Reset()
        {
            foreach (var r in new List<Rec>(_byLevel.Values)) Forget(r);
            _byLevel.Clear(); _byLoader.Clear();
            _entering = null;
        }

        internal static bool IsNetworked(UT_ChamberLoader l)
        {
            if (l == null || l.chambers == null) return false;
            foreach (var c in l.chambers)
                if (c != null && c.GetComponentInChildren<ENV_RoachTrader>(true) != null) return true;
            return false;
        }

        public static bool IsChamberLevel(ushort level) => _byLevel.ContainsKey(level);

        private static ushort LevelFor(NetId loader)
        {
            uint h = loader.Value * 2654435761u;
            return (ushort)(0xFFC0 | (int)(h >> 26));
        }

        internal static bool BeforeLoad(UT_ChamberLoader l)
        {
            if (!Net.IsHost || !IsNetworked(l) || l.chambers.Count == 0) return true;
            ref var rng = ref LoaderRng(l);
            var prefab = l.chambers[rng.NextRange(0, l.chambers.Count)];
            var ch = UnityEngine.Object.Instantiate(prefab, l.transform.position + HostOffset, Quaternion.identity, null);
            ch.SetParentLoader(l);
            ch.gameObject.SetActive(false);
            ch.seedSalt = rng.Next();
            WorldLoader.instance?.GetHandholdManager()?.LoadHandholds(ch.gameObject);
            GameFields.ChamberLoaderSpawned(l) = ch;
            var rec = Register(l, ch);
            if (rec != null) rec.HostShadow = true;
            ch.gameObject.SetActive(true);
            HostLoads++;
            CtLog.Info($"[Chambers] host loaded {ch.name} for {(rec != null ? rec.LoaderId.ToString() : "?")} as level {(rec != null ? rec.Level : 0)} (live, offset)");
            return false;
        }

        internal static void AfterLoad(UT_ChamberLoader l)
        {
            if (!Net.IsClient || !IsNetworked(l)) return;
            var ch = GameFields.ChamberLoaderSpawned(l);
            if (ch == null) return;
            var rec = Register(l, ch);
            if (rec == null) return;
            Requests++;
            Net.Send(new ChamberLoadRequest { Loader = rec.LoaderId }, Target.Host);
        }

        internal static bool BeforeEnter(UT_ChamberLoader l)
        {
            if (!Net.Active || !IsNetworked(l) || !Computers.AtComputer()) return true;
            _entering = l;
            return false;
        }

        private static void TickEntering()
        {
            if (_entering is null) return;
            var l = _entering;
            _entering = null;
            var me = ENT_Player.GetPlayer();
            if (l == null || me == null || me.dead) return;
            Computers.Leave();
            CtLog.Info($"[Chambers] the local player left the computer to enter the bazaar at {l.name}");
            using (InteractScope.Apply()) l.EnterChamber();
        }

        internal static void AfterEnter(UT_ChamberLoader l)
        {
            if (l != null && _byLoader.TryGetValue(l, out var r)) { r.LocalInside = true; CtLog.Info($"[Chambers] local player entered {r.Chamber?.name} (level {r.Level})"); }
        }

        internal static bool BeforeLeave(UT_ChamberLoader l)
        {
            if (l != null && _entering == l) _entering = null;
            if (!Net.Active || l == null || !_byLoader.TryGetValue(l, out var r)) return true;
            if (!r.LocalInside) return false;
            r.LocalInside = false;
            if (Net.IsHost)
            {
                AccessTools.Method(typeof(WorldLoader), "ShowWorld")?.Invoke(null, null);
                WorldLoader.SetCurrentNonLevelParent(null);
                ENT_Player.playerObject?.Teleport(ExitPos(l), ExitRot(l));
                l.leaveEvent?.Invoke();
                CtLog.Info($"[Chambers] local player left {r.Chamber?.name}; kept live for the others");
                return false;
            }
            l.destroyChamberOnExit = false;
            return true;
        }

        private static void OnRequest(ChamberLoadRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            if (!StaticIds.TryResolve(m.Loader, out var t) || t == null) { CtLog.Warn($"[Chambers] request for unknown loader {m.Loader}"); return; }
            var l = t.GetComponent<UT_ChamberLoader>();
            if (l == null || !IsNetworked(l)) return;
            if (GameFields.ChamberLoaderSpawned(l) != null) return;
            try { l.LoadChamber(); } catch (Exception e) { CtLog.Error("[Chambers] host load", e); }
        }

        private static Rec Register(UT_ChamberLoader l, M_Chamber ch)
        {
            if (!StaticIds.TryGet(l.transform, out var lid) || !lid.IsStatic) { CtLog.Warn($"[Chambers] loader {l.name} has no static id; chamber not networked"); return null; }
            ushort level = LevelFor(lid);
            if (_byLevel.TryGetValue(level, out var other) && other.Chamber != null && other.Loader != l)
            {
                CtLog.Warn($"[Chambers] level id {level} already used by {other.Chamber.name}; {ch.name} not networked");
                return null;
            }
            if (_byLoader.TryGetValue(l, out var old)) Forget(old);
            var rec = new Rec { Loader = l, LoaderId = lid, Chamber = ch, Level = level, Local = BoxCorners.MeshLocal(ch.transform, 250f, 60f, 4f) };
            _byLevel[level] = rec; _byLoader[l] = rec;
            LevelSpace.Register(level, ch.transform);
            uint hash = StaticIds.IndexLevel(level, ch.transform);
            WrapLocate();
            Registered++;
            CtLog.Info($"[Chambers] {ch.name} (loader {lid}) is level {level}, hash {hash:X8}, bounds {rec.Local.size}");
            return rec;
        }

        private static void Forget(Rec r)
        {
            StaticIds.Forget(r.Level);
            LevelSpace.Unregister(r.Level);
            _byLevel.Remove(r.Level);
            if (r.Loader != null) _byLoader.Remove(r.Loader);
        }

        private static void WrapLocate()
        {
            if (_myLocate != null && LevelSpace.Locate == _myLocate) return;
            _innerLocate = LevelSpace.Locate;
            _myLocate = p =>
            {
                foreach (var r in _byLevel.Values)
                {
                    if (r.Chamber == null || !r.Chamber.gameObject.activeInHierarchy) continue;
                    if (r.Local.Contains(r.Chamber.transform.InverseTransformPoint(p))) return r.Level;
                }
                ushort pc = PrivateChambers.Locate(p);
                if (pc != LevelSpace.NoLevel) return pc;
                return _innerLocate != null ? _innerLocate(p) : LevelSpace.NoLevel;
            };
            LevelSpace.Locate = _myLocate;
        }

        internal static void EnsureLocate() => WrapLocate();

        internal static void Tick()
        {
            if (_myLocate != null && LevelSpace.Locate != _myLocate) WrapLocate();
            TickEntering();
            if (_byLevel.Count == 0) return;
            List<Rec> gone = null;
            foreach (var r in _byLevel.Values) if (r.Chamber == null) (gone ?? (gone = new List<Rec>())).Add(r);
            if (gone != null) foreach (var r in gone) { CtLog.Info($"[Chambers] chamber level {r.Level} destroyed"); Forget(r); }
        }

        public static string Describe()
        {
            var sb = new System.Text.StringBuilder($"chambers={_byLevel.Count} registered={Registered} requests={Requests} hostLoads={HostLoads}");
            foreach (var r in _byLevel.Values)
                sb.Append($" [{r.Level}:{(r.Chamber != null ? r.Chamber.name : "-")}{(r.LocalInside ? " inside" : "")}{(r.HostShadow ? " live" : "")}]");
            return sb.Append(" | ").Append(BazaarSales.Describe()).ToString();
        }

        internal static UT_ChamberLoader NearestLoader(Vector3 p)
        {
            UT_ChamberLoader best = null; float bd = float.MaxValue;
            foreach (var l in UnityEngine.Object.FindObjectsByType<UT_ChamberLoader>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!IsNetworked(l)) continue;
                float d = (l.transform.position - p).sqrMagnitude;
                if (d < bd) { bd = d; best = l; }
            }
            return best;
        }

        internal static bool LocalInsideAny()
        {
            foreach (var r in _byLevel.Values) if (r.LocalInside) return true;
            return false;
        }
    }

    public sealed class ChambersModule : CtModule
    {
        public override string Name => "Chambers";
        public override int Order => 32;
        public override void Init() { Chambers.Init(); BazaarSales.Init(); }
        public override void Update() { if (Net.Active) { Chambers.Tick(); BazaarSales.Tick(); } }
        public override void OnSessionEnded(string reason) { Chambers.Reset(); BazaarSales.Reset(); }
        public override void OnSceneLoaded(string sceneName) { Chambers.Reset(); BazaarSales.Reset(); }
        public override void OnPeerJoined(NetPeerInfo peer) => BazaarSales.SendTo(peer.Id);
    }

    [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LoadChamber))]
    internal static class Patch_UT_ChamberLoader_LoadChamber
    {
        private static bool Prefix(UT_ChamberLoader __instance) => Chambers.BeforeLoad(__instance);
        private static void Postfix(UT_ChamberLoader __instance) { try { Chambers.AfterLoad(__instance); } catch (Exception e) { CtLog.Error("[Chambers] load", e); } }
    }

    [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.EnterChamber))]
    internal static class Patch_UT_ChamberLoader_EnterChamber
    {
        private static bool Prefix(UT_ChamberLoader __instance) => Chambers.BeforeEnter(__instance);
        private static void Postfix(UT_ChamberLoader __instance, bool __runOriginal) { if (__runOriginal) Chambers.AfterEnter(__instance); }
    }

    [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LeaveChamber))]
    internal static class Patch_UT_ChamberLoader_LeaveChamber
    {
        private static bool Prefix(UT_ChamberLoader __instance) => Chambers.BeforeLeave(__instance);
    }
}
