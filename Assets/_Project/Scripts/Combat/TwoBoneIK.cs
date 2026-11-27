using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Analytic two-bone IK in world space for any bone orientation (the titan's stance feet, the kaiju's stomp foot).
    /// Writes the upper and middle bone rotations directly: wrap the call in AdditiveBone.Begin / Commit so the offsets
    /// never accumulate. The bend plane is the animated one (the knee keeps bending the way the clip bends it),
    /// optionally twisted about the hip -> target axis.
    /// </summary>
    public static class TwoBoneIK
    {
        /// <summary>
        /// Solves upper (hip) -> mid (knee) -> end (ankle) so that end reaches <paramref name="target"/> (clamped to the
        /// reachable range). <paramref name="weight"/> 0..1 blends from the current pose. <paramref name="twistDeg"/>
        /// rotates the solved chain about the hip -> target axis (e.g. the knee pointing outward).
        /// </summary>
        public static void Solve(Transform upper, Transform mid, Transform end, Vector3 target, float weight, float twistDeg = 0f)
        {
            if (!upper || !mid || !end || weight <= 0f) return;
            Vector3 a = upper.position, b = mid.position, c = end.position;
            float la = Vector3.Distance(a, b), lb = Vector3.Distance(b, c);
            if (la < 1e-4f || lb < 1e-4f) return;

            // 1) knee angle for the wanted hip -> ankle distance (bend axis = the animated bend plane)
            float want = Mathf.Clamp(Vector3.Distance(a, target), Mathf.Abs(la - lb) + 1e-3f, la + lb - 1e-3f);
            Vector3 u = (a - b) / la, v = (c - b) / lb;
            var axis = Vector3.Cross(u, v);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(u, upper.forward); // fully straight: any perpendicular
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(u, Vector3.right);
            axis.Normalize();
            float cosK = Mathf.Clamp((la * la + lb * lb - want * want) / (2f * la * lb), -1f, 1f);
            var vNew = Quaternion.AngleAxis(Mathf.Acos(cosK) * Mathf.Rad2Deg, axis) * u;
            var md = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(v, vNew), weight);
            mid.rotation = md * mid.rotation;

            // 2) aim the chain at the target, then twist the bend plane about that axis
            var toEnd = end.position - a;
            var toTarget = Vector3.Lerp(toEnd, target - a, weight);
            var ud = Quaternion.FromToRotation(toEnd, toTarget);
            if (Mathf.Abs(twistDeg) > 1e-3f && toTarget.sqrMagnitude > 1e-6f)
                ud = Quaternion.AngleAxis(twistDeg * weight, toTarget.normalized) * ud;
            upper.rotation = ud * upper.rotation;
        }
    }

    /// <summary>
    /// Position counterpart of <see cref="AdditiveBone"/>: a world offset layered on an animated bone position; if the
    /// Animator did not write the position this frame, the previous offset is removed first (never accumulates).
    /// </summary>
    public struct AdditivePosition
    {
        private readonly Transform bone;
        private Vector3 written, animated;
        private bool hasWritten;

        public AdditivePosition(Transform t)
        {
            bone = t;
            written = animated = Vector3.zero;
            hasWritten = false;
        }

        public bool Valid => bone;

        public void Begin()
        {
            if (!bone) return;
            if (hasWritten && bone.localPosition == written) bone.localPosition = animated;
            animated = bone.localPosition;
            written = animated;
            hasWritten = true;
        }

        /// <summary>Moves the bone by a WORLD-space offset on top of the animated position.</summary>
        public void Apply(Vector3 worldOffset)
        {
            if (!bone) return;
            Begin();
            bone.position += worldOffset;
            written = bone.localPosition;
        }
    }
}
