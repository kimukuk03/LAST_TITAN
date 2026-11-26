using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Layers a procedural rotation on top of an animated bone (call from LateUpdate, after the Animator).
    /// If the Animator did not write the bone this frame (no curve in the current clip), the previous offset is
    /// removed first, so offsets never accumulate.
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

        /// <summary>Rotates the bone by a WORLD-space delta (axis-agnostic: works with any bone orientation).</summary>
        public void Apply(Quaternion worldDelta)
        {
            if (!bone) return;
            if (hasWritten && bone.localRotation == written) bone.localRotation = animated;
            animated = bone.localRotation;
            bone.rotation = worldDelta * bone.rotation;
            written = bone.localRotation;
            hasWritten = true;
        }
    }
}
