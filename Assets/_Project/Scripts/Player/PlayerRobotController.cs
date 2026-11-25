using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Player robot input, movement and combat (legacy Input Manager).
    /// WASD move (camera relative), Shift dash (i-frames), LMB punch combo, RMB hold to fire shoulder cannon.
    /// Read-only state for the HUD is exposed as properties; <see cref="Instance"/> is the active robot.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [RequireComponent(typeof(Health))]
    public class PlayerRobotController : MonoBehaviour
    {
        public static PlayerRobotController Instance { get; private set; }

        [Header("References")]
        public PlayerRobotRig rig;
        public Transform muzzle;
        [Tooltip("Optional; defaults to ThirdPersonCamera.Instance / Camera.main.")]
        public ThirdPersonCamera cameraRig;

        [Header("Movement")]
        public float moveSpeed = 30f;
        public float acceleration = 220f;
        public float deceleration = 260f;
        public float turnSpeed = 900f;
        public float gravity = 60f;
        [Range(0f, 1f)] public float attackMoveFactor = 0.4f;

        [Header("Dash (booster slide)")]
        public float dashSpeed = 110f;
        public float dashDuration = 0.3f;
        public float dashCooldown = 0.8f;
        [Tooltip("Time to reach full dash speed (ignition thrust).")]
        public float dashRampTime = 0.08f;
        [Tooltip("After the thrust ends the robot slides on and slows down to walking speed over this time (inertia).")]
        public float dashSlideTime = 0.35f;
        [Tooltip("Steering during the dash (deg/s toward the move input).")]
        public float dashSteer = 90f;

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
        public float lungeSpeed = 45f;
        public float inputBuffer = 0.25f;

        [Header("Machine gun (right gun-arm)")]
        public float shotDamage = 20f;
        public float shotBuildingDamage = 6f;
        public float fireRate = 6f;
        public float shotRange = 2000f;
        [Tooltip("Projectile speed (m/s). Rounds fly with a slight gravity drop and are tested along their path.")]
        public float projectileSpeed = 400f;
        public Color tracerColor = new Color(1f, 0.8f, 0.4f);

        private enum MeleePhase { None, Windup, Active, Recovery }

        private CharacterController cc;
        private Health health;
        private Vector3 horizontalVelocity;
        private float verticalVelocity;
        private Vector3 moveInputDir;

        private bool dashing;
        private float dashTimer, dashCooldownTimer;
        private Vector3 dashDir;

        private MeleePhase meleePhase;
        private int comboIndex;
        private float meleeTimer, meleeBufferTimer;

        private float fireTimer;
        private float aimHoldTimer;
        private Vector3 aimPoint;

        private bool dead;

        private float slideTimer;
        private bool knockedBack;
        private Vector3 knockVel;
        private float knockTimer, knockAge, postKnockInvuln;
        private readonly HashSet<IDamageable> knockHits = new HashSet<IDamageable>();
        private Collider sideHitCollider;
        private Vector3 sideHitPoint, sideHitNormal;

        private static readonly Collider[] OverlapBuffer = new Collider[64];
        private static readonly HashSet<IDamageable> HitSet = new HashSet<IDamageable>();

        // ---------------- HUD / read-only state ----------------
        public Health Health => health ? health : (health = GetComponent<Health>());
        public bool IsDead => dead;
        public bool IsDashing => dashing;
        /// <summary>1 right after a dash started, 0 when dash is ready.</summary>
        public float DashCooldown01 => dashing ? 1f : Mathf.Clamp01(dashCooldownTimer / Mathf.Max(0.01f, dashCooldown));
        public bool DashReady => !dashing && dashCooldownTimer <= 0f;
        public bool IsAttacking => meleePhase != MeleePhase.None;
        public int ComboIndex => comboIndex;
        public bool IsAiming => aimHoldTimer > 0f;
        public Vector3 AimPoint => aimPoint;
        public float Speed => horizontalVelocity.magnitude;
        public bool IsGrounded => cc && cc.isGrounded;
        /// <summary>Sliding out of a dash (inertia after the thrust).</summary>
        public bool IsSliding => !dashing && slideTimer > 0f;
        public bool IsKnockedBack => knockedBack;

        private void Awake()
        {
            cc = GetComponent<CharacterController>();
            health = GetComponent<Health>();
            if (!rig) rig = GetComponent<PlayerRobotRig>();
            // Loose rubble never traps the robot (same as the kaiju); intact buildings still block it.
            cc.excludeLayers = 1 << CombatLayers.Debris;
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
            if (dt <= 0f) return;

            // Safety net in every state: never stay below the street (rubble depenetration, collapsing slabs).
            if (transform.position.y < -2f) ClampAboveGround();

            if (postKnockInvuln > 0f)
            {
                postKnockInvuln -= dt;
                if (postKnockInvuln <= 0f && !dashing && !dead) Health.Invulnerable = false;
            }

            if (dead)
            {
                if (knockedBack) { UpdateKnockback(dt); return; }
                horizontalVelocity = Vector3.MoveTowards(horizontalVelocity, Vector3.zero, deceleration * dt);
                ApplyMotion(dt);
                return;
            }

            if (knockedBack)
            {
                UpdateKnockback(dt); // no player control until it ends
                return;
            }

            bool mouseActive = ThirdPersonCamera.GameplayInputActive;
            var camYaw = Quaternion.Euler(0f, CameraYaw, 0f);

            // --- Move input ---
            var input = new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
            if (input.sqrMagnitude > 1f) input.Normalize();
            moveInputDir = camYaw * new Vector3(input.x, 0f, input.y);

            // --- Dash ---
            if (dashCooldownTimer > 0f && !dashing) dashCooldownTimer -= dt;
            if (!dashing && dashCooldownTimer <= 0f && (Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift)))
                StartDash();
            if (dashing)
            {
                dashTimer -= dt;
                if (dashTimer <= 0f) EndDash();
            }

            // --- Melee ---
            if (mouseActive && Input.GetMouseButtonDown(0)) meleeBufferTimer = inputBuffer;
            else meleeBufferTimer -= dt;
            UpdateMelee(dt, camYaw);

            // --- Cannon ---
            bool fireHeld = mouseActive && Input.GetMouseButton(1);
            fireTimer = Mathf.Max(0f, fireTimer - dt);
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
            else if (dashing) faceDir = dashDir;
            else if (moveInputDir.sqrMagnitude > 0.01f) faceDir = moveInputDir;
            if (faceDir.sqrMagnitude > 0.001f)
            {
                var targetRot = Quaternion.LookRotation(faceDir, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRot, turnSpeed * dt);
            }

            if (fireHeld && fireTimer <= 0f)
            {
                fireTimer = 1f / Mathf.Max(0.1f, fireRate);
                Fire();
            }

            // --- Velocity ---
            if (dashing)
            {
                // Booster thrust: ignition ramp to full speed, slight steering toward the stick, ground glide.
                if (moveInputDir.sqrMagnitude > 0.01f)
                    dashDir = Vector3.RotateTowards(dashDir, moveInputDir.normalized, dashSteer * Mathf.Deg2Rad * dt, 0f);
                float ramp = Mathf.Clamp01((dashDuration - dashTimer) / Mathf.Max(0.01f, dashRampTime));
                horizontalVelocity = dashDir * dashSpeed * Mathf.Lerp(0.45f, 1f, ramp);
            }
            else
            {
                if (slideTimer > 0f) slideTimer -= dt;
                Vector3 desired = moveInputDir * moveSpeed;
                if (meleePhase == MeleePhase.Windup || meleePhase == MeleePhase.Active)
                    desired = desired * attackMoveFactor + transform.forward * lungeSpeed;
                else if (meleePhase == MeleePhase.Recovery)
                    desired *= attackMoveFactor;
                float rate = desired.sqrMagnitude > horizontalVelocity.sqrMagnitude ? acceleration : deceleration;
                if (horizontalVelocity.magnitude > moveSpeed * 1.2f)
                    // Slide out of a dash with inertia (dash speed -> walk speed over dashSlideTime), else bleed off fast.
                    rate = slideTimer > 0f ? (dashSpeed - moveSpeed) / Mathf.Max(0.05f, dashSlideTime) : deceleration * 1.5f;
                horizontalVelocity = Vector3.MoveTowards(horizontalVelocity, desired, rate * dt);
            }

            ApplyMotion(dt);
        }

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            // Side contacts only (walls); used by the knockback impact and to stop a dash slide against a wall.
            if (Mathf.Abs(hit.normal.y) > 0.5f) return;
            sideHitCollider = hit.collider;
            sideHitPoint = hit.point;
            sideHitNormal = hit.normal;
        }

        private void ApplyMotion(float dt)
        {
            if (cc.isGrounded && verticalVelocity < 0f) verticalVelocity = -10f;
            else verticalVelocity -= gravity * dt;
            var flags = cc.Move((horizontalVelocity + Vector3.up * verticalVelocity) * dt);
            // Dash / slide into a wall: keep only the sliding component (no pushing on through, no stored speed).
            if ((flags & CollisionFlags.Sides) != 0 && (dashing || slideTimer > 0f) && sideHitCollider)
                horizontalVelocity = Vector3.ProjectOnPlane(horizontalVelocity, new Vector3(sideHitNormal.x, 0f, sideHitNormal.z).normalized);
            if (rig) rig.SetLocomotion(new Vector3(cc.velocity.x, 0f, cc.velocity.z).magnitude, cc.isGrounded, dashing);
        }

        // ---------------- Dash ----------------

        private void StartDash()
        {
            dashDir = moveInputDir.sqrMagnitude > 0.01f ? moveInputDir.normalized : transform.forward;
            dashDir.y = 0f;
            dashDir.Normalize();
            dashing = true;
            dashTimer = dashDuration;
            meleePhase = MeleePhase.None; // dash cancels attacks
            meleeBufferTimer = 0f;
            Health.Invulnerable = true;
        }

        private void EndDash()
        {
            dashing = false;
            dashCooldownTimer = dashCooldown;
            // Keep the thrust speed: the Update slide branch decelerates it over dashSlideTime (inertia, no hard stop).
            slideTimer = dashSlideTime;
            if (!dead && postKnockInvuln <= 0f) Health.Invulnerable = false;
        }

        // ---------------- Melee ----------------

        private void UpdateMelee(float dt, Quaternion camYaw)
        {
            if (dashing) return;

            bool canChain = meleePhase == MeleePhase.None || (meleePhase == MeleePhase.Recovery && comboIndex < 2);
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
            float side = comboIndex == 1 ? -6f : 6f;
            Vector3 center = transform.position + transform.forward * meleeReach + transform.right * side + Vector3.up * meleeHeight;
            float damage = meleeDamage * (comboIndex >= 2 ? finisherMultiplier : 1f);

            HitSet.Clear();
            bool hitSomething = false;
            int n = Physics.OverlapSphereNonAlloc(center, meleeRadius, OverlapBuffer, CombatLayers.KaijuMask, QueryTriggerInteraction.Collide);
            for (int i = 0; i < n; i++)
            {
                var c = OverlapBuffer[i];
                if (!c) continue;
                var target = c.GetComponentInParent<IDamageable>();
                if (target == null || !HitSet.Add(target)) continue;
                if (target is Health h && !h.IsHostileTo(Team.Player)) continue;
                var hitPoint = c.ClosestPoint(center);
                target.ApplyDamage(damage, hitPoint);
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
                int destroyed = DestructionUtility.Explode(center, meleeRadius * 0.7f, meleeBuildingDamage * (comboIndex >= 2 ? finisherMultiplier : 1f),
                    12f, CombatLayers.WorldMask);
                if (destroyed > 0)
                {
                    if (!hitSomething) CombatFX.Play(CombatFX.Sfx.Crumble, center, 0.7f, Random.Range(0.9f, 1.1f));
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
            if (Physics.Raycast(origin, fwd, out var hit, shotRange, CombatLayers.PlayerAttackMask, QueryTriggerInteraction.Ignore))
                return hit.point;
            return origin + fwd * shotRange;
        }

        private void Fire()
        {
            Vector3 from = muzzle ? muzzle.position : transform.position + Vector3.up * 45f;
            Vector3 dir = aimPoint - from;
            if (dir.sqrMagnitude < 1f || Vector3.Dot(dir, transform.forward) < 0f)
            {
                var cam = ActiveCamera;
                dir = cam ? cam.transform.forward : transform.forward;
            }
            dir.Normalize();
            Vector3 target = Vector3.Dot(aimPoint - from, dir) > 1f ? aimPoint : from + dir * shotRange;

            // Real pooled round from the gun-arm muzzle; damage is applied where it actually hits (RobotProjectiles).
            RobotProjectiles.Fire(from, target, dir, projectileSpeed, shotDamage, shotBuildingDamage, shotRange, tracerColor);

            // Muzzle flash + a few sparks + a small smoke puff.
            CombatFX.Flash(from + dir * 1.5f, new Color(1f, 0.75f, 0.4f), 5f, 28f, 0.05f);
            CombatFX.Sparks(from + dir * 2f, new Color(1f, 0.8f, 0.45f), 3, 25f);
            DebrisManager.Instance.EmitDust(from + dir * 4f, 0.8f, 1);
            CombatFX.Play(CombatFX.Sfx.Shot, from, 0.35f, Random.Range(0.95f, 1.1f));
            if (rig) rig.Recoil();
            ThirdPersonCamera.Shake(0.25f, 0.06f);
        }

        // ---------------- Knockback ----------------

        /// <summary>
        /// Throws the robot (e.g. kaiju body slam): <paramref name="velocity"/> in m/s (its y lifts the robot), player
        /// control disabled for at least <paramref name="stunSeconds"/> and until it lands. Attacks/dash are cancelled.
        /// Thrown into a building fast enough, it damages the building at the contact (once per building per knockback)
        /// and takes a little damage itself. Afterwards: knockbackRecoveryInvuln seconds of invulnerability.
        /// </summary>
        public void ApplyKnockback(Vector3 velocity, float stunSeconds)
        {
            if (!cc) return;
            // Dash i-frames dodge it; recovery invulnerability prevents chain knockbacks.
            if (!dead && Health.Invulnerable) return;
            knockedBack = true;
            knockVel = new Vector3(velocity.x, 0f, velocity.z);
            verticalVelocity = Mathf.Max(verticalVelocity, velocity.y);
            knockTimer = Mathf.Max(0.2f, stunSeconds);
            knockAge = 0f;
            knockHits.Clear();
            horizontalVelocity = Vector3.zero;
            slideTimer = 0f;
            if (dashing)
            {
                dashing = false;
                dashCooldownTimer = dashCooldown;
            }
            meleePhase = MeleePhase.None;
            meleeBufferTimer = 0f;
            aimHoldTimer = 0f;
            if (rig)
            {
                rig.ClearAim();
                var flat = knockVel.sqrMagnitude > 1e-3f ? knockVel.normalized : -transform.forward;
                rig.KnockbackHit(transform.position + Vector3.up * 30f - flat * 20f); // hit from where it came
            }
        }

        private void UpdateKnockback(float dt)
        {
            knockAge += dt;
            knockTimer -= dt;

            // Drag (air / sliding) + extra ground friction; gravity on the vertical part.
            knockVel *= Mathf.Exp(-knockbackDamping * dt);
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
                    KnockbackImpact();
                    break;
                }
            }
            ClampAboveGround();
            if (rig) rig.SetLocomotion(0f, cc.isGrounded, false); // slide in the hit pose, not a run cycle

            bool landed = cc.isGrounded && knockVel.magnitude < 6f;
            if ((knockTimer <= 0f && landed) || knockAge > knockTimer + 3f || (dead && knockVel.magnitude < 2f))
                EndKnockback();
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
                float dmg = knockbackImpactDamage * into;
                DestructionUtility.Explode(p, 7f + into * 0.08f, dmg, 10f, CombatLayers.WorldMask, knockHits);
                var dm = DebrisManager.Instance;
                dm.EmitDust(p + n * 3f, 6f, 14);
                dm.EmitChips(p, Vector3.one * 4f, 14);
                dm.EmitChunks(new Bounds(p, Vector3.one * 8f), n * 6f, 6f, 6);
                CombatFX.Play(CombatFX.Sfx.Heavy, p, 1f, Random.Range(0.85f, 1f));
                CombatFX.Play(CombatFX.Sfx.Crumble, p, 0.9f, Random.Range(0.9f, 1.05f));
                CombatFX.Flash(p, new Color(1f, 0.8f, 0.6f), 4f, 40f, 0.1f);
                ThirdPersonCamera.Shake(Mathf.Clamp(into * 0.035f, 0.8f, 2.2f), 0.35f);
                if (!dead) Health.ApplyDamage(into * knockbackSelfDamage, p);
            }
            // The wall absorbs most of the throw: slide along it a little, small bounce off it.
            knockVel = Vector3.ProjectOnPlane(knockVel, n) * 0.3f + n * Mathf.Min(6f, into * 0.1f);
        }

        private void EndKnockback()
        {
            knockedBack = false;
            horizontalVelocity = Vector3.ClampMagnitude(knockVel, moveSpeed);
            knockVel = Vector3.zero;
            ClampAboveGround();
            if (!dead)
            {
                postKnockInvuln = knockbackRecoveryInvuln;
                Health.Invulnerable = true; // anti chain-hit; cleared in Update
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
            dashing = false;
            meleePhase = MeleePhase.None;
            aimHoldTimer = 0f;
            Health.Invulnerable = false;
            if (rig)
            {
                rig.ClearAim();
                rig.Collapse();
            }
            ThirdPersonCamera.Shake(2.5f, 0.5f);
        }
    }
}
