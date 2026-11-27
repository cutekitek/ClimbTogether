using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Aiming parts of denizens whose movement module is a DenizenMovementModule_Turret (DEN_GantryTurret's head and
    /// barrels, turret-style drones...). The module rotates <c>turretSegments[i].turretTransform</c> locally in
    /// DenizenMovementModule.Update, which runs inside the (puppet-skipped) DEN_BasicDenizen.Update, so on clients the
    /// head never turned although its shots were aimed (play-test: "the Gantry turret model in the Core does not
    /// rotate for clients"). The authority appends the segments' local rotations to every entity state; puppets
    /// slerp toward them. Entities without such a module cost 4 bits.
    /// </summary>
    internal sealed class AimSegments
    {
        private const int Max = 8;
        private Transform[] _segs = new Transform[0];
        private readonly Quaternion[] _rep = new Quaternion[Max];
        private int _repCount;
        private bool _has;

        internal int Count => _segs.Length;

        internal static void Bind(EntityNet n)
        {
            var list = new List<Transform>();
            if (n.Basic != null && n.Basic.movementModule is DenizenMovementModule_Turret t && t.turretSegments != null)
                foreach (var s in t.turretSegments)
                    if (s != null && s.turretTransform != null && list.Count < Max) list.Add(s.turretTransform);
            n.Aim._segs = list.ToArray();
        }

        internal void Write(BitWriter w)
        {
            w.WriteBits((uint)_segs.Length, 4);
            for (int i = 0; i < _segs.Length; i++)
                w.WriteRotation(_segs[i] != null ? _segs[i].localRotation : Quaternion.identity);
        }

        internal void Read(BitReader r)
        {
            int n = (int)r.ReadBits(4);
            if (n > Max) n = 0;
            for (int i = 0; i < n; i++) _rep[i] = r.ReadRotation();
            if (r.Overflow) return;
            _repCount = n;
            _has = n > 0;
        }

        /// <summary>Puppet side, every frame.</summary>
        internal void Apply(float dt)
        {
            if (!_has) return;
            float k = 1f - Mathf.Exp(-15f * dt);
            int n = Mathf.Min(_repCount, _segs.Length);
            for (int i = 0; i < n; i++)
            {
                var t = _segs[i];
                if (t != null) t.localRotation = Quaternion.Slerp(t.localRotation, _rep[i], k);
            }
        }

        internal string Describe()
        {
            if (_segs.Length == 0) return "no aim segments";
            var t = _segs[0];
            return $"{_segs.Length} aim segment(s), [0] local euler {(t != null ? t.localEulerAngles.ToString("F0") : "-")}";
        }
    }
}
