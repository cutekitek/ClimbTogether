using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [System.Flags]
    public enum PoseFlags : byte
    {
        None = 0,
        Crouch = 1 << 0,
        Sprint = 1 << 1,
        Swim = 1 << 2,
        Grounded = 1 << 3,
        Dead = 1 << 4,
        Hanging = 1 << 5,
        Spectating = 1 << 6,
        Locked = 1 << 7,
    }

    /// <summary>Per-hand replicated state.</summary>
    public struct HandPose
    {
        /// <summary>ENT_Player.InteractType as byte (none, press, grab, hold, hanging).</summary>
        public byte State;
        /// <summary>Index into <see cref="GameAccess.PoseNames"/>.</summary>
        public byte Pose;
        /// <summary>Grip strength 0..1.</summary>
        public float Grip;
        /// <summary>Hand (hold) position relative to the body, in the body's level frame.</summary>
        public Vector3 RelPos;

        public bool IsGripping => State == (byte)ENT_Player.InteractType.hanging || State == (byte)ENT_Player.InteractType.hold || State == (byte)ENT_Player.InteractType.grab;
    }

    /// <summary>
    /// One player pose sample. Positions are level-local (<see cref="Level"/> frame); yaw and velocity are world values
    /// (levels have identical rotations on every machine, only the floating-origin translation differs).
    /// </summary>
    public struct PoseState
    {
        public ushort Level;
        public Vector3 Pos;
        public float Yaw;
        public float Pitch;
        public Vector3 Vel;
        public PoseFlags Flags;
        public float Health;     // 0..1
        public float Visibility; // 0..1 (GameEntity.GetVisibility of the real player, for AI sight on the proxy)
        public float Ascent;     // world-offset-free max height
        public HandPose H0, H1;

        public bool Has(PoseFlags f) => (Flags & f) != 0;

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Level);
            w.WritePos(Pos);
            w.WriteAngle(Yaw);
            w.WriteRanged(Mathf.Clamp(Pitch, -90f, 90f), -90f, 90f, 10);
            w.WriteHalfVector3(Vel);
            w.WriteByte((byte)Flags);
            w.WriteRanged(Health, 0f, 1f, 7);
            w.WriteRanged(Visibility, 0f, 1f, 5);
            w.WriteFixed(Ascent, 0.1f);
            WriteHand(w, in H0);
            WriteHand(w, in H1);
        }

        public void Read(BitReader r)
        {
            Level = (ushort)r.ReadVarUInt();
            Pos = r.ReadPos();
            Yaw = r.ReadAngle();
            Pitch = r.ReadRanged(-90f, 90f, 10);
            Vel = r.ReadHalfVector3();
            Flags = (PoseFlags)r.ReadByte();
            Health = r.ReadRanged(0f, 1f, 7);
            Visibility = r.ReadRanged(0f, 1f, 5);
            Ascent = r.ReadFixed(0.1f);
            H0 = ReadHand(r);
            H1 = ReadHand(r);
            Sanitize();
        }

        private static void WriteHand(BitWriter w, in HandPose h)
        {
            w.WriteBits(h.State, 3);
            w.WriteBits(h.Pose, 3);
            w.WriteRanged(h.Grip, 0f, 1f, 6);
            w.WritePos(Vector3.ClampMagnitude(h.RelPos, 8f));
        }

        private static HandPose ReadHand(BitReader r)
        {
            var h = new HandPose
            {
                State = (byte)r.ReadBits(3),
                Pose = (byte)r.ReadBits(3),
                Grip = r.ReadRanged(0f, 1f, 6),
                RelPos = r.ReadPos(),
            };
            if (h.State > 4) h.State = 0;
            if (h.Pose >= GameAccess.PoseNames.Length) h.Pose = 0;
            if (!Valid(h.RelPos) || h.RelPos.sqrMagnitude > 64f * 1.01f) h.RelPos = Vector3.zero;
            return h;
        }

        /// <summary>Never trust a remote sample: clamp NaN/huge values.</summary>
        private void Sanitize()
        {
            if (!Valid(Pos)) Pos = Vector3.zero;
            if (!Valid(Vel) || Vel.sqrMagnitude > 400f * 400f) Vel = Vector3.zero;
            if (float.IsNaN(Ascent) || float.IsInfinity(Ascent)) Ascent = 0f;
        }

        private static bool Valid(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z))
            && Mathf.Abs(v.x) < 1e6f && Mathf.Abs(v.y) < 1e6f && Mathf.Abs(v.z) < 1e6f;

        /// <summary>SnapshotBuffer lerp (t may exceed 1 for extrapolation). Different levels: no blending, pick the nearer sample.</summary>
        public static PoseState Lerp(in PoseState a, in PoseState b, float t)
        {
            if (a.Level != b.Level) return t < 0.5f ? a : b;
            float tc = Mathf.Clamp01(t);
            var o = b;
            o.Pos = Vector3.LerpUnclamped(a.Pos, b.Pos, t);
            o.Yaw = a.Yaw + Mathf.DeltaAngle(a.Yaw, b.Yaw) * t;
            o.Pitch = Mathf.Lerp(a.Pitch, b.Pitch, tc);
            o.Vel = Vector3.Lerp(a.Vel, b.Vel, tc);
            o.Flags = tc < 0.5f ? a.Flags : b.Flags;
            o.Health = Mathf.Lerp(a.Health, b.Health, tc);
            o.Visibility = Mathf.Lerp(a.Visibility, b.Visibility, tc);
            o.H0 = LerpHand(a.H0, b.H0, tc);
            o.H1 = LerpHand(a.H1, b.H1, tc);
            return o;
        }

        private static HandPose LerpHand(in HandPose a, in HandPose b, float t)
        {
            var o = t < 0.5f ? a : b;
            o.Grip = Mathf.Lerp(a.Grip, b.Grip, t);
            // While gripping the same thing the anchor is fixed; otherwise blend.
            o.RelPos = Vector3.Lerp(a.RelPos, b.RelPos, t);
            return o;
        }

        /// <summary>Byte-exact comparison helper for change detection (quantized encoding).</summary>
        public static bool SameEncoding(BitWriter scratchA, BitWriter scratchB, in PoseState a, in PoseState b)
        {
            scratchA.Reset(); scratchB.Reset();
            a.Write(scratchA); b.Write(scratchB);
            if (scratchA.BitLength != scratchB.BitLength) return false;
            var ba = scratchA.Buffer; var bb = scratchB.Buffer;
            for (int i = 0, n = scratchA.ByteLength; i < n; i++) if (ba[i] != bb[i]) return false;
            return true;
        }
    }
}
