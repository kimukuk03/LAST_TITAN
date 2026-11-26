using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// Keeps the kaiju's visible body on its CharacterController (no more passing through the robot).
    ///
    /// The Lizard attack clips lunge the whole body forward (pelvis travel measured: attack1 53 m, attack2 66 m) while root
    /// motion is off, so the model used to slide far ahead of the capsule and straight through anything in front.
    /// Here, after the Animator, the pelvis' horizontal travel beyond a small dead zone (idle / walk / run sway stays
    /// visual) is converted into CharacterController.Move: the capsule really lunges and is stopped by the robot or a
    /// building. The model is shifted back by the requested lunge, so a blocked lunge also stops visually at the contact.
    /// When the clip brings the pelvis back, the capsule walks back by what it actually moved.
    ///
    /// Also adds a torso blocker (capsule on the Kaiju layer, ignored by the kaiju's own controller) so the robot cannot
    /// walk into the long body behind the vertical capsule. Arms / tail may still overlap the robot (hit visuals).
    /// </summary>
    [DefaultExecutionOrder(-40)]
    [RequireComponent(typeof(CharacterController))]
    public class KaijuLungeSync : MonoBehaviour
    {
        [Tooltip("Pelvis rest offset (root space, x / z) in the battle idle (measured).")]
        public Vector2 pelvisRest = new Vector2(0f, 1.5f);
        [Tooltip("Pelvis sway within this radius stays visual (idle / walk / run cycles move it up to ~6 m).")]
        public float deadZone = 7f;
        [Header("Torso blocker (root space)")]
        public Vector3 blockerCenter = new Vector3(0f, 30f, -6f);
        public float blockerLength = 44f;
        public float blockerRadius = 12f;

        private CharacterController cc;
        private KaijuController ctrl;
        private Transform model, pelvis;
        private Vector2 applied; // lunge realised by the capsule (root space)
        private int blockMask;   // layers the kaiju's controller collides with (minus its own / debris)
        private static readonly Collider[] Touching = new Collider[16];

        private int BlockMask
        {
            get
            {
                if (blockMask != 0) return blockMask;
                int self = gameObject.layer;
                for (int i = 0; i < 32; i++)
                    if (!Physics.GetIgnoreLayerCollision(self, i)) blockMask |= 1 << i;
                blockMask &= ~cc.excludeLayers.value;
                blockMask &= ~(1 << CombatLayers.IgnoreRaycast);
                return blockMask;
            }
        }

        private void Awake()
        {
            cc = GetComponent<CharacterController>();
            ctrl = GetComponent<KaijuController>();
            var anim = GetComponentInChildren<Animator>();
            model = anim ? anim.transform : null;
            pelvis = FindDeep(transform, "Bip01 Pelvis");
            if (!model || !pelvis || model == transform) { enabled = false; return; }

            // The kaiju's own controller ignores its blocker (and the rest of the Kaiju layer); the robot does not.
            cc.excludeLayers |= 1 << CombatLayers.Kaiju;
            var b = new GameObject("TorsoBlocker") { layer = CombatLayers.Kaiju };
            b.transform.SetParent(transform, false);
            var cap = b.AddComponent<CapsuleCollider>();
            cap.direction = 2; // along Z (body length)
            cap.center = blockerCenter;
            cap.height = blockerLength;
            cap.radius = blockerRadius;
        }

        private void LateUpdate()
        {
            if (!cc.enabled || (ctrl && ctrl.IsDead) || Time.deltaTime <= 0f) return; // frozen while dying (no jump)

            // Pelvis in root space as animated (without the offset this component put on the model).
            var local = transform.InverseTransformPoint(pelvis.position) - model.localPosition;
            var d = new Vector2(local.x - pelvisRest.x, local.z - pelvisRest.y);
            float mag = d.magnitude;
            var want = mag > deadZone ? d * ((mag - deadZone) / mag) : Vector2.zero;

            if (want == Vector2.zero)
            {
                applied = Vector2.zero; // clip back at rest: whatever displacement is left is kept
            }
            else
            {
                var step = want - applied;
                if (step.sqrMagnitude > 1e-6f)
                {
                    // Straight-line only: cast the capsule along the lunge and stop short of the first obstacle (the
                    // robot, a building). A plain Move would slide along it and carry the kaiju around / past the robot.
                    var world = transform.TransformVector(new Vector3(step.x, 0f, step.y));
                    float len = world.magnitude;
                    var dir = world / len;
                    // Both body volumes must be clear: the vertical controller capsule and the long torso blocker.
                    var c = transform.TransformPoint(cc.center);
                    float half = Mathf.Max(0f, cc.height * 0.5f - cc.radius);
                    var top = c + Vector3.up * half;
                    var bottom = c - Vector3.up * half + Vector3.up * (cc.stepOffset + 0.5f); // clear of the street
                    len = Clear(bottom, top, cc.radius, c, dir, len);
                    var bc = transform.TransformPoint(blockerCenter);
                    var axis = transform.forward * Mathf.Max(0f, blockerLength * 0.5f - blockerRadius);
                    len = Clear(bc + axis, bc - axis, blockerRadius, bc, dir, len);
                    if (len > 1e-3f)
                    {
                        var before = transform.position;
                        cc.Move(dir * len);
                        var moved = transform.InverseTransformVector(transform.position - before);
                        applied += new Vector2(moved.x, moved.z);
                    }
                }
            }
            // Visual pelvis = root + offset + animated: with offset = -want the body sits over the capsule (+ dead zone).
            model.localPosition = new Vector3(-want.x, model.localPosition.y, -want.y);
        }

        /// <summary>
        /// How far a capsule (a..b, radius) can travel along dir (up to len) without entering anything. A cast ignores
        /// colliders it starts inside, so something already touching on that side means 0.
        /// </summary>
        private float Clear(Vector3 a, Vector3 b, float radius, Vector3 center, Vector3 dir, float len)
        {
            if (len <= 0f) return 0f;
            float skin = cc.skinWidth;
            int n = Physics.OverlapCapsuleNonAlloc(a, b, radius + skin + 0.2f, Touching, BlockMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                if (Touching[i].gameObject.layer == CombatLayers.Ground) continue;
                var to = Touching[i].bounds.center - center;
                to.y = 0f;
                if (Vector3.Dot(to, dir) > 0f) return 0f;
            }
            if (Physics.CapsuleCast(a, b, radius, dir, out var hit, len + skin, BlockMask, QueryTriggerInteraction.Ignore))
                return Mathf.Max(0f, hit.distance - skin);
            return len;
        }

        private static Transform FindDeep(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform c in t)
            {
                var r = FindDeep(c, name);
                if (r) return r;
            }
            return null;
        }
    }
}
