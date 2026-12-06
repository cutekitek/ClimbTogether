using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    public static class Areas
    {
        public static ushort LocalLevel => PlayerRegistry.Local?.Level ?? LevelSpace.NoLevel;

        public static bool SameAsLocal(ushort level) => !Net.Active || PrivateChambers.Disabled || AreaRules.SameArea(LocalLevel, level);

        public static bool IsAway(NetPlayer p) => p != null && !PrivateChambers.Disabled && AreaRules.IsChamberLevel(p.Level);
    }
}
