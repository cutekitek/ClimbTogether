using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Economy
{
    /// <summary>
    /// Host: identical entity-replacement scopes from several players' perks count once.
    ///
    /// Bindings and perks with a <c>PerkModule_WorldEntityReplacer</c> (e.g. the "Pitons And Beans" binding: food bars
    /// become beans, most other items are removed) add a <c>CL_GameManager.ReplaceInfo</c> to
    /// <c>gMan.replacementScopes</c>. The host runs them for its own perks and for a proxy of every remote player's perk
    /// (<see cref="Perks"/>). <c>GameEntity.Start</c> applies every matching scope without stopping, and the replaced
    /// entity is destroyed only at the end of the frame, so two identical scopes replace the same food bar twice: two
    /// beans per food bar when both players have the binding (single player: one). Here the second identical scope is
    /// not added; it only counts as an extra owner, so the effect stays while any owner still has the perk.
    /// Different scopes (another replacement prefab, tags or chance) still stack as in vanilla.
    /// </summary>
    internal static class ReplacerDedup
    {
        private sealed class RefEq : IEqualityComparer<CL_GameManager.ReplaceInfo>
        {
            public bool Equals(CL_GameManager.ReplaceInfo a, CL_GameManager.ReplaceInfo b) => ReferenceEquals(a, b);
            public int GetHashCode(CL_GameManager.ReplaceInfo o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        /// <summary>Scope in the game's list → number of perk modules sharing it (absent = 1).</summary>
        private static readonly Dictionary<CL_GameManager.ReplaceInfo, int> _owners = new Dictionary<CL_GameManager.ReplaceInfo, int>(new RefEq());
        /// <summary>Duplicate scope (never added) → the scope in the list it was merged into.</summary>
        private static readonly Dictionary<CL_GameManager.ReplaceInfo, CL_GameManager.ReplaceInfo> _alias = new Dictionary<CL_GameManager.ReplaceInfo, CL_GameManager.ReplaceInfo>(new RefEq());
        private static CL_GameManager _gm;
        public static int Merged;

        private static void SyncGameManager()
        {
            if (ReferenceEquals(_gm, CL_GameManager.gMan)) return;
            _gm = CL_GameManager.gMan;       // new scene: new scope list
            _owners.Clear(); _alias.Clear();
        }

        internal static bool Same(CL_GameManager.ReplaceInfo a, CL_GameManager.ReplaceInfo b)
        {
            if (a == null || b == null) return false;
            return a.replacementPrefab == b.replacementPrefab && a.replaceChance == b.replaceChance
                && a.replaceOnEnable == b.replaceOnEnable && a.disableOnReplace == b.disableOnReplace
                && SameTags(a.entityReplaceTags, b.entityReplaceTags) && SameTags(a.entityIgnoreTags, b.entityIgnoreTags);
        }

        private static bool SameTags(string[] a, string[] b)
        {
            if ((a == null || a.Length == 0) && (b == null || b.Length == 0)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>Initialize prefix (host): merge into an identical scope already in the list. False = skip vanilla.</summary>
        internal static bool BeforeInitialize(PerkModule_WorldEntityReplacer m, Perk p)
        {
            if (!Net.IsHost || m == null || m.replacer == null) return true;
            SyncGameManager();
            var gm = CL_GameManager.gMan;
            if (gm == null || gm.replacementScopes == null) return true;
            CL_GameManager.ReplaceInfo canon = null;
            foreach (var s in gm.replacementScopes) if (!ReferenceEquals(s, m.replacer) && Same(s, m.replacer)) { canon = s; break; }
            if (canon == null) return true;
            Perks.ModulePerk(m) = p;                                   // the base bookkeeping vanilla would do
            _alias[m.replacer] = canon;
            _owners[canon] = (_owners.TryGetValue(canon, out int n) ? n : 1) + 1;
            Merged++;
            CtLog.Info($"[Perks] {p?.name}: identical replacement scope ({(m.replacer.replacementPrefab != null ? m.replacer.replacementPrefab.name : "remove")}) already active, shared ({_owners[canon]} owners)");
            return false;
        }

        /// <summary>OnDestroy prefix (host). Returns the scope the postfix must keep in the list (or null).</summary>
        internal static CL_GameManager.ReplaceInfo BeforeDestroy(PerkModule_WorldEntityReplacer m)
        {
            if (!Net.IsHost || m == null || m.replacer == null) return null;
            SyncGameManager();
            var r = m.replacer;
            if (_alias.TryGetValue(r, out var canon))
            {
                _alias.Remove(r);
                int left = (_owners.TryGetValue(canon, out int n) ? n : 1) - 1;
                if (left <= 0) { _owners.Remove(canon); CL_GameManager.gMan?.replacementScopes?.Remove(canon); }
                else _owners[canon] = left;
                return null;                                           // vanilla removes r, which is not in the list
            }
            if (_owners.TryGetValue(r, out int owners) && owners > 1)
            {
                _owners[r] = owners - 1;                               // other players still have it: keep the scope
                return r;
            }
            return null;
        }

        internal static void AfterDestroy(CL_GameManager.ReplaceInfo keep)
        {
            var list = CL_GameManager.gMan?.replacementScopes;
            if (keep != null && list != null && !list.Contains(keep)) list.Add(keep);
        }
    }

    [HarmonyPatch(typeof(PerkModule_WorldEntityReplacer), nameof(PerkModule_WorldEntityReplacer.Initialize))]
    internal static class Patch_PerkModule_WorldEntityReplacer_Initialize_Dedup
    {
        private static bool Prefix(PerkModule_WorldEntityReplacer __instance, Perk p) => ReplacerDedup.BeforeInitialize(__instance, p);
    }

    [HarmonyPatch(typeof(PerkModule_WorldEntityReplacer), nameof(PerkModule_WorldEntityReplacer.OnDestroy))]
    internal static class Patch_PerkModule_WorldEntityReplacer_OnDestroy_Dedup
    {
        private static void Prefix(PerkModule_WorldEntityReplacer __instance, out CL_GameManager.ReplaceInfo __state) => __state = ReplacerDedup.BeforeDestroy(__instance);
        private static void Postfix(CL_GameManager.ReplaceInfo __state) => ReplacerDedup.AfterDestroy(__state);
    }
}
