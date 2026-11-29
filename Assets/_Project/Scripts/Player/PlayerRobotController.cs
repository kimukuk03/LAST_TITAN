using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Player robot input, movement and combat (legacy Input Manager).
    /// WASD move (camera relative), Shift held = sustained booster dash (gauge), Space = jump, Space held in the air =
    /// booster hover, LMB punch combo (also in the air), RMB hold to fire the gun-arm.
    /// One BOOST gauge feeds the dash and the hover; it regenerates on the ground after a short delay. Only the dash
    /// ignition grants brief i-frames, rate-limited by dashInvulnCooldown (holding / re-tapping Shift never chains them).
    /// All motion goes through a single CharacterController.Move per frame (sub-stepped when fast; knockback has its own).
    /// Read-only state for the HUD is exposed as properties; <see cref="Instance"/> is the active robot.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [RequireComponent(typeof(Health))]
    public partial class PlayerRobotController : MonoBehaviour
    {
        public static PlayerRobotController Instance { get; private set; }

        [Header("References")]
        public PlayerRobotRig rig;
        public Transform muzzle;
        [Tooltip("Left gun-arm muzzle. Empty = created at runtime under LowerArm_L, mirrored from the right muzzle " +
                 "(both forearms carry the same gun head); a project-only transform, the model asset is untouched.")]
        public Transform muzzleLeft;
        [Tooltip("Optional; defaults to ThirdPersonCamera.Instance / Camera.main.")]
        public ThirdPersonCamera cameraRig;

        [Header("Movement")]
        public float moveSpeed = 30f;
        public float acceleration = 220f;
        public float deceleration = 260f;
        public float turnSpeed = 900f;
        public float gravity = 60f;
        [Range(0f, 1f)] public float attackMoveFactor = 0.4f;

        [Header("Booster gauge")]
        public float maxBoost = 100f;
        [Tooltip("Gauge per second while the Shift booster is held.")]
        public float dashBoostCost = 28f;
        [Tooltip("Gauge per second while hovering (Space held in the air).")]
        public float hoverBoostCost = 22f;
        [Tooltip("Shift + Space together: dash cost + this fraction of the hover cost (not the full sum).")]
        [Range(0f, 1f)] public float combinedHoverCostFactor = 0.35f;
        [Tooltip("Gauge per second while regenerating.")]
        public float boostRegenRate = 18f;
        [Tooltip("Seconds after the last boost use before regeneration starts.")]
        public float boostRegenDelay = 1f;
        public bool regenOnlyWhenGrounded = true;
        [Tooltip("Minimum gauge to ignite a new dash / hover.")]
        public float boostMinToStart = 5f;
        [Tooltip("After the gauge ran empty, boosting stays locked until it has refilled to this amount.")]
        public float boostRestartAmount = 20f;

        [Header("Dash (sustained booster, Shift held)")]
        public float dashSpeed = 110f;
        [Tooltip("Time to reach full dash speed (ignition thrust).")]
        public float dashRampTime = 0.12f;
        [Tooltip("After the thrust ends the robot slides on and slows down to walking speed over this time (inertia).")]
        public float dashSlideTime = 0.35f;
        [Tooltip("Steering during the boost (deg/s toward the move input).")]
        public float boostSteer = 240f;
        [Tooltip("I-frames granted only at the dash ignition.")]
        public float dashInvulnTime = 0.2f;
        [Tooltip("Minimum seconds between two dash i-frame grants (re-tapping Shift cannot chain them).")]
        public float dashInvulnCooldown = 1.2f;
        [Tooltip("Gravity factor while boosting in the air without hovering (shallow glide).")]
        [Range(0f, 1f)] public float airDashGravityFactor = 0.3f;
        public float airDashMaxFallSpeed = 18f;

        [Header("Jump / hover (Space)")]
        [Tooltip("Takeoff speed; height = v^2 / 2g (45 m/s at g 60 = ~17 m).")]
        public float jumpSpeed = 45f;
        public float coyoteTime = 0.12f;
        public float jumpBufferTime = 0.12f;
        public float fallGravityMultiplier = 1.25f;
        public float airMoveSpeed = 32f;
        public float airAcceleration = 90f;
        [Tooltip("Space held this long after takeoff starts the hover (immediately when already falling).")]
        public float hoverHoldDelay = 0.22f;
        public float hoverRiseSpeed = 10f;
        public float hoverVerticalAccel = 80f;
        [Tooltip("Hover never climbs higher than this above the surface below (keeps the robot in the kaiju's reach).")]
        public float maxHoverHeight = 45f;
        public float maxRiseSpeed = 50f;
        public float maxFallSpeed = 120f;
        [Tooltip("Shorter airtime than this lands without dust / shake.")]
        public float landingMinAirTime = 0.3f;
        [Tooltip("Fall speed (m/s) of a full-strength landing impact.")]
        public float hardLandingSpeed = 55f;

        [Header("Knockback (kaiju body slam)")]
        public float knockbackDamping = 1.6f;      // exponential air/slide drag (1/s)
        public float knockbackGroundFriction = 45f; // extra m/s^2 while touching the ground
        public float knockbackImpactMinSpeed = 15f;
        [Tooltip("Building damage per m/s of impact speed when the robot is thrown into a building.")]
        public float knockbackImpactDamage = 12f;
        [Tooltip("Robot self damage per m/s of impact speed.")]
        public float knockbackSelfDamage = 0.6f;
        [Tooltip("Invulnerability after a knockback ends (no chain hits).")]
        public float knockbackRecoveryInvuln = 0.6f;
        [Tooltip("Kaiju melee contact: the robot is displaced this far in the hit frame itself (then the shove slides on).")]
        public float meleeHitSnap = 0f;
        /// <summary>Walk velocity used while input is blocked (battle entrance). Zero = stand.</summary>
        [System.NonSerialized] public Vector3 ScriptedMove;
        [Tooltip("Kaiju melee contact: shove speed (m/s) applied in the hit frame, decays in the slide.")]
        public float meleeHitKick = 30f;

        [Header("Melee")]
        public float meleeDamage = 60f;
        public float finisherMultiplier = 1.5f;
        public float meleeBuildingDamage = 45f;
        public float meleeWindup = 0.1f;
        public float meleeActive = 0.08f;
        public float meleeRecovery = 0.2f;
        public float finisherRecovery = 0.38f;
        public float meleeReach = 20f;
        public float meleeRadius = 15f;
        public float meleeHeight = 36f;
        [Tooltip("Kaiju reaction: sway of the upper body per jab / finisher, and the finisher's shove (m/s).")]
        public float jabSway = 0.6f;
        public float finisherSway = 1.1f;
        public float finisherPush = 14f;
        [Tooltip("Building contact of a punch: swept along the arm from the chest, the first wall hit takes the blast " +
                 "(small radius, nothing behind the wall).")]
        public float punchBuildingRadius = 6f;
        [Tooltip("Extra reach / height of the hit sphere for the two jabs only (combo 0, 1): keeps the hit on the fist " +
                 "for longer-arm variants. The finisher is a kick and keeps meleeReach / meleeHeight.")]
        public float punchReachBonus = 0f;
        public float punchHeightBonus = 0f;
        [Tooltip("Sideways offset of the jab hit sphere: right jab +value, left jab -value (robot right = +). The mech's " +
                 "jabs are crosses that end past the centre line, so a measured fist position is negative.")]
        public float punchSideOffset = 6f;
        public float lungeSpeed = 45f;
        public float inputBuffer = 0.25f;

        [Header("Machine gun (right gun-arm)")]
        [Tooltip("Minigun: damage per round (24 rounds/s x 5 = ~120 DPS, same as the old 6 x 20).")]
        public float shotDamage = 5f;
        [Tooltip("City damage per round (small blast at the impact); 24/s x 5.5 = ~130/s at full focus: a section breaks in a few " +
                 "seconds of sustained fire, a stray burst only chips it.")]
        public float shotBuildingDamage = 5.5f;
        [Tooltip("Rounds per second for both arms together (they alternate). Frame-rate independent.")]
        public float fireRate = 24f;
        [Tooltip("Camera shake per round (kept small: it is applied 24 times a second).")]
        public float shotShake = 0.1f;
        public float shotRange = 2000f;
        [Tooltip("Round speed (m/s), slight gravity drop, tested along its path. 280 with 12 rounds/s per arm = ~23 m between same-arm rounds: a tight dashed line " +
                 "with the 11 m tracer bolts (RobotProjectiles.TracerLength).")]
        public float projectileSpeed = 280f;
        public Color tracerColor = new Color(1f, 0.75f, 0.25f);

        private enum MeleePhase { None, Windup, Active, Recovery }

        private CharacterController cc;
        private Health health;
        private Vector3 horizontalVelocity;
        private float verticalVelocity;
        private Vector3 moveInputDir;

        private bool dashing;
        private float dashAge, dashCurrentSpeed, dashBufferTimer;
        private float dashInvulnTimer, lastDashInvulnTime = -999f;
        private Vector3 dashDir;

        // Automation seam (smoke tests / scripted input): OR-ed with the keyboard, never serialized.
        [System.NonSerialized] public bool simShift, simSpace, simFire;
        [System.NonSerialized] public Vector2 simMove;
        private bool simShiftPrev, simSpacePrev;

        private float boost = -1f; // < 0: not initialised yet (filled in Awake)
        private bool boostLocked;
        private float boostIdleTimer;

        private bool hovering, jumping, wasGrounded = true;
        private float airTime, coyoteTimer, jumpBufferTimer, spaceHoldTimer;

        private MeleePhase meleePhase;
        private int comboIndex;
        private float meleeTimer, meleeBufferTimer;

        private float fireTimer, hitShoveTimer;
        private RobotMuzzleFlash muzzleFlash;
        private float aimHoldTimer;
        private Vector3 aimPoint;

        private bool dead;
        private bool cinematicFrozen;
        private float exchangeStunUntil;

        /// <summary>Revision09 melee exchange: staggered by the kaiju's first hit - no new attack / dash / skill until it ends.</summary>
        public bool ExchangeStunned => Time.time < exchangeStunUntil;

        /// <summary>Melee exchange: the kaiju's first hit staggers the robot for <paramref name="seconds"/> (movement input too).</summary>
        public void ExchangeStun(float seconds)
        {
            if (dead || grabbed) return;
            exchangeStunUntil = Mathf.Max(exchangeStunUntil, Time.time + seconds);
            hitShoveTimer = Mathf.Max(hitShoveTimer, seconds);
            meleePhase = MeleePhase.None;
            meleeBufferTimer = 0f;
            if (dashing) EndDash();
        }

        /// <summary>
        /// Defeat cinematic: the fallen robot stops simulating (no gravity / Move, controller capsule off so the kaiju can
        /// step up to the wreck). Only a scene reload brings it back.
        /// </summary>
        public void FreezeForCinematic()
        {
            if (cinematicFrozen) return;
            cinematicFrozen = true;
            knockedBack = grabbed = false;
            horizontalVelocity = Vector3.zero;
            verticalVelocity = 0f;
            if (minigunAudio) minigunAudio.SetFiring(false);
            if (cc) cc.enabled = false;
        }

        private float slideTimer;
        private bool knockedBack, grabbed;
        private float knockDampNow, knockSelfCap = float.MaxValue, knockSelfDealt, knockBuildingScale = 1f;
        private float grabProtectUntil;
        private bool knockFromGrab;
        private Vector3 knockVel;
        private float knockTimer, knockAge, postKnockInvuln;
        private readonly HashSet<IDamageable> knockHits = new HashSet<IDamageable>();
        private Collider sideHitCollider;
        private Vector3 sideHitPoint, sideHitNormal;

        private static readonly Collider[] OverlapBuffer = new Collider[64];
        private static readonly HashSet<IDamageable> HitSet = new HashSet<IDamageable>();
        private static readonly List<(IDamageable target, Collider col)> MeleeTargets = new List<(IDamageable, Collider)>();

        // ---------------- HUD / read-only state ----------------
        public Health Health => health ? health : (health = GetComponent<Health>());
        public bool IsDead => dead;
        public bool IsDashing => dashing;
        /// <summary>A dash can be ignited now (gauge not locked and above the start minimum).</summary>
        public bool DashReady => !dashing && CanIgnite;
        public float Boost => Mathf.Max(0f, boost);
        public float MaxBoost => maxBoost;
        public float Boost01 => maxBoost > 0f ? Mathf.Clamp01(Boost / maxBoost) : 0f;
        /// <summary>Gauge ran empty: no boosting until it refilled to boostRestartAmount.</summary>
        public bool BoostLocked => boostLocked;
        public float BoostRestart01 => maxBoost > 0f ? Mathf.Clamp01(boostRestartAmount / maxBoost) : 0f;
        public bool BoostRegenerating { get; private set; }
        public bool IsUsingBoost => dashing || hovering;
        public bool IsHovering => hovering;
        public bool IsAirborne => !wasGrounded;
        private bool CanIgnite => !boostLocked && Boost >= boostMinToStart;
        public bool IsAttacking => meleePhase != MeleePhase.None;
        public int ComboIndex => comboIndex;
        public bool IsAiming => aimHoldTimer > 0f;
        public Vector3 AimPoint => aimPoint;
        public float Speed => horizontalVelocity.magnitude;
        public bool IsGrounded => cc && cc.isGrounded;
        /// <summary>Sliding out of a dash (inertia after the thrust).</summary>
        public bool IsSliding => !dashing && slideTimer > 0f;
        public bool IsKnockedBack => knockedBack;
        public bool IsGrabbed => grabbed;
        /// <summary>Kaiju grab can catch the robot now (not dashing with i-frames, not thrown, not just released).</summary>
        public bool CanBeGrabbed => !dead && !grabbed && !knockedBack && !Health.Invulnerable && Time.time >= grabProtectUntil
                                    && !CombatGameManager.BattleOver;

        private void Awake()
        {
            cc = GetComponent<CharacterController>();
            health = GetComponent<Health>();
            if (!rig) rig = GetComponent<PlayerRobotRig>();
            // Loose rubble never traps the robot (same as the kaiju); intact buildings still block it.
            cc.excludeLayers = 1 << CombatLayers.Debris;
            if (boost < 0f) boost = maxBoost;
            if (muzzle && !muzzleLeft) muzzleLeft = CreateLeftMuzzle();
            linkedCannon = GetComponent<RobotLinkedCannon>(); // Revision12: present only where the scene added it
        }

        private void OnEnable()
        {
            Instance = this;
            if (health)
            {
                health.Damaged += OnDamaged;
                health.Died += OnDied;
            }
        }

        private void OnDisable()
        {
            if (health)
            {
                health.Damaged -= OnDamaged;
                health.Died -= OnDied;
                health.Invulnerable = false;
            }
            if (Instance == this) Instance = null;
        }

        private Camera ActiveCamera
        {
            get
            {
                if (!cameraRig) cameraRig = ThirdPersonCamera.Instance;
                return cameraRig ? cameraRig.Cam : Camera.main;
            }
        }

        private float CameraYaw
        {
            get
            {
                if (!cameraRig) cameraRig = ThirdPersonCamera.Instance;
                if (cameraRig) return cameraRig.Yaw;
                var cam = Camera.main;
                return cam ? cam.transform.eulerAngles.y : transform.eulerAngles.y;
            }
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f || cinematicFrozen) return;

            // Safety net in every state: never stay below the street (rubble depenetration, collapsing slabs).
            if (!grabbed && transform.position.y < -2f) ClampAboveGround();

            UpdateInvulnerability(dt);

            if (dead)
            {
                if (knockedBack) { UpdateKnockback(dt); return; }
                horizontalVelocity = Vector3.MoveTowards(horizontalVelocity, Vector3.zero, deceleration * dt);
                IntegrateVertical(dt, cc.isGrounded);
                ApplyMotion(dt);
                return;
            }

            if (grabbed)
            {
                UpdateBoostGauge(dt); // held in the kaiju's hand: the kaiju moves the robot (HoldAt), no control
                if (rig) { rig.SetLocomotion(0f, false, false); rig.SetAirState(false, false); }
                return;
            }

            if (CombatGameManager.InputBlocked && !knockedBack)
            {
                // Countdown / menus / battle over: no input. Skills end, the gun goes quiet, the robot coasts to a stop.
                if (dashing) EndDash();
                hovering = false;
                meleePhase = MeleePhase.None;
                meleeBufferTimer = 0f;
                aimHoldTimer = 0f;
                CancelSkills();
                if (minigunAudio) minigunAudio.SetFiring(false);
                UpdateBoostGauge(dt);
                // Scripted walk (battle entrance): real locomotion (the walk clip plants the feet), no player input.
                horizontalVelocity = Vector3.MoveTowards(horizontalVelocity, ScriptedMove, (ScriptedMove.sqrMagnitude > 0.01f ? acceleration : deceleration) * dt);
                if (ScriptedMove.sqrMagnitude > 0.01f)
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(new Vector3(ScriptedMove.x, 0f, ScriptedMove.z)), turnSpeed * dt);
                IntegrateVertical(dt, cc.isGrounded);
                ApplyMotion(dt);
                if (rig) rig.SetLocomotion(horizontalVelocity.magnitude, cc.isGrounded, false);
                return;
            }

            if (knockedBack)
            {
                UpdateBoostGauge(dt); // no boosting while thrown: only regeneration
                UpdateKnockback(dt); // no player control until it ends
                return;
            }

            bool mouseActive = ThirdPersonCamera.GameplayInputActive;
            var camYaw = Quaternion.Euler(0f, CameraYaw, 0f);

            // --- Move input ---
            var input = new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical")) + simMove;
            if (input.sqrMagnitude > 1f) input.Normalize();
            moveInputDir = camYaw * new Vector3(input.x, 0f, input.y);

            bool grounded = cc.isGrounded;

            // --- Jump (Space tap; no gauge needed) ---
            coyoteTimer = grounded ? coyoteTime : coyoteTimer - dt;
            bool spacePressed = Input.GetKeyDown(KeyCode.Space) || (simSpace && !simSpacePrev);
            bool shiftPressed = Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift) || (simShift && !simShiftPrev);
            simSpacePrev = simSpace;
            simShiftPrev = simShift;
            if (spacePressed) jumpBufferTimer = jumpBufferTime;
            else jumpBufferTimer -= dt;
            if (jumpBufferTimer > 0f && coyoteTimer > 0f && !jumping) DoJump();

            // --- Hover (Space held in the air) ---
            bool spaceHeld = Input.GetKey(KeyCode.Space) || simSpace;
            bool inAir = jumping || (!grounded && coyoteTimer <= 0f);
            spaceHoldTimer = spaceHeld && inAir ? spaceHoldTimer + dt : 0f;
            if (hovering)
            {
                if (!spaceHeld || !inAir || Boost <= 0f) hovering = false;
            }
            else if (spaceHeld && inAir && CanIgnite && (spaceHoldTimer >= hoverHoldDelay || verticalVelocity <= 0f))
                hovering = true;

            // --- Dash (Shift held, sustained) ---
            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) || simShift;
            if (shiftPressed) dashBufferTimer = 0.15f;
            else dashBufferTimer -= dt;
            if (!dashing && shiftHeld && dashBufferTimer > 0f && CanIgnite && !BoostPunchActive && !missileAimActive && !ExchangeStunned) StartDash();
            else if (dashing && (!shiftHeld || Boost <= 0f)) EndDash();
            if (dashing) dashAge += dt;

            UpdateBoostGauge(dt);
            UpdateSkills(dt, camYaw, mouseActive);

            // --- Melee ---
            if (mouseActive && Input.GetMouseButtonDown(0)) meleeBufferTimer = inputBuffer;
            else meleeBufferTimer -= dt;
            UpdateMelee(dt, camYaw);

            // --- Cannon ---
            bool fireHeld = ((mouseActive && Input.GetMouseButton(1)) || simFire) && !BoostPunchActive && !charging && !ExchangeStunned;
            fireTimer -= dt; // may go below 0 inside a frame: those rounds are fired with their exact lateness
            if (fireHeld) aimHoldTimer = 0.4f;
            else if (aimHoldTimer > 0f) aimHoldTimer -= dt;

            bool aiming = aimHoldTimer > 0f || meleePhase != MeleePhase.None;
            if (aimHoldTimer > 0f)
            {
                aimPoint = ComputeAimPoint();
                if (rig) rig.SetAim(aimPoint);
            }
            else if (rig) rig.ClearAim();

            // --- Facing ---
            Vector3 faceDir = Vector3.zero;
            if (aiming) faceDir = camYaw * Vector3.forward;
            else if (BoostPunchActive) faceDir = punchDir;
            else if (charging) faceDir = camYaw * Vector3.forward;
            else if (dashing) faceDir = dashDir;
            else if (moveInputDir.sqrMagnitude > 0.01f) faceDir = moveInputDir;
            if (faceDir.sqrMagnitude > 0.001f)
            {
                var targetRot = Quaternion.LookRotation(faceDir, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRot, turnSpeed * dt);
            }

            // Fixed-rate fire independent of the frame rate: every round due this frame is fired, each one advanced by
            // how late it is (so 24/s at 30 fps still gives evenly spaced rounds in the air). Capped per frame.
            float interval = 1f / Mathf.Max(0.1f, fireRate);
            int shotsThisFrame = 0;
            while (fireHeld && fireTimer <= 0f && shotsThisFrame < 8)
            {
                Fire(-fireTimer);
                fireTimer += interval;
                shotsThisFrame++;
                MinigunRoundsFired++;
            }
            if (!fireHeld && fireTimer < 0f) fireTimer = 0f;
            if (minigunAudio || fireHeld) MinigunAudio.SetFiring(fireHeld);
            // Revision12/16: the 20 cm cannons (both forearms, in turn) join the minigun every interval of continuous fire -
            // only plain minigun fire (no missile aim, melee, Q / X - those already block fireHeld - or exchange stun)
            if (linkedCannon) linkedCannon.Tick(dt, fireHeld && !missileAimActive && meleePhase == MeleePhase.None, aimPoint);

            // --- Velocity ---
            if (BoostPunchActive)
            {
                horizontalVelocity = BoostPunchVelocity(dt);
            }
            else if (dashing)
            {
                // Booster thrust: fast ignition ramp to full speed, WASD steers the thrust, ground glide / air boost.
                if (moveInputDir.sqrMagnitude > 0.01f)
                    dashDir = Vector3.RotateTowards(dashDir, moveInputDir.normalized, boostSteer * Mathf.Deg2Rad * dt, 0f);
                dashCurrentSpeed = Mathf.MoveTowards(dashCurrentSpeed, dashSpeed, dashSpeed / Mathf.Max(0.01f, dashRampTime) * dt);
                horizontalVelocity = dashDir * dashCurrentSpeed;
            }
            else
            {
                if (slideTimer > 0f) slideTimer -= dt;
                if (hitShoveTimer > 0f) hitShoveTimer -= dt;
                float cap = grounded ? moveSpeed : airMoveSpeed;
                Vector3 desired = moveInputDir * cap * (charging || chargeWindupTimer > 0f || missileAimActive ? 0f : 1f);
                // Melee lunge: full on the ground, half in the air (no long mid-air swoops).
                float lunge = grounded ? lungeSpeed : lungeSpeed * 0.5f;
                if (meleePhase == MeleePhase.Windup || meleePhase == MeleePhase.Active)
                    desired = desired * attackMoveFactor + transform.forward * lunge;
                else if (meleePhase == MeleePhase.Recovery)
                    desired *= attackMoveFactor;
                if (hitShoveTimer > 0f) desired = Vector3.zero; // shoved by a kaiju hit: no input / lunge for a moment
                float accel = grounded ? acceleration : airAcceleration;
                float decel = grounded ? deceleration : airAcceleration * 0.6f;
                float rate = desired.sqrMagnitude > horizontalVelocity.sqrMagnitude ? accel : decel;
                if (horizontalVelocity.magnitude > cap * 1.2f)
                    // Slide out of a dash with inertia (dash speed -> walk speed over dashSlideTime), else bleed off
                    // (fast on the ground, slowly in the air: momentum carries a jump).
                    rate = slideTimer > 0f ? (dashSpeed - cap) / Mathf.Max(0.05f, dashSlideTime)
                         : grounded ? deceleration * 1.5f : airAcceleration * 0.4f;
                horizontalVelocity = Vector3.MoveTowards(horizontalVelocity, desired, rate * dt);
            }

            IntegrateVertical(dt, grounded);
            ApplyMotion(dt);
        }

        // ---------------- Jump / hover / vertical motion ----------------

        private void DoJump()
        {
            jumping = true;
            jumpBufferTimer = 0f;
            coyoteTimer = 0f;
            spaceHoldTimer = 0f;
            verticalVelocity = jumpSpeed;
            var feet = transform.position;
            DebrisManager.Instance.EmitDust(feet + Vector3.up * 2f, 8f, 6);
            CombatFX.Play(CombatFX.Sfx.Heavy, feet, 0.35f, 1.3f);
            if (rig) rig.Jump();
        }

        /// <summary>Gravity / hover thrust on verticalVelocity (one place, applied once by ApplyMotion's single Move).</summary>
        private void IntegrateVertical(float dt, bool grounded)
        {
            if (punchPhase == PunchPhase.Charge && !grounded)
            {
                verticalVelocity = 0f; // the thrust carries the robot in a straight line
                return;
            }
            if (hovering)
            {
                // Rise toward the ceiling above the surface below, then hold the height there.
                float h = HeightAboveSurface();
                float target = Mathf.Clamp((maxHoverHeight - h) * 1.5f, -12f, hoverRiseSpeed);
                verticalVelocity = Mathf.MoveTowards(verticalVelocity, target, hoverVerticalAccel * dt);
            }
            else if (grounded && verticalVelocity <= 0f) verticalVelocity = -10f; // stick to the street / slopes
            else
            {
                float g = gravity * (verticalVelocity < 0f ? fallGravityMultiplier : 1f);
                if (dashing && verticalVelocity < 0f) g *= airDashGravityFactor;
                verticalVelocity -= g * dt;
                if (dashing) verticalVelocity = Mathf.Max(verticalVelocity, -airDashMaxFallSpeed);
            }
            verticalVelocity = Mathf.Clamp(verticalVelocity, -maxFallSpeed, maxRiseSpeed);
        }

        /// <summary>Height of the feet above the street / roof below (rubble ignored).</summary>
        private float HeightAboveSurface()
        {
            var origin = transform.position + Vector3.up * 2f;
            if (Physics.Raycast(origin, Vector3.down, out var hit, maxHoverHeight + 60f, CombatLayers.WorldMask, QueryTriggerInteraction.Ignore))
                return transform.position.y - hit.point.y;
            return maxHoverHeight; // nothing below within range: hold the height
        }

        private void OnLanded(float impactSpeed)
        {
            bool wasJump = jumping;
            jumping = false;
            hovering = false;
            float air = airTime;
            if (rig) rig.Land();
            if (air < landingMinAirTime && !wasJump) return;
            float k = Mathf.Clamp01(impactSpeed / Mathf.Max(1f, hardLandingSpeed));
            if (k < 0.12f) return;
            var feet = transform.position;
            var dm = DebrisManager.Instance;
            dm.EmitCloud(feet + Vector3.up * 2f, 10f + 10f * k, Mathf.RoundToInt(4 + 8 * k), 6f + 14f * k);
            dm.EmitDust(feet + Vector3.up * 1f, 12f + 8f * k, Mathf.RoundToInt(6 + 10 * k));
            CombatFX.Play(CombatFX.Sfx.Heavy, feet, 0.4f + 0.6f * k, Random.Range(0.75f, 0.9f));
            ThirdPersonCamera.Shake(0.5f + 2f * k, 0.25f + 0.15f * k);
        }

        // ---------------- Booster gauge / i-frames ----------------

        private void UpdateBoostGauge(float dt)
        {
            float cost = 0f;
            if (dashing) cost += dashBoostCost;
            // Shift + Space: the dash pays in full, the hover only partly (the two thrusts share the same engine).
            if (hovering) cost += dashing ? hoverBoostCost * combinedHoverCostFactor : hoverBoostCost;
            if (IsUppercutHolding) cost += boostPunchDrainPerSec; // Q held: the thrust drains BOOST per second

            if (cost > 0f)
            {
                BoostRegenerating = false;
                boostIdleTimer = 0f;
                boost = Mathf.Max(0f, boost - cost * dt);
                if (boost <= 0f)
                {
                    boostLocked = true; // empty: thrust cuts out, the robot falls
                    if (dashing) EndDash();
                    hovering = false;
                }
                return;
            }

            boostIdleTimer += dt;
            bool canRegen = boostIdleTimer >= boostRegenDelay && (!regenOnlyWhenGrounded || (cc && cc.isGrounded)) && !dead;
            BoostRegenerating = canRegen && boost < maxBoost;
            if (BoostRegenerating) boost = Mathf.Min(maxBoost, boost + boostRegenRate * dt);
            if (boostLocked && boost >= Mathf.Min(boostRestartAmount, maxBoost)) boostLocked = false;
        }

        private void UpdateInvulnerability(float dt)
        {
            if (dashInvulnTimer > 0f) dashInvulnTimer -= dt;
            if (postKnockInvuln > 0f) postKnockInvuln -= dt;
            // Battle over: no more damage of any kind (defeat sequence / result screen).
            Health.Invulnerable = !dead && (dashInvulnTimer > 0f || postKnockInvuln > 0f || CombatGameManager.BattleOver);
        }

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            // Side contacts only (walls); used by the knockback impact and to stop a dash slide against a wall.
            if (Mathf.Abs(hit.normal.y) > 0.5f) return;
            sideHitCollider = hit.collider;
            sideHitPoint = hit.point;
            sideHitNormal = hit.normal;
        }

        /// <summary>
        /// The only CharacterController.Move of the frame (controlled / dead states; knockback moves itself).
        /// Velocity was integrated before; fast frames are sub-stepped so the boost cannot tunnel into buildings.
        /// </summary>
        private void ApplyMotion(float dt)
        {
            float fallSpeed = -verticalVelocity;
            var delta = (horizontalVelocity + Vector3.up * verticalVelocity) * dt + SeparationFromKaiju(dt);
            int steps = Mathf.Clamp(Mathf.CeilToInt(delta.magnitude / Mathf.Max(0.5f, cc.radius * 0.5f)), 1, 6);
            var step = delta / steps;
            CollisionFlags flags = CollisionFlags.None;
            sideHitCollider = null;
            for (int i = 0; i < steps; i++) flags |= cc.Move(step);

            // Dash / slide into a wall: keep only the sliding component (no pushing on through, no stored speed).
            if ((flags & CollisionFlags.Sides) != 0 && (dashing || slideTimer > 0f || !cc.isGrounded) && sideHitCollider)
            {
                var n = new Vector3(sideHitNormal.x, 0f, sideHitNormal.z);
                if (n.sqrMagnitude > 1e-4f)
                {
                    horizontalVelocity = Vector3.ProjectOnPlane(horizontalVelocity, n.normalized);
                    if (dashing)
                    {
                        // The thrust is redirected along the wall (head-on it is lost and re-ramps).
                        dashCurrentSpeed = horizontalVelocity.magnitude;
                        if (dashCurrentSpeed > 1f) dashDir = horizontalVelocity / dashCurrentSpeed;
                    }
                }
            }
            if (punchPhase == PunchPhase.Charge && (flags & CollisionFlags.Sides) != 0 && sideHitCollider) BoostPunchWall();
            // Bumped a ceiling / overhang: stop rising.
            if ((flags & CollisionFlags.Above) != 0 && verticalVelocity > 0f) verticalVelocity = 0f;

            bool grounded = cc.isGrounded;
            if (grounded && !wasGrounded) OnLanded(fallSpeed);
            else if (grounded && jumping && verticalVelocity <= 0f) jumping = false;
            airTime = grounded ? 0f : airTime + dt;
            wasGrounded = grounded;

            if (rig)
            {
                rig.SetLocomotion(new Vector3(cc.velocity.x, 0f, cc.velocity.z).magnitude, grounded, dashing);
                // Short ledge drops / steps stay in the locomotion blend; jumps and real falls switch to the air states.
                rig.SetAirState(!grounded && (jumping || hovering || airTime > 0.15f), hovering);
            }
        }

        private static readonly Collider[] SepBuffer = new Collider[8];

        /// <summary>
        /// If the robot's capsule overlaps the kaiju's body (it turned / lunged into the robot), the horizontal way out,
        /// limited to 60 m/s so it reads as a shove, not a teleport. Added to this frame's single Move.
        /// </summary>
        private Vector3 SeparationFromKaiju(float dt)
        {
            var c = transform.position + cc.center;
            float half = Mathf.Max(0f, cc.height * 0.5f - cc.radius);
            int n = Physics.OverlapCapsuleNonAlloc(c + Vector3.up * half, c - Vector3.up * half, cc.radius, SepBuffer,
                                                   CombatLayers.KaijuMask, QueryTriggerInteraction.Ignore);
            var sep = Vector3.zero;
            for (int i = 0; i < n; i++)
            {
                var other = SepBuffer[i];
                if (!other || other.isTrigger) continue;
                if (Physics.ComputePenetration(cc, transform.position, transform.rotation, other, other.transform.position,
                                               other.transform.rotation, out var dir, out float dist))
                {
                    dir.y = 0f;
                    if (dir.sqrMagnitude < 1e-4f) dir = -transform.forward;
                    sep += dir.normalized * dist;
                }
            }
            return Vector3.ClampMagnitude(sep, 60f * dt);
        }

        /// <summary>
        /// Short heavy shove from a normal kaiju hit (claw): sets the horizontal speed, the player keeps control and the
        /// slide brakes it within ~0.3 s. Ignored while thrown / dead (the knockback owns the motion then).
        /// </summary>
        /// <summary>
        /// Kaiju melee contact (claw / tail / slam / grab strike), called before the damage: the hit pose starts and the
        /// robot is jolted off the blow in the same frame (the shove impulse / knockback then carries it on).
        /// </summary>
        public void MeleeHitReaction(Vector3 point, Vector3 shoveDir)
        {
            if (dead || grabbed) return;
            if (rig) rig.MeleeHit(point);
            shoveDir.y = 0f;
            if (!knockedBack && cc && cc.enabled && shoveDir.sqrMagnitude > 1e-4f)
            {
                // Pushed from the contact frame on: a strong velocity kick along the blow (slides out over ~0.3 s),
                // no teleport. meleeHitSnap > 0 keeps an optional small instant offset.
                if (meleeHitSnap > 0f) cc.Move(shoveDir.normalized * meleeHitSnap);
                horizontalVelocity = shoveDir.normalized * meleeHitKick;
                slideTimer = 0.3f;
                hitShoveTimer = 0.25f;
                // The kaiju's hit test runs after this robot's Update: move this frame's share of the shove now, so the
                // body is already moving in the contact frame (one frame of velocity - not a teleport; walls still stop it).
                if (Time.deltaTime > 0f) cc.Move(horizontalVelocity * Time.deltaTime);
            }
        }

        public void ApplyHitImpulse(Vector3 velocity)
        {
            if (dead || knockedBack || grabbed) return;
            velocity.y = 0f;
            // keep the stronger of this shove and the contact kick already applied this frame
            if (velocity.sqrMagnitude >= horizontalVelocity.sqrMagnitude || hitShoveTimer <= 0f) horizontalVelocity = velocity;
            slideTimer = 0.3f;
            hitShoveTimer = 0.25f; // the shove plays out before input / lunge take over again
            if (dashing) dashing = false;
            meleePhase = MeleePhase.None; // the hit interrupts the robot's own swing
            meleeBufferTimer = 0f;
        }

        // ---------------- Dash ----------------

        private void StartDash()
        {
            dashDir = moveInputDir.sqrMagnitude > 0.01f ? moveInputDir.normalized : transform.forward;
            dashDir.y = 0f;
            dashDir.Normalize();
            dashing = true;
            dashAge = 0f;
            dashBufferTimer = 0f;
            // Ignition: start from the current speed along the thrust (at least 45 %), then ramp to full.
            dashCurrentSpeed = Mathf.Max(dashSpeed * 0.45f, Vector3.Dot(horizontalVelocity, dashDir));
            meleePhase = MeleePhase.None; // dash cancels attacks
            meleeBufferTimer = 0f;
            // I-frames only at the ignition and at most once per dashInvulnCooldown: holding Shift or re-tapping it
            // never keeps the robot invulnerable.
            if (Time.time - lastDashInvulnTime >= dashInvulnCooldown)
            {
                lastDashInvulnTime = Time.time;
                dashInvulnTimer = dashInvulnTime;
                Health.Invulnerable = true;
            }
        }

        private void EndDash()
        {
            dashing = false;
            // Keep the thrust speed: the Update slide branch decelerates it over dashSlideTime (inertia, no hard stop).
            slideTimer = dashSlideTime;
        }

        // ---------------- Melee ----------------

        private void UpdateMelee(float dt, Quaternion camYaw)
        {
            if (dashing || BoostPunchActive || charging || chargeWindupTimer > 0f) return;

            bool canChain = meleePhase == MeleePhase.None || (meleePhase == MeleePhase.Recovery && comboIndex < 2);
            // Revision09 exchange: staggered = no swing; after landing two hits, no NEW combo for attackerRecovery (the
            // combo already running may still finish - its finisher never staggers)
            if (ExchangeStunned || (meleePhase == MeleePhase.None && !MeleeExchange.PlayerMayStartCombo)) canChain = false;
            if (canChain && meleeBufferTimer > 0f)
            {
                comboIndex = meleePhase == MeleePhase.None ? 0 : comboIndex + 1;
                meleePhase = MeleePhase.Windup;
                meleeTimer = meleeWindup;
                meleeBufferTimer = 0f;
                transform.rotation = camYaw; // snap to aim for responsiveness
                if (rig) rig.Punch(comboIndex, meleeWindup);
                return;
            }

            if (meleePhase == MeleePhase.None) return;
            meleeTimer -= dt;
            if (meleeTimer > 0f) return;

            switch (meleePhase)
            {
                case MeleePhase.Windup:
                    DoMeleeHit();
                    meleePhase = MeleePhase.Active;
                    meleeTimer = meleeActive;
                    break;
                case MeleePhase.Active:
                    meleePhase = MeleePhase.Recovery;
                    meleeTimer = comboIndex >= 2 ? finisherRecovery : meleeRecovery;
                    break;
                case MeleePhase.Recovery:
                    meleePhase = MeleePhase.None;
                    comboIndex = 0;
                    break;
            }
        }

        private void DoMeleeHit()
        {
            float side = comboIndex == 1 ? -punchSideOffset : comboIndex == 0 ? punchSideOffset : 6f;
            bool jab = comboIndex < 2;
            Vector3 center = transform.position + transform.forward * (meleeReach + (jab ? punchReachBonus : 0f)) + transform.right * side
                             + Vector3.up * (meleeHeight + (jab ? punchHeightBonus : 0f));
            float damage = meleeDamage * (comboIndex >= 2 ? finisherMultiplier : 1f);

            HitSet.Clear();
            bool hitSomething = false;
            int n = Physics.OverlapSphereNonAlloc(center, meleeRadius, OverlapBuffer, CombatLayers.KaijuMask, QueryTriggerInteraction.Collide);
            // One target per kaiju (a weak-point part beats the body): body + part overlaps never damage twice.
            CowMeat.Kaiju.KaijuPart.PickPerKaiju(OverlapBuffer, n, center, Team.Player, MeleeTargets);
            foreach (var (target, c) in MeleeTargets)
            {
                var hitPoint = c.ClosestPoint(center);
                target.ApplyDamage(damage, hitPoint);
                var kc = c.GetComponentInParent<CowMeat.Kaiju.KaijuController>();
                var ex = MeleeExchange.Instance;
                if (kc && ex)
                {
                    // Revision09: visible reaction on every blow; the exchange decides if the kaiju's attack is interrupted
                    var re = ex.PlayerMeleeHit();
                    bool stagger = re == MeleeExchange.Reaction.Stagger || (MeleeExchange.PlayerHasCounter && re != MeleeExchange.Reaction.Armored);
                    float strength = (comboIndex >= 2 ? 1.4f : 1f) * (re == MeleeExchange.Reaction.Heavy ? 1.5f : 1f);
                    kc.MeleeReaction(transform.forward, hitPoint, strength, stagger, ex.firstHitStun);
                }
                else if (kc) kc.TakeImpact(transform.forward, comboIndex >= 2 ? finisherSway : jabSway, comboIndex >= 2 ? finisherPush : 0f);
                if (!hitSomething) // one impact effect per swing
                {
                    bool finisher = comboIndex >= 2;
                    CombatFX.Hit(hitPoint, new Color(1f, 0.65f, 0.25f), finisher ? 1.8f : 1.1f, finisher ? CombatFX.Sfx.Heavy : CombatFX.Sfx.Punch);
                    CombatFX.HitStop(finisher ? 0.09f : 0.05f);
                }
                hitSomething = true;
            }

            if (meleeBuildingDamage > 0f)
            {
                // The fist's path: from the chest toward the hit centre; the first building surface on it takes a small
                // blast at the contact (section there / pieces around it). Never reaches through the wall.
                var chest = transform.position - transform.forward * 2f;
                chest.y = center.y;
                var toCenter = center - chest;
                float reach = toCenter.magnitude + meleeRadius * 0.4f;
                const int BuildingMask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
                if (Physics.SphereCast(chest, 4f, toCenter.normalized, out var wall, reach, BuildingMask, QueryTriggerInteraction.Ignore))
                {
                    var p = wall.point;
                    // Pieces break off along the swing (never pulverized): the wall visibly breaks, it does not vanish.
                    int destroyed;
                    // Section buildings: one blow breaks the wall where the fist landed (finisher wider), the ring around shakes.
                    using (Building.Local(punchBuildingRadius + 3f, comboIndex >= 2 ? finisherBreakRadius : jabBreakRadius, transform.forward))
                        destroyed = DestructionUtility.Explode(p, punchBuildingRadius, meleeBuildingDamage * (comboIndex >= 2 ? finisherMultiplier : 1f),
                            12f, CombatLayers.WorldMask, null, false, transform.forward * 12f + Vector3.up * 3f);
                    var dm = DebrisManager.Instance;
                    dm.EmitChips(p, Vector3.one * 2.5f, comboIndex >= 2 ? 14 : 8);
                    dm.EmitDust(p + wall.normal * 2f, 3f, comboIndex >= 2 ? 6 : 3);
                    if (!hitSomething)
                    {
                        CombatFX.Hit(p, new Color(1f, 0.75f, 0.45f), comboIndex >= 2 ? 1.2f : 0.8f, destroyed > 0 ? CombatFX.Sfx.Crumble : CombatFX.Sfx.Punch);
                        CombatFX.HitStop(0.04f);
                    }
                    hitSomething = true;
                }
            }

            if (hitSomething) ThirdPersonCamera.Shake(comboIndex >= 2 ? 2.2f : 1.2f, 0.18f);
        }

        // ---------------- Cannon ----------------

        private Vector3 ComputeAimPoint()
        {
            var cam = ActiveCamera;
            if (!cam) return transform.position + transform.forward * shotRange;
            var ct = cam.transform;
            var fwd = ct.forward;
            // Start the ray at the robot's depth so geometry between camera and robot is ignored.
            Vector3 muzzlePos = muzzle ? muzzle.position : transform.position + Vector3.up * 45f;
            float skip = Mathf.Max(0f, Vector3.Dot(muzzlePos - ct.position, fwd));
            var origin = ct.position + fwd * skip;
            // Solid world / kaiju body first, then the kaiju's weak-point capsules (triggers) in front of it: both gun-arms
            // aim at exactly this point, so the alternating rounds converge where the cross-hair is.
            bool solid = Physics.Raycast(origin, fwd, out var hit, shotRange, CombatLayers.PlayerAttackMask, QueryTriggerInteraction.Ignore);
            if (Physics.Raycast(origin, fwd, out var part, solid ? hit.distance : shotRange, CombatLayers.KaijuMask, QueryTriggerInteraction.Collide))
                return part.point;
            if (solid) return hit.point;
            return origin + fwd * shotRange;
        }

        /// <summary>Left forearm muzzle: the right one mirrored across the robot's centre plane, parented to LowerArm_L.</summary>
        private Transform CreateLeftMuzzle()
        {
            var lowerL = FindChildDeep(transform, "LowerArm_L");
            if (!lowerL) return null;
            var local = transform.InverseTransformPoint(muzzle.position);
            local.x = -local.x;
            var m = new GameObject("Muzzle_L").transform;
            m.SetParent(lowerL, false);
            m.position = transform.TransformPoint(local);
            m.rotation = muzzle.rotation;
            return m;
        }

        private static Transform FindChildDeep(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform c in t)
            {
                var r = FindChildDeep(c, name);
                if (r) return r;
            }
            return null;
        }

        private RobotLinkedCannon linkedCannon;
        /// <summary>Minigun rounds fired so far (smoke tests: 24/s check).</summary>
        public int MinigunRoundsFired { get; private set; }
        private RobotMinigunAudio minigunAudio;
        private RobotMinigunAudio MinigunAudio => minigunAudio ? minigunAudio : (minigunAudio = RobotMinigunAudio.Attach(transform));
        private bool fireLeftNext;
        private int shotCount;
        private RobotMuzzleFlash muzzleFlashLeft;

        /// <summary>
        /// One minigun round from alternating arms (right, left, right ...). <paramref name="late"/> = seconds this round
        /// is overdue inside the frame; the projectile starts that far along its path.
        /// FX budget per round: flickering quad flash every round, a light flash every 2nd, smoke every 4th per arm.
        /// </summary>
        private void Fire(float late)
        {
            bool left = fireLeftNext && muzzleLeft;
            fireLeftNext = !fireLeftNext;
            shotCount++;
            var gun = left ? muzzleLeft : muzzle;
            Vector3 from = gun ? gun.position : transform.position + Vector3.up * 45f;
            Vector3 dir = aimPoint - from;
            if (dir.sqrMagnitude < 1f || Vector3.Dot(dir, transform.forward) < 0f)
            {
                var cam = ActiveCamera;
                dir = cam ? cam.transform.forward : transform.forward;
            }
            dir.Normalize();
            Vector3 target = Vector3.Dot(aimPoint - from, dir) > 1f ? aimPoint : from + dir * shotRange;

            // Real pooled round from the gun-arm muzzle; damage is applied where it actually hits (RobotProjectiles).
            RobotProjectiles.Fire(from, target, dir, projectileSpeed, shotDamage, shotBuildingDamage, shotRange, tracerColor, late);

            // Muzzle flash on the firing arm (pooled quads), a light every 2nd round, sparks, smoke every 4th per arm.
            if (left)
            {
                if (!muzzleFlashLeft) muzzleFlashLeft = RobotMuzzleFlash.Attach(muzzleLeft);
                muzzleFlashLeft.Show(dir);
            }
            else
            {
                if (!muzzleFlash && muzzle) muzzleFlash = RobotMuzzleFlash.Attach(muzzle);
                if (muzzleFlash) muzzleFlash.Show(dir);
            }
            if (shotCount % 2 == 0) CombatFX.Flash(from + dir * 2f, new Color(1f, 0.72f, 0.35f), 8f, 40f, 0.05f);
            CombatFX.Sparks(from + dir * 2.5f, new Color(1f, 0.82f, 0.45f), 3, 45f);
            if (shotCount % 8 < 2) DebrisManager.Instance.EmitDust(from + dir * 6f + Vector3.up, 1.4f, 1);
            if (rig) rig.RecoilArm(left ? -1 : 1, 0.55f);
            ThirdPersonCamera.Shake(shotShake, 0.05f);
        }

        // ---------------- Knockback ----------------

        /// <summary>
        /// Throws the robot (e.g. kaiju body slam): <paramref name="velocity"/> in m/s (its y lifts the robot), player
        /// control disabled for at least <paramref name="stunSeconds"/> and until it lands. Attacks/dash are cancelled.
        /// Thrown into a building fast enough, it damages the building at the contact (once per building per knockback)
        /// and takes a little damage itself. Afterwards: knockbackRecoveryInvuln seconds of invulnerability.
        /// </summary>
        /// <summary>Knockback with its own drag and building-impact scale (Revision09 body slam: a long, heavy throw).</summary>
        public void ApplyKnockback(Vector3 velocity, float stunSeconds, float damping, float buildingScale)
        {
            ApplyKnockback(velocity, stunSeconds);
            if (!knockedBack) return;
            knockDampNow = damping;
            knockBuildingScale = buildingScale;
        }

        public void ApplyKnockback(Vector3 velocity, float stunSeconds)
        {
            if (!cc) return;
            // Dash i-frames dodge it; recovery invulnerability prevents chain knockbacks.
            if (!dead && Health.Invulnerable) return;
            if (grabbed) return; // held by the kaiju: only its throw moves the robot
            CancelSkills();
            knockedBack = true;
            knockVel = new Vector3(velocity.x, 0f, velocity.z);
            verticalVelocity = Mathf.Max(verticalVelocity, velocity.y);
            knockTimer = Mathf.Max(0.2f, stunSeconds);
            knockAge = 0f;
            knockHits.Clear();
            knockDampNow = knockbackDamping;
            knockSelfCap = float.MaxValue;
            knockSelfDealt = 0f;
            knockBuildingScale = 1f;
            knockFromGrab = false;
            knockHeavy = false;
            horizontalVelocity = Vector3.zero;
            slideTimer = 0f;
            dashing = false;  // boost cut: thrown robots do not fly / hover (gauge only regenerates)
            hovering = false;
            jumping = false;
            meleePhase = MeleePhase.None;
            meleeBufferTimer = 0f;
            aimHoldTimer = 0f;
            if (rig)
            {
                rig.ClearAim();
                var flat = knockVel.sqrMagnitude > 1e-3f ? knockVel.normalized : -transform.forward;
                rig.KnockbackHit(transform.position + Vector3.up * 30f - flat * 20f); // hit from where it came
            }
            // Same as the melee shove: this frame's share of the throw right away (kaiju hits are tested after our Update).
            if (Time.deltaTime > 0f && cc.enabled) cc.Move(knockVel * Time.deltaTime);
        }

        private TrailRenderer throwStreak;

        [Header("Heavy knockback flight (Revision11)")]
        [Tooltip("Heavy throws (kaiju body slam / grab throw in Revision11): the flight ends only on landing (ground contact " +
                 "and slowed down) or against a building - never on a timer in the air. Safety cap (s) for stuck cases.")]
        public float heavyKnockMaxTime = 7f;
        [Tooltip("Heavy throws: beyond this horizontal distance (m) from the launch point, or with no street below, the " +
                 "flight brakes hard so the robot never leaves the map.")]
        public float heavyKnockMaxTravel = 280f;
        [Tooltip("Heavy throws: loose props up to this size (m) are knocked away instead of stopping the flight.")]
        public float heavyKnockPropSize = 12f;

        private bool knockHeavy;
        private float knockMaxTravel;
        private Vector3 knockStart;
        private readonly HashSet<Object> knockSelfHit = new HashSet<Object>();
        /// <summary>Current knockback flight velocity (horizontal, m/s; pose layer / lab readout).</summary>
        public Vector3 KnockVelocity => knockVel;
        /// <summary>The current knockback is a Revision11 heavy throw (flight pose, ends on landing / impact).</summary>
        public bool IsHeavyKnock => knockedBack && knockHeavy;
        /// <summary>Lab readouts: peak speed of the last knockback flight, speed into the last building, building impacts.</summary>
        public float KnockPeakSpeed { get; private set; }
        public float LastKnockImpactSpeed { get; private set; }
        public int KnockBuildingImpacts { get; private set; }

        /// <summary>
        /// Revision11: turns the knockback just applied into a heavy flight (after ApplyKnockback / ThrowFromGrab): no
        /// timer end in the air, props swept aside, building impacts at most once each (city + self damage), map-safe.
        /// </summary>
        public void MarkHeavyFlight(float maxTravel = -1f)
        {
            if (!knockedBack) return;
            knockHeavy = true;
            knockMaxTravel = maxTravel > 0f ? maxTravel : heavyKnockMaxTravel;
            knockStart = transform.position;
            knockSelfHit.Clear();
            KnockPeakSpeed = knockVel.magnitude;
            LastKnockImpactSpeed = 0f;
            KnockBuildingImpacts = 0;
        }

        private void UpdateKnockback(float dt)
        {
            knockAge += dt;
            if (knockHeavy)
            {
                KnockPeakSpeed = Mathf.Max(KnockPeakSpeed, knockVel.magnitude);
                // map safety: past the travel limit or over no street, the flight brakes hard (it then lands normally)
                var flat = transform.position - knockStart;
                flat.y = 0f;
                bool noGround = Time.frameCount % 4 == 0 && !Physics.Raycast(new Vector3(transform.position.x, 500f, transform.position.z), Vector3.down, 1000f, 1 << CombatLayers.Ground, QueryTriggerInteraction.Ignore);
                if (flat.magnitude > knockMaxTravel || noGround) knockVel *= Mathf.Exp(-8f * dt);
            }
            // Revision08: thrown by the kaiju's grab - a speed streak along the flight (Revision11: every heavy throw)
            if ((knockFromGrab || knockHeavy) && CowMeat.Kaiju.KaijuAttackFX.Enhanced)
            {
                if (!throwStreak) throwStreak = CowMeat.Kaiju.KaijuAttackFX.Trail(transform, "ThrowStreak", Vector3.up * 28f, 26f, 0.35f, new Color(1f, 0.8f, 0.55f), new Color(0.5f, 0.45f, 0.4f));
                CowMeat.Kaiju.KaijuAttackFX.SetEmitting(throwStreak, knockVel.magnitude > 15f);
            }
            else if (throwStreak && throwStreak.emitting) throwStreak.emitting = false;
            knockTimer -= dt;

            // Drag (air / sliding) + extra ground friction; gravity on the vertical part.
            knockVel *= Mathf.Exp(-knockDampNow * dt);
            if (cc.isGrounded) knockVel = Vector3.MoveTowards(knockVel, Vector3.zero, knockbackGroundFriction * dt);
            if (cc.isGrounded && verticalVelocity < 0f) verticalVelocity = -10f;
            else verticalVelocity -= gravity * dt;

            // Sub-stepped move: never more than half the capsule radius per step, so fast throws cannot tunnel.
            var delta = (knockVel + Vector3.up * verticalVelocity) * dt;
            int steps = Mathf.Clamp(Mathf.CeilToInt(delta.magnitude / Mathf.Max(0.5f, cc.radius * 0.5f)), 1, 8);
            var step = delta / steps;
            for (int i = 0; i < steps; i++)
            {
                sideHitCollider = null;
                var flags = cc.Move(step);
                if ((flags & CollisionFlags.Sides) != 0 && sideHitCollider)
                {
                    if (SmashProp(sideHitCollider)) continue; // a street light / sign does not stop a thrown titan
                    KnockbackImpact();
                    break;
                }
            }
            ClampAboveGround();
            if (rig)
            {
                rig.SetLocomotion(0f, cc.isGrounded, false); // slide in the hit pose, not a run cycle
                rig.SetAirState(false, false);              // keep the hit clip; no jump / fall states mid-throw
            }
            wasGrounded = cc.isGrounded;
            airTime = 0f;

            bool landed = cc.isGrounded && knockVel.magnitude < 6f;
            // Revision11 heavy flight: only landing (or the long safety cap) ends it - never a timer while airborne
            float maxAge = knockHeavy ? heavyKnockMaxTime : knockTimer + 3f;
            if ((knockTimer <= 0f && landed) || knockAge > maxAge || (dead && knockVel.magnitude < 2f))
                EndKnockback();
        }

        /// <summary>
        /// Heavy throws only (body slam / grab, building scale >= 1): a small loose prop (not a building, not the kaiju,
        /// a few metres across) is knocked away - removed with a puff of dust and chips - and the flight carries on.
        /// </summary>
        private bool SmashProp(Collider c)
        {
            if (knockBuildingScale < 1f || !c || knockVel.magnitude < knockbackImpactMinSpeed) return false;
            if (c.GetComponentInParent<IDamageable>() != null || c.gameObject.layer == CombatLayers.Kaiju || c.gameObject.layer == CombatLayers.Ground) return false;
            var b = c.bounds;
            float maxProp = knockHeavy ? heavyKnockPropSize : 8f;
            if (b.size.x > maxProp || b.size.z > maxProp) return false;
            var dm = DebrisManager.Instance;
            dm.EmitDust(b.center, 4f, 4);
            dm.EmitChips(b.center, b.extents, 8);
            CombatFX.Play(CombatFX.Sfx.Crash, b.center, 0.5f, 1.3f);
            c.gameObject.SetActive(false);
            return true;
        }

        /// <summary>Thrown into something solid: building damage proportional to the impact speed, FX, small bounce.</summary>
        private void KnockbackImpact()
        {
            float speed = knockVel.magnitude;
            var n = new Vector3(sideHitNormal.x, 0f, sideHitNormal.z);
            if (n.sqrMagnitude < 1e-4f) n = -knockVel.normalized;
            n.Normalize();
            float into = Mathf.Max(0f, Vector3.Dot(knockVel, -n)); // speed component into the wall
            bool isBuilding = sideHitCollider.GetComponentInParent<IDamageable>() is IDamageable d && !(d is Health);

            if (into >= knockbackImpactMinSpeed && isBuilding)
            {
                var p = sideHitPoint;
                float dmg = knockbackImpactDamage * into * knockBuildingScale;
                if (knockBuildingScale >= 1f)
                {
                    // Revision09 heavy throws (body slam / grab): the wall, columns and sections at the contact break open
                    using (Building.Local(9f + into * 0.08f, 6f + into * 0.06f, -n))
                        DestructionUtility.Explode(p, 7f + into * 0.1f, dmg, 14f, CombatLayers.WorldMask, knockHits, false, -n * 14f + Vector3.up * 4f);
                }
                else DestructionUtility.Explode(p, 7f + into * 0.08f, dmg, 10f, CombatLayers.WorldMask, knockHits);
                var dm = DebrisManager.Instance;
                dm.EmitDust(p + n * 3f, 6f, 14);
                dm.EmitChips(p, Vector3.one * 4f, 14);
                dm.EmitChunks(new Bounds(p, Vector3.one * 8f), n * 6f, 6f, 6);
                CombatFX.Play(CombatFX.Sfx.Heavy, p, 1f, Random.Range(0.85f, 1f));
                CombatFX.Play(CombatFX.Sfx.Crumble, p, 0.9f, Random.Range(0.9f, 1.05f));
                CombatFX.Flash(p, new Color(1f, 0.8f, 0.6f), 4f, 40f, 0.1f);
                ThirdPersonCamera.Shake(Mathf.Clamp(into * 0.035f, 0.8f, 2.2f), 0.35f);
                if (CowMeat.Kaiju.KaijuAttackFX.Enhanced) CowMeat.Kaiju.KaijuAttackFX.BuildingImpact(p, n, into / 45f);
                // Revision11 heavy flight: one building = one impact's worth of self damage (no repeats while sliding on it)
                Object key = null;
                if (knockHeavy)
                {
                    var hb = sideHitCollider.GetComponentInParent<Building>();
                    if (hb) key = hb;
                    else { var hs = sideHitCollider.GetComponentInParent<DestructibleStructure>(); if (hs) key = hs; }
                }
                bool firstOnThis = !knockHeavy || !key || knockSelfHit.Add(key);
                if (knockHeavy) { LastKnockImpactSpeed = into; if (firstOnThis) { KnockBuildingImpacts++; BgmDirector.Duck(0.58f, 0.15f); } }
                float self = firstOnThis ? Mathf.Min(into * knockbackSelfDamage, knockSelfCap - knockSelfDealt) : 0f;
                if (!dead && self > 0f) { knockSelfDealt += self; Health.ApplyDamage(self, p); }
            }
            // The wall absorbs most of the throw: slide along it a little, small bounce off it.
            knockVel = Vector3.ProjectOnPlane(knockVel, n) * 0.3f + n * Mathf.Min(6f, into * 0.1f);
        }

        private void EndKnockback()
        {
            if (knockFromGrab && !dead && rig) rig.KnockbackHit(transform.position + transform.forward * 30f + Vector3.up * 30f); // gets back up
            knockFromGrab = false;
            knockedBack = false;
            horizontalVelocity = Vector3.ClampMagnitude(knockVel, moveSpeed);
            knockVel = Vector3.zero;
            ClampAboveGround();
            if (!dead)
            {
                postKnockInvuln = knockbackRecoveryInvuln;
                Health.Invulnerable = true; // anti chain-hit; cleared in UpdateInvulnerability
            }
        }

        /// <summary>Never end up below the street (e.g. after depenetration from collapsing rubble).</summary>
        private void ClampAboveGround()
        {
            // From a fixed altitude: finds the street even if the robot already fell far below it.
            var top = new Vector3(transform.position.x, 500f, transform.position.z);
            if (!Physics.Raycast(top, Vector3.down, out var hit, 1000f, 1 << CombatLayers.Ground, QueryTriggerInteraction.Ignore)) return;
            if (transform.position.y >= hit.point.y - 0.5f) return;
            cc.enabled = false;
            transform.position = new Vector3(transform.position.x, hit.point.y + 0.1f, transform.position.z);
            cc.enabled = true;
            if (verticalVelocity < 0f) verticalVelocity = 0f;
        }

        // ---------------- Kaiju grab ----------------

        /// <summary>Caught by the kaiju: all skills end, no control, the CharacterController is off (the kaiju places it).</summary>
        public void BeginGrab()
        {
            CancelSkills();
            grabbed = true;
            knockedBack = false;
            dashing = hovering = jumping = false;
            meleePhase = MeleePhase.None;
            meleeBufferTimer = 0f;
            aimHoldTimer = 0f;
            dashInvulnTimer = 0f;
            horizontalVelocity = Vector3.zero;
            verticalVelocity = 0f;
            slideTimer = 0f;
            cc.enabled = false;
            if (rig)
            {
                rig.ClearAim();
                rig.KnockbackHit(transform.position + transform.forward * 30f + Vector3.up * 30f);
            }
        }

        /// <summary>Held pose each frame (the kaiju keeps it outside its body and above the street).</summary>
        public void HoldAt(Vector3 position, Quaternion rotation)
        {
            if (!grabbed) return;
            transform.SetPositionAndRotation(position, rotation);
        }

        /// <summary>Struggles in the grip: flinch / arm jerks / small shake.</summary>
        public void Struggle(Vector3 handPoint)
        {
            if (!grabbed || !rig) return;
            rig.Flinch(handPoint + Random.insideUnitSphere * 8f);
            rig.RecoilArm(Random.value < 0.5f ? -1 : 1, 1f);
            ThirdPersonCamera.Shake(0.5f, 0.12f);
            CombatFX.Sparks(transform.position + Vector3.up * 30f, new Color(1f, 0.7f, 0.4f), 4, 25f);
        }

        /// <summary>
        /// Released by the kaiju at <paramref name="from"/> (outside its body): with a velocity it is a knockback flight
        /// (building impacts damage the city, self impact damage capped), otherwise it just drops. Grab protection after.
        /// </summary>
        public void ThrowFromGrab(Vector3 from, Vector3 velocity, float stun, float damping, float selfImpactCap, float buildingScale, float reprotect)
        {
            if (!grabbed) return;
            grabbed = false;
            transform.position = from;
            cc.enabled = true;
            ClampAboveGround();
            grabProtectUntil = Time.time + reprotect + stun + 3f;
            if (dead || velocity.sqrMagnitude < 1f)
            {
                verticalVelocity = 0f;
                if (!dead) { postKnockInvuln = knockbackRecoveryInvuln; grabProtectUntil = Time.time + reprotect; }
                return;
            }
            Health.Invulnerable = false; // held robots are never invulnerable; the throw must apply
            postKnockInvuln = 0f;
            ApplyKnockback(velocity, stun);
            knockDampNow = damping;
            knockSelfCap = selfImpactCap;
            knockBuildingScale = buildingScale;
            knockFromGrab = true;
        }

        // ---------------- Health reactions ----------------

        private void OnDamaged(float amount, Vector3 point)
        {
            if (rig)
            {
                rig.Flash();
                rig.Flinch(point);
            }
            ThirdPersonCamera.Shake(Mathf.Clamp(amount * 0.04f, 0.6f, 3.5f), 0.25f);
        }

        private void OnDied(Health h)
        {
            if (dead) return;
            dead = true;
            CancelSkills();
            if (grabbed) { grabbed = false; cc.enabled = true; ClampAboveGround(); }
            dashing = false;
            hovering = false;
            dashInvulnTimer = 0f;
            meleePhase = MeleePhase.None;
            aimHoldTimer = 0f;
            Health.Invulnerable = false;
            if (minigunAudio) minigunAudio.SetFiring(false);
            if (rig)
            {
                rig.ClearAim();
                // Revision07: the defeat cinematic plays the stagger first and starts the fall itself.
                if (!DefeatCinematic.HandlesRobotDeath) rig.Collapse();
            }
            ThirdPersonCamera.Shake(2.5f, 0.5f);
        }
    }
}
