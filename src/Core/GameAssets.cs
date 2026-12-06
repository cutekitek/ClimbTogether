using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether
{
    public static class GameAssets
    {
        private static readonly FieldInfo _databases = AccessTools.Field(typeof(CL_AssetManager), "databases");

        public static bool Ready
        {
            get
            {
                try { return _databases?.GetValue(null) is ICollection c && c.Count > 0; }
                catch { return false; }
            }
        }

        public static IEnumerable<WKAssetDatabase> Databases()
        {
            if (!(_databases?.GetValue(null) is IEnumerable holders)) yield break;
            foreach (var holder in holders)
            {
                if (holder == null) continue;
                if (AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) is WKAssetDatabase db && db != null) yield return db;
            }
        }

        public static IEnumerable<T> All<T>(Func<WKAssetDatabase, IEnumerable<T>> list) where T : UnityEngine.Object
        {
            foreach (var db in Databases())
            {
                var items = list(db);
                if (items == null) continue;
                foreach (var t in items) if (t != null) yield return t;
            }
        }

        public static IEnumerable<GameObject> EntityPrefabs() => All(db => db.entityPrefabs);

        public static IEnumerable<GameObject> ItemPrefabs() => All(db => db.itemPrefabs);

        public static IEnumerable<M_Gamemode> Gamemodes() => All(db => db.gamemodeAssets);

        public static IEnumerable<Trinket> Trinkets() => All(db => db.trinketAssets);

        public static M_Gamemode FindGamemode(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var gm in Gamemodes())
                if (gm.name == name || gm.gamemodeName == name) return gm;
            foreach (var gm in Gamemodes())
                if (gm.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || (gm.gamemodeName ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return gm;
            return null;
        }
    }
}
