using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    internal static class GroupTransitDev
    {
        public static string Summon()
        {
            foreach (var d in Resources.FindObjectsOfTypeAll<DEN_HadalDiver>())
            {
                if (d == null || !d.gameObject.scene.IsValid()) continue;
                for (var x = d.transform; x != null && x.GetComponent<M_Level>() == null; x = x.parent)
                    if (!x.gameObject.activeSelf) x.gameObject.SetActive(true);
                return $"summoned diver in level {LevelSpace.LevelOf(d.transform)}";
            }
            return "no hadal diver loaded";
        }

        public static string Board(ENT_Player me)
        {
            var d = DEN_HadalDiver.instance;
            if (d == null || me == null) return "no active diver";
            LevelSpace.TryGetLevel(LevelSpace.LevelOf(d.transform), out var level);
            if (level == null && StaticIds.TryGet(d.transform, out var id)) LevelSpace.TryGetLevel(id.LevelInstance, out level);
            var zone = GroupTransit.FindZone(level, nameof(DEN_HadalDiver.PullPlayerToTail));
            if (zone == null) return "no jump zone";
            var bc = zone.GetComponent<BoxCollider>();
            var c = bc != null ? zone.transform.TransformPoint(bc.center) : zone.transform.position;
            me.Teleport(c + Vector3.up * 3f);
            return $"dropping into '{zone.name}' at {c} (active={zone.gameObject.activeInHierarchy})";
        }

        public static string Domain(ENT_Player me)
        {
            var d = DEN_HadalDiver.instance;
            if (d == null || me == null) return "no active diver";
            var zone = GroupTransit.FindZone(d.transform, nameof(DEN_HadalDiver.BeginDive));
            if (zone == null) return "no EnterDomain zone";
            GameFields.TriggerZoneHasRun(zone) = true;
            zone.onEnter.Invoke(me.transform);
            return $"entered the domain via '{zone.name}'";
        }

        public static string Exit(ENT_Player me)
        {
            var d = DEN_HadalDiver.instance;
            if (d == null || me == null) return "no active diver";
            var zone = GroupTransit.FindZone(d.transform, "FadeTo");
            if (zone == null) return "no head exit zone (BeginDive first)";
            GameFields.TriggerZoneHasRun(zone) = true;
            zone.onEnter.Invoke(me.transform);
            UT_PlayerTriggerRadius target = null;
            foreach (var r in zone.transform.parent.GetComponentsInChildren<UT_PlayerTriggerRadius>(true))
                for (int i = 0; i < r.enterEvent.GetPersistentEventCount(); i++)
                    if (r.enterEvent.GetPersistentMethodName(i) == nameof(UT_HadalDiverController.ExitDiver)) target = r;
            if (target == null) return "no head teleport radius";
            me.Teleport(target.transform.position + Vector3.up * 0.5f);
            return $"at the head teleport trigger '{target.name}' (active={target.gameObject.activeInHierarchy}) {target.transform.position}";
        }
    }
}
