using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Longer-arm variant of the MediumMechStriker (test prefab PlayerRobot_MechStriker_LongArm).
    /// The rig is rigid-skinned (every vertex 100 % on one bone) with no hand bone: Shoulder -> UpperArm -> LowerArm,
    /// the LowerArm carrying forearm + fist / gun head. The longer look comes from two parts working together:
    ///  - arm meshes rebuilt by RobotLongArmBuilder (editor): only the middle tube of each segment is stretched, the
    ///    shoulder / elbow joints and the fist / gun head keep their size;
    ///  - this component: moves the elbow (LowerArm bone) further down the upper arm after the Animator wrote the pose
    ///    (every clip keys LowerArm localPosition to its rest value, so a prefab edit alone would be overwritten).
    /// Rotations are untouched, so every clip (punch, kick, walk, jump, hits, death) plays exactly as before.
    /// Runs before the other LateUpdates (aim layer, booster FX, afterimage bake) so they all see the final pose.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class RobotArmExtender : MonoBehaviour
    {
        [Tooltip("LowerArm (elbow) bones, left and right; moved along their parent upper arm.")]
        public Transform lowerArmL, lowerArmR;
        [Tooltip("Upper-arm length factor (shoulder -> elbow); must match the value the arm meshes were built with.")]
        public float upperArmFactor = 1.18f;

        private Vector3 restL, restR;
        private bool ready;

        private void Awake()
        {
            if (!lowerArmL || !lowerArmR) { enabled = false; return; }
            restL = lowerArmL.localPosition;
            restR = lowerArmR.localPosition;
            ready = true;
        }

        private void LateUpdate()
        {
            if (!ready) return;
            // Absolute (rest * factor), never "current * factor": frames the Animator skips cannot accumulate.
            lowerArmL.localPosition = restL * upperArmFactor;
            lowerArmR.localPosition = restR * upperArmFactor;
        }
    }
}
