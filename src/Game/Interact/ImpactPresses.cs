using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>How a button was hit (wire value of <see cref="ImpactPressMsg.Kind"/>).</summary>
    public static class ImpactKind
    {
        public const byte None = 0;
        /// <summary><c>Projectile.HitInteractions</c>: thrown rebar / spear / pipe, bullets, flares... (<c>projectilesCanPress</c>).</summary>
        public const byte Projectile = 1;
        /// <summary><c>HandItem_Melee.ApplyHit</c>: hammer and other melee swings (<c>hammerCanPress</c>).</summary>
        public const byte Melee = 2;
        /// <summary><c>HandItem_GrapplingHook.Grapple</c>: the grapple's hook cast (<c>projectilesCanPress</c>).</summary>
        public const byte Grapple = 3;

        public static string Name(byte k) => k == Projectile ? "projectile" : k == Melee ? "melee" : k == Grapple ? "grapple" : "none";

        /// <summary>Host check: how far the hitting player may be from the button (m).</summary>
        public static float Range(byte k) => k == Projectile ? 150f : k == Grapple ? 80f : 12f;
    }

    /// <summary>
    /// Buttons pressed by a HIT instead of a click (play-test: "button triggers in the Interlude fail to synchronize if a
    /// client hits them with a rebar or other throwable").
    /// <para>Vanilla presses a <c>CL_Button</c> in three more places, all through the no-argument <c>CL_Button.Interact()</c>
    /// (a click goes through <c>Interact(InteractionInfo)</c>, which <see cref="Patch_CL_Button_Interact"/> replicates):
    /// <c>Projectile.HitInteractions</c> (a collider tagged "Button" without a Damageable, if <c>projectilesCanPress</c>),
    /// <c>HandItem_Melee.ApplyHit</c> (tag "Button", <c>hammerCanPress</c>) and <c>HandItem_GrapplingHook.Grapple</c>
    /// (<c>projectilesCanPress</c>). None of these was replicated: a client's throw pressed the button on its own machine
    /// only (the host's copy of the projectile is a replica, which never runs hit interactions), and a host's throw
    /// pressed it on the host only.</para>
    /// <para>Fix: while one of those three methods runs (an "impact scope"), the outermost <c>CL_Button.Interact()</c> /
    /// <c>CL_ToggleButton.Interact()</c> is treated exactly like a click: the host runs it and relays it
    /// (<see cref="Clickables.AfterButton"/>), a client mirrors it and asks the host with <see cref="ImpactPressMsg"/>
    /// (hit-sized range, the button's own projectilesCanPress / hammerCanPress), seal and lift buttons are never mirrored and
    /// keep their host gates. Presses the host ran are counted as world state (<c>ButtonPresses</c>), so late joiners and
    /// peers that were loading replay them (<see cref="InteractReplay"/>).</para>
    /// <para>Double presses: replica projectiles never press (ProjectileSync skips their hit interactions); on a client a
    /// projectile that is not the local player's is not forwarded and does not press here (the host's copy decides);
    /// buttons inside a GameEntity (roach "Explode Sphere") stay with their entity's own kill sync.</para>
    /// </summary>
    public static class ImpactPresses
    {
        private static readonly AccessTools.FieldRef<Projectile, GameEntity> SourceEntity = AccessTools.FieldRefAccess<Projectile, GameEntity>("sourceEntity");

        private static int _scope;           // impact scope depth
        private static byte _kind;
        private static Projectile _proj;
        private static int _pressDepth;      // outermost impact press running

        public static int HostPresses, ClientForwarded, ClientBlocked, Received, Applied, Refused, Skipped;
        public static string Last = "";

        public static void Init() => Net.On<ImpactPressMsg>(OnImpact);

        internal struct ScopeState { public bool Entered; public byte Kind; public Projectile Proj; }

        internal static ScopeState Enter(byte kind, Projectile p)
        {
            var st = new ScopeState { Entered = true, Kind = _kind, Proj = _proj };
            _scope++; _kind = kind; _proj = p;
            return st;
        }

        internal static void Exit(ScopeState st)
        {
            if (!st.Entered) return;
            if (_scope > 0) _scope--;
            _kind = st.Kind; _proj = st.Proj;
        }

        internal struct PressState { public bool Outer; public Clickables.PressState Click; }

        /// <summary>No-argument CL_Button.Interact / CL_ToggleButton.Interact prefix. True = run vanilla.</summary>
        internal static bool BeforePress(CL_Button b, out PressState st)
        {
            st = default;
            if (_pressDepth > 0 || _scope == 0 || b == null) return true;   // nested call, or not a hit: unchanged
            if (!Net.Active || Net.Suppressed) return true;
            st.Outer = true; _pressDepth++;
            byte kind = _kind;
            string how = ImpactKind.Name(kind);
            if (b.GetComponentInParent<GameEntity>() != null || !InteractScope.TryGetId(b, out var id) || Computers.IsLocalOnly(b))
            {
                Skipped++;   // entity part (its own kill sync), unindexed or per-player computer button: vanilla
                return true;
            }
            if (Net.IsClient)
            {
                if (kind == ImpactKind.Projectile && !OwnProjectile(_proj))
                {
                    ClientBlocked++;   // a teammate's / enemy projectile copy: the host's copy decides
                    Note($"{how} press of '{b.name}' ({id}) by a projectile that is not ours: left to the host");
                    return false;
                }
                if (Hatches.IsSeal(b) || Lifts.IsLiftButton(b) || DoorSwitches.IsGated(b))
                {
                    // never mirrored: the host decides (hatch / lift gates) and relays to everybody
                    ClientForwarded++;
                    Net.Send(new ImpactPressMsg { Id = id, Kind = kind }, Target.Host);
                    Note($"{how} hit on gated button '{b.name}' ({id}) sent to the host");
                    return false;
                }
                st.Click = Clickables.BeforeButton(b, kind);
                ClientForwarded++;
                Note($"{how} press of '{b.name}' ({id}) mirrored here and sent to the host");
                return true;
            }
            // host: same gates as a click by the host
            if (!Hatches.BeforePress(b)) return false;
            if (!Lifts.BeforePress(b)) return false;
            if (!DoorSwitches.BeforePress(b)) return false;
            st.Click = Clickables.BeforeButton(b);
            HostPresses++;
            Note($"{how} press of '{b.name}' ({id}) by the host: relayed");
            return true;
        }

        internal static void AfterPress(CL_Button b, PressState st)
        {
            if (!st.Outer) return;
            if (_pressDepth > 0) _pressDepth--;
            Clickables.AfterButton(b, st.Click);
        }

        private static bool OwnProjectile(Projectile p)
        {
            if (p == null) return true;   // grapple / melee have no projectile
            var lp = ENT_Player.GetPlayer();
            GameEntity src;
            try { src = SourceEntity(p); } catch { return false; }
            return lp != null && src != null && src == (GameEntity)lp;
        }

        private static void OnImpact(ImpactPressMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            Received++;
            var b = InteractScope.Resolve<CL_Button>(m.Id);
            var sender = PlayerRegistry.Get(ctx.Sender);
            string how = ImpactKind.Name(m.Kind);
            string why = null;
            if (b == null) why = "unknown button";
            else if (Computers.IsLocalOnly(b)) why = "per-player computer";
            else if (sender == null || !sender.Alive) why = "sender not alive";
            else if (m.Kind == ImpactKind.Melee ? !b.hammerCanPress : m.Kind == ImpactKind.Projectile || m.Kind == ImpactKind.Grapple ? !b.projectilesCanPress : true)
                why = "this button can't be pressed by a " + how;
            if (why == null && !Clickables.HostPress(m.Id, b, ctx.Sender, ImpactKind.Range(m.Kind))) why = "not pressable now / too far / gated";
            if (why != null)
            {
                Refused++;
                Note($"{how} press of '{(b != null ? b.name : "?")}' ({m.Id}) from #{ctx.Sender} refused: {why}");
                return;
            }
            Applied++;
            Note($"{how} press of '{b.name}' ({m.Id}) from #{ctx.Sender} run on the host and relayed");
        }

        private static void Note(string s)
        {
            Last = s;
            CtLog.Info("[ImpactPress] " + s);
        }

        public static string Describe() =>
            $"impact presses host={HostPresses} fwd={ClientForwarded} blocked={ClientBlocked} rx={Received} applied={Applied} refused={Refused} skipped={Skipped}";
    }

    /// <summary>Client → host: the local player's hit (<see cref="ImpactKind"/>) pressed static button <c>Id</c>.</summary>
    [NetMessage(MsgIds.InteractBase + 13, RateLimit = 20)]
    public struct ImpactPressMsg : INetMessage
    {
        public NetId Id; public byte Kind;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte(Kind); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = r.ReadByte(); }
    }

    public sealed class ImpactPressModule : CtModule
    {
        public override string Name => "ImpactPresses";
        public override int Order => 38;
        public override void Init() => ImpactPresses.Init();
    }

    // ======================= patches =======================

    [HarmonyPatch(typeof(CL_Button), nameof(CL_Button.Interact), new Type[0])]
    internal static class Patch_CL_Button_InteractNoArg
    {
        private static bool Prefix(CL_Button __instance, out ImpactPresses.PressState __state) => ImpactPresses.BeforePress(__instance, out __state);

        private static Exception Finalizer(Exception __exception, CL_Button __instance, ImpactPresses.PressState __state)
        {
            try { ImpactPresses.AfterPress(__instance, __state); } catch (Exception e) { CtLog.Error("[ImpactPress] press", e); }
            return __exception;
        }
    }

    /// <summary>Declared override: the toggle flips before it calls base.Interact(), so it must be scoped here.</summary>
    [HarmonyPatch(typeof(CL_ToggleButton), nameof(CL_ToggleButton.Interact), new Type[0])]
    internal static class Patch_CL_ToggleButton_InteractNoArg
    {
        private static bool Prefix(CL_ToggleButton __instance, out ImpactPresses.PressState __state) => ImpactPresses.BeforePress(__instance, out __state);

        private static Exception Finalizer(Exception __exception, CL_ToggleButton __instance, ImpactPresses.PressState __state)
        {
            try { ImpactPresses.AfterPress(__instance, __state); } catch (Exception e) { CtLog.Error("[ImpactPress] toggle", e); }
            return __exception;
        }
    }

    /// <summary>Impact scopes. Projectile.HitInteractions is an Entities method; this patch only marks the scope
    /// (no behaviour change; ProjectileSync's replica prefix still skips replicas).</summary>
    [HarmonyPatch(typeof(Projectile), "HitInteractions")]
    internal static class Patch_Projectile_HitInteractions_ImpactScope
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Projectile __instance, out ImpactPresses.ScopeState __state) =>
            __state = Net.Active ? ImpactPresses.Enter(ImpactKind.Projectile, __instance) : default;

        private static Exception Finalizer(Exception __exception, ImpactPresses.ScopeState __state)
        {
            ImpactPresses.Exit(__state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(HandItem_Melee), "ApplyHit")]
    internal static class Patch_HandItem_Melee_ApplyHit_ImpactScope
    {
        private static void Prefix(out ImpactPresses.ScopeState __state) =>
            __state = Net.Active ? ImpactPresses.Enter(ImpactKind.Melee, null) : default;

        private static Exception Finalizer(Exception __exception, ImpactPresses.ScopeState __state)
        {
            ImpactPresses.Exit(__state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(HandItem_GrapplingHook), "Grapple")]
    internal static class Patch_HandItem_GrapplingHook_Grapple_ImpactScope
    {
        private static void Prefix(out ImpactPresses.ScopeState __state) =>
            __state = Net.Active ? ImpactPresses.Enter(ImpactKind.Grapple, null) : default;

        private static Exception Finalizer(Exception __exception, ImpactPresses.ScopeState __state)
        {
            ImpactPresses.Exit(__state);
            return __exception;
        }
    }
}
