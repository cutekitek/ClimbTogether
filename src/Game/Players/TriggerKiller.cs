using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Dev (<c>triggerkill</c>): kills the local player from inside a physics trigger callback, like falling into a kill
    /// volume does (the path where Unity refuses DestroyImmediate).
    /// </summary>
    internal sealed class TriggerKiller : MonoBehaviour
    {
        private bool _done;

        public static string Spawn()
        {
            var p = ENT_Player.playerObject;
            if (p == null) return "no local player";
            var go = new GameObject("CT_TriggerKiller");
            int layer = LayerMask.NameToLayer("Trigger");
            if (layer >= 0) go.layer = layer;
            go.transform.position = p.transform.position;
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = Vector3.one * 3f;
            var rb = go.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            go.AddComponent<TriggerKiller>();
            Object.Destroy(go, 5f);
            return $"kill trigger at {go.transform.position} (layer {LayerMask.LayerToName(go.layer)})";
        }

        private void OnTriggerEnter(Collider other) => Hit(other);
        private void OnTriggerStay(Collider other) => Hit(other);

        private void Hit(Collider other)
        {
            if (_done || other == null) return;
            var p = other.GetComponentInParent<ENT_Player>();
            if (p == null || p != ENT_Player.playerObject || p.dead) return;
            _done = true;
            CtLog.Info("[Dev] triggerkill: killing the local player inside OnTrigger");
            p.Kill("ct-trigger-test");
        }
    }
}
