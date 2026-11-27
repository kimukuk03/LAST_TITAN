using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Layers a procedural rotation on top of an animated bone (call from LateUpdate, after the Animator).
    /// If the Animator did not write the bone this frame (no curve in the current clip), the previous offset is
    /// removed first, so offsets never accumulate.
    /// Either <see cref="Apply"/> once per frame, or <see cref="Begin"/> ... (any direct writes, e.g. IK) ... <see cref="Commit"/>.
    /// </summary>
    public struct AdditiveBone
    {
        private readonly Transform bone;
        private Quaternion written, animated;
        private bool hasWritten;

        public AdditiveBone(Transform t)
        {
            bone = t;
            written = animated = Quaternion.identity;
            hasWritten = false;
        }

        public bool Valid => bone;
        public Transform Bone => bone;

        /// <summary>
        /// Starts this frame's edit: puts back the animated pose if the Animator did not write the bone this frame, and
        /// records it. Direct writes to the bone may follow; close with <see cref="Commit"/>.
        /// </summary>
        public void Begin()
        {
            if (!bone) return;
            if (hasWritten && bone.localRotation == written) bone.localRotation = animated;
            animated = bone.localRotation;
            written = animated;
            hasWritten = true;
        }

        /// <summary>Records the bone's current rotation as this frame's procedural result (see <see cref="Begin"/>).</summary>
        public void Commit()
        {
            if (bone) written = bone.localRotation;
        }

        /// <summary>Rotates the bone by a WORLD-space delta (axis-agnostic: works with any bone orientation).</summary>
        public void Apply(Quaternion worldDelta)
        {
            if (!bone) return;
            Begin();
            bone.rotation = worldDelta * bone.rotation;
            Commit();
        }
    }
}
