using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>How an entity type is networked.</summary>
    public enum EntityFamily : byte
    {
        /// <summary>Ground creatures (DEN_BasicDenizen + walker/climber modules, roaches, crawlers...). Default.</summary>
        Walker = 0,
        /// <summary>Flying creatures (fliers, drones, bloodbugs, gasbags).</summary>
        Flier = 1,
        /// <summary>Static gun turrets: replicated aim + shot events.</summary>
        Turret = 2,
        /// <summary>Barnacles: tongue reach points + grabbed player.</summary>
        Barnacle = 3,
        /// <summary>Segmented chasers (DEN_Hunter): head replicated, body/tendrils simulated locally.</summary>
        Segmented = 4,
        /// <summary>Swarms: root only, sub objects are cosmetic.</summary>
        Swarm = 5,
        /// <summary>Global singletons (DEN_Teeth, DEN_Face).</summary>
        Singleton = 6,
        /// <summary>DEN_Hopper_Tick: can attach to a player (authority moves to the victim).</summary>
        Tick = 7,
        /// <summary>
        /// Player-view dependent scares (look-at checks, camera takeovers): every peer runs its own copy, nothing
        /// is replicated and none of our patches touch them.
        /// </summary>
        LocalScare = 8,
        /// <summary>DEN_VentThing: simulated on the targeted player's machine (authority follows the host's target choice).</summary>
        VentThing = 9,
        /// <summary>Not an entity we handle (players, props, items, bear traps, the death floor...).</summary>
        Excluded = 255,
    }

    /// <summary>Type classification + the reflection lists used by the multi-target patches.</summary>
    public static class EntityFamilies
    {
        private static readonly Dictionary<Type, EntityFamily> _cache = new Dictionary<Type, EntityFamily>();

        /// <summary>Per-player scares: simulated locally on every peer (report 03 R5).</summary>
        private static readonly HashSet<string> LocalScareTypes = new HashSet<string>
        {
            "DEN_Phage", "DEN_Remains_Active", "DEN_Mask", "DEN_EngravedDoor", "DEN_Mother",
        };

        public static EntityFamily Of(GameEntity e) => e == null ? EntityFamily.Excluded : Of(e.GetType());

        public static EntityFamily Of(Type t)
        {
            if (t == null) return EntityFamily.Excluded;
            lock (_cache)
            {
                if (_cache.TryGetValue(t, out var f)) return f;
                f = Classify(t);
                _cache[t] = f;
                return f;
            }
        }

        private static EntityFamily Classify(Type t)
        {
            if (!typeof(AIGameEntity).IsAssignableFrom(t)) return EntityFamily.Excluded; // players, props, mass, rat king...
            if (typeof(ENV_BearTrap).IsAssignableFrom(t)) return EntityFamily.Excluded;   // owned by Interact (ENV_*)
            if (typeof(DEN_VentThing).IsAssignableFrom(t)) return EntityFamily.VentThing;  // was a local scare (play-test 3)
            for (var b = t; b != null && b != typeof(AIGameEntity); b = b.BaseType)
                if (LocalScareTypes.Contains(b.Name)) return EntityFamily.LocalScare;

            if (typeof(DEN_Hopper_Tick).IsAssignableFrom(t)) return EntityFamily.Tick;
            if (typeof(DEN_Hunter).IsAssignableFrom(t)) return EntityFamily.Segmented;
            if (typeof(DEN_Teeth).IsAssignableFrom(t) || typeof(DEN_Face).IsAssignableFrom(t)) return EntityFamily.Singleton;
            if (typeof(DEN_Barnacle).IsAssignableFrom(t)) return EntityFamily.Barnacle;
            if (typeof(DEN_Turret).IsAssignableFrom(t) || typeof(DEN_GantryTurret).IsAssignableFrom(t)) return EntityFamily.Turret;
            if (typeof(DEN_BasicDenizen_Flier_Swarm).IsAssignableFrom(t)) return EntityFamily.Swarm;
            if (typeof(DEN_BasicDenizen_Flier).IsAssignableFrom(t) || typeof(DEN_BasicFlier).IsAssignableFrom(t) ||
                typeof(DEN_Drone).IsAssignableFrom(t) || typeof(DEN_Bloodbug).IsAssignableFrom(t) || typeof(DEN_Gasbag).IsAssignableFrom(t))
                return EntityFamily.Flier;
            return EntityFamily.Walker;
        }

        /// <summary>True for entity types we replicate (host simulated, puppets elsewhere).</summary>
        public static bool IsReplicated(EntityFamily f) => f != EntityFamily.Excluded && f != EntityFamily.LocalScare;

        /// <summary>
        /// True if a prefab spawned by a spawner is replicated by some module (so clients must not spawn their own
        /// copy): replicated denizens (this module), any other GameEntity such as props (Interact), items (Interact).
        /// Local scares and plain decoration stay local on every peer.
        /// </summary>
        public static bool IsReplicatedPrefab(GameObject prefab)
        {
            if (prefab == null) return false;
            if (prefab.GetComponent<Item_Object>() != null) return true;
            var ge = prefab.GetComponent<GameEntity>();
            if (ge == null) return false;
            if (ge is CL_Prop) return true;           // Interact replicates props
            return IsReplicated(Of(ge));               // replicated denizen families (not local scares / players)
        }

        private static List<Type> _gameTypes;

        /// <summary>All loaded game types (Assembly-CSharp).</summary>
        public static IEnumerable<Type> GameTypes()
        {
            if (_gameTypes != null) return _gameTypes;
            Type[] types;
            try { types = typeof(GameEntity).Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray(); }
            _gameTypes = types.ToList();
            return _gameTypes;
        }

        /// <summary>Concrete+abstract AIGameEntity types (incl. AIGameEntity/Denizen themselves) that we network.</summary>
        public static IEnumerable<Type> ReplicatedAiTypes()
        {
            foreach (var t in GameTypes())
            {
                if (!typeof(AIGameEntity).IsAssignableFrom(t)) continue;
                if (t == typeof(AIGameEntity) || t == typeof(Denizen) || t == typeof(DEN_BasicDenizen)) { yield return t; continue; }
                if (IsReplicated(Of(t))) yield return t;
            }
        }

        public static MethodInfo Declared(Type t, string name, params Type[] args)
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            return args == null || args.Length == 0
                ? t.GetMethods(F).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == 0 && !m.IsAbstract)
                : t.GetMethod(name, F, null, args, null);
        }
    }
}
