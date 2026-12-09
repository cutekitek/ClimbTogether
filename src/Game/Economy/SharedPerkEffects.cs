using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ClimbTogether.Game.Entities;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy
{
    [NetMessage(MsgIds.EconomyBase + 11, HostOnly = true, RateLimit = 10)]
    public struct TeamPerksMsg : INetMessage
    {
        public string[] Ids;
        public void Write(BitWriter w)
        {
            int n = Ids == null ? 0 : Math.Min(Ids.Length, 128);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) w.WriteString(Ids[i] ?? "", 96);
        }
        public void Read(BitReader r)
        {
            uint n = Math.Min(r.ReadVarUInt(), 128u);
            Ids = new string[n];
            for (int i = 0; i < n && !r.Overflow; i++) Ids[i] = r.ReadString(96);
        }
    }

    internal static class SharedPerkEffects
    {
        internal static readonly string[] TraderTeamPerks = { "Perk_PheromoneGlands", "Perk_U_T4_FunniestTimeline" };

        private static SortedSet<string> _team = new SortedSet<string>(StringComparer.Ordinal);
        private static bool _haveHostSet;
        private static string _lastSentSig = "";
        private static float _nextTick;
        private static readonly HashSet<string> _managedFlags = new HashSet<string>();
        private static Dictionary<string, Perk> _assets;
        private static readonly Dictionary<string, float> _lastCheck = new Dictionary<string, float>();
        internal static int TeamScope;
        public static int Checks, TeamHits, TraderHits;

        public static void Init() => Net.On<TeamPerksMsg>(OnTeamPerks);

        public static void Reset()
        {
            _team = new SortedSet<string>(StringComparer.Ordinal); _haveHostSet = false; _lastSentSig = "";
            _managedFlags.Clear(); _lastCheck.Clear(); TeamScope = 0;
        }

        internal static ICollection<string> Team
        {
            get
            {
                if (!Net.Active) return null;
                if (Net.IsClient && _haveHostSet) return _team;
                if (Net.IsClient) return Compute();
                return _team;
            }
        }

        internal static bool TeamHas(string id)
        {
            var t = Team;
            return t != null && !string.IsNullOrEmpty(id) && t.Contains(id);
        }

        private static SortedSet<string> Compute()
        {
            var lists = new List<IEnumerable<string>>();
            var p = ENT_Player.GetPlayer();
            if (p != null && p.perks != null) lists.Add(p.perks.Where(x => x != null).Select(x => x.id));
            foreach (var peer in Net.Peers)
            {
                if (peer.Id == Net.LocalPeer) continue;
                string s = Perks.RemoteSummary(peer.Id);
                if (!string.IsNullOrEmpty(s)) lists.Add(s.Split(','));
            }
            return EconomyMath.TeamPerks(lists);
        }

        public static void TickHost()
        {
            if (Time.unscaledTime < _nextTick) return;
            _nextTick = Time.unscaledTime + 1f;
            var team = Compute();
            string sig = string.Join(",", team);
            if (sig != _lastSentSig)
            {
                _lastSentSig = sig;
                _team = team;
                CtLog.Info($"[Economy] team perks: {(sig.Length > 0 ? sig : "none")}");
                Net.Send(new TeamPerksMsg { Ids = team.ToArray() }, Target.Others, Delivery.Reliable);
            }
            SyncFlags();
        }

        internal static void OnPeerJoined()
        {
            _lastSentSig = "";
            _nextTick = 0f;
        }

        private static void OnTeamPerks(TeamPerksMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost || m.Ids == null) return;
            ApplyHostTeam(m.Ids);
        }

        private static void ApplyHostTeam(IEnumerable<string> ids)
        {
            _team = new SortedSet<string>(ids.Where(s => !string.IsNullOrEmpty(s)), StringComparer.Ordinal);
            _haveHostSet = true;
            CtLog.Info($"[Economy] host team perks: {(_team.Count > 0 ? string.Join(",", _team) : "none")}");
        }

        internal static void WriteJoin(BitWriter w) => new TeamPerksMsg { Ids = _team.ToArray() }.Write(w);

        internal static void ReadJoin(BitReader r)
        {
            var m = default(TeamPerksMsg);
            m.Read(r);
            if (r.Overflow || m.Ids == null || Net.IsHost) return;
            ApplyHostTeam(m.Ids);
        }

        private static Perk Asset(string id)
        {
            if (_assets == null)
            {
                var db = CL_AssetManager.GetFullCombinedAssetDatabase();
                if (db?.perkAssets == null) return null;
                _assets = new Dictionary<string, Perk>(StringComparer.Ordinal);
                foreach (var p in db.perkAssets) if (p != null && !string.IsNullOrEmpty(p.id) && !_assets.ContainsKey(p.id)) _assets[p.id] = p;
            }
            return _assets.TryGetValue(id, out var a) ? a : null;
        }

        private static void SyncFlags()
        {
            if (CL_GameManager.gMan == null) return;
            var wanted = new HashSet<string>();
            foreach (var id in _team)
            {
                var a = Asset(id);
                if (a?.flags != null) foreach (var f in a.flags) if (!string.IsNullOrEmpty(f)) wanted.Add(f);
            }
            EconomyMath.FlagChanges(wanted, _managedFlags, out var set, out var clear);
            try
            {
                foreach (var f in set)
                    if (!CL_GameManager.HasActiveFlag(f)) { CL_GameManager.SetGameFlag(f, true); CtLog.Info($"[Economy] perk flag {f} on (a player owns a perk that sets it)"); }
                foreach (var f in clear)
                    if (CL_GameManager.HasActiveFlag(f)) { CL_GameManager.SetGameFlag(f, false); CtLog.Info($"[Economy] perk flag {f} off (no player owns a perk that sets it)"); }
            }
            catch (Exception e) { CtLog.Debug("[Economy] perk flags: " + e.Message); }
            _managedFlags.Clear();
            foreach (var f in wanted) _managedFlags.Add(f);
        }

        internal static float SpawnCheck(SSM_PerkChecker c)
        {
            string id = c.perk != null ? c.perk.id : c.perkID;
            float v = EconomyMath.SpawnCheck(Team, id, c.trueValue, c.falseValue);
            Checks++;
            if (v == c.trueValue && v != c.falseValue) TeamHits++;
            string key = id + "|" + c.trueValue + "|" + c.falseValue;
            if (!_lastCheck.TryGetValue(key, out float last) || last != v)
            {
                _lastCheck[key] = v;
                var me = ENT_Player.GetPlayer();
                bool own = me != null && !string.IsNullOrEmpty(id) && me.HasPerk(id);
                CtLog.Info($"[Economy] spawn check {id} (true {c.trueValue}, false {c.falseValue}) = {v} (team {(TeamHas(id) ? "has" : "lacks")} it, this player {(own ? "has" : "lacks")} it)");
            }
            return v;
        }

        internal static bool TraderHasPerk(ENT_Player p, string id)
        {
            if (TeamScope <= 0 || !Net.Active || p == null || p != ENT_Player.GetPlayer() || Array.IndexOf(TraderTeamPerks, id) < 0 || !TeamHas(id)) return false;
            TraderHits++;
            return true;
        }

        public static float TeamMassBuff(float vanilla, string key)
        {
            if (!Net.IsHost) return vanilla;
            var me = ENT_Player.GetPlayer();
            float local = 0f;
            try { if (me != null && me.curBuffs != null) local = me.curBuffs.GetBuff(key); } catch { }
            return MassControl.BuffFor(local, key);
        }

        public static string MassProbe()
        {
            var f = DEN_DeathFloor.instance;
            var me = ENT_Player.GetPlayer();
            float lm = 0f;
            try { if (me != null) lm = me.curBuffs.GetBuff("massSpeedMult"); } catch { }
            string s = $"local massSpeedMult {lm:0.###}, team massSpeedMult {TeamMassBuff(lm, "massSpeedMult"):0.###}, massSlow {TeamMassBuff(0f, "massSlow"):0.###}, massResist {TeamMassBuff(0f, "massResist"):0.###}";
            if (f != null)
            {
                float y = f.transform.position.y, t = Time.time;
                string rate = _probeT > 0f && t > _probeT ? $"{(y - _probeY) / (t - _probeT):0.###} m/s" : "-";
                _probeY = y; _probeT = t;
                s += $"; floor y {y:0.00} climb {rate}, floor read massSpeedMult {FloorReadSpeedMult:0.###} ({Time.frameCount - FloorReadFrame} frames ago)";
            }
            return s;
        }

        private static float _probeY, _probeT;
        internal static float FloorReadSpeedMult;
        internal static int FloorReadFrame;
        internal static bool InFloorUpdate;

        public static string Describe()
            => $"team perks {(Net.IsClient ? (_haveHostSet ? "host" : "local") : "host")} [{string.Join(",", Team ?? new string[0])}] flags [{string.Join(",", _managedFlags)}] checks={Checks} teamHits={TeamHits} traderHits={TraderHits}";
    }


    [HarmonyPatch(typeof(SSM_PerkChecker), nameof(SSM_PerkChecker.Check))]
    internal static class Patch_SSM_PerkChecker_Check
    {
        private static bool Prefix(SSM_PerkChecker __instance, ref float __result)
        {
            if (!Net.Active || __instance == null) return true;
            __result = SharedPerkEffects.SpawnCheck(__instance);
            return false;
        }
    }

    [HarmonyPatch]
    internal static class Patch_RoachTrader_TeamScope
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var upd = AccessTools.Method(typeof(ENV_RoachTrader), "Update");
            if (upd != null) yield return upd;
            var group = AccessTools.Inner(typeof(ENV_RoachTrader), "RoachTradeGroup");
            var spawn = group != null ? AccessTools.Method(group, "Spawn") : null;
            if (spawn != null) yield return spawn;
        }

        private static void Prefix() { if (Net.Active) SharedPerkEffects.TeamScope++; }
        private static Exception Finalizer(Exception __exception) { if (SharedPerkEffects.TeamScope > 0) SharedPerkEffects.TeamScope--; return __exception; }
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.HasPerk), new[] { typeof(string) })]
    internal static class Patch_ENT_Player_HasPerk_Team
    {
        private static void Postfix(ENT_Player __instance, string __0, ref bool __result)
        {
            if (!__result && SharedPerkEffects.TeamScope > 0 && SharedPerkEffects.TraderHasPerk(__instance, __0)) __result = true;
        }
    }

    [HarmonyPatch]
    internal static class Patch_CreatureMassBuffs
    {
        private static readonly string[] Keys = { "massResist", "massSpeedMult", "massSlow" };
        private static readonly MethodInfo TeamBuff = AccessTools.Method(typeof(SharedPerkEffects), nameof(SharedPerkEffects.TeamMassBuff));
        internal static readonly Dictionary<string, int> Sites = new Dictionary<string, int>();

        private static IEnumerable<MethodBase> TargetMethods()
        {
            var list = new List<MethodBase>
            {
                AccessTools.Method(typeof(DEN_Face), nameof(DEN_Face.Update)),
                AccessTools.Method(typeof(DEN_Hunter), "Movement"),
                AccessTools.Method(typeof(DEN_Pseudopod), nameof(DEN_Pseudopod.Update)),
                AccessTools.Method(typeof(DarkMachine.AI.AIC_Face_Stalk), "Execute"),
            };
            foreach (var m in list) if (m != null) yield return m;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var list = new List<CodeInstruction>(instructions);
            int n = 0;
            for (int i = 1; i < list.Count; i++)
            {
                if ((list[i].opcode != System.Reflection.Emit.OpCodes.Callvirt && list[i].opcode != System.Reflection.Emit.OpCodes.Call) || !Equals(list[i].operand, MassTranspiler.GetBuffM)) continue;
                if (list[i - 1].opcode != System.Reflection.Emit.OpCodes.Ldstr || !(list[i - 1].operand is string key) || Array.IndexOf(Keys, key) < 0) continue;
                list.Insert(i + 1, new CodeInstruction(System.Reflection.Emit.OpCodes.Ldstr, key));
                list.Insert(i + 2, new CodeInstruction(System.Reflection.Emit.OpCodes.Call, TeamBuff));
                i += 2; n++;
            }
            Sites[__originalMethod.DeclaringType?.Name + "." + __originalMethod.Name] = n;
            if (n == 0) CtLog.Warn($"[Economy] {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}: no mass buff read found");
            return list;
        }
    }

    [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.Update))]
    internal static class Patch_DeathFloor_UpdateScope
    {
        private static void Prefix() => SharedPerkEffects.InFloorUpdate = Net.IsHost;
        private static Exception Finalizer(Exception __exception) { SharedPerkEffects.InFloorUpdate = false; return __exception; }
    }

    [HarmonyPatch(typeof(MassControl), nameof(MassControl.BuffFor))]
    internal static class Patch_MassControl_BuffFor_Record
    {
        private static void Postfix(string key, float __result)
        {
            if (!SharedPerkEffects.InFloorUpdate || key != "massSpeedMult") return;
            SharedPerkEffects.FloorReadSpeedMult = __result;
            SharedPerkEffects.FloorReadFrame = Time.frameCount;
        }
    }

    public static class SharedPerkEffectsDebug
    {
        public static string Describe() => SharedPerkEffects.Describe() + " | mass buff sites " + string.Join(",", Patch_CreatureMassBuffs.Sites.Select(kv => kv.Key + "=" + kv.Value));
    }
}
