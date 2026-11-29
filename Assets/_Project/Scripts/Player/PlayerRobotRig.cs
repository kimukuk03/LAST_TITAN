using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Robot animation, driven by PlayerRobotController (same API either way):
    ///  - no animator (primitive robot): procedural walk bob / leg swing, punches, cannon aim + recoil, death collapse;
    ///  - with an animator (imported mech, see RobotMech.controller): drives its parameters instead and only layers
    ///    the torso aim pitch + recoil on top. Root motion is off: the CharacterController alone moves the robot.
    /// Damage flash works in both modes. References set by PlayerRobotFactory / the mech prefab.
    /// </summary>
    public class PlayerRobotRig : MonoBehaviour
    {
        public Transform visualRoot, pelvis, torso, head, leftArm, rightArm, leftLeg, rightLeg, cannon;

        [Header("Imported model (optional)")]
        public Animator animator;
        [Tooltip("Spine bone pitched toward the aim point while shooting (layered on the animation).")]
        public Transform aimBone;
        [Tooltip("Normalized time of the hit frame in the punch / kick clips (measured from the clips: arm / toe furthest forward).")]
        public float punchImpact = 0.53f;
        public float kickImpact = 0.5f;
        public string punchClip = "c1PunchRight", kickClip = "c1KickRight";
        [Tooltip("Q contact strike (Revision08): the X ultimate's strike clip (punchClip) entered at the end of its coil (s, " +
                 "clip time) so the booster thrust flows straight into the swing - the clip's own wind-up is skipped.")]
        public float qStrikeEntry = 0.36f;
        [Tooltip("Clip time (s) where the fist is fully out (measured: fist furthest forward 0.62-0.80 s).")]
        public float qStrikeImpact = 0.62f;
        [Tooltip("Ground speed (m/s at this model scale) of the walk / backward-walk clips, for playback speed.")]
        public float walkGroundSpeed = 40f;
        public float backGroundSpeed = 24f;

        private static readonly int SignedSpeedId = Animator.StringToHash("SignedSpeed");
        private static readonly int LocoSpeedId = Animator.StringToHash("LocoSpeed");
        private static readonly int AttackSpeedId = Animator.StringToHash("AttackSpeed");
        private static readonly int DashId = Animator.StringToHash("Dash");
        private static readonly int DeadId = Animator.StringToHash("Dead");
        private static readonly int PunchRId = Animator.StringToHash("PunchR");
        private static readonly int PunchLId = Animator.StringToHash("PunchL");
        private static readonly int KickId = Animator.StringToHash("Kick");
        private static readonly int HitFrontId = Animator.StringToHash("HitFront");
        private static readonly int HitBackId = Animator.StringToHash("HitBack");
        // Jump / hover states (added by RobotAirAnimatorSetup; skipped when the controller has not been upgraded).
        private static readonly int GroundedId = Animator.StringToHash("Grounded");
        private static readonly int HoverId = Animator.StringToHash("Hover");
        private static readonly int JumpId = Animator.StringToHash("Jump");
        private bool hasAirParams;

        private float punchLen = 1f, kickLen = 1f, attackUntil, aimPitch;
        private Vector3 lastPos;
        private AdditiveBone aimAdd;
        // Gun-arm recoil kicks (layered on any clip).
        private AdditiveBone armUpperL, armUpperR, armLowerL, armLowerR;
        private float forcedHitUntil;
        private float upT = -1f, upImpact = 0.3f;
        private static readonly int HitFrontStateId = Animator.StringToHash("HitFront");
        private static readonly int HitBackStateId = Animator.StringToHash("HitBack");
        private static readonly int PunchRStateId = Animator.StringToHash("PunchR");
        private static readonly int DeathFallStateId = Animator.StringToHash("DeathFall");
        private static readonly int DeathPoseStateId = Animator.StringToHash("DeathPose");
        private TitanPoseLayer pose;
        private int lastCombo;

        // ---- read-only state for the pose layer (Revision07) ----
        /// <summary>A punch / kick clip started by <see cref="Punch"/> is still playing.</summary>
        public bool AttackClipActive => Time.time < attackUntil;
        /// <summary>The kick (combo finisher) clip is playing: it owns the legs.</summary>
        public bool KickActive => Time.time < attackUntil && lastCombo >= 2;
        /// <summary>The hit-reaction clip forced by a melee / knockback hit is playing.</summary>
        public bool HitReactionActive => Time.time < forcedHitUntil;
        public bool IsAirborne => airborne;
        public bool IsGrounded => grounded;
        public float HorizontalSpeed => speed;
        public bool IsCollapsing => collapsing;
        public TitanPoseLayer Pose => pose;

        [Header("Locomotion")]
        public float strideLength = 34f;     // meters per full step cycle
        public float legSwing = 30f;
        public float armSwing = 14f;
        public float bobHeight = 1.4f;
        public float dashLean = 18f;

        [Header("Punch")]
        public float punchExtendTime = 0.06f;
        public float punchHoldTime = 0.07f;
        public float punchRetractTime = 0.18f;

        [Header("Hit feedback")]
        public Color flashColor = new Color(1f, 0.15f, 0.1f);
        public float flashTime = 0.15f;

        private struct ArmPunch
        {
            public bool active;
            public float t, windup, power;
        }

        private ArmPunch punchL, punchR;
        private float phase, moveBlend, leanBlend;
        private float speed;
        private bool grounded = true, dashing;
        private bool airborne, hovering;
        private float landDip;
        private float recoil, armRecoilL, armRecoilR;
        private float flinch;
        private Vector3 flinchAxis = Vector3.right;
        private float flashTimer;
        private bool hasAim;
        private Vector3 aimPoint;
        private bool collapsing;
        private float collapseT;
        private bool collapseImpactDone;
        private bool flashActive;

        private Vector3 cannonBasePos;
        private Quaternion cannonBaseRot;
        private Vector3 visualBasePos;
        private Renderer[] renderers;
        private Color[] baseColors;
        private MaterialPropertyBlock mpb;
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private void Awake()
        {
            if (cannon)
            {
                cannonBasePos = cannon.localPosition;
                cannonBaseRot = cannon.localRotation;
            }
            if (visualRoot) visualBasePos = visualRoot.localPosition;
            renderers = (visualRoot ? visualRoot : transform).GetComponentsInChildren<Renderer>(true);
            baseColors = new Color[renderers.Length];
            for (int i = 0; i < renderers.Length; i++)
            {
                var m = renderers[i].sharedMaterial;
                baseColors[i] = m && m.HasProperty(ColorId) ? m.color : Color.white;
            }
            mpb = new MaterialPropertyBlock();

            if (animator)
            {
                animator.applyRootMotion = false;
                foreach (var c in animator.runtimeAnimatorController ? animator.runtimeAnimatorController.animationClips : new AnimationClip[0])
                {
                    if (c.name == punchClip) punchLen = c.length;
                    else if (c.name == kickClip) kickLen = c.length;
                }
                aimAdd = new AdditiveBone(aimBone);
                armUpperL = new AdditiveBone(FindDeep(animator.transform, "UpperArm_L"));
                armUpperR = new AdditiveBone(FindDeep(animator.transform, "UpperArm_R"));
                armLowerL = new AdditiveBone(FindDeep(animator.transform, "LowerArm_L"));
                armLowerR = new AdditiveBone(FindDeep(animator.transform, "LowerArm_R"));
                hasAirParams = false;
                foreach (var p in animator.parameters)
                    if (p.nameHash == GroundedId) { hasAirParams = true; break; }
                if (!hasAirParams)
                    Debug.LogWarning("[PlayerRobotRig] Animator has no 'Grounded' parameter: run Tools/Combat/Add Robot Jump + Hover Animator States.");
                lastPos = transform.position;
                pose = GetComponent<TitanPoseLayer>();
                if (pose && pose.enabled) pose.Init(this, animator.transform);
                else pose = null;

                // Boost dash thrusters on the backpack (rides on the UpperTorso bone).
                var upper = aimBone ? aimBone : FindDeep(animator.transform, "UpperTorso");
                var booster = GetComponent<RobotBoosterFX>();
                if (!booster) booster = gameObject.AddComponent<RobotBoosterFX>();
                booster.Init(animator.transform, upper);
                // Revision13: HP-driven smoke / sparks (visual only)
                if (!GetComponent<RobotDamageFX>()) gameObject.AddComponent<RobotDamageFX>();
            }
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

        /// <summary>Strong hit (knockback): flinch + hit clip regardless of speed (never while dying).</summary>
        public void KnockbackHit(Vector3 fromWorldPoint)
        {
            Flinch(fromWorldPoint);
            flinch = 1.6f;
            PlayHitNow(fromWorldPoint);
        }

        /// <summary>
        /// Kaiju melee contact: the hit pose starts in this very frame (no trigger / transition wait, whatever the robot
        /// was doing) and the torso snaps away from the blow. Called before the damage is applied.
        /// </summary>
        public void MeleeHit(Vector3 fromWorldPoint)
        {
            Flinch(fromWorldPoint);
            flinch = 2.4f; // ~17 deg torso jolt in this very frame (the clip's own reaction peaks 0.12 s in)
            PlayHitNow(fromWorldPoint);
        }

        private void PlayHitNow(Vector3 fromWorldPoint)
        {
            if (!animator || collapsing || !animator.isInitialized) return;
            var local = transform.InverseTransformDirection(fromWorldPoint - (transform.position + Vector3.up * 30f));
            animator.ResetTrigger(PunchRId);
            animator.ResetTrigger(PunchLId);
            animator.ResetTrigger(KickId);
            animator.ResetTrigger(HitFrontId);
            animator.ResetTrigger(HitBackId);
            if (airborne) return; // the air clips stay; the procedural flinch shows the hit
            // Very short blend, clip entered slightly past its first frame: the recoil reads at once.
            // Entered 0.06 s into the clip (already leaning away) with a 0.02 s blend: visible in the hit frame itself.
            animator.CrossFadeInFixedTime(local.z >= 0f ? HitFrontStateId : HitBackStateId, 0.02f, 0, 0.06f);
            forcedHitUntil = Time.time + 0.35f;
            attackUntil = 0f;
        }

        // ---------------- API used by the controller ----------------

        public void SetLocomotion(float horizontalSpeed, bool isGrounded, bool isDashing)
        {
            speed = horizontalSpeed;
            grounded = isGrounded;
            dashing = isDashing;
        }

        /// <summary>Air state for the jump / fall / hover clips (airborne ignores tiny ledge drops).</summary>
        public void SetAirState(bool isAirborne, bool isHovering)
        {
            airborne = isAirborne;
            hovering = isHovering;
        }

        /// <summary>Jump takeoff (a8Jump). Grounded is cleared at once so the clip is not cut by a stale grounded flag.</summary>
        public void Jump()
        {
            airborne = true;
            if (!animator || collapsing || !hasAirParams || !animator.isInitialized) return;
            animator.SetBool(GroundedId, false);
            animator.ResetTrigger(HitFrontId);
            animator.ResetTrigger(HitBackId);
            animator.SetTrigger(JumpId);
        }

        /// <summary>Touchdown: the animator lands on Grounded; the procedural rig dips the body.</summary>
        public void Land()
        {
            airborne = false;
            hovering = false;
            landDip = 1f;
            if (animator && hasAirParams && animator.isInitialized) animator.SetBool(GroundedId, true);
        }

        /// <summary>Starts a punch. combo 0 = right jab, 1 = left jab, 2 = right heavy.</summary>
        public void Punch(int combo, float windup)
        {
            var p = new ArmPunch { active = true, t = 0f, windup = Mathf.Max(0.01f, windup), power = combo == 2 ? 1.25f : 1f };
            lastCombo = combo;
            if (combo == 1) punchL = p;
            else punchR = p;

            if (animator)
            {
                // Play the clip so its hit frame lands exactly when the controller applies the damage (after windup).
                float len = combo >= 2 ? kickLen : punchLen;
                float impact = len * (combo >= 2 ? kickImpact : punchImpact);
                float speed = impact / Mathf.Max(0.05f, windup);
                animator.SetFloat(AttackSpeedId, speed);
                // A hit trigger left latched (set during a blocked moment) must not fire after this punch and cut it.
                animator.ResetTrigger(HitFrontId);
                animator.ResetTrigger(HitBackId);
                animator.SetTrigger(combo == 0 ? PunchRId : combo == 1 ? PunchLId : KickId);
                attackUntil = Time.time + len / speed;
            }
        }

        public void SetAim(Vector3 worldPoint) { hasAim = true; aimPoint = worldPoint; }

        /// <summary>
        /// Q contact strike (Revision08): the X ultimate's strike motion (c1PunchRight: coiled torso, fist driving out)
        /// cut in at the end of its coil - no wind-up of its own and no extra dash, the booster thrust already carries the
        /// robot - timed so the fist is fully out <paramref name="impactIn"/> s from now.
        /// </summary>
        public void ContactStrike(float impactIn)
        {
            if (!animator || collapsing || !animator.isInitialized) return;
            float spd = Mathf.Max(0.05f, qStrikeImpact - qStrikeEntry) / Mathf.Max(0.05f, impactIn);
            animator.SetFloat(AttackSpeedId, spd);
            animator.ResetTrigger(PunchRId);
            animator.ResetTrigger(PunchLId);
            animator.ResetTrigger(KickId);
            animator.ResetTrigger(HitFrontId);
            animator.ResetTrigger(HitBackId);
            animator.CrossFadeInFixedTime(PunchRStateId, 0.05f, 0, qStrikeEntry);
            lastCombo = 0;
            attackUntil = Time.time + Mathf.Max(0.1f, punchLen - qStrikeEntry) / spd;
        }

        /// <summary>
        /// Booster uppercut (Q): the punch clip plus a procedural right-arm swing - fist drops low and back during the
        /// thrust, then whips forward and up through the hit frame (<paramref name="impactTime"/> s from now), held, back.
        /// </summary>
        public void Uppercut(float impactTime)
        {
            Punch(0, impactTime);
            upT = 0f;
            upImpact = Mathf.Max(0.05f, impactTime);
            if (pose) pose.BeginUppercut(impactTime);
        }

        public void ClearAim() => hasAim = false;
        public void Recoil() => recoil = 1f;

        /// <summary>Quick light kick of one gun arm (side -1 left, +1 right), for the alternating minigun.</summary>
        public void RecoilArm(int side, float amount)
        {
            if (side < 0) armRecoilL = Mathf.Max(armRecoilL, amount);
            else armRecoilR = Mathf.Max(armRecoilR, amount);
            recoil = Mathf.Max(recoil, amount * 0.25f); // a touch of torso
        }

        public void Flash() => flashTimer = flashTime;

        public void Flinch(Vector3 fromWorldPoint)
        {
            var local = transform.InverseTransformDirection(fromWorldPoint - (transform.position + Vector3.up * 30f));
            local.y = 0f;
            if (local.sqrMagnitude < 0.01f) local = Vector3.forward;
            // Tilt away from the hit: axis perpendicular to hit direction.
            flinchAxis = Vector3.Cross(Vector3.up, local.normalized) * -1f;
            flinch = 1f;
            // Hit reaction clip only when standing / walking slowly and not cutting a punch / dash (the attack logic keeps
            // running regardless). While moving faster the full-body clip would freeze the legs and slide: the torso
            // flinch layered in UpdateAnimator is used instead.
            if (animator && !collapsing && !dashing && grounded && !airborne && Time.time >= attackUntil && speed < 8f && Time.time >= forcedHitUntil)
                animator.SetTrigger(local.z >= 0f ? HitFrontId : HitBackId);
        }

        public void Collapse()
        {
            if (collapsing) return;
            collapsing = true;
            collapseT = 0f;
            hasAim = false;
            if (animator) animator.SetBool(DeadId, true);
        }

        public bool CollapseFinished => collapsing && collapseT >= 1.8f;

        // ---------------- Animation ----------------

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            UpdateFlash(dt);
            if (animator)
            {
                UpdateAnimator(dt);
                return;
            }
            if (collapsing)
            {
                AnimateCollapse(dt);
                return;
            }

            float targetBlend = airborne ? 0.2f : Mathf.Clamp01(speed / 25f);
            landDip = Mathf.MoveTowards(landDip, 0f, dt * 4f);
            moveBlend = Mathf.MoveTowards(moveBlend, dashing ? 0.3f : targetBlend, dt * 6f);
            leanBlend = Mathf.MoveTowards(leanBlend, dashing ? 1f : Mathf.Clamp01(speed / 60f) * 0.3f, dt * 8f);
            phase = Mathf.Repeat(phase + speed / strideLength * Mathf.PI * 2f * dt, Mathf.PI * 2f);
            recoil = Mathf.MoveTowards(recoil, 0f, dt * 7f);
            flinch = Mathf.MoveTowards(flinch, 0f, dt * 5f);

            float s = Mathf.Sin(phase);
            float swing = s * legSwing * moveBlend;

            if (visualRoot)
            {
                visualRoot.localPosition = visualBasePos + Vector3.down * (Mathf.Abs(s) * bobHeight * moveBlend + landDip * 2.5f);
                visualRoot.localRotation = Quaternion.AngleAxis(flinch * 7f, flinchAxis);
            }
            if (leftLeg) leftLeg.localRotation = Quaternion.Euler(swing + leanBlend * 10f, 0f, 0f);
            if (rightLeg) rightLeg.localRotation = Quaternion.Euler(-swing + leanBlend * 10f, 0f, 0f);

            float extL = UpdatePunch(ref punchL, dt);
            float extR = UpdatePunch(ref punchR, dt);

            float twist = (extR - extL) * -18f;
            if (torso)
                torso.localRotation = Quaternion.Euler(leanBlend * dashLean - recoil * 4f + Mathf.Max(extL, extR) * 6f,
                                                       twist + s * 4f * moveBlend, 0f);
            if (head) head.localRotation = Quaternion.Euler(-leanBlend * dashLean * 0.5f, -twist * 0.6f, 0f);

            if (leftArm) leftArm.localRotation = ArmRotation(extL, -swing * armSwing / Mathf.Max(1f, legSwing), -1f);
            if (rightArm) rightArm.localRotation = ArmRotation(extR, swing * armSwing / Mathf.Max(1f, legSwing), 1f);

            AnimateCannon(dt);
        }

        /// <summary>Animator mode: locomotion / dash parameters from the actual motion, then the aim pitch on top.</summary>
        private void UpdateAnimator(float dt)
        {
            if (dt <= 0f) return;
            if (collapsing && !animator.enabled)
            {
                // death pose held (see below): only the procedural layers still run
                collapseT += dt;
                if (pose) pose.ApplyCollapsed(dt);
                return;
            }
            if (!animator.isInitialized) return; // first frame after a (re)load: parameters would warn
            var v = (transform.position - lastPos) / dt;
            lastPos = transform.position;
            v.y = 0f;
            float flat = Mathf.Min(v.magnitude, speed + 1f); // position delta can spike on teleports / depenetration
            bool back = flat > 2f && Vector3.Dot(v, transform.forward) < -0.3f * v.magnitude;
            animator.SetFloat(SignedSpeedId, back ? -flat : flat, 0.12f, dt);
            // Standing: idle plays at its own speed (the 0.6 floor only exists to keep slow walking readable).
            float loco = back ? Mathf.Clamp(flat / backGroundSpeed, 0.6f, 1.3f)
                              : Mathf.Clamp(flat / walkGroundSpeed * 1.25f, 0.6f, 1.3f);
            animator.SetFloat(LocoSpeedId, Mathf.Lerp(1f, loco, Mathf.Clamp01(flat / 3f)));
            animator.SetBool(DashId, dashing && !collapsing);
            if (hasAirParams)
            {
                animator.SetBool(GroundedId, !airborne || collapsing);
                animator.SetBool(HoverId, hovering && !dashing && !collapsing);
            }

            if (collapsing)
            {
                collapseT += dt;
                if (!collapseImpactDone && collapseT >= 1.25f) // b2DeathFallDown1 hits the ground at its end
                {
                    collapseImpactDone = true;
                    ThirdPersonCamera.Shake(4f, 0.6f);
                }
                // The fall has played out: hold the final frame. The controller's AnyState -> DeathFall transition (Dead)
                // would otherwise start the fall again as soon as the state moves on to DeathPose.
                if (collapseT > 1.2f && !animator.IsInTransition(0))
                {
                    var st = animator.GetCurrentAnimatorStateInfo(0);
                    if (st.shortNameHash == DeathPoseStateId || (st.shortNameHash == DeathFallStateId && st.normalizedTime >= 0.97f))
                        animator.enabled = false;
                }
                if (pose) pose.ApplyCollapsed(dt);
                return;
            }

            // Torso pitch toward the aim point (arms are the guns) + recoil kick.
            recoil = Mathf.MoveTowards(recoil, 0f, dt * 7f);
            float wanted = 0f;
            if (hasAim && aimBone)
            {
                var d = aimPoint - aimBone.position;
                float horiz = new Vector2(d.x, d.z).magnitude;
                if (horiz > 1f) wanted = Mathf.Clamp(-Mathf.Atan2(d.y, horiz) * Mathf.Rad2Deg, -30f, 30f);
            }
            aimPitch = Mathf.Lerp(aimPitch, wanted, 1f - Mathf.Exp(-12f * dt));
            // Hit flinch on the torso (always; the full-body hit clip only plays when standing, see Flinch).
            flinch = Mathf.MoveTowards(flinch, 0f, dt * 5f);
            var flinchRot = Quaternion.AngleAxis(flinch * 7f, transform.TransformDirection(flinchAxis));
            float poseLean = pose ? pose.TorsoPitch : 0f; // Revision07: Q lean in / strike lean back / boost sway
            float poseRoll = pose ? pose.TorsoRoll : 0f;  // Revision09: lean into sideways boosts
            float poseYaw = pose ? pose.TorsoYaw : 0f;    // Revision11: Q ignition coil
            if (aimAdd.Valid) aimAdd.Apply(flinchRot * Quaternion.AngleAxis(poseYaw, Vector3.up) * Quaternion.AngleAxis(poseRoll, transform.forward) * Quaternion.AngleAxis(aimPitch - recoil * 4f + poseLean, transform.right));
            ApplyArmRecoil(dt);
        }

        /// <summary>Gun-arm kicks per round (fast decay: rapid, light jolts at 24 rounds/s): forearm tips up, upper arm back.</summary>
        private void ApplyArmRecoil(float dt)
        {
            armRecoilL = Mathf.MoveTowards(armRecoilL, 0f, dt * 12f);
            armRecoilR = Mathf.MoveTowards(armRecoilR, 0f, dt * 12f);
            if (pose)
            {
                // Revision07 pose layer owns the arm / leg bones (idle, minigun, Q, boost inertia, per-round kick).
                if (upT >= 0f && (upT += dt) > upImpact + 0.64f) upT = -1f;
                pose.Apply(dt, armRecoilL, armRecoilR);
                return;
            }
            // Uppercut swing angles (deg about the robot's right axis: + = back / down, - = forward / up).
            float upU = 0f, upL = 0f;
            if (upT >= 0f)
            {
                upT += dt;
                float t = upT;
                if (collapsing) upT = -1f;
                else if (t < upImpact) { float u = t / upImpact; upU = 35f * u; upL = 25f * u; }
                else if (t < upImpact + 0.12f) { float u = (t - upImpact) / 0.12f; upU = Mathf.Lerp(35f, -105f, u); upL = Mathf.Lerp(25f, -60f, u); }
                else if (t < upImpact + 0.34f) { upU = -105f; upL = -60f; }
                else if (t < upImpact + 0.64f) { float u = (t - upImpact - 0.34f) / 0.3f; upU = Mathf.Lerp(-105f, 0f, u); upL = Mathf.Lerp(-60f, 0f, u); }
                else upT = -1f;
            }
            if ((armRecoilL <= 0.01f && armRecoilR <= 0.01f && upT < 0f) || !armUpperL.Valid) return;
            var r = transform.right;
            // AdditiveBone is a struct holding its restore state: always applied by ref, never on a copy.
            armUpperL.Apply(Quaternion.AngleAxis(-armRecoilL * 4f, r));
            armLowerL.Apply(Quaternion.AngleAxis(-armRecoilL * 9f, r));
            armUpperR.Apply(Quaternion.AngleAxis(-armRecoilR * 4f + upU, r));
            armLowerR.Apply(Quaternion.AngleAxis(-armRecoilR * 9f + upL, r));
        }

        private float UpdatePunch(ref ArmPunch p, float dt)
        {
            if (!p.active) return 0f;
            p.t += dt;
            float t = p.t;
            if (t < p.windup) return -0.35f * (t / p.windup); // pull back
            t -= p.windup;
            if (t < punchExtendTime) return Mathf.Lerp(-0.35f, p.power, t / punchExtendTime);
            t -= punchExtendTime;
            if (t < punchHoldTime) return p.power;
            t -= punchHoldTime;
            if (t < punchRetractTime) return Mathf.Lerp(p.power, 0f, t / punchRetractTime);
            p.active = false;
            return 0f;
        }

        /// <summary>ext 1 = arm straight forward (Euler -90 on X), negative = pulled back.</summary>
        private static Quaternion ArmRotation(float ext, float walkSwing, float side)
        {
            float pitch = ext >= 0f ? -90f * Mathf.Min(ext, 1f) - (ext > 1f ? (ext - 1f) * 80f : 0f) : -ext * 60f;
            float yaw = -side * 10f * Mathf.Clamp01(ext); // cross toward the centerline
            float roll = side * 6f * (1f - Mathf.Clamp01(ext));
            return Quaternion.Euler(pitch + walkSwing * (1f - Mathf.Clamp01(Mathf.Abs(ext))), yaw, roll);
        }

        private void AnimateCannon(float dt)
        {
            if (!cannon) return;
            Quaternion targetRot = cannonBaseRot;
            if (hasAim && cannon.parent)
            {
                var dir = aimPoint - cannon.position;
                if (dir.sqrMagnitude > 1f)
                {
                    var localDir = cannon.parent.InverseTransformDirection(dir.normalized);
                    if (localDir.z > 0.1f) targetRot = Quaternion.LookRotation(localDir, Vector3.up);
                }
            }
            cannon.localRotation = Quaternion.Slerp(cannon.localRotation, targetRot, 1f - Mathf.Exp(-30f * dt));
            cannon.localPosition = cannonBasePos + cannon.localRotation * Vector3.back * (recoil * 2.2f);
        }

        private void AnimateCollapse(float dt)
        {
            collapseT += dt;
            // Knees buckle first, then the whole body topples forward around the feet (gravity-like ease-in).
            float buckle = Mathf.Clamp01(collapseT / 0.4f);
            float fall = Mathf.Clamp01((collapseT - 0.25f) / 1.1f);
            fall *= fall;
            float bounce = collapseT > 1.35f ? Mathf.Sin(Mathf.Clamp01((collapseT - 1.35f) / 0.35f) * Mathf.PI) * 3f : 0f;

            if (visualRoot)
            {
                visualRoot.localRotation = Quaternion.Euler(fall * 84f - bounce, 0f, fall * 6f);
                visualRoot.localPosition = visualBasePos + Vector3.down * (buckle * 3f);
            }
            if (leftLeg) leftLeg.localRotation = Quaternion.Slerp(leftLeg.localRotation, Quaternion.Euler(-25f * buckle, 0f, -5f), dt * 8f);
            if (rightLeg) rightLeg.localRotation = Quaternion.Slerp(rightLeg.localRotation, Quaternion.Euler(-15f * buckle, 0f, 5f), dt * 8f);
            if (torso) torso.localRotation = Quaternion.Slerp(torso.localRotation, Quaternion.Euler(25f * buckle, 10f, 0f), dt * 6f);
            if (head) head.localRotation = Quaternion.Slerp(head.localRotation, Quaternion.Euler(30f, -15f, 10f), dt * 4f);
            if (leftArm) leftArm.localRotation = Quaternion.Slerp(leftArm.localRotation, Quaternion.Euler(-150f * fall, 0f, -20f), dt * 6f);
            if (rightArm) rightArm.localRotation = Quaternion.Slerp(rightArm.localRotation, Quaternion.Euler(-130f * fall, 0f, 25f), dt * 6f);
            if (cannon) cannon.localRotation = Quaternion.Slerp(cannon.localRotation, cannonBaseRot, dt * 4f);

            if (!collapseImpactDone && collapseT >= 1.35f)
            {
                collapseImpactDone = true;
                ThirdPersonCamera.Shake(4f, 0.6f);
            }
        }

        private void UpdateFlash(float dt)
        {
            if (renderers == null || flashTimer <= 0f && !flashActive) return;
            flashTimer -= dt;
            if (flashTimer <= 0f)
            {
                for (int i = 0; i < renderers.Length; i++) if (renderers[i]) renderers[i].SetPropertyBlock(null);
                flashActive = false;
                return;
            }
            flashActive = true;
            float k = Mathf.Clamp01(flashTimer / flashTime) * 0.8f;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (!renderers[i]) continue;
                mpb.Clear();
                mpb.SetColor(ColorId, Color.Lerp(baseColors[i], flashColor, k));
                renderers[i].SetPropertyBlock(mpb);
            }
        }
    }
}
