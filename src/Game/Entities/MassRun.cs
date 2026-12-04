using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Run boundaries, deaths and the Endless speed tiers of the death mass (play-test: "in Endless the regular mass
    /// does not pursue the player").
    /// <list type="bullet">
    /// <item><b>Every run starts clean.</b> The host's world-script state of the mass (<see cref="MassGate"/>: session and
    /// per-player active / speed multiplier / rubber band / object slots; <see cref="MassLevels"/>: per-player level
    /// multipliers keyed by level instance id; timed effects; the remembered target; client travel reports) was cleared
    /// only when the SESSION started or ended. A restart (death screen / pause menu RESTART, END RUN and a new run) kept
    /// it, and <see cref="MassGate.Enforce"/> re-applied it every frame to the new run's mass. Every Endless breakroom
    /// has a "Goo Slow Zone" (enter SetSpeedMult(0.2), exit 1): a team that died in a breakroom started the next run with
    /// the mass at a fifth of its speed (0.2 x the Endless base speed 0.2 m/s), level-multiplier overrides of the old
    /// run's level ids hit unrelated levels of the new chain, and an old SetActive(false) / SetGooObjectActive(false)
    /// (bazaar or Rho portal chamber) froze it outright. Now <see cref="OnSceneLoaded"/> clears all of it on every scene
    /// load (each run loads Game-Main).</item>
    /// <item><b>A dead player's location state is dropped.</b> Zone exits never fire for a body that died inside the
    /// zone (breakroom slow zone, secret room, bazaar chamber), so the slot stayed at 0.2 / 0 / hidden and came back
    /// whenever that player was chased again after respawning. Vanilla has no such case (death ends the run).
    /// <see cref="HostTick"/> forgets the player's MassGate location slots and MassLevels overrides when they die;
    /// zones they respawn in fire their enter again.</item>
    /// <item><b>Endless tiers use the team's best travel distance.</b> Vanilla DEN_DeathFloor.Update (gamemode tag
    /// "endless" only) raises the mass's top speed after the player's BEST travel distance passes 5000 m (x1.5, growth
    /// x1.3) and 10000 m (x100, growth x5). It read the host's own best only, so with the host behind, dead or
    /// spectating the catch-up never came for the climbers. Transpiled (<see cref="MassTranspiler"/>) to
    /// <see cref="BestTravelDistance"/>: the furthest any player got this run.</item>
    /// </list>
    /// </summary>
    public static class MassRun
    {
        private static float _teamBest;
        private static readonly MassMath.DeathWatch _deaths = new MassMath.DeathWatch();
        private static readonly List<KeyValuePair<byte, bool>> _buf = new List<KeyValuePair<byte, bool>>();
        public static int Resets { get; private set; }
        public static int Forgotten { get; private set; }

        /// <summary>Every machine, every scene load (EntitiesModule.OnSceneLoaded): a new run, or back to the menu.</summary>
        internal static void OnSceneLoaded(string scene)
        {
            _teamBest = 0f;
            _deaths.Reset();
            if (!Net.Active) return;
            Resets++;
            MassControl.Clear();
            CtLog.Info($"[Entities] mass state reset for the new scene '{scene}' (gate, level multipliers, effects, target)");
        }

        /// <summary>Host Update (MassControl.HostUpdate, before the target / gate): forget players who just died.</summary>
        internal static void HostTick()
        {
            _buf.Clear();
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++) _buf.Add(new KeyValuePair<byte, bool>(all[i].Peer, all[i].Alive));
            var died = _deaths.Update(_buf);
            for (int i = 0; i < died.Count; i++)
            {
                Forgotten++;
                MassGate.ForgetPeer(died[i]);
                MassLevels.ForgetPeer(died[i]);
                CtLog.Info($"[Entities] mass: forgot the location state of #{died[i]} (dead or gone)");
            }
        }

        // ------------------------------------------------------------ players in another area (chambers)

        /// <summary>
        /// The player is in a chamber (bazaar, per-player Rho chamber): another area, outside the level stack, where the
        /// world and the mass are hidden (vanilla switches the mass off when the local player enters one). Such a player
        /// is absent for the mass and the Abyss Face: never the target, never the fallback.
        /// </summary>
        internal static bool Away(NetPlayer p) => p != null && MassMath.IsAwayLevel(p.Level);

        /// <summary>Lowest living player still in the world (fallback when nobody is "trusted"); null if none.</summary>
        internal static NetPlayer LowestPresent()
        {
            NetPlayer best = null;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == null || !p.Alive || Away(p)) continue;
                if (best == null || p.Position.y < best.Position.y) best = p;
            }
            return best;
        }

        public static bool Holding { get; private set; }

        /// <summary>
        /// Host, every frame: when every living player is away (in chambers) the mass has no target in the world and
        /// HOLDS: frame speed multiplier 0 (it neither climbs nor speeds up), as vanilla's chamber enter switches it off
        /// for a single player. It resumes, from where it stopped, as soon as somebody is back in the world.
        /// </summary>
        internal static void HoldIfAllAway(DEN_DeathFloor f, NetPlayer chased)
        {
            bool hold = false;
            if (chased == null)
            {
                var all = PlayerRegistry.All;
                for (int i = 0; i < all.Count; i++) if (all[i] != null && all[i].Alive) { hold = true; break; }
            }
            if (hold != Holding)
            {
                Holding = hold;
                CtLog.Info(hold ? "[Entities] mass holds: every living player is in a chamber (another area)"
                                : "[Entities] mass resumes: a living player is back in the world (or nobody is alive)");
            }
            if (hold && f != null) f.SetUpdateSpeedMultiplier(0f);
        }

        /// <summary>Transpiled over <c>CL_GameManager.GetPlayerBestTravelDistance()</c> in DEN_DeathFloor.Update (host).</summary>
        public static float BestTravelDistance(CL_GameManager gm)
        {
            float own = gm != null ? gm.GetPlayerBestTravelDistance() : 0f;
            if (!Net.IsHost) return own;
            _teamBest = MassMath.TeamBest(_teamBest, own, MassControl.TravelDistance());
            return _teamBest;
        }

        public static string Describe() => $"run resets {Resets} forgotten {Forgotten} teamBest {_teamBest:0}{(Holding ? " HOLD (all away)" : "")}";

        /// <summary>For MassTranspiler: rewrites the endless-tier reads of the best travel distance, returns how many.</summary>
        internal static int RewriteBestReads(List<CodeInstruction> list)
        {
            var bestM = AccessTools.Method(typeof(CL_GameManager), nameof(CL_GameManager.GetPlayerBestTravelDistance));
            var helper = AccessTools.Method(typeof(MassRun), nameof(BestTravelDistance));
            if (bestM == null || helper == null) return 0;
            int n = 0;
            foreach (var ci in list)
                if ((ci.opcode == OpCodes.Callvirt || ci.opcode == OpCodes.Call) && ci.operand is MethodInfo m && m == bestM)
                { ci.opcode = OpCodes.Call; ci.operand = helper; n++; }
            return n;
        }
    }
}
