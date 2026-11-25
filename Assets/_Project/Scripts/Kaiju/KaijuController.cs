using System.Collections;
using System.Collections.Generic;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Kaiju
{
    public enum KaijuState { Idle, Chase, ClawWindup, Claw, TailWindup, TailSwing, BeamCharge, BeamLock, BeamFire, Smash, Recover, Stagger, RamWindup, Ram, Dead }

    /// <summary>
    /// Enemy kaiju AI: Idle -> Chase -> telegraphed attack (claw / tail / beam / smash) -> Recover -> Chase.
    /// Every attack has a readable windup so the player can dash (i-frames via Health.Invulnerable) or take cover.
    /// Player damage is applied once per melee swing; city damage goes through DestructionUtility (never hits the kaiju).
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [RequireComponent(typeof(Health))]
    public class KaijuController : MonoBehaviour
    {
        public static KaijuController Instance { get; private set; }

        [Header("Refs (assigned by KaijuFactory)")]
        public KaijuRig rig;
        public KaijuBeam beam;

        [Header("Movement")]
        public float walkSpeed = 14f;
        public float turnSpeed = 55f;       // deg/s
        public float gravity = 30f;
        public float aggroRange = 1500f;
        public float stopDistance = 32f;

        [Header("Buildings in the way (only when actually blocked)")]
        [Tooltip("Body push damage while the capsule is pressed against a building (not when merely walking past).")]
        public float ploughInterval = 0.6f;
        public float ploughDamage = 60f;
        public float ploughRadius = 8f;
        [Tooltip("Blocked by a building this long -> attack it (claw or smash) to open the way.")]
        public float stuckTime = 1.2f;
        public float obstacleCooldown = 2.5f;
        public float smashDamage = 1800f;
        public float smashRadius = 18f;

        [Header("Body slam (ram)")]
        [Tooltip("Start range: the charge covers ~ramSpeed x (ramDuration - 0.2) m (~80 m) plus ~28 m of hit reach.")]
        public float ramMinRange = 60f;
        public float ramMaxRange = 110f;
        public float ramCooldown = 10f;
        public float ramWindup = 0.9f;
        public float ramDuration = 1.6f;
        public float ramSpeed = 60f;
        public float ramDamage = 180f;
        public float ramKnockback = 70f;
        public float ramLift = 16f;
        public float ramBuildingDamage = 900f;
        [Tooltip("Recovery after a ram that hit nothing (opening for the player).")]
        public float ramMissRecover = 1.8f;

        [Header("Claw")]
        public float clawRange = 45f;
        public float clawWindup = 0.6f;
        public float clawActive = 0.3f;
        public float clawDamage = 120f;
        public float clawReach = 26f;
        public float clawRadius = 19f;
        public float clawBuildingDamage = 700f;

        [Header("Tail")]
        public float tailRange = 60f;
        public float tailWindup = 0.7f;
        public float tailSwingTime = 1.0f;
        public float tailDamage = 150f;
        public float tailHitRadius = 9f;
        public float tailBuildingDamage = 450f;
        public float tailCooldown = 3f;
        [Range(0f, 1f)] public float tailRandomChance = 0.3f;

        [Header("Beam")]
        public float beamMinRange = 70f;
        public float beamLosMinRange = 35f;
        public float beamCooldown = 8f;
        [Tooltip("Charge time: the kaiju stops, opens its mouth and an energy orb grows in front of it (no aim laser).")]
        public float beamCharge = 1.5f;
        [Tooltip("Unused since the orb charge replaced the aim-laser lock phase (kept for serialized data).")]
        public float beamLock = 0.3f;
        public float beamDuration = 2f;
        [Tooltip("Orb diameter (m) at full charge.")]
        public float beamOrbSize = 10f;
        [Tooltip("Head may twist this far from the body's facing; beyond it the body turns (slowly) in place.")]
        public float beamHeadYawLimit = 50f;
        public float beamBodyTurnSpeed = 25f;
        public float beamLength = 500f;
        public float beamRadius = 4f;
        public float beamTick = 0.1f;
        [Tooltip("Damage per tick to city pieces/sections (FireBeam).")]
        public float beamWorldDamage = 70f;
        [Tooltip("Multiplier on beam damage to section-based buildings (destructible pieces are unaffected). " +
                 "A full beam is 25 ticks x 70 = 1750 at full power; x0.2 = ~350, so one beam weakens a 400-900 HP section " +
                 "and only repeated beams break through it.")]
        public float beamSectionDamageScale = 0.2f;
        public float beamPenetration = 1.5f;
        public float beamDetachBelowPower = 0.8f;
        [Tooltip("Damage per second to the player while fully exposed (~300 over the whole beam).")]
        public float beamPlayerDps = 120f;
        [Tooltip("Optional side-to-side sweep of the beam (deg). 0 = pure tracking.")]
        public float beamSweepDeg = 0f;
        [Tooltip("How fast the beam (and head) turns toward the robot, during the charge and while firing. " +
                 "A dash moves the robot faster than this sideways, so it can escape the beam.")]
        [Range(25f, 35f)] public float beamTrackDegPerSec = 30f;

        [Header("Recovery / reactions")]
        public float recoverMin = 0.6f;
        public float recoverMax = 1.2f;
        public float staggerThreshold = 300f;
        public float staggerTime = 0.45f;

        public KaijuState State { get; private set; } = KaijuState.Idle;
        public string StateName => State.ToString();
        public Health Health { get; private set; }
        public Health Target { get; private set; }
        public bool IsDead => State == KaijuState.Dead;
        public bool IsBeamActive => State == KaijuState.BeamCharge || State == KaijuState.BeamLock || State == KaijuState.BeamFire;
        /// <summary>Beam cooldown remaining in seconds (HUD).</summary>
        public float BeamCooldownRemaining => Mathf.Max(0f, nextBeamTime - Time.time);

        private CharacterController cc;
        private float verticalVel;
        private Vector3 extraMove;
        private float nextBeamTime, nextTailTime, nextPloughTime, nextTargetSearch, nextLosCheck;
        private bool cachedLos;
        private float stuckTimer;
        private float staggerAccum, staggerDecayTime;
        private Collider[] targetColliders;
        private Health cachedFor;
        private readonly HashSet<Health> swingHits = new HashSet<Health>();
        // One set per attack: a building / piece is damaged at most once by one swing, spin, smash or ram.
        private readonly HashSet<CowMeat.City.IDamageable> cityHits = new HashSet<CowMeat.City.IDamageable>();
        private float nextRamTime, nextObstacleTime;
        // Last sideways contact of the capsule with a building (OnControllerColliderHit).
        private float blockedTime = -10f;
        private Vector3 blockedPoint;

        /// <summary>The capsule is pressed against an intact building right now (not just near one).</summary>
        private bool BlockedByBuilding => Time.time - blockedTime < 0.15f;

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            if (hit.normal.y > 0.5f || !hit.collider) return; // ground / roofs
            var piece = hit.collider.GetComponent<DestructiblePiece>();
            bool building = piece ? piece.IsIntact : hit.collider.GetComponentInParent<CowMeat.City.Building>() != null;
            if (!building) return;
            blockedTime = Time.time;
            blockedPoint = hit.point;
        }
        private static readonly Collider[] Buf = new Collider[64];
        private static readonly RaycastHit[] CastBuf = new RaycastHit[32];

        private Transform Mouth => rig && rig.mouth ? rig.mouth : transform;

        // ------------------------------------------------------------------ lifecycle

        private void Awake()
        {
            cc = GetComponent<CharacterController>();
            Health = GetComponent<Health>();
            if (!rig) rig = GetComponent<KaijuRig>();
            if (!beam) beam = GetComponentInChildren<KaijuBeam>(true);
            // Loose debris never blocks the kaiju (Collider.excludeLayers, Unity 2022.2+).
            cc.excludeLayers = 1 << CombatLayers.Debris;
            nextBeamTime = Time.time + 4f;
            nextRamTime = Time.time + 6f;
        }

        private void OnEnable()
        {
            Instance = this;
            if (Health == null) Health = GetComponent<Health>();
            Health.Damaged += OnDamaged;
            Health.Died += OnDied;
        }

        private void OnDisable()
        {
            if (Instance == this) Instance = null;
            if (Health != null)
            {
                Health.Damaged -= OnDamaged;
                Health.Died -= OnDied;
            }
        }

        private void Update()
        {
            if (State == KaijuState.Dead) return;
            float dt = Time.deltaTime;

            if (Time.time >= nextTargetSearch || (Target && Target.IsDead))
            {
                nextTargetSearch = Time.time + 0.5f;
                Target = Health.Find(Team.Player);
            }
            if (Time.time > staggerDecayTime) staggerAccum = 0f;

            Vector3 horizontal = extraMove;
            if (State == KaijuState.Idle || State == KaijuState.Chase) horizontal += UpdateChase(dt);

            if (cc.enabled)
            {
                if (cc.isGrounded && verticalVel < 0f) verticalVel = -2f;
                else verticalVel -= gravity * dt;
                var before = transform.position;
                cc.Move((horizontal + Vector3.up * verticalVel) * dt);
                UpdateStuck(horizontal, before, dt);
            }
            if (rig) rig.walk = State == KaijuState.Chase ? Mathf.Clamp01(new Vector3(cc.velocity.x, 0f, cc.velocity.z).magnitude / Mathf.Max(0.01f, walkSpeed) + 0.1f) : 0f;
        }

        // ------------------------------------------------------------------ chase + decision

        private Vector3 UpdateChase(float dt)
        {
            if (!HasTarget() || FlatDistance() > aggroRange)
            {
                State = KaijuState.Idle;
                return Vector3.zero;
            }
            State = KaijuState.Chase;

            Vector3 to = Flat(Target.transform.position - transform.position);
            float dist = to.magnitude;
            float angle = Vector3.Angle(transform.forward, to);
            TurnToward(to, turnSpeed, dt);

            // --- attack choice
            bool beamReady = Time.time >= nextBeamTime;
            bool tailReady = Time.time >= nextTailTime;
            if (dist < clawRange && angle < 45f)
            {
                if (tailReady && Random.value < tailRandomChance) { StartAttack(TailRoutine()); return Vector3.zero; }
                StartAttack(ClawRoutine());
                return Vector3.zero;
            }
            if (dist < tailRange && angle > 70f && tailReady) { StartAttack(TailRoutine()); return Vector3.zero; }
            if (beamReady && angle < 50f && (dist > beamMinRange || (dist > beamLosMinRange && HasLineOfSight())))
            {
                StartAttack(BeamRoutine());
                return Vector3.zero;
            }
            if (Time.time >= nextRamTime && dist > ramMinRange && dist < ramMaxRange && angle < 20f && RamPathClear())
            {
                StartAttack(RamRoutine());
                return Vector3.zero;
            }

            // --- move: walk forward while roughly facing the target. Buildings block the capsule; only while actually
            // pressed against one does the body push damage it (weakly). Staying blocked -> obstacle attack (UpdateStuck).
            if (dist <= stopDistance || angle > 75f) return Vector3.zero;
            float speed = walkSpeed * Mathf.Clamp01(1.2f - angle / 75f);
            if (BlockedByBuilding && Time.time >= nextPloughTime)
            {
                nextPloughTime = Time.time + ploughInterval;
                Plough();
            }
            return transform.forward * speed;
        }

        private void StartAttack(IEnumerator routine)
        {
            stuckTimer = 0f;
            StartCoroutine(routine);
        }

        private void UpdateStuck(Vector3 wanted, Vector3 before, float dt)
        {
            if (State != KaijuState.Chase || wanted.sqrMagnitude < 1f) { stuckTimer = 0f; return; }
            float moved = Flat(transform.position - before).magnitude;
            // Only a real building contact counts (not the robot, not slowing down to turn).
            if (BlockedByBuilding && moved < wanted.magnitude * dt * 0.5f) stuckTimer += dt;
            else stuckTimer = Mathf.Max(0f, stuckTimer - dt * 2f);
            if (stuckTimer >= stuckTime && Time.time >= nextObstacleTime)
            {
                stuckTimer = 0f;
                nextObstacleTime = Time.time + obstacleCooldown;
                StartAttack(ObstacleRoutine(blockedPoint));
            }
        }

        /// <summary>Weak body push at the contact point while pressed against a building (one blast, small radius).</summary>
        private void Plough()
        {
            DestructionUtility.Explode(blockedPoint + Vector3.up * 8f, ploughRadius, ploughDamage, 4f, CombatLayers.WorldMask);
        }

        /// <summary>Blocked by a building: face the wall, then claw (high wall) or smash (default) it to open the way.</summary>
        private IEnumerator ObstacleRoutine(Vector3 wallPoint)
        {
            State = KaijuState.Recover; // brief turn toward the obstacle
            float t = 0f;
            var to = Flat(wallPoint - transform.position);
            while (t < 0.35f && Vector3.Angle(transform.forward, to) > 8f)
            {
                t += Time.deltaTime;
                TurnToward(to, turnSpeed * 2f, Time.deltaTime);
                yield return null;
            }
            if (Random.value < 0.4f) yield return ClawRoutine();
            else yield return SmashRoutine();
        }

        // ------------------------------------------------------------------ attacks

        private IEnumerator ClawRoutine()
        {
            State = KaijuState.ClawWindup;
            rig.armSide = Random.value < 0.5f ? -1f : 1f;
            float t = 0f;
            while (t < clawWindup)
            {
                t += Time.deltaTime;
                rig.armRaise = Mathf.SmoothStep(0f, 1f, t / clawWindup);
                rig.redFlash = 0.5f + 0.5f * Mathf.Sin(t * 30f);
                if (t < clawWindup - 0.15f && HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed * 1.3f, Time.deltaTime);
                yield return null;
            }

            State = KaijuState.Claw;
            rig.redFlash = 0f;
            rig.armStrike = 1f;
            swingHits.Clear();
            cityHits.Clear();
            bool cityHit = false;
            t = 0f;
            while (t < clawActive)
            {
                t += Time.deltaTime;
                var f = transform.forward;
                var a = transform.position + f * clawReach + Vector3.up * 6f;
                var b = transform.position + f * clawReach + Vector3.up * 46f;
                HitPlayerCapsule(a, b, clawRadius, clawDamage);
                if (!cityHit && t >= clawActive * 0.4f)
                {
                    cityHit = true;
                    // Hit frame of attack1 (time-aligned by KaijuRig): the arm's sweep in front, wall facing it.
                    DestructionUtility.Explode(transform.position + f * clawReach + Vector3.up * 30f, 14f, clawBuildingDamage, 12f, CombatLayers.WorldMask, cityHits);
                    DestructionUtility.Explode(transform.position + f * clawReach + Vector3.up * 12f, 12f, clawBuildingDamage, 12f, CombatLayers.WorldMask, cityHits);
                }
                yield return null;
            }
            rig.armRaise = 0f;
            rig.armStrike = 0f;
            yield return Recover();
        }

        private IEnumerator TailRoutine()
        {
            State = KaijuState.TailWindup;
            nextTailTime = Time.time + tailCooldown;
            float dir = 1f;
            if (HasTarget())
            {
                var to = Flat(Target.transform.position - transform.position);
                dir = Vector3.SignedAngle(transform.forward, to, Vector3.up) >= 0f ? 1f : -1f;
            }

            // Coil: body twists away, tail drawn to the side, slight crouch glow.
            // With the imported model the spin is in the attack2 clip itself: the root must not turn as well.
            bool clipSpins = rig && rig.animator;
            const float coilAngle = 30f;
            float t = 0f, prev = 0f;
            while (t < tailWindup)
            {
                t += Time.deltaTime;
                float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / tailWindup));
                if (!clipSpins) transform.Rotate(0f, -dir * coilAngle * (u - prev), 0f, Space.World);
                prev = u;
                rig.tailCoil = dir * 0.9f * u;
                rig.redFlash = 0.35f * (0.5f + 0.5f * Mathf.Sin(t * 25f));
                yield return null;
            }

            // Swing: full spin (net 360 incl. coil) so the tail sweeps all around; tail trails the spin.
            State = KaijuState.TailSwing;
            rig.redFlash = 0f;
            rig.tailLift = 1f;
            rig.tailCoil = -dir;
            swingHits.Clear();
            cityHits.Clear();
            float total = 360f + coilAngle;
            t = 0f;
            prev = 0f;
            float nextCity = 0f;
            while (t < tailSwingTime)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / tailSwingTime);
                u = u * u * (3f - 2f * u);
                if (!clipSpins) transform.Rotate(0f, dir * total * (u - prev), 0f, Space.World);
                prev = u;

                var segs = rig.tail;
                if (segs != null)
                {
                    for (int i = 1; i < segs.Length; i++)
                        if (segs[i]) HitPlayerSphere(segs[i].position, tailHitRadius + (segs.Length - i) * 0.5f, tailDamage);
                    if (t >= nextCity)
                    {
                        nextCity = t + 0.1f;
                        var tip = segs[segs.Length - 1];
                        var mid = segs[segs.Length / 2];
                        // Along the animated tail's path; each building / piece once per swing.
                        if (tip) DestructionUtility.Explode(tip.position, 10f, tailBuildingDamage, 14f, CombatLayers.WorldMask, cityHits);
                        if (mid) DestructionUtility.Explode(mid.position, 9f, tailBuildingDamage, 14f, CombatLayers.WorldMask, cityHits);
                    }
                }
                yield return null;
            }
            rig.tailLift = 0f;
            rig.tailCoil = 0f;
            yield return Recover();
        }

        private IEnumerator BeamRoutine()
        {
            State = KaijuState.BeamCharge;
            nextBeamTime = float.MaxValue; // set properly when the beam ends
            beam.HideAim(); // no aim laser / path preview: the growing orb and its light are the telegraph
            beam.BeginCharge(Mouth.position);
            Vector3 tracked = HasTarget() ? (TargetPoint() - Mouth.position).normalized : transform.forward;
            const float orbOffset = 4f; // orb centre in front of the mouth

            // --- charge: stop, turn body + head to the robot, jaw opens wide, orb grows and throbs, energy gathers.
            // The aim already tracks at the limited speed, so a robot moving at the end is not hit instantly.
            float t = 0f;
            while (t < beamCharge)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / beamCharge);
                float pulse = 0.5f + 0.5f * Mathf.Sin(t * Mathf.Lerp(8f, 34f, u));
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed, Time.deltaTime);
                tracked = TrackTarget(tracked, Time.deltaTime);
                rig.aimDir = tracked;
                rig.aimWeight = 1f;
                rig.spineGlow = Mathf.Lerp(0.15f, 1f, u) * Mathf.Lerp(0.5f, 1f, pulse);
                rig.beamRear = 0.25f * Mathf.Clamp01(u * 3f);
                rig.jawOpen = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u * 1.6f));
                var orbPos = Mouth.position + tracked * orbOffset;
                beam.ShowOrb(orbPos, Mathf.Lerp(1.5f, beamOrbSize, u * u) * (0.9f + 0.2f * pulse), u, pulse, u > 0.85f);
                beam.SetMouthGlow(orbPos, u * (0.6f + 0.4f * pulse));
                beam.ChargeFx(orbPos, u);
                yield return null;
            }

            // --- fire: the beam leaves the orb at the mouth and keeps tracking the robot at beamTrackDegPerSec
            // (head + upper body turn; the body stays planted unless the head would twist past its limit).
            State = KaijuState.BeamFire;
            beam.BeginFire(Mouth.position);
            float nextTick = 0f;
            float lastDist = beamLength;
            bool impactVisible = false;
            t = 0f;
            while (t < beamDuration)
            {
                t += Time.deltaTime;
                tracked = TrackTarget(tracked, Time.deltaTime);
                float sweep = beamSweepDeg != 0f ? Mathf.Sin(t / beamDuration * Mathf.PI * 2f) * beamSweepDeg : 0f;
                Vector3 dir = (Quaternion.AngleAxis(sweep, Vector3.up) * tracked).normalized; // casts require a unit direction
                rig.aimDir = dir;
                rig.aimWeight = 1f;
                if (Mathf.Abs(Vector3.SignedAngle(Flat(transform.forward), Flat(dir), Vector3.up)) > beamHeadYawLimit)
                    TurnToward(Flat(dir), beamBodyTurnSpeed, Time.deltaTime);

                rig.spineGlow = 0.85f + 0.15f * Mathf.Sin(t * 40f);
                rig.jawOpen = 1f;
                rig.beamRear = 0.1f;

                var origin = Mouth.position;
                beam.ShowOrb(origin + dir * orbOffset, beamOrbSize * (0.65f + 0.1f * Mathf.Sin(t * 50f)), 1f, 1f, false);
                if (t >= nextTick)
                {
                    nextTick = t + beamTick;
                    var r = DestructionUtility.FireBeam(origin, dir, beamLength, beamRadius, beamWorldDamage, beamPenetration,
                                                        CombatLayers.WorldMask, beamDetachBelowPower, beamSectionDamageScale);
                    lastDist = Vector3.Distance(origin, r.end);
                    impactVisible = r.stopped;
                    // The robot is not in the world mask: if it stands in front of the world hit, the beam ends on it.
                    float robotDist = BeamHitPlayer(origin, dir, lastDist, beamPlayerDps * beamTick);
                    if (robotDist >= 0f && robotDist < lastDist)
                    {
                        lastDist = robotDist;
                        impactVisible = true;
                    }
                }
                beam.ShowBeam(origin, origin + dir * lastDist, impactVisible);
                yield return null;
            }
            EndBeam();
            yield return Recover();
        }

        private void EndBeam()
        {
            if (beam) beam.HideAll();
            if (rig)
            {
                rig.spineGlow = 0f;
                rig.jawOpen = 0f;
                rig.beamRear = 0f;
                rig.aimWeight = 0f; // head eases back to the animation
            }
            nextBeamTime = Time.time + beamCooldown;
        }

        /// <summary>Turns the beam direction toward the robot's chest at most beamTrackDegPerSec (no instant snapping).</summary>
        private Vector3 TrackTarget(Vector3 current, float dt)
        {
            if (!HasTarget()) return current;
            var want = (TargetPoint() - Mouth.position).normalized;
            return Vector3.RotateTowards(current, want, beamTrackDegPerSec * Mathf.Deg2Rad * dt, 0f).normalized;
        }

        /// <summary>Stuck against a building: telegraphed double-arm smash that clears the way (city only).</summary>
        private IEnumerator SmashRoutine()
        {
            State = KaijuState.Smash;
            rig.armSide = Random.value < 0.5f ? -1f : 1f;
            float t = 0f;
            while (t < 0.45f)
            {
                t += Time.deltaTime;
                rig.armRaise = t / 0.45f;
                yield return null;
            }
            rig.armStrike = 1f;
            swingHits.Clear();
            cityHits.Clear();
            var f = transform.forward;
            var p = transform.position;
            foreach (float h in new[] { 8f, 24f, 40f })
                DestructionUtility.Explode(p + f * 18f + Vector3.up * h, smashRadius, smashDamage, 10f, CombatLayers.WorldMask, cityHits);
            CombatFX.Play(CombatFX.Sfx.Heavy, p + f * 18f + Vector3.up * 20f, 1f, 0.8f);
            CowMeat.Player.ThirdPersonCamera.Shake(1.5f, 0.3f);
            HitPlayerCapsule(p + f * 18f + Vector3.up * 6f, p + f * 18f + Vector3.up * 40f, smashRadius, clawDamage);
            yield return new WaitForSeconds(0.25f);
            rig.armRaise = 0f;
            rig.armStrike = 0f;
            yield return Recover(0.3f, 0.5f);
        }

        /// <summary>
        /// Body slam: telegraphed crouch (red flash, head lowered, small step back), then a straight charge along the
        /// locked direction (CharacterController, so buildings stop it). Robot hit -> damage + knockback (dash i-frames
        /// avoid it). Wall hit -> stops, impact damage to that building, recoil. Miss -> long recovery (opening).
        /// </summary>
        private IEnumerator RamRoutine()
        {
            State = KaijuState.RamWindup;
            nextRamTime = Time.time + ramCooldown;
            CombatFX.Play(CombatFX.Sfx.Heavy, transform.position + Vector3.up * 30f, 0.8f, 0.6f);
            float t = 0f;
            while (t < ramWindup)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / ramWindup);
                rig.redFlash = 0.6f + 0.4f * Mathf.Sin(t * 28f);
                rig.beamRear = -0.7f * u; // negative rear = head and torso lowered forward
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed * 1.5f, Time.deltaTime);
                extraMove = -transform.forward * 5f * (1f - u);
                yield return null;
            }
            rig.redFlash = 0f;

            State = KaijuState.Ram;
            var dir = Flat(transform.forward).normalized;
            swingHits.Clear();
            cityHits.Clear();
            bool hitRobot = false, hitWall = false;
            t = 0f;
            while (t < ramDuration)
            {
                t += Time.deltaTime;
                float speed = ramSpeed * Mathf.Clamp01(t / 0.2f) * Mathf.Clamp01((ramDuration - t) / 0.25f);
                extraMove = dir * speed; // moved by Update's cc.Move: collides with buildings

                var front = transform.position + dir * 14f;
                int n = Physics.OverlapCapsuleNonAlloc(front + Vector3.up * 6f, front + Vector3.up * 40f, 14f, Buf, CombatLayers.PlayerMask, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n && !hitRobot; i++)
                {
                    var h = Buf[i].GetComponentInParent<Health>();
                    if (h == null || !h.IsHostileTo(Team.Kaiju) || h.Invulnerable || swingHits.Contains(h)) continue;
                    swingHits.Add(h);
                    hitRobot = true;
                    var point = Buf[i].ClosestPoint(front + Vector3.up * 25f);
                    h.ApplyDamage(ramDamage, point);
                    CombatFX.Hit(point, new Color(1f, 0.4f, 0.15f), 2f, CombatFX.Sfx.Heavy);
                    CombatFX.HitStop(0.08f);
                    CowMeat.Player.ThirdPersonCamera.Shake(2.2f, 0.4f);
                    var robot = h.GetComponent<CowMeat.Player.PlayerRobotController>();
                    if (robot) robot.ApplyKnockback(dir * ramKnockback + Vector3.up * ramLift, 0.9f);
                }
                if (hitRobot) break;
                if (t > 0.15f && BlockedByBuilding) { hitWall = true; break; }
                yield return null;
            }
            extraMove = Vector3.zero;
            rig.beamRear = 0f;

            if (hitWall)
            {
                var p = blockedPoint;
                DestructionUtility.Explode(p + Vector3.up * 10f, 16f, ramBuildingDamage, 14f, CombatLayers.WorldMask, cityHits);
                DestructionUtility.Explode(p + Vector3.up * 30f, 14f, ramBuildingDamage * 0.6f, 14f, CombatLayers.WorldMask, cityHits);
                DebrisManager.Instance.EmitCloud(p + Vector3.up * 10f, 12f, 6, 6f);
                CombatFX.Play(CombatFX.Sfx.Crash, p, 1f, 0.9f);
                CowMeat.Player.ThirdPersonCamera.Shake(1.6f, 0.35f);
                yield return StaggerRoutine(); // recoil from the wall (ends in Chase)
                yield break;
            }
            if (hitRobot) yield return Recover(0.6f, 0.9f);
            else yield return Recover(ramMissRecover, ramMissRecover + 0.4f);
        }

        /// <summary>Ground-level path to the target free of buildings (a ram would otherwise just hit the wall).</summary>
        private bool RamPathClear()
        {
            if (!HasTarget()) return false;
            var from = transform.position + Vector3.up * 20f;
            var to = Flat(Target.transform.position - transform.position);
            return !Physics.SphereCast(from, 12f, to.normalized, out _, Mathf.Max(0f, to.magnitude - 15f), CombatLayers.WorldMask & ~(1 << CombatLayers.Ground),
                                       QueryTriggerInteraction.Ignore);
        }

        private IEnumerator Recover() => Recover(recoverMin, recoverMax);

        private IEnumerator Recover(float min, float max)
        {
            State = KaijuState.Recover;
            if (rig) rig.redFlash = 0f;
            yield return new WaitForSeconds(Random.Range(min, max));
            State = KaijuState.Chase;
        }

        private IEnumerator StaggerRoutine()
        {
            State = KaijuState.Stagger;
            float t = 0f;
            while (t < staggerTime)
            {
                t += Time.deltaTime;
                extraMove = -transform.forward * 8f * (1f - t / staggerTime);
                yield return null;
            }
            extraMove = Vector3.zero;
            State = KaijuState.Chase;
        }

        // ------------------------------------------------------------------ player hit helpers

        private void TryHit(Collider c, float damage, Vector3 from)
        {
            var h = c.GetComponentInParent<Health>();
            if (h == null || !h.IsHostileTo(Team.Kaiju) || h.Invulnerable || swingHits.Contains(h)) return;
            swingHits.Add(h); // only after a real hit: dodging (i-frames) during the window does not consume the swing
            var point = c.ClosestPoint(from);
            h.ApplyDamage(damage, point);
            CombatFX.Hit(point, new Color(1f, 0.35f, 0.15f), 1.5f, CombatFX.Sfx.Heavy);
            CombatFX.HitStop(0.06f);
        }

        private void HitPlayerSphere(Vector3 center, float radius, float damage)
        {
            int n = Physics.OverlapSphereNonAlloc(center, radius, Buf, CombatLayers.KaijuAttackMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++) TryHit(Buf[i], damage, center);
        }

        private void HitPlayerCapsule(Vector3 a, Vector3 b, float radius, float damage)
        {
            int n = Physics.OverlapCapsuleNonAlloc(a, b, radius, Buf, CombatLayers.KaijuAttackMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++) TryHit(Buf[i], damage, (a + b) * 0.5f);
        }

        /// <summary>
        /// Beam exposure: the player only takes damage if it is in front of where the beam stopped (cover works).
        /// Returns the distance along the beam where it meets the player (the visual beam ends there), or -1 if not hit.
        /// </summary>
        private float BeamHitPlayer(Vector3 origin, Vector3 dir, float dist, float damage)
        {
            int n = Physics.SphereCastNonAlloc(origin, beamRadius + 1f, dir, CastBuf, dist, CombatLayers.PlayerMask, QueryTriggerInteraction.Ignore);
            Health hit = null;
            Vector3 point = origin;
            float hitDist = float.MaxValue;
            for (int i = 0; i < n; i++) // results are unordered: take the nearest hostile hit
            {
                var h = CastBuf[i].collider.GetComponentInParent<Health>();
                if (h == null || !h.IsHostileTo(Team.Kaiju) || CastBuf[i].distance >= hitDist) continue;
                hit = h;
                hitDist = CastBuf[i].distance;
                // distance 0 = the cast started inside the collider: the beam ends right at the mouth
                point = hitDist > 0f ? CastBuf[i].point : origin;
            }
            if (hit == null) return -1f;
            hit.ApplyDamage(damage, point); // ignored during dash i-frames, but the beam still visibly hits the robot
            return Mathf.Max(hitDist, 1f);
        }

        // ------------------------------------------------------------------ health reactions

        private void OnDamaged(float amount, Vector3 point)
        {
            if (State == KaijuState.Dead) return;
            if (rig) rig.Hit(amount / 150f);
            staggerAccum += amount;
            staggerDecayTime = Time.time + 1.5f;
            if (staggerAccum >= staggerThreshold && (State == KaijuState.Chase || State == KaijuState.Idle || State == KaijuState.Recover))
            {
                staggerAccum = 0f;
                StopAllCoroutines();
                StartCoroutine(StaggerRoutine());
            }
        }

        private void OnDied(Health h)
        {
            StopAllCoroutines();
            if (beam) beam.HideAll();
            extraMove = Vector3.zero;
            State = KaijuState.Dead;
            if (rig)
            {
                rig.dead = true;
                rig.walk = rig.armRaise = rig.armStrike = rig.spineGlow = rig.redFlash = rig.tailLift = rig.tailCoil = rig.beamRear = 0f;
                rig.aimWeight = 0f;
                rig.jawOpen = 0.6f;
            }
            StartCoroutine(CollapseRoutine());
        }

        /// <summary>Procedural topple around the feet (root pivot), sideways-forward, crushing the city where it lands.</summary>
        private IEnumerator CollapseRoutine()
        {
            cc.enabled = false;
            var startRot = transform.rotation;
            var startPos = transform.position;
            if (rig && rig.animator)
            {
                // The die clip does the fall (head ends ~3.5 model units behind the feet): only crush where it lands.
                yield return new WaitForSeconds(2.6f);
                for (int i = 1; i <= 5; i++)
                    DestructionUtility.Explode(startPos - transform.forward * (i * 14f) + Vector3.up * 6f, 14f, 1500f, 12f, CombatLayers.WorldMask);
                yield break;
            }
            var axis = Quaternion.AngleAxis(Random.Range(-35f, 35f), Vector3.up) * transform.right;
            var fallDir = Vector3.Cross(axis, Vector3.up); // direction the head travels (+angle about right = forward)
            // Wobble first (stagger), then accelerate into the fall.
            float t = 0f;
            while (t < 0.8f)
            {
                t += Time.deltaTime;
                transform.rotation = Quaternion.AngleAxis(Mathf.Sin(t * 12f) * 3f * (1f - t / 0.8f), axis) * startRot;
                yield return null;
            }
            const float fallTime = 2.2f;
            t = 0f;
            while (t < fallTime)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / fallTime);
                float ang = 84f * u * u;
                transform.rotation = Quaternion.AngleAxis(ang, axis) * startRot;
                transform.position = startPos + Vector3.down * 3f * u;
                yield return null;
            }
            for (int i = 1; i <= 5; i++)
                DestructionUtility.Explode(startPos + fallDir.normalized * (i * 11f) + Vector3.up * 6f, 14f, 1500f, 12f, CombatLayers.WorldMask);
        }

        // ------------------------------------------------------------------ utils

        private bool HasTarget() => Target && !Target.IsDead;

        private float FlatDistance() => HasTarget() ? Flat(Target.transform.position - transform.position).magnitude : float.MaxValue;

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        private void TurnToward(Vector3 flatDir, float degPerSec, float dt)
        {
            if (flatDir.sqrMagnitude < 1e-4f) return;
            var want = Quaternion.LookRotation(flatDir.normalized, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, want, degPerSec * dt);
        }

        /// <summary>Player's chest: upper part of its collider bounds (falls back to root + 20 m).</summary>
        private Vector3 TargetPoint()
        {
            if (!HasTarget()) return transform.position + transform.forward * 100f + Vector3.up * 20f;
            if (cachedFor != Target)
            {
                cachedFor = Target;
                targetColliders = Target.GetComponentsInChildren<Collider>();
            }
            bool any = false;
            var b = new Bounds();
            if (targetColliders != null)
                foreach (var c in targetColliders)
                {
                    if (!c || !c.enabled || c.isTrigger) continue;
                    if (!any) { b = c.bounds; any = true; }
                    else b.Encapsulate(c.bounds);
                }
            return any ? b.center + Vector3.up * b.extents.y * 0.35f : Target.transform.position + Vector3.up * 20f;
        }

        private bool HasLineOfSight()
        {
            if (Time.time < nextLosCheck) return cachedLos;
            nextLosCheck = Time.time + 0.25f;
            var from = Mouth.position;
            var to = TargetPoint();
            var d = to - from;
            cachedLos = !Physics.Raycast(from, d.normalized, out var hit, d.magnitude, CombatLayers.WorldMask, QueryTriggerInteraction.Ignore)
                        || hit.distance >= d.magnitude - 3f;
            return cachedLos;
        }

        private Vector3 AimEnd(Vector3 from, Vector3 dir)
        {
            return Physics.Raycast(from, dir, out var hit, beamLength, CombatLayers.KaijuAttackMask, QueryTriggerInteraction.Ignore)
                ? hit.point
                : from + dir * beamLength;
        }
    }
}
