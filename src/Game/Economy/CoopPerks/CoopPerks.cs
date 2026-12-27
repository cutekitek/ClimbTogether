using System;
using System.Collections.Generic;
using System.IO;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    public static class CoopPerkIds
    {
        public const string Prefix = "Perk_CT_";
        public const string LegUp = "Perk_CT_LegUp";
        public const string StrengthInNumbers = "Perk_CT_StrengthInNumbers";
        public const string SurvivorsGuilt = "Perk_CT_SurvivorsGuilt";
        public const string SpookyAction = "Perk_CT_SpookyAction";
        public const string EntangledPouchPerk = "Perk_CT_EntangledPouch";
        public const string EntangledPouchTrinket = "Trinket_CT_EntangledPouch";
        public const string ChainedPerk = "Perk_CT_ChainedTogether";
        public const string ChainedBinding = "Binding_CT_ChainedTogether";
        public const string ChainedFlag = "ct_chainedtogether";

        public static bool IsOurs(string id) => id != null && id.StartsWith(Prefix, StringComparison.Ordinal);
    }

    public static class CoopPerks
    {
        private const string DatabaseId = "ClimbTogether";

        private static readonly Dictionary<string, Perk> _assets = new Dictionary<string, Perk>(StringComparer.Ordinal);
        private static Trinket _trinket, _chained;
        private static bool _registered;
        private static float _nextTry;
        private static float _nextListSync;

        public static Trinket Trinket => _trinket;
        public static bool Registered => _registered;

        public static Perk Asset(string id) => id != null && _assets.TryGetValue(id, out var p) ? p : null;

        public static bool Offerable => CoopPerkConfig.Enabled && Net.PlayerCount >= 2;

        public static bool LocalHas(string id)
        {
            var p = ENT_Player.GetPlayer();
            return p != null && p.perks != null && p.HasPerk(id);
        }

        public static bool Owns(byte peer, string id)
        {
            if (!Net.Active) return false;
            return peer == Net.LocalPeer ? LocalHas(id) : Perks.RemoteHas(peer, id);
        }

        public static float StackEval(Perk asset, int stacks)
        {
            if (asset == null || stacks <= 0) return 0f;
            float v = 1f;
            int max = Mathf.Max(1, asset.stackMax);
            if (asset.multiplierCurve != null)
                for (int i = 1; i < Mathf.Min(stacks, max); i++) v += asset.multiplierCurve.Evaluate((float)i / max);
            return v;
        }

        public static void Tick()
        {
            if (!_registered && Time.unscaledTime >= _nextTry)
            {
                _nextTry = Time.unscaledTime + 1f;
                TryRegister();
            }
            if (_registered && Time.unscaledTime >= _nextListSync)
            {
                _nextListSync = Time.unscaledTime + 1f;
                SyncTrinketLists();
            }
        }

        private static void TryRegister()
        {
            if (!GameAssets.Ready) return;
            try
            {
                var template = PickTemplate();
                if (template == null) { CtLog.Warn("[CoopPerks] no paid standard perk to copy the card art from yet"); _nextTry = Time.unscaledTime + 10f; return; }
                CtLog.Info($"[CoopPerks] card frame and type copied from {template.id} ({template.perkType}, tags {string.Join(",", template.tags)})");
                Build(template);
                var db = ScriptableObject.CreateInstance<WKAssetDatabase>();
                db.name = DatabaseId;
                db.id = DatabaseId;
                FillLists(db);
                db.perkAssets = new List<Perk>(_assets.Values);
                db.trinketAssets = new List<Trinket> { _trinket, _chained };
                UnityEngine.Object.DontDestroyOnLoad(db);
                CL_AssetManager.AddNewDatabase(DatabaseId, db);
                _registered = true;
                CtLog.Info($"[CoopPerks] registered {_assets.Count} perks, {_trinket.name} and {_chained.name} (art from {ArtDir})");
            }
            catch (Exception e) { CtLog.Error("[CoopPerks] registering perks", e); _nextTry = Time.unscaledTime + 30f; }
        }

        private static void FillLists(WKAssetDatabase db)
        {
            foreach (var f in typeof(WKAssetDatabase).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            {
                var t = f.FieldType;
                if (!t.IsGenericType || t.GetGenericTypeDefinition() != typeof(List<>) || f.GetValue(db) != null) continue;
                f.SetValue(db, Activator.CreateInstance(t));
            }
        }

        private static Perk PickTemplate()
        {
            Perk best = null;
            foreach (var p in GameAssets.All(db => db.perkAssets))
            {
                if (p == null || CoopPerkIds.IsOurs(p.id)) continue;
                if (p.spawnPool != Perk.PerkPool.standard || p.cost <= 0 || p.perkCard == null || p.perkFrame == null || p.icon == null) continue;
                if (p.tags == null || !p.tags.Contains("standard") || !p.tags.Contains("tier2")) continue;
                bool orange = p.perkType == Perk.PerkType.orange, bestOrange = best != null && best.perkType == Perk.PerkType.orange;
                if (best == null || (orange && !bestOrange) || (orange == bestOrange && string.CompareOrdinal(p.id, best.id) < 0)) best = p;
            }
            return best;
        }

        private static void Build(Perk template)
        {
            Add(Make(template, CoopPerkIds.LegUp, "Leg Up", 5, 1, false,
                "Teammates hanging from you drain grip half as fast and jump 50% higher off your hand. Their weight no longer drags you down, and you drain 20% less grip while carrying them.",
                "Give a teammate a leg up. They'll get the next one."));
            Add(Make(template, CoopPerkIds.StrengthInNumbers, "Strength in Numbers", 10, 3, true,
                "You and everyone within 40 m (full effect within 16 m) gain +10% speed, climb speed, jump height and stamina regen for each living teammate near you (up to 3). Other carriers add to it, up to +45%.",
                "Alone, a roach. Together, an infestation."));
            Add(Make(template, CoopPerkIds.SurvivorsGuilt, "Survivor's Guilt", 5, 1, false,
                "When every teammate is dead: +50% speed and climb speed, +30% jump height, +50% stamina regen and 33% less grip drain. Respawning your team costs half.",
                "You should have waited for them."));
            Add(Make(template, CoopPerkIds.SpookyAction, "Spooky Action", 10, 1, false,
                "Hold drop with a free hand while aiming at a teammate within 30 m, even through walls, to teleport to them. Crouch while doing it to pull them to you instead. 30 s cooldown.",
                "Spooky action at a distance. Mostly spooky."));

            var pouchPerk = Make(template, CoopPerkIds.EntangledPouchPerk, "Entangled Pouch", 0, 1, false, EntangledPouchText.Description, EntangledPouchText.Flavor);
            pouchPerk.spawnPool = Perk.PerkPool.never;
            pouchPerk.perkType = Perk.PerkType.trinket;
            pouchPerk.removeOnCleanse = false;
            pouchPerk.tags = new List<string> { "trinket" };
            Add(pouchPerk);

            Trinket tTemplate = null;
            foreach (var t in GameAssets.Trinkets()) if (t != null && !t.isBinding) { tTemplate = t; break; }
            _trinket = ScriptableObject.CreateInstance<Trinket>();
            _trinket.name = CoopPerkIds.EntangledPouchTrinket;
            _trinket.title = "Entangled Pouch";
            _trinket.description = EntangledPouchText.Description;
            _trinket.flavorText = EntangledPouchText.Flavor;
            _trinket.isBinding = false;
            _trinket.cost = tTemplate != null ? tTemplate.cost : 1;
            _trinket.lockIcon = tTemplate != null ? tTemplate.lockIcon : null;
            _trinket.icon = LoadSprite(Path.Combine(ArtDir, "trinkets", CoopPerkIds.EntangledPouchTrinket + ".png"), tTemplate != null ? tTemplate.icon : null, FilterMode.Point) ?? tTemplate?.icon;
            _trinket.itemsToGrant = new List<Item_Object>();
            _trinket.perksToGrant = new List<Perk> { pouchPerk };
            _trinket.pouchesToGrant = 0;
            _trinket.progressionUnlock = null;
            _trinket.scoreMultiplierBonus = -0.1f;
            _trinket.scoreBonus = 0f;
            _trinket.comingSoon = false;
            _trinket.settingBlacklist = new List<string>();
            _trinket.activateOrder = 0;
            UnityEngine.Object.DontDestroyOnLoad(_trinket);
            pouchPerk.icon = _trinket.icon ?? pouchPerk.icon;
            BuildChained(template);
        }

        private static void BuildChained(Perk template)
        {
            var perk = Make(template, CoopPerkIds.ChainedPerk, "Chained Together", 0, 1, false, ChainedText.Description, ChainedText.Flavor);
            perk.spawnPool = Perk.PerkPool.never;
            perk.perkType = Perk.PerkType.binding;
            perk.removeOnCleanse = false;
            perk.tags = new List<string> { "binding" };
            perk.flags = new List<string> { CoopPerkIds.ChainedFlag };
            Add(perk);

            Trinket like = null;
            foreach (var t in GameAssets.Trinkets()) if (t != null && t.isBinding && !t.comingSoon) { like = t; break; }
            _chained = ScriptableObject.CreateInstance<Trinket>();
            _chained.name = CoopPerkIds.ChainedBinding;
            _chained.title = "Chained Together";
            _chained.description = ChainedText.Description;
            _chained.flavorText = ChainedText.Flavor;
            _chained.isBinding = true;
            _chained.cost = like != null ? like.cost : 1;
            _chained.lockIcon = like != null ? like.lockIcon : null;
            _chained.icon = LoadSprite(Path.Combine(ArtDir, "trinkets", CoopPerkIds.ChainedBinding + ".png"), like != null ? like.icon : null, FilterMode.Point) ?? like?.icon;
            _chained.itemsToGrant = new List<Item_Object>();
            _chained.perksToGrant = new List<Perk> { perk };
            _chained.scoreMultiplierBonus = like != null ? like.scoreMultiplierBonus : 0.1f;
            _chained.settingBlacklist = new List<string>();
            UnityEngine.Object.DontDestroyOnLoad(_chained);
            perk.icon = _chained.icon ?? perk.icon;
        }

        private static void Add(Perk p) => _assets[p.id] = p;

        private static Perk Make(Perk template, string id, string title, int cost, int stackMax, bool canStack, string description, string flavor)
        {
            var p = UnityEngine.Object.Instantiate(template);
            p.name = id;
            p.id = id;
            p.title = title;
            p.description = description;
            p.flavorText = flavor;
            p.cost = cost;
            p.stackMax = stackMax;
            p.canStack = canStack;
            p.stackAmount = 0;
            p.spawnPool = Perk.PerkPool.standard;
            p.spawnInEndless = true;
            p.competitive = true;
            p.tags = template.tags != null ? new List<string>(template.tags) : new List<string> { "standard", "tier2" };
            p.useBuff = false;
            p.buff = new BuffContainer { id = "", buffs = new List<BuffContainer.Buff>(), loseOverTime = false };
            p.useBaseBuff = false;
            p.baseBuff = new BuffContainer { id = "", buffs = new List<BuffContainer.Buff>(), loseOverTime = false };
            p.buffMultiplier = 1f;
            p.flags = new List<string>();
            p.playerTag = new List<string>();
            p.modules = new List<PerkModule>();
            p.perkBlacklist = null;
            p.perkWhitelist = null;
            p.unlockProgressionID = "";
            p.unlockXP = 0;
            if (p.multiplierCurve == null || p.multiplierCurve.length == 0) p.multiplierCurve = AnimationCurve.Linear(0f, 1f, 1f, 0.5f);
            p.icon = LoadSprite(Path.Combine(ArtDir, "perks", id + ".png"), template.icon, FilterMode.Bilinear) ?? template.icon;
            p.perkCard = LoadSprite(Path.Combine(ArtDir, "perks", id + "_card.png"), template.perkCard, FilterMode.Bilinear) ?? template.perkCard;
            p.perkFrame = template.perkFrame;
            UnityEngine.Object.DontDestroyOnLoad(p);
            return p;
        }

        internal static string ArtDir
        {
            get
            {
                string dll = typeof(CoopPerks).Assembly.Location;
                return Path.Combine(string.IsNullOrEmpty(dll) ? "." : Path.GetDirectoryName(dll), "assets");
            }
        }

        private static Sprite LoadSprite(string path, Sprite like, FilterMode filter)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!tex.LoadImage(File.ReadAllBytes(path))) { UnityEngine.Object.Destroy(tex); return null; }
                tex.filterMode = filter;
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.name = Path.GetFileNameWithoutExtension(path);
                UnityEngine.Object.DontDestroyOnLoad(tex);
                float ppu = 100f;
                if (like != null && like.rect.width > 0f) ppu = like.pixelsPerUnit * tex.width / like.rect.width;
                var s = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), ppu);
                s.name = tex.name;
                UnityEngine.Object.DontDestroyOnLoad(s);
                return s;
            }
            catch (Exception e) { CtLog.Warn($"[CoopPerks] art {path}: {e.Message}"); return null; }
        }

        private static bool _reloading;

        internal static bool SyncTrinketLists()
        {
            if (_trinket == null) return false;
            bool want = CoopPerkConfig.Enabled, changed = false;
            foreach (var mode in GameAssets.Gamemodes())
            {
                changed |= Offer(mode?.availableTrinkets?.trinkets, _trinket, want);
                changed |= Offer(mode?.availableTrinkets?.bindings, _chained, Net.Active);
            }
            if (changed && !_reloading) ReloadPickers();
            return changed;
        }

        private static bool Offer(List<Trinket> list, Trinket t, bool want)
        {
            if (list == null || t == null) return false;
            bool has = list.Contains(t);
            if (want == has || want && list.Count == 0) return false;
            if (want) list.Add(t); else list.Remove(t);
            return true;
        }

        internal static void SyncBeforePickerReload()
        {
            if (_reloading) return;
            _reloading = true;
            try { SyncTrinketLists(); } finally { _reloading = false; }
        }

        private static void ReloadPickers()
        {
            _reloading = true;
            try
            {
                foreach (var picker in UnityEngine.Object.FindObjectsByType<UI_TrinketPicker>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                {
                    if (picker == null || !picker.isActiveAndEnabled) continue;
                    try { picker.ReloadTrinkets(); CtLog.Info("[CoopPerks] trinket picker reloaded (co-op perks " + (CoopPerkConfig.Enabled ? "on" : "off") + ")"); }
                    catch (Exception e) { CtLog.Warn("[CoopPerks] trinket picker reload: " + e.Message); }
                }
            }
            finally { _reloading = false; }
        }

        internal static void EnsureModules(Perk p)
        {
            if (p == null || !CoopPerkIds.IsOurs(p.id)) return;
            if (p.modules == null) p.modules = new List<PerkModule>();
            p.modules.RemoveAll(m => m == null);
            Type want = ModuleType(p.id);
            if (want == null) return;
            foreach (var m in p.modules) if (m != null && m.GetType() == want) return;
            p.modules.Add((PerkModule)Activator.CreateInstance(want));
        }

        private static Type ModuleType(string id)
        {
            switch (id)
            {
                case CoopPerkIds.LegUp: return typeof(PerkModule_LegUp);
                case CoopPerkIds.StrengthInNumbers: return typeof(PerkModule_StrengthInNumbers);
                case CoopPerkIds.SurvivorsGuilt: return typeof(PerkModule_SurvivorsGuilt);
                case CoopPerkIds.SpookyAction: return typeof(PerkModule_SpookyAction);
                case CoopPerkIds.EntangledPouchPerk: return typeof(PerkModule_EntangledPouch);
                default: return null;
            }
        }

        public static string Describe()
        {
            var p = ENT_Player.GetPlayer();
            var mine = new List<string>();
            if (p != null && p.perks != null) foreach (var k in p.perks) if (k != null && CoopPerkIds.IsOurs(k.id)) mine.Add(k.id + "x" + k.stackAmount);
            return $"coop perks {(CoopPerkConfig.Enabled ? "on" : "off")} registered={_registered} offerable={Offerable} mine=[{string.Join(",", mine)}]";
        }
    }

    internal static class EntangledPouchText
    {
        public const string Description = "A pouch shared by everyone who carries one. Holds 5 items, +2 for each other carrier. Items of any kind can mix.";
        public const string Flavor = "Whatever goes in, goes in everywhere. Don't ask where \"everywhere\" is.";
    }

    internal static class ChainedText
    {
        public const string Description = "All players are tied together by a rope. It snags on corners, and whoever hangs from it weighs on everyone holding on. A closing door cuts it, and a player it leaves tied to nobody dies.";
        public const string Flavor = "Your problems are now everyone's problems.";
    }

    public sealed class CoopPerksModule : CtModule
    {
        public override string Name => "CoopPerks";
        public override int Order => 42;

        public override void Init()
        {
            CoopPerkConfig.Setting.Bind();
            SpookyNet.Init();
            EntangledStore.Init();
        }

        public override void Update()
        {
            CoopPerks.Tick();
            if (!Net.Active) { LegUp.Reset(); StrengthInNumbers.Reset(); SpookyAction.ResetGlobal(); return; }
            LegUp.Tick();
            StrengthInNumbers.Tick();
            SpookyAction.TickGlobal();
            EntangledStore.Tick();
        }

        public override void OnSessionStarted() { SpookyNet.Reset(); EntangledStore.Reset(); }
        public override void OnSessionEnded(string reason) { SpookyNet.Reset(); EntangledStore.Reset(); LegUp.Reset(); StrengthInNumbers.Reset(); SpookyAction.ResetGlobal(); }
        public override void OnPeerJoined(NetPeerInfo peer) => EntangledStore.OnPeerJoined(peer.Id);
        public override void OnPeerLeftRun(NetPeerInfo peer) { SpookyNet.OnPeerLeft(peer.Id); EntangledStore.OnPeerLeft(peer.Id); }
    }


    [HarmonyPatch(typeof(UI_TrinketPicker), nameof(UI_TrinketPicker.ReloadTrinkets))]
    internal static class Patch_TrinketPicker_ReloadTrinkets_Coop
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix() => CoopPerks.SyncBeforePickerReload();
    }

    [HarmonyPatch(typeof(Perk), nameof(Perk.CanSpawn))]
    internal static class Patch_Perk_CanSpawn_Coop
    {
        private static void Postfix(Perk __instance, ref bool __result)
        {
            if (__result && __instance != null && CoopPerkIds.IsOurs(__instance.id) && (!CoopPerks.Offerable || __instance.spawnPool == Perk.PerkPool.never)) __result = false;
        }
    }

    [HarmonyPatch(typeof(Perk), nameof(Perk.Initialize))]
    internal static class Patch_Perk_Initialize_Coop
    {
        private static void Prefix(Perk __instance) => CoopPerks.EnsureModules(__instance);
    }

    [HarmonyPatch(typeof(Trinket), nameof(Trinket.Activate))]
    internal static class Patch_Trinket_Activate_Coop
    {
        private static bool Prefix(Trinket __instance)
        {
            if (__instance == null || __instance.name != CoopPerkIds.EntangledPouchTrinket || CoopPerkConfig.Enabled) return true;
            CtLog.Info("[CoopPerks] Entangled Pouch skipped: co-op perks are off or this is not a multiplayer run");
            return false;
        }
    }

    [HarmonyPatch(typeof(StatManager.SaveData), nameof(StatManager.SaveData.GetGamemodeTrinkets))]
    internal static class Patch_SaveData_GetGamemodeTrinkets_Coop
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(ref List<string> __result)
        {
            if (__result == null || CoopPerkConfig.Enabled || !__result.Contains(CoopPerkIds.EntangledPouchTrinket)) return;
            __result = new List<string>(__result);
            __result.RemoveAll(n => n == CoopPerkIds.EntangledPouchTrinket);
        }
    }

    [HarmonyPatch(typeof(StatManager.SaveData), nameof(StatManager.SaveData.GetGamemodeTrinkets))]
    internal static class Patch_SaveData_GetGamemodeTrinkets_Chained
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(ref List<string> __result)
        {
            if (__result == null || Net.Active || !__result.Contains(CoopPerkIds.ChainedBinding)) return;
            __result = new List<string>(__result);
            __result.RemoveAll(n => n == CoopPerkIds.ChainedBinding);
        }
    }
}
