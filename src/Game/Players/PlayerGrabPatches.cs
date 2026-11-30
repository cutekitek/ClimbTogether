using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// The local player's physics while linked to other players (owned by the Players workstream: ENT_Player.*).
    /// <list type="bullet">
    /// <item><c>Movement</c>: applies the pending reaction from grabbers (supporter side) and, when the player hangs from
    /// player bodies and does not stand, runs the step in the held bodies' frame and measures the holds' support
    /// (grabber side, see <see cref="PlayerGrab"/>).</item>
    /// <item><c>HandStamina</c>: a hanging hand's grip drain is multiplied by the weight hanging from the player.</item>
    /// <item><c>Hang</c>: climbing input is scaled down by the weight while loaded.</item>
    /// </list>
    /// Everything falls through to vanilla when no session is active, for other ENT_Player instances, or when grabbing
    /// is off.
    /// </summary>
    internal static class PlayerGrabPatches
    {
        internal static readonly AccessTools.FieldRef<ENT_Player, Vector3> Vel = AccessTools.FieldRefAccess<ENT_Player, Vector3>("vel");
        internal static readonly AccessTools.FieldRef<ENT_Player, Vector2> InputAxis = AccessTools.FieldRefAccess<ENT_Player, Vector2>("inputAxis");
        private static readonly AccessTools.FieldRef<ENT_Player, float> GravityMult = AccessTools.FieldRefAccess<ENT_Player, float>("gravityMult");
        private static readonly AccessTools.FieldRef<ENT_Player, float> TempGravityMult = AccessTools.FieldRefAccess<ENT_Player, float>("tempGravityMult");
        private static readonly AccessTools.FieldRef<ENT_Player, bool> HasGravity = AccessTools.FieldRefAccess<ENT_Player, bool>("hasGravity");
        private static readonly AccessTools.FieldRef<ENT_Player, bool> IsGroundedField = AccessTools.FieldRefAccess<ENT_Player, bool>("isGrounded");
        private static readonly AccessTools.FieldRef<ENT_Player, float> TimeSinceGrounded = AccessTools.FieldRefAccess<ENT_Player, float>("timeSinceGrounded");

        /// <summary>Dev (<c>movefor</c>): extra motion of the local player per second (m/s) until <see cref="DevMoveUntil"/>.</summary>
        internal static Vector3 DevMove;
        internal static float DevMoveUntil;
        /// <summary>Dev (<c>climbfor</c>): the climb input is held until this time.</summary>
        internal static float DevClimbUntil;

        internal struct MoveState
        {
            public bool Active;
            public Vector3 Frame;        // velocity units
            public Vector3 VelBefore;    // velocity units, after the frame shift was undone (absolute)
            public Vector3 GravityStep;  // velocity units
            public int Holding;          // hands holding anything
            public byte S0, S1;          // supporters (255 = none)
            public int N0, N1;           // hands on each
        }

        internal static bool IsLocalLive(ENT_Player p) =>
            Net.Active && p != null && p == ENT_Player.playerObject && !p.dead && !Spectator.Active && !p.noclip;

        internal static Vector3 GravityStep(ENT_Player p)
        {
            try
            {
                if (!HasGravity(p) || p.IsSwimming() || p.fly) return Vector3.zero;
                float add = p.curBuffs != null ? p.curBuffs.GetBuff("addGravity") : 0f;
                float g = p.gravity * GravityMult(p) * Mathf.Max(1f + add, 0.2f) * TempGravityMult(p);
                return Vector3.up * (g * Time.fixedDeltaTime);
            }
            catch { return Vector3.up * (p.gravity * Time.fixedDeltaTime); }
        }

        public static void MovementPrefix(ENT_Player p, ref MoveState st)
        {
            st = default;
            st.S0 = st.S1 = NetConst.InvalidPeer;
            if (!IsLocalLive(p)) { PlayerGrab.PendingImpulse = Vector3.zero; return; }

            // supporter side: the grabbers' reaction (weight, jerks, shared jumps)
            var imp = PlayerGrab.PendingImpulse;
            if (imp != Vector3.zero)
            {
                PlayerGrab.PendingImpulse = Vector3.zero;
                if (PlayerGrab.Enabled && !p.IsMoveLocked()) Vel(p) += imp;
            }

            if (Time.time < DevMoveUntil && p.cCon != null && p.cCon.enabled) p.cCon.Move(DevMove * Time.fixedDeltaTime);

            PlayerGrab.LastFrame = Vector3.zero;
            if (!PlayerGrab.Enabled || p.hands == null || p.hands.Length < 2) return;
            Vector3 frame = Vector3.zero;
            int onPlayers = 0;
            for (int i = 0; i < 2; i++)
            {
                var h = p.hands[i];
                if (!PlayerGrab.Holding(h)) continue;
                st.Holding++;
                byte s = PlayerGrab.HeldPeer(h);
                if (s == NetConst.InvalidPeer || !PlayerGrab.Bodies.TryGetValue(s, out var body) || body == null) continue;
                onPlayers++;
                frame += body.FrameVel;
                if (st.S0 == NetConst.InvalidPeer || st.S0 == s) { st.S0 = s; st.N0++; }
                else { st.S1 = s; st.N1++; }
            }
            if (onPlayers == 0) return;
            // standing (with the vanilla hang carry's 0.1 s margin: cCon.isGrounded flickers while walking)
            bool grounded = IsGroundedField(p) || TimeSinceGrounded(p) < 0.15f;
            if (grounded || p.IsSwimming()) return;    // the ground (or water) carries this player: no frame shift, no reaction
            // wall hands count as a frame at rest: the average over all holding hands
            st.Frame = frame / Mathf.Max(1, st.Holding) / PlayerGrab.VelScale;
            st.GravityStep = GravityStep(p);
            st.VelBefore = Vel(p);
            st.Active = true;
            Vel(p) -= st.Frame;
            PlayerGrab.LastFrame = st.Frame;
        }

        public static void MovementPostfix(ENT_Player p, ref MoveState st)
        {
            if (!st.Active || p == null) return;
            Vel(p) += st.Frame;
            if (p.cCon != null && p.cCon.enabled && st.Frame != Vector3.zero)
                p.cCon.Move(st.Frame * (Time.fixedDeltaTime * PlayerGrab.VelScale));
            PlayerGrab.CarrySteps++;
            var after = Vel(p);
            var support = ChainMath.Support(V(st.VelBefore), V(after), V(st.GravityStep));
            if (!support.IsFinite) return;
            PlayerGrab.LastSupport = U(support);
            float gain = GrabConfig.Gain;
            if (st.S0 != NetConst.InvalidPeer) PlayerGrab.AddReaction(st.S0, U(ChainMath.Reaction(support, st.N0, st.Holding, gain)));
            if (st.S1 != NetConst.InvalidPeer) PlayerGrab.AddReaction(st.S1, U(ChainMath.Reaction(support, st.N1, st.Holding, gain)));
        }

        private static Vec3 V(Vector3 v) => new Vec3(v.x, v.y, v.z);
        private static Vector3 U(Vec3 v) => new Vector3(v.X, v.Y, v.Z);
    }

    [HarmonyPatch(typeof(ENT_Player), "Movement")]
    internal static class Patch_ENT_Player_Movement_Grab
    {
        private static void Prefix(ENT_Player __instance, out PlayerGrabPatches.MoveState __state)
        {
            __state = default;
            if (!Net.Active) return;
            try { PlayerGrabPatches.MovementPrefix(__instance, ref __state); }
            catch (Exception e) { __state = default; CtLog.Debug("[Grab] movement prefix: " + e.Message); }
        }

        private static void Postfix(ENT_Player __instance, PlayerGrabPatches.MoveState __state)
        {
            if (!__state.Active) return;
            try { PlayerGrabPatches.MovementPostfix(__instance, ref __state); }
            catch (Exception e) { CtLog.Debug("[Grab] movement postfix: " + e.Message); }
        }
    }

    /// <summary>Grip drain of a hanging hand × (1 + extra weight × PlayerGrabLoadDrain).</summary>
    [HarmonyPatch(typeof(ENT_Player), "HandStamina")]
    internal static class Patch_ENT_Player_HandStamina_Grab
    {
        private static void Prefix(ENT_Player __instance, ENT_Player.Hand curhand, out float __state)
        {
            __state = float.NaN;
            if (!Net.Active || curhand == null || !(PlayerGrab.LocalLoad > 1.001f) || !PlayerGrabPatches.IsLocalLive(__instance)) return;
            __state = curhand.gripStrength;
        }

        private static void Postfix(ENT_Player __instance, ENT_Player.Hand curhand, float __state)
        {
            if (float.IsNaN(__state) || curhand == null) return;
            float drained = __state - curhand.gripStrength;
            if (!(drained > 0f) || curhand.interactState != ENT_Player.InteractType.hanging) return;
            float mult = ChainMath.DrainMultiplier(PlayerGrab.LocalLoad, GrabConfig.Drain);
            curhand.gripStrength = Mathf.Max(0f, curhand.gripStrength - drained * (mult - 1f));
        }
    }

    /// <summary>Climbing input scaled by 1/sqrt(weight) while the player carries others.</summary>
    [HarmonyPatch(typeof(ENT_Player), "Hang")]
    internal static class Patch_ENT_Player_Hang_Grab
    {
        private static void Prefix(ENT_Player __instance, out Vector2 __state)
        {
            __state = new Vector2(float.NaN, 0f);
            if (!Net.Active || !PlayerGrabPatches.IsLocalLive(__instance)) return;
            bool dev = Time.time < PlayerGrabPatches.DevClimbUntil;
            bool slow = GrabConfig.ClimbSlow && PlayerGrab.LocalLoad > 1.001f;
            if (!dev && !slow) return;
            var a = PlayerGrabPatches.InputAxis(__instance);
            __state = a;
            if (dev) a.y = 1f;   // dev "climbfor": hold the climb input
            if (slow) a *= ChainMath.ClimbFactor(PlayerGrab.LocalLoad);
            PlayerGrabPatches.InputAxis(__instance) = a;
        }

        private static void Postfix(ENT_Player __instance, Vector2 __state)
        {
            if (float.IsNaN(__state.x)) return;
            PlayerGrabPatches.InputAxis(__instance) = __state;
        }
    }
}
