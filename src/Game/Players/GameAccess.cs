using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class GameAccess
    {
        private static readonly AccessTools.FieldRef<ENT_Player, float> _camY = TryFieldRef<ENT_Player, float>("camY");
        private static readonly AccessTools.FieldRef<ENT_Player, Vector3> _vel = TryFieldRef<ENT_Player, Vector3>("vel");
        private static readonly AccessTools.FieldRef<GameEntity, bool> _grappled = TryFieldRef<GameEntity, bool>("grappled");

        public static bool EntityGrappled(GameEntity e) => _grappled != null && e != null && _grappled(e);

        private static readonly FieldInfo _gmDead = AccessTools.Field(typeof(CL_GameManager), "dead");
        private static readonly MethodInfo _endGameSequence = AccessTools.Method(typeof(CL_GameManager), "EndGameSequence", new[] { typeof(bool) });

        private static bool _warned;

        private static AccessTools.FieldRef<T, F> TryFieldRef<T, F>(string name)
        {
            try { return AccessTools.FieldRefAccess<T, F>(name); }
            catch (Exception e) { CtLog.Warn($"[Players] field {typeof(T).Name}.{name} not found: {e.Message}"); return null; }
        }

        public static float CamY(ENT_Player p) => _camY != null && p != null ? _camY(p) : 0f;
        public static void SetCamY(ENT_Player p, float v) { if (_camY != null && p != null) _camY(p) = v; }

        public static Vector3 Velocity(ENT_Player p)
        {
            if (p == null) return Vector3.zero;
            if (_vel != null) return _vel(p);
            return p.cCon != null ? p.cCon.velocity : Vector3.zero;
        }

        public static bool GameManagerDead
        {
            get { try { return _gmDead != null && (bool)_gmDead.GetValue(null); } catch { return false; } }
            set { try { _gmDead?.SetValue(null, value); } catch (Exception e) { WarnOnce("CL_GameManager.dead", e); } }
        }

        public static bool StartEndGameSequence(CL_GameManager gm, bool win)
        {
            if (gm == null || _endGameSequence == null) return false;
            try
            {
                var routine = _endGameSequence.Invoke(gm, new object[] { win }) as IEnumerator;
                if (routine == null) return false;
                gm.StartCoroutine(routine);
                return true;
            }
            catch (Exception e) { WarnOnce("EndGameSequence", e); return false; }
        }

        private static void WarnOnce(string what, Exception e)
        {
            if (_warned) return;
            _warned = true;
            CtLog.Warn($"[Players] game access '{what}' failed: {e.Message}");
        }

        public static readonly string[] PoseNames = { "normal", "open", "grab", "sprint", "crouch" };

        public static byte PoseId(ENT_Player.Hand hand)
        {
            try
            {
                if (hand?.handPoses == null || hand.curBackgroundSprite == null) return 0;
                foreach (var hp in hand.handPoses)
                {
                    if (hp == null || hp.sprite != hand.curBackgroundSprite) continue;
                    int i = Array.IndexOf(PoseNames, hp.id);
                    return (byte)(i < 0 ? 0 : i);
                }
            }
            catch { }
            return 0;
        }

        public static bool IsPoseSprite(ENT_Player.Hand hand)
        {
            try
            {
                if (hand == null) return true;
                if (hand.curForegroundSprite != null) return false;
                if (hand.curBackgroundSprite == null || hand.handPoses == null) return true;
                foreach (var hp in hand.handPoses) if (hp != null && hp.sprite == hand.curBackgroundSprite) return true;
                return false;
            }
            catch { return true; }
        }
    }
}
