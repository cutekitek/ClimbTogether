using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class StaticObjects
    {
        public static int Registered;

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (root == null) return;
            int n = 0;
            foreach (var p in root.GetComponentsInChildren<CL_Prop>(true)) n += RegisterStatic(p.gameObject) ? 1 : 0;
            foreach (var io in root.GetComponentsInChildren<Item_Object>(true)) n += RegisterStatic(io.gameObject) ? 1 : 0;
            foreach (var d in root.GetComponentsInChildren<VEH_Driveable>(true)) n += RegisterStatic(d.gameObject) ? 1 : 0;
            foreach (var c in root.GetComponentsInChildren<VEH_Crane>(true)) n += RegisterStatic(c.gameObject) ? 1 : 0;
            Registered += n;
            CtLog.Debug($"[Interact] level {level}: {n} static net objects");
        }

        private static bool RegisterStatic(GameObject go)
        {
            if (!StaticIds.TryGet(go.transform, out var id) || !id.IsStatic) return false;
            return RegisterStatic(go, id);
        }

        public static bool RegisterStatic(GameObject go, NetId id)
        {
            if (go.GetComponent<AIGameEntity>() != null) return false;
            if (Replicator.TryGet(id, out var already) && already != null) return false;
            NetObject no;
            if (go.GetComponent<VEH_Crane>() != null) no = go.GetComponent<NetCrane>() ?? go.AddComponent<NetCrane>();
            else no = Items.EnsureBody(go);
            if (no.IsRegistered) return false;
            Replicator.Register(no, id, NetConst.HostPeer);
            return no.IsRegistered;
        }
    }
}
