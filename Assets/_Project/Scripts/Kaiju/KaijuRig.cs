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

        // ---- Revision09: melee hit kick (strong, fast) and the procedural left-arm claw swipe ----
        private float kick, kickT;
        private Vector3 kickDir = Vector3.forward;
        /// <summary>Left-arm swipe timeline set by KaijuController: -1 off, 0..1 wind-up, 1..2 strike, 2..3 return.</summary>
        [System.NonSerialized] public float swipeT = -1f;
        private float swipeW;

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
        // ---- Revision13 enrage look (phase 2): eyes, mouth embers, heat off the shoulders / back, a lower stance
        [System.NonSerialized] public float enrage; // 0..1, KaijuController sets it (stays 1 for the rest of the battle)
        [Header("Enrage look (Revision13)")]
        public Color enrageColor = new Color(1f, 0.16f, 0.06f);
        [Tooltip("Eye glow: offsets from the head bone in metres - along the snout, above it, to each side - and size.")]
        public float eyeAlongSnout = 6.0f, eyeAbove = -1.1f, eyeSide = 2.9f, eyeSize = 2.6f;
        [Tooltip("Heat / ember particles off the shoulders and back per second at full enrage, and their size (m).")]
        public float heatRate = 22f, heatSize = 7f;
        [Tooltip("Skin emission at full enrage (kept low: the hide must not turn red).")]
        [Range(0f, 0.5f)] public float enrageSkinGlow = 0.1f;
        [Tooltip("Extra forward lean of the torso / lower head in phase 2 (deg).")]
        public float enrageLean = 6f, enrageHeadDown = 4f;
        private float sEnrage;
        private Transform[] eyeGlow;
        private Light eyeLight;
        private ParticleSystem[] heatFx;
        private ParticleSystem mouthFx;
        private Transform headBone, spineBone;
        private static Material enrageAdditive;

        [System.NonSerialized] public float kneel;  // 0..1 (down); KaijuController sets it
        private float sKneel;

        // ---- Revision11 body-slam crouch (bones only: pelvis tips, knees bend, spine / neck reach, tail lifts)
        [System.NonSerialized] public float ramCrouch; // 0..1.3, KaijuController sets it during the body slam
        [Header("Body-slam crouch (Revision11)")]
        [Tooltip("At full crouch: pelvis pitched nose-down (deg).")]
        public float crouchPelvisPitch = 24f;
        [Tooltip("At full crouch: how far the body sinks onto the bent legs (m); the feet stay planted (two-bone IK).")]
        public float crouchDepth = 7f;
        [Tooltip("At full crouch: spine forward (deg), neck / head raised to keep looking ahead (deg), tail lift (deg/segment).")]
        public float crouchSpine = 20f, crouchNeckUp = 4f, crouchHeadUp = 12f, crouchTailLift = 4f;
        private float sCrouch;
        private AdditiveBone crThighL, crThighR, crCalfL, crCalfR, crFootL, crFootR;
        private Transform crFootTL, crFootTR;
        /// <summary>Current crouch sink of the model (m), from the bent legs (feet stay on the street).</summary>
        public float CrouchSink { get; private set; }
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
                crThighL = new AdditiveBone(FindBone("Bip01 L Thigh"));
                crThighR = new AdditiveBone(FindBone("Bip01 R Thigh"));
                crCalfL = new AdditiveBone(FindBone("Bip01 L Calf"));
                crCalfR = new AdditiveBone(FindBone("Bip01 R Calf"));
                crFootTL = FindBone("Bip01 L Foot");
                crFootTR = FindBone("Bip01 R Foot");
                crFootL = new AdditiveBone(crFootTL);
                crFootR = new AdditiveBone(crFootTR);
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
        /// Revision09 melee hit reaction: the torso bends away from the blow at once (up to ~20 deg), neck and head whip and
        /// shake for a moment, skin flash. strength ~1 jab .. 2 heavy. Decays in ~0.35 s.
        /// </summary>
        public void HitKick(Vector3 worldDir, float strength)
        {
            worldDir.y = 0f;
            if (worldDir.sqrMagnitude < 1e-4f) return;
            kickDir = worldDir.normalized;
            kick = Mathf.Max(kick, Mathf.Clamp(strength, 0f, 2.2f));
            kickT = 0f;
            hitFlash = 1f;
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
                UpdateEnrageLook(dt);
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

            if (dead) { sCrouch = 0f; return; }
            // Revision11 crouch: only while the body slam runs (a cancelled / interrupted slam springs back up)
            bool ramming = ctrl && (ctrl.State == KaijuState.RamWindup || ctrl.State == KaijuState.Ram);
            sCrouch = Mathf.MoveTowards(sCrouch, ramming ? Mathf.Clamp(ramCrouch, 0f, 1.3f) : 0f, dt * (ramming ? 4f : 2.5f));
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
            // Revision09 hit kick: snaps in at full strength, eases out; neck / head shake on top
            kickT += dt;
            kick = Mathf.MoveTowards(kick, 0f, dt * 4.5f);
            var kickAxis = Vector3.Cross(Vector3.up, kickDir);
            float shake = Mathf.Sin(kickT * 38f) * Mathf.Exp(-kickT * 7f);
            swayRot = Quaternion.AngleAxis(kick * 10f, kickAxis) * swayRot;
            // left-arm swipe: the torso coils left in the wind-up and whips right through the strike
            float swipeYaw = 0f;
            if (swipeT >= 0f)
            {
                swipeYaw = swipeT < 1f ? -16f * Mathf.SmoothStep(0f, 1f, swipeT) : swipeT < 2f ? Mathf.Lerp(-16f, 24f, Mathf.SmoothStep(0f, 1f, swipeT - 1f))
                         : Mathf.Lerp(24f, 0f, Mathf.Clamp01(swipeT - 2f));
            }
            swayRot = Quaternion.AngleAxis(swipeYaw, up) * swayRot;
            var rightNeck = Quaternion.AngleAxis(yw * 0.6f, up) * right;  // pitch axis follows the yaw already applied below
            var rightHead = Quaternion.AngleAxis(yw, up) * right;

            // Beam: torso/neck/head rear back, jaw opens. Flinch leans the torso back.
            additive[0].Apply(swayRot * Quaternion.AngleAxis(yw * 0.25f, up) * Quaternion.AngleAxis(-sRear * 8f - flinch * 6f + sCrouch * crouchSpine + sEnrage * enrageLean, right));
            additive[1].Apply(Quaternion.AngleAxis(sway * 7f + kick * 7f, swayAxis) * Quaternion.AngleAxis(shake * kick * 7f, up) * Quaternion.AngleAxis(yw * 0.35f, up) * Quaternion.AngleAxis(-sRear * 18f + pw * 0.4f - sCrouch * crouchNeckUp, rightNeck));
            additive[2].Apply(Quaternion.AngleAxis(sway * 5f + kick * 6f, swayAxis) * Quaternion.AngleAxis(shake * kick * 12f, up) * Quaternion.AngleAxis(yw * 0.4f, up) * Quaternion.AngleAxis(-sRear * 10f + flinch * 6f + pw * 0.6f - sCrouch * crouchHeadUp - sEnrage * enrageHeadDown, rightHead));
            additive[3].Apply(Quaternion.AngleAxis(sJaw * 28f, right));
            // Tail: coil to the side during the tail windup, raised during the swing (attack2 does the sweep itself).
            for (int i = 4; i < additive.Length; i++)
                additive[i].Apply(Quaternion.AngleAxis(sCoil * 14f, up) * Quaternion.AngleAxis(sLift * 6f + sCrouch * crouchTailLift, right));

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
                if (k == 0) SwipeLeft(la, fwd, right, dt);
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
            var pelvisRot = Quaternion.identity;
            bool pelvisOn = false;
            if (limpWeight > 0.001f && pelvisAdd.Valid)
            {
                float moving = Mathf.Clamp01(animSpeed / Mathf.Max(1f, walkBlendSpeed));
                limpPhase += dt * Mathf.PI * 2f * Mathf.Lerp(0.3f, 0.9f, moving);
                float roll = -limpLegSide * (5f + 7f * Mathf.Max(0f, Mathf.Sin(limpPhase))) * limpWeight;
                pelvisRot = Quaternion.AngleAxis(roll, fwd);
                pelvisOn = true;
            }
            // Revision11 crouch: pelvis tips nose-down (spine / tail follow), then the legs fold
            Vector3 footL0 = crFootTL ? crFootTL.position : Vector3.zero, footR0 = crFootTR ? crFootTR.position : Vector3.zero;
            Quaternion footRotL0 = crFootTL ? crFootTL.rotation : Quaternion.identity, footRotR0 = crFootTR ? crFootTR.rotation : Quaternion.identity;
            if (sCrouch > 0.001f && pelvisAdd.Valid) { pelvisRot = Quaternion.AngleAxis(sCrouch * crouchPelvisPitch, right) * pelvisRot; pelvisOn = true; }
            if (pelvisOn) pelvisAdd.Apply(pelvisRot);
            CrouchSink = sCrouch > 0.001f ? CrouchLegs(footL0, footR0, footRotL0, footRotR0) : 0f;

            sKneel = Mathf.MoveTowards(sKneel, dead ? 0f : kneel, dt * 1.5f);
            var m = animator.transform;
            var lp = m.localPosition;
            m.localPosition = new Vector3(lp.x, -kneelDepth * sKneel - CrouchSink, lp.z);
        }

        /// <summary>
        /// Revision11 crouch legs: thighs swing forward, calves fold back, feet counter-rotated to stay flat. Returns how
        /// far the feet rose relative to the model (m) - the model is lowered by it, so the feet stay on the street and
        /// the bent knees carry the lowered body.
        /// </summary>
        private float CrouchLegs(Vector3 footL0, Vector3 footR0, Quaternion footRotL, Quaternion footRotR)
        {
            if (!crThighL.Valid || !crThighR.Valid || !crCalfL.Valid || !crCalfR.Valid || !crFootTL || !crFootTR) return 0f;
            // the model sinks by 'sink' after this; each foot is solved to its animated spot raised by the same amount,
            // so it ends where the clip planted it while the hips come down on bent knees (digitigrade: calf + horse
            // link + foot act as one lower segment)
            float sink = crouchDepth * sCrouch;
            var up = Vector3.up * sink;
            crThighL.Begin(); crCalfL.Begin();
            TwoBoneIK.Solve(crThighL.Bone, crCalfL.Bone, crFootTL, footL0 + up, 1f);
            crThighL.Commit(); crCalfL.Commit();
            crThighR.Begin(); crCalfR.Begin();
            TwoBoneIK.Solve(crThighR.Bone, crCalfR.Bone, crFootTR, footR0 + up, 1f);
            crThighR.Commit(); crCalfR.Commit();
            // feet keep their animated world orientation (claws flat on the street)
            crFootL.Begin(); crFootTL.rotation = footRotL; crFootL.Commit();
            crFootR.Begin(); crFootTR.rotation = footRotR; crFootR.Commit();
            return sink;
        }

        /// <summary>
        /// Procedural left claw (the clip set has no mirrored claw): arm raised out and back in the wind-up, then swept
        /// across to the front-right, forearm following, then back to the clip. Arm directions in the kaiju's frame.
        /// </summary>
        private void SwipeLeft(LimpArm la, Vector3 fwd, Vector3 right, float dt)
        {
            bool on = swipeT >= 0f && swipeT < 2.6f && !la.on && !dead;
            swipeW = Mathf.MoveTowards(swipeW, on ? 1f : 0f, dt * (on ? 7f : 3.5f));
            if (swipeW <= 0.001f || !la.upper.Valid || !la.tFore || !la.tHand) return;
            var up = Vector3.up;
            Vector3 L(float x, float y, float z) => (right * x + up * y + fwd * z).normalized;
            var raised = L(-0.75f, 0.6f, -0.3f);
            var swept = L(0.5f, -0.2f, 0.85f);
            float t = Mathf.Max(0f, swipeT);
            var wantUpper = t < 1f ? Vector3.Slerp(L(-0.3f, -0.9f, 0.2f), raised, Mathf.SmoothStep(0f, 1f, t))
                          : Vector3.Slerp(raised, swept, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t - 1f)));
            // forearm leads the sweep slightly (the claws trail out in front of the elbow)
            var wantFore = t < 1f ? Vector3.Slerp(wantUpper, up, 0.35f) : Vector3.Slerp(wantUpper, L(0.85f, -0.1f, 0.5f), 0.4f * Mathf.Clamp01(t - 1f));
            la.upper.Begin(); la.fore.Begin();
            var curU = (la.tFore.position - la.tUpper.position).normalized;
            la.tUpper.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(curU, wantUpper), swipeW) * la.tUpper.rotation;
            var curF = (la.tHand.position - la.tFore.position).normalized;
            la.tFore.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(curF, wantFore), swipeW) * la.tFore.rotation;
            la.upper.Commit(); la.fore.Commit();
        }

        private void Trigger(int id, float speed)
        {
            animator.SetFloat(AttackSpeedId, speed);
            animator.SetTrigger(id);
        }

        /// <summary>Revision13 phase-2 look: glowing eyes + light, embers at the mouth, heat off shoulders / back.</summary>
        private void UpdateEnrageLook(float dt)
        {
            bool gone = dead || (ctrl && ctrl.State == KaijuState.Dead);
            sEnrage = Mathf.MoveTowards(sEnrage, gone ? 0f : Mathf.Clamp01(enrage), dt * (gone ? 0.6f : 1.5f));
            if (sEnrage <= 0.001f && eyeGlow == null) return;
            if (eyeGlow == null) BuildEnrageLook();
            if (eyeGlow == null) return;
            float pulse = 0.85f + 0.15f * Mathf.Sin(Time.time * 7f);
            foreach (var e in eyeGlow)
            {
                if (!e) continue;
                e.gameObject.SetActive(sEnrage > 0.01f);
                e.localScale = Vector3.one * (eyeSize * sEnrage * pulse / Mathf.Max(1e-4f, e.parent ? e.parent.lossyScale.x : 1f));
            }
            if (eyeLight)
            {
                eyeLight.enabled = sEnrage > 0.01f;
                eyeLight.intensity = 3.5f * sEnrage * pulse;
            }
            if (heatFx != null) foreach (var h in heatFx) SetRate(h, heatRate * sEnrage);
            SetRate(mouthFx, heatRate * 0.55f * sEnrage);
        }

        private static void SetRate(ParticleSystem ps, float rate)
        {
            if (!ps) return;
            var em = ps.emission;
            em.rateOverTime = rate;
        }

        private void BuildEnrageLook()
        {
            headBone = FindBone("Bip01 Head");
            spineBone = FindBone("Bip01 Spine2");
            if (!spineBone) spineBone = torso;
            if (!headBone) return;
            if (!enrageAdditive)
            {
                var sh = Shader.Find("Legacy Shaders/Particles/Additive");
                if (!sh) sh = Shader.Find("Sprites/Default");
                enrageAdditive = new Material(sh) { name = "KaijuEnrageAdditive" };
                enrageAdditive.mainTexture = CowMeat.Destruction.DebrisManager.CreateSoftTexture(64);
                if (enrageAdditive.HasProperty("_TintColor")) enrageAdditive.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
            }
            // eyes: the lizard head bone's -X runs out along the snout, +Y points under the jaw (see KaijuController.OrbPoint)
            var dir = -headBone.right;
            var up = -headBone.up;
            var side = headBone.forward;
            eyeGlow = new Transform[2];
            for (int i = 0; i < 2; i++)
            {
                var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                q.name = "EnrageEye" + i;
                Destroy(q.GetComponent<Collider>());
                var r = q.GetComponent<Renderer>();
                var m = new Material(enrageAdditive);
                if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", new Color(1f, 0.25f, 0.12f, 1f));
                r.sharedMaterial = m;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                q.AddComponent<EnrageBillboard>();
                q.transform.position = headBone.position + dir * eyeAlongSnout + up * eyeAbove + side * (i == 0 ? eyeSide : -eyeSide);
                q.transform.SetParent(headBone, true);
                q.layer = gameObject.layer;
                q.SetActive(false);
                eyeGlow[i] = q.transform;
            }
            var lg = new GameObject("EnrageEyeLight");
            lg.transform.position = headBone.position + dir * (eyeAlongSnout + 2f) + up * eyeAbove;
            lg.transform.SetParent(headBone, true);
            eyeLight = lg.AddComponent<Light>();
            eyeLight.type = LightType.Point;
            eyeLight.color = enrageColor;
            eyeLight.range = 28f;
            eyeLight.shadows = LightShadows.None;
            eyeLight.enabled = false;
            // heat off the back surface and both shoulders (outside the hide - emitters inside the body were hidden)
            var back = -transform.forward;
            var clL = FindBone("Bip01 L Clavicle");
            var clR = FindBone("Bip01 R Clavicle");
            heatFx = new[]
            {
                // measured: the hide over the back is ~12 m above the Spine2 bone, the shoulders ~7 m above the clavicles
                MakeEnrageFx("EnrageHeatBack", spineBone, spineBone.position + Vector3.up * 14f + back * 3f, 4f, heatSize, new Vector2(5f, 11f), 1.5f),
                MakeEnrageFx("EnrageHeatShoulderL", clL ? clL : spineBone, (clL ? clL.position : spineBone.position) + Vector3.up * 9f + (clL ? (clL.position - spineBone.position).normalized * 3f : Vector3.zero), 3f, heatSize * 0.85f, new Vector2(4f, 9f), 1.3f),
                MakeEnrageFx("EnrageHeatShoulderR", clR ? clR : spineBone, (clR ? clR.position : spineBone.position) + Vector3.up * 9f + (clR ? (clR.position - spineBone.position).normalized * 3f : Vector3.zero), 3f, heatSize * 0.85f, new Vector2(4f, 9f), 1.3f),
            };
            // faint red energy at the jaws, in front of the snout (the rig's Mouth marker sits off to the side)
            mouthFx = MakeEnrageFx("EnrageMouth", headBone, headBone.position + dir * (eyeAlongSnout + 3f) - up * 2.5f, 2.2f, heatSize * 0.5f, new Vector2(1f, 4f), 0.7f);
        }

        private ParticleSystem MakeEnrageFx(string name, Transform parent, Vector3 world, float radius, float size, Vector2 speed, float life)
        {
            var go = new GameObject(name);
            go.transform.position = world;
            go.transform.SetParent(parent, true);
            go.layer = gameObject.layer;
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 300;
            main.startLifetime = new ParticleSystem.MinMaxCurve(life * 0.6f, life);
            main.startSize = new ParticleSystem.MinMaxCurve(size * 0.5f, size);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speed.x, speed.y);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.45f, 0.18f, 1f), new Color(1f, 0.2f, 0.06f, 1f));
            main.gravityModifier = -0.15f; // heat rises
            main.scalingMode = ParticleSystemScalingMode.Hierarchy; // parented (world-kept) to scaled bones: localScale is tiny
            var em = ps.emission;
            em.rateOverTime = 0f;
            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Sphere;
            sh.radius = radius;
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(new Color(1f, 0.55f, 0.25f), 0f), new GradientColorKey(new Color(0.6f, 0.08f, 0.04f), 1f) },
                      new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.9f, 0.15f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var sz = ps.sizeOverLifetime;
            sz.enabled = true;
            sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 1.4f));
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = enrageAdditive;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Play();
            return ps;
        }

        private void UpdateMaterials()
        {
            if (skinInst)
            {
                var e = new Color(1f, 0.08f, 0.02f) * (sRed * 0.9f) + Color.white * (hitFlash * 0.35f);
                // Revision13: a faint red heat under the hide in phase 2 (never a red repaint)
                if (sEnrage > 0.001f) e += enrageColor * (enrageSkinGlow * sEnrage * (0.7f + 0.3f * Mathf.Sin(Time.time * 5f)));
                skinInst.SetColor(EmissionId, e);
            }
            if (clawInst) clawInst.SetColor(EmissionId, new Color(1f, 0.1f, 0.05f) * (sRed * 4f + hitFlash * 0.5f + sEnrage * 0.8f));
            if (spineInst)
            {
                float g = Mathf.Lerp(idleSpineGlow, maxSpineGlow, sGlow) * (dead ? deadFade * deadFade : 1f);
                // phase 2: the spine plates smoulder red (the beam charge still drives them brighter)
                var sc = Color.Lerp(spineGlowColor, enrageColor, sEnrage * (1f - sGlow * 0.6f));
                g = Mathf.Max(g, Mathf.Lerp(idleSpineGlow, maxSpineGlow, 0.3f) * sEnrage * (0.8f + 0.2f * Mathf.Sin(Time.time * 3f)));
                spineInst.SetColor(EmissionId, sc * g);
            }
        }
    }
}

