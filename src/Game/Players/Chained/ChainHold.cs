using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Players.Chained
{
    internal struct RopeGrip
    {
        public bool On;
        public float Material;
        public float Arc;
    }

    [Serializable]
    internal sealed class ChainHoldRule : HandholdModule
    {
        [NonSerialized] public ChainHold Hold;
        public override bool CanInteract(ENT_Player p, ENT_Player.Hand hand) => Hold != null && RopeClimb.Climbable(Hold.Link);
    }

    internal sealed class ChainHold : MonoBehaviour
    {
        private const float GrabRadius = 0.14f;
        private const string Layer = "Interactable No Collide";

        public ChainLink Link;
        public int Index;
        public int Count;
        private Collider _col;
        private static readonly List<ChainHold> _live = new List<ChainHold>();
        private static int _hidden;

        public static bool Any => _live.Count > 0;

        private void OnEnable()
        {
            if (_col == null) _col = GetComponent<Collider>();
            _col.enabled = _hidden == 0;
            _live.Add(this);
        }

        private void OnDisable() => _live.Remove(this);

        public static void Hide()
        {
            if (_hidden++ > 0) return;
            for (int i = 0; i < _live.Count; i++) _live[i]._col.enabled = false;
        }

        public static void Show()
        {
            if (_hidden == 0 || --_hidden > 0) return;
            for (int i = 0; i < _live.Count; i++) _live[i]._col.enabled = true;
        }

        public static ChainHold Of(ENT_Player.Hand h)
        {
            if (h == null || h.interactState != ENT_Player.InteractType.hanging || h.handhold == null) return null;
            return h.handhold.GetComponent<ChainHold>();
        }

        public static ChainHold Create(Transform segment, ENT_Player p)
        {
            var go = new GameObject("CT_RopeHold");
            go.SetActive(false);
            go.transform.SetParent(segment, false);
            go.layer = LayerFor(p);
            go.AddComponent<ObjectTagger>().tags = new List<string> { "Handhold" };
            var col = go.AddComponent<CapsuleCollider>();
            col.direction = 2;
            col.radius = GrabRadius;
            col.height = 1f + GrabRadius;
            col.center = Vector3.forward * 0.5f;
            col.isTrigger = Physics.queriesHitTriggers;
            col.excludeLayers = ~0;
            var hold = go.AddComponent<ChainHold>();
            var hand = go.AddComponent<CL_Handhold>();
            hand.activeEvent = new UnityEvent();
            hand.stopEvent = new UnityEvent();
            hand.hammerEvent = new UnityEvent();
            hand.useSharedHandholdMaterial = false;
            hand.dropOnInactive = true;
            hand.velocityMult = 0f;
            hand.climbMult = 0f;
            hand.speedMult = 0f;
            hand.hangVelAdjust = 0f;
            hand.dragMult = 1f;
            hand.modules = new List<HandholdModule> { new ChainHoldRule { Hold = hold, id = "ct_rope" } };
            return hold;
        }

        private static int LayerFor(ENT_Player p)
        {
            int layer = LayerMask.NameToLayer(Layer);
            if (layer >= 0 && (p.interactMask.value & (1 << layer)) != 0) return layer;
            foreach (var b in PlayerGrab.Bodies.Values) if (b != null) return b.gameObject.layer;
            for (int i = 0; i < 32; i++) if ((p.interactMask.value & (1 << i)) != 0 && i != p.gameObject.layer) return i;
            return 0;
        }
    }

    [HarmonyPatch]
    internal static class ToolsPassRopePatch
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(HandItem_Piton), "PitonRaycast");
            foreach (string name in new[] { "Update", "HitCast", "Hit" })
            {
                var m = AccessTools.DeclaredMethod(typeof(HandItem_Melee), name);
                if (m != null) yield return m;
            }
        }

        private static void Prefix(out bool __state)
        {
            __state = ChainHold.Any;
            if (__state) ChainHold.Hide();
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) ChainHold.Show();
            return __exception;
        }
    }

    [NetMessage(MsgIds.PlayersBase + 62, RateLimit = 30)]
    public struct ChainHoldMsg : INetMessage
    {
        public byte Other;
        public bool On0, On1;
        public float Material0, Material1, Arc0, Arc1;

        public void Write(BitWriter w)
        {
            w.WriteBits(Other, 4);
            w.WriteBool(On0);
            if (On0) { w.WriteHalf(Material0); w.WriteHalf(Arc0); }
            w.WriteBool(On1);
            if (On1) { w.WriteHalf(Material1); w.WriteHalf(Arc1); }
        }

        public void Read(BitReader r)
        {
            Other = (byte)r.ReadBits(4);
            On0 = r.ReadBool();
            if (On0) { Material0 = r.ReadHalf(); Arc0 = r.ReadHalf(); }
            On1 = r.ReadBool();
            if (On1) { Material1 = r.ReadHalf(); Arc1 = r.ReadHalf(); }
        }
    }
}
