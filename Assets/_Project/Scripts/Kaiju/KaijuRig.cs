using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// Pose driver. KaijuController writes the pose inputs every frame; the rig smooths them.
    ///  - No animator (primitive kaiju): rotations relative to the rest pose captured in Awake.
    ///  - With an animator (imported Lizard, see KaijuLizard.controller): parameters/triggers follow
    ///    KaijuController.State, attack clips are time-scaled so their hit frame matches the damage timing, and the
    ///    moves without a clip (beam rear, jaw, tail coil, flinch) are layered on the animated bones.
    ///    Root motion is off: the CharacterController alone moves the kaiju.
    /// Also owns the runtime material instances (skin hit/telegraph flash, glowing dorsal spines).
    /// </summary>
    public class KaijuRig : MonoBehaviour
    {
        [Header("Imported model (optional)")]
        public Animator animator;
        [Tooltip("Normalized hit frame of the claw clip (attack1: right hand furthest forward, measured).")]
        public float clawImpact = 0.57f;
        public string clawClip = "attack1", tailClip = "attack2", hitClip = "hit";
        [Tooltip("Ground speed (m/s at this model scale) of the walk clip, for playback speed.")]
        public float walkGroundSpeed = 84f;
        [Tooltip("Speed threshold of the walk clip in the Locomotion blend tree (= KaijuController.walkSpeed). The run " +
                 "threshold is placed proportionally to its ground speed, so one playback rate fits the whole blend.")]
        public float walkBlendSpeed = 22f;

        [Header("Bones (assigned by KaijuFactory)")]
        public Transform body;
        public Transform torso;
        public Transform neck;
        public Transform head;
        public Transform jaw;
        public Transform mouth;
        public Transform armL, armR, elbowL, elbowR;
        public Transform legL, legR, kneeL, kneeR;
        public Transform[] tail;

        [Header("Materials (cloned at runtime)")]
        public Material skinMaterial;
        public Material spineMaterial;
        public Material clawMaterial;
        public Color spineGlowColor = new Color(0.45f, 0.35f, 1f);
        public float idleSpineGlow = 0.35f;
        public float maxSpineGlow = 6f;

        // ---- pose inputs (written by the controller, smoothed here)
        [System.NonSerialized] public float walk;        // 0..1 stride intensity
        [System.NonSerialized] public float armRaise;    // 0..1 claw windup
        [System.NonSerialized] public float armStrike;   // 0..1 claw strike
        [System.NonSerialized] public float armSide = 1f; // +1 right arm, -1 left arm
        [System.NonSerialized] public float tailCoil;    // -1..1 tail bent sideways
        [System.NonSerialized] public float tailLift;    // 0..1 tail raised (swing)
        [System.NonSerialized] public float beamRear;    // 0..1 head/neck reared back
        [System.NonSerialized] public float jawOpen;     // 0..1
        [System.NonSerialized] public float spineGlow;   // 0..1 (pulse applied by the controller)
        [System.NonSerialized] public float redFlash;    // 0..1 attack telegraph tint
        [System.NonSerialized] public bool dead;
        /// <summary>World direction the head should face (beam). aimWeight 0..1 blends it in on torso/neck/head.</summary>
        [System.NonSerialized] public Vector3 aimDir;
        [System.NonSerialized] public float aimWeight;
        private float sAimYaw, sAimPitch, sAimWeight;

        private float sWalk, sRaise, sStrike, sCoil, sLift, sRear, sJaw, sGlow, sRed;
        private float flinch, hitFlash, phase, deadFade = 1f;

        private Transform[] bones;
        private Quaternion[] rest;
        private Vector3 bodyRestPos;
        private Material skinInst, spineInst, clawInst;

        private static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        private static readonly int SpeedId = Animator.StringToHash("Speed");
        private static readonly int LocoSpeedId = Animator.StringToHash("LocoSpeed");
        private static readonly int AttackSpeedId = Animator.StringToHash("AttackSpeed");
        private static readonly int CombatId = Animator.StringToHash("Combat");
        private static readonly int DeadId = Animator.StringToHash("Dead");
        private static readonly int ClawId = Animator.StringToHash("Claw");
        private static readonly int TailId = Animator.StringToHash("Tail");
        private static readonly int HitId = Animator.StringToHash("Hit");

        private KaijuController ctrl;
        private KaijuState lastState = KaijuState.Idle;
        private float clawLen = 1f, tailLen = 1f, hitLen = 1f, animSpeed;
        private Vector3 lastPos;
        private AdditiveBone[] additive; // torso, neck, head, jaw, tail...
        private Vector3 swayDir = Vector3.forward;
        private float sway;

        // ---- Weak points (KaijuWeakPoints): limp arms, limping leg, kneel. Applied after the Animator. ----
        private class LimpArm
        {
            public bool on;
            public float weight;
            public AdditiveBone clavicle, upper, fore;
            public Transform tUpper, tFore, tHand;
            public float length;
            public Vector3 tip, tipVel; // pendulum (hand) point, world
            public bool tipInit;
        }
        private readonly LimpArm[] limp = { new LimpArm(), new LimpArm() }; // 0 = left, 1 = right
        private AdditiveBone pelvisAdd;
        private int limpLegSide; // -1 left, +1 right, 0 none
        private float limpWeight, limpPhase;
        [System.NonSerialized] public float kneel;  // 0..1 (down); KaijuController sets it
        private float sKneel;
        [Tooltip("How far the model sinks while kneeling (m).")]
        public float kneelDepth = 9f;
        /// <summary>Current model sink (m) from the kneel (smoothed); KaijuController lowers its body volumes by it.</summary>
        public float KneelOffset => kneelDepth * sKneel;

        private void Awake()
        {
            if (animator)
            {
                animator.applyRootMotion = false;
                ctrl = GetComponent<KaijuController>();
                foreach (var c in animator.runtimeAnimatorController ? animator.runtimeAnimatorController.animationClips : new AnimationClip[0])
                {
                    if (c.name == clawClip) clawLen = c.length;
                    else if (c.name == tailClip) tailLen = c.length;
                    else if (c.name == hitClip) hitLen = c.length;
                }
                int n = 4 + (tail != null ? tail.Length : 0);
                additive = new AdditiveBone[n];
                additive[0] = new AdditiveBone(torso);
                additive[1] = new AdditiveBone(neck);
                additive[2] = new AdditiveBone(head);
                additive[3] = new AdditiveBone(jaw);
                for (int i = 4; i < n; i++) additive[i] = new AdditiveBone(tail[i - 4]);
                for (int k = 0; k < 2; k++)
                {
                    string sd = k == 0 ? "L" : "R";
                    var la = limp[k];
                    la.tUpper = FindBone($"Bip01 {sd} UpperArm");
                    la.tFore = FindBone($"Bip01 {sd} Forearm");
                    la.tHand = FindBone($"Bip01 {sd} Hand");
                    la.clavicle = new AdditiveBone(FindBone($"Bip01 {sd} Clavicle"));
                    la.upper = new AdditiveBone(la.tUpper);
                    la.fore = new AdditiveBone(la.tFore);
                    if (la.tUpper && la.tFore && la.tHand)
                        la.length = Vector3.Distance(la.tUpper.position, la.tFore.position) + Vector3.Distance(la.tFore.position, la.tHand.position);
                }
                pelvisAdd = new AdditiveBone(FindBone("Bip01 Pelvis"));
                lastPos = transform.position;
            }
            bones = new[] { body, torso, neck, head, jaw, armL, armR, elbowL, elbowR, legL, legR, kneeL, kneeR };
            rest = new Quaternion[bones.Length + (tail != null ? tail.Length : 0)];
            for (int i = 0; i < bones.Length; i++) rest[i] = bones[i] ? bones[i].localRotation : Quaternion.identity;
            if (tail != null)
                for (int i = 0; i < tail.Length; i++) rest[bones.Length + i] = tail[i] ? tail[i].localRotation : Quaternion.identity;
            if (body) bodyRestPos = body.localPosition;

            // Per-instance materials so runtime emission changes never touch the scene-embedded originals.
            if (skinMaterial) skinInst = new Material(skinMaterial);
            if (spineMaterial) spineInst = new Material(spineMaterial);
            if (clawMaterial) clawInst = new Material(clawMaterial);
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (r is LineRenderer) continue;
                var m = r.sharedMaterial;
                if (!m) continue;
                if (m == skinMaterial && skinInst) r.sharedMaterial = skinInst;
                else if (m == spineMaterial && spineInst) r.sharedMaterial = spineInst;
                else if (m == clawMaterial && clawInst) r.sharedMaterial = clawInst;
            }
            foreach (var m in new[] { skinInst, spineInst, clawInst })
                if (m) m.EnableKeyword("_EMISSION");
        }

        private Transform FindBone(string n)
        {
            var stack = new System.Collections.Generic.Stack<Transform>();
            stack.Push(transform);
            while (stack.Count > 0)
            {
                var t = stack.Pop();
                if (t.name == n) return t;
                foreach (Transform c in t) stack.Push(c);
            }
            return null;
        }

        /// <summary>Arm disabled: from now on it hangs limp (blends in ~0.3 s), whatever clip plays.</summary>
        public void SetArmLimp(bool left) => limp[left ? 0 : 1].on = true;

        /// <summary>Leg disabled: limping gait on that side (both legs: kneel is driven by KaijuController).</summary>
        public void SetLegLimp(bool left, int disabledLegs) => limpLegSide = disabledLegs >= 2 ? 0 : (left ? -1 : 1);

        /// <summary>Brief white flash + backward flinch scaled by 0..1.</summary>
        public void Hit(float strength)
        {
            hitFlash = 1f;
            flinch = Mathf.Max(flinch, Mathf.Clamp01(strength));
        }

        /// <summary>
        /// Directional sway: torso / neck / head lean away from the hit along <paramref name="worldDir"/> (the direction
        /// the blow travels), strength ~0.5 (jab) .. 1.5 (booster punch). Decays by itself.
        /// </summary>
        public void HitFrom(Vector3 worldDir, float strength)
        {
            worldDir.y = 0f;
            if (worldDir.sqrMagnitude < 1e-4f) return;
            swayDir = worldDir.normalized;
            sway = Mathf.Max(sway, Mathf.Clamp(strength, 0f, 1.6f));
            hitFlash = 1f;
        }

        private static void Pose(Transform t, Quaternion restRot, float x, float y, float z)
        {
            if (t) t.localRotation = restRot * Quaternion.Euler(x, y, z);
        }

        private void LateUpdate()
        {
            if (bones == null) return;
            float dt = Time.deltaTime;
            float k = 1f - Mathf.Exp(-14f * dt);
            sWalk = Mathf.Lerp(sWalk, walk, 1f - Mathf.Exp(-5f * dt));
            sRaise = Mathf.Lerp(sRaise, armRaise, k);
            sStrike = Mathf.Lerp(sStrike, armStrike, 1f - Mathf.Exp(-22f * dt));
            sCoil = Mathf.Lerp(sCoil, tailCoil, 1f - Mathf.Exp(-6f * dt));
            sLift = Mathf.Lerp(sLift, tailLift, 1f - Mathf.Exp(-6f * dt));
            sRear = Mathf.Lerp(sRear, beamRear, 1f - Mathf.Exp(-6f * dt));
            sJaw = Mathf.Lerp(sJaw, jawOpen, 1f - Mathf.Exp(-10f * dt));
            sGlow = Mathf.Lerp(sGlow, spineGlow, 1f - Mathf.Exp(-12f * dt));
            sRed = Mathf.Lerp(sRed, redFlash, k);
            flinch = Mathf.MoveTowards(flinch, 0f, dt * 3f);
            hitFlash = Mathf.MoveTowards(hitFlash, 0f, dt * 7f);
            if (dead) deadFade = Mathf.MoveTowards(deadFade, 0f, dt * 0.4f);

            if (animator)
            {
                UpdateAnimator(dt);
                UpdateMaterials();
                return;
            }

            if (!dead) phase += dt * Mathf.PI * 2f * 0.55f * Mathf.Max(0.15f, sWalk);
            float t = Time.time;
            float s = Mathf.Sin(phase), c = Mathf.Cos(phase);
            float w = dead ? 0f : sWalk;
            float breathe = Mathf.Sin(t * 1.3f) * 1.5f;

            // Body: bob + sway, flinch leans back.
            if (body)
            {
                body.localPosition = bodyRestPos + Vector3.up * ((Mathf.Abs(s) - 0.5f) * 1.4f * w);
                Pose(body, rest[0], -flinch * 7f, s * 5f * w, s * 3f * w);
            }
            Pose(torso, rest[1], breathe * 0.5f - sRear * 10f - flinch * 6f, 0f, 0f);
            Pose(neck, rest[2], -sRear * 26f + breathe * 0.4f, 0f, 0f);
            Pose(head, rest[3], -sRear * 12f + flinch * 10f, Mathf.Sin(t * 0.7f) * 3f * (1f - sRear), 0f);
            Pose(jaw, rest[4], 4f + sJaw * 30f + Mathf.Max(0f, Mathf.Sin(t * 0.9f)) * 4f, 0f, 0f);

            // Arms: active arm raises high (windup) then swipes down/across (strike).
            for (int side = -1; side <= 1; side += 2)
            {
                var arm = side < 0 ? armL : armR;
                var elbow = side < 0 ? elbowL : elbowR;
                float active = Mathf.Approximately(Mathf.Sign(armSide), side) ? 1f : 0f;
                float raise = sRaise * active, strike = sStrike * active;
                float swing = -s * side * 10f * w;
                float x = -150f * raise * (1f - strike) + 35f * strike + swing;
                float yaw = -side * 45f * strike + side * 15f * raise * (1f - strike);
                Pose(arm, rest[side < 0 ? 5 : 6], x, yaw, 0f);
                Pose(elbow, rest[side < 0 ? 7 : 8], -30f * raise * (1f - strike) + 10f * strike, 0f, 0f);
            }

            // Legs: alternating stride, knees bend on the forward swing.
            Pose(legL, rest[9], -s * 24f * w, 0f, 0f);
            Pose(legR, rest[10], s * 24f * w, 0f, 0f);
            Pose(kneeL, rest[11], Mathf.Max(0f, c) * 30f * w, 0f, 0f);
            Pose(kneeR, rest[12], Mathf.Max(0f, -c) * 30f * w, 0f, 0f);

            // Tail: traveling wave + coil (sideways bend) + lift.
            if (tail != null)
            {
                float alive = dead ? 0.15f : 1f;
                for (int i = 0; i < tail.Length; i++)
                {
                    float wave = Mathf.Sin(t * 1.4f - i * 0.6f) * (2.5f + i * 1.2f) * alive * (1f - Mathf.Abs(sCoil) * 0.6f);
                    float yaw = wave + sCoil * (6f + i * 1.5f) + s * 2f * w;
                    float pitch = sLift * 3.5f + Mathf.Sin(t * 0.9f - i * 0.5f) * 0.8f * alive;
                    Pose(tail[i], rest[bones.Length + i], pitch, yaw, 0f);
                }
            }

            UpdateMaterials();
        }

        /// <summary>Animator mode: state -> parameters/triggers, then the clip-less moves layered on top.</summary>
        private void UpdateAnimator(float dt)
        {
            if (dt <= 0f || !animator.isInitialized) return; // first frame after a (re)load: parameters would warn
            var st = ctrl ? ctrl.State : KaijuState.Idle;
            if (st != lastState)
            {
                switch (st)
                {
                    case KaijuState.ClawWindup: // hit frame of attack1 lands when the claw's active window opens
                        Trigger(ClawId, clawLen * clawImpact / Mathf.Max(0.1f, ctrl.clawWindup));
                        break;
                    case KaijuState.Smash: // same clip, faster (fixed 0.45 s windup in SmashRoutine)
                        Trigger(ClawId, clawLen * clawImpact / 0.45f);
                        break;
                    case KaijuState.TailWindup: // attack2 = full spin with tail sweep: stretched over windup + swing
                        Trigger(TailId, tailLen / Mathf.Max(0.1f, ctrl.tailWindup + ctrl.tailSwingTime));
                        break;
                    case KaijuState.SlamWindup: // attack1's raise + down-strike / stomp lands at the slam
                        Trigger(ClawId, clawLen * ctrl.slamImpactU / Mathf.Max(0.1f, ctrl.slamWindup));
                        break;
                    case KaijuState.GrabWindup: // attack1 reach: the hand arrives at the end of the windup
                        Trigger(ClawId, clawLen * clawImpact / Mathf.Max(0.1f, ctrl.grabWindup));
                        break;
                    case KaijuState.ThrowWindup: // attack1's forward swing: release at the end of the windup
                        Trigger(ClawId, clawLen * ctrl.throwReleaseU / Mathf.Max(0.1f, ctrl.throwWindup));
                        break;
                    case KaijuState.Stagger:
                        Trigger(HitId, hitLen / Mathf.Max(0.1f, ctrl.staggerTime));
                        break;
                }
                lastState = st;
            }
            animator.SetBool(DeadId, dead);
            animator.SetBool(CombatId, st != KaijuState.Idle);

            var v = (transform.position - lastPos) / dt;
            lastPos = transform.position;
            v.y = 0f;
            bool locomotion = st == KaijuState.Chase || st == KaijuState.Ram; // stagger push-back is not walking
            float flat = locomotion ? Mathf.Min(v.magnitude, 70f) : 0f;
            animSpeed = Mathf.Lerp(animSpeed, flat, 1f - Mathf.Exp(-6f * dt));
            animator.SetFloat(SpeedId, animSpeed);
            // No foot slide: at walk weight w = speed / walkBlendSpeed the clip moves the feet at w * walkGroundSpeed * play,
            // which equals the actual speed when play = walkBlendSpeed / walkGroundSpeed (same for the proportional run
            // threshold). Standing still (battleidle) blends back to normal playback.
            float moving = Mathf.Clamp01(animSpeed / Mathf.Max(1f, walkBlendSpeed));
            // Above the run threshold (body slam) the clip is fully 'run': playback rises with speed to keep the feet planted.
            float runThreshold = walkBlendSpeed * 5.40f / 3.52f; // run / walk clip ground speeds (measured)
            float fast = Mathf.Max(1f, animSpeed / runThreshold);
            animator.SetFloat(LocoSpeedId, Mathf.Lerp(1f, Mathf.Clamp(walkBlendSpeed / Mathf.Max(1f, walkGroundSpeed), 0.15f, 1.2f), moving) * fast);

            if (dead) return;
            var right = transform.right;
            var up = Vector3.up;
            // Beam: torso/neck/head rear back, jaw opens. Flinch leans the torso back.
            // Head aim (beam): yaw/pitch toward aimDir spread over torso 25 % / neck 35 % / head 40 % (yaw) and
            // neck 40 % / head 60 % (pitch, + = down), smoothed; the body itself does not move.
            float wantYaw = 0f, wantPitch = 0f;
            if (aimWeight > 0f && aimDir.sqrMagnitude > 1e-4f)
            {
                var a = aimDir.normalized;
                var fwd = transform.forward;
                wantYaw = Mathf.Clamp(Vector3.SignedAngle(new Vector3(fwd.x, 0f, fwd.z), new Vector3(a.x, 0f, a.z), Vector3.up), -70f, 70f);
                wantPitch = Mathf.Clamp(-Mathf.Asin(Mathf.Clamp(a.y, -1f, 1f)) * Mathf.Rad2Deg, -35f, 35f);
            }
            float ka = 1f - Mathf.Exp(-8f * dt);
            sAimYaw = Mathf.Lerp(sAimYaw, wantYaw, ka);
            sAimPitch = Mathf.Lerp(sAimPitch, wantPitch, ka);
            sAimWeight = Mathf.Lerp(sAimWeight, Mathf.Clamp01(aimWeight), ka);
            float yw = sAimYaw * sAimWeight, pw = sAimPitch * sAimWeight;
            // Hit sway: tilt the upper body away from the blow (axis = up x blow direction), fast decay.
            sway = Mathf.MoveTowards(sway, 0f, dt * 2.5f);
            var swayAxis = Vector3.Cross(Vector3.up, swayDir);
            var swayRot = Quaternion.AngleAxis(sway * 9f, swayAxis);
            var rightNeck = Quaternion.AngleAxis(yw * 0.6f, up) * right;  // pitch axis follows the yaw already applied below
            var rightHead = Quaternion.AngleAxis(yw, up) * right;

            // Beam: torso/neck/head rear back, jaw opens. Flinch leans the torso back.
            additive[0].Apply(swayRot * Quaternion.AngleAxis(yw * 0.25f, up) * Quaternion.AngleAxis(-sRear * 8f - flinch * 6f, right));
            additive[1].Apply(Quaternion.AngleAxis(sway * 7f, swayAxis) * Quaternion.AngleAxis(yw * 0.35f, up) * Quaternion.AngleAxis(-sRear * 18f + pw * 0.4f, rightNeck));
            additive[2].Apply(Quaternion.AngleAxis(sway * 5f, swayAxis) * Quaternion.AngleAxis(yw * 0.4f, up) * Quaternion.AngleAxis(-sRear * 10f + flinch * 6f + pw * 0.6f, rightHead));
            additive[3].Apply(Quaternion.AngleAxis(sJaw * 28f, right));
            // Tail: coil to the side during the tail windup, raised during the swing (attack2 does the sweep itself).
            for (int i = 4; i < additive.Length; i++)
                additive[i].Apply(Quaternion.AngleAxis(sCoil * 14f, up) * Quaternion.AngleAxis(sLift * 6f, right));

            ApplyWeakPointPoses(dt);
        }

        /// <summary>
        /// Limp arms (pendulum-driven, angle-limited, after the Animator so no clip can lift them), limping pelvis roll,
        /// and the kneel (model sinks; KaijuLungeSync only owns the model's x / z, so y is free here).
        /// </summary>
        private void ApplyWeakPointPoses(float dt)
        {
            var fwd = transform.forward;
            var right = transform.right;
            for (int k = 0; k < 2; k++)
            {
                var la = limp[k];
                la.weight = Mathf.MoveTowards(la.weight, la.on && !dead ? 1f : 0f, dt * 3.5f);
                if (la.weight <= 0.001f || !la.upper.Valid || !la.tFore || !la.tHand) continue;
                float side = k == 0 ? -1f : 1f;

                // Hanging direction: down, a little out from the body and forward (never into the torso).
                var hang = (Vector3.down + right * side * 0.28f + fwd * 0.12f).normalized;
                var shoulder = la.tUpper.position;
                var rest = shoulder + hang * la.length;
                if (!la.tipInit) { la.tip = la.tHand.position; la.tipVel = Vector3.zero; la.tipInit = true; }
                // Damped spring: the hand lags behind body motion / turns -> weak swing.
                la.tipVel += (rest - la.tip) * (28f * dt) - la.tipVel * (4.5f * dt);
                la.tip += la.tipVel * dt;
                var dir = (la.tip - shoulder).normalized;
                // Angle limit around the hanging direction (no swinging through the body or up into a pose).
                float ang = Vector3.Angle(hang, dir);
                if (ang > 28f) dir = Vector3.Slerp(hang, dir, 28f / ang).normalized;
                la.tip = shoulder + dir * la.length;

                float w = la.weight;
                // Shoulder drops, upper arm hangs along dir, forearm hangs a bit straighter (slight elbow bend).
                la.clavicle.Apply(Quaternion.AngleAxis(-side * 14f * w, fwd));
                var upperAxis = (la.tFore.position - la.tUpper.position).normalized;
                la.upper.Apply(Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(upperAxis, dir), w));
                var foreAxis = (la.tHand.position - la.tFore.position).normalized;
                var foreDir = Vector3.Slerp(dir, Vector3.down, 0.35f).normalized;
                la.fore.Apply(Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(foreAxis, foreDir), w));
            }

            // Limp: the pelvis dips / rolls toward the bad leg in step with the walk.
            limpWeight = Mathf.MoveTowards(limpWeight, limpLegSide != 0 && !dead ? 1f : 0f, dt * 2f);
            if (limpWeight > 0.001f && pelvisAdd.Valid)
            {
                float moving = Mathf.Clamp01(animSpeed / Mathf.Max(1f, walkBlendSpeed));
                limpPhase += dt * Mathf.PI * 2f * Mathf.Lerp(0.3f, 0.9f, moving);
                float roll = -limpLegSide * (5f + 7f * Mathf.Max(0f, Mathf.Sin(limpPhase))) * limpWeight;
                pelvisAdd.Apply(Quaternion.AngleAxis(roll, fwd));
            }

            sKneel = Mathf.MoveTowards(sKneel, dead ? 0f : kneel, dt * 1.5f);
            var m = animator.transform;
            var lp = m.localPosition;
            m.localPosition = new Vector3(lp.x, -kneelDepth * sKneel, lp.z);
        }

        private void Trigger(int id, float speed)
        {
            animator.SetFloat(AttackSpeedId, speed);
            animator.SetTrigger(id);
        }

        private void UpdateMaterials()
        {
            if (skinInst)
            {
                var e = new Color(1f, 0.08f, 0.02f) * (sRed * 0.9f) + Color.white * (hitFlash * 0.35f);
                skinInst.SetColor(EmissionId, e);
            }
            if (clawInst) clawInst.SetColor(EmissionId, new Color(1f, 0.1f, 0.05f) * (sRed * 4f + hitFlash * 0.5f));
            if (spineInst)
            {
                float g = Mathf.Lerp(idleSpineGlow, maxSpineGlow, sGlow) * (dead ? deadFade * deadFade : 1f);
                spineInst.SetColor(EmissionId, spineGlowColor * g);
            }
        }
    }
}
