using System.Collections;
using System.Collections.Generic;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Kaiju
{
    public enum KaijuState { Idle, Chase, ClawWindup, Claw, TailWindup, TailSwing, BeamCharge, BeamLock, BeamFire, Smash, Recover, Stagger, RamWindup, Ram, Dead,
                            SlamWindup, Slam, ThrowPickup, ThrowWindup, Throw, RoarWindup, Roar,
                            GrabWindup, Grab, GrabHold, GrabThrow, ClawLeftWindup, ClawLeft, Enrage }

    /// <summary>
    /// Enemy kaiju AI: Idle -> Chase -> telegraphed attack -> Recover -> Chase.
    /// Attacks: claw, tail, ram, beam (+ smash vs. buildings) and Ground Slam, Debris Throw, Roar. The choice is a weighted
    /// pick among the attacks whose range / angle / cooldown fit (see ChooseAttack): repeats are penalised, ground attacks
    /// are dropped while the robot stays airborne, and no knockback attack follows a knockback within knockbackLockout.
    /// Every attack has a readable windup so the player can dash (i-frames via Health.Invulnerable) or take cover.
    /// Player damage is applied once per melee swing; city damage goes through DestructionUtility (never hits the kaiju).
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [RequireComponent(typeof(Health))]
    public partial class KaijuController : MonoBehaviour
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

        [Header("Grab & throw")]
        [Tooltip("Start range (robot distance); the attack1 lunge carries the hand to the robot.")]
        public float grabRange = 50f;
        public float grabCooldown = 16f;
        [Tooltip("Telegraph: arm reaches out, red pulse (dash i-frames dodge the catch).")]
        public float grabWindup = 1.0f;
        [Tooltip("Catch window after the windup: a free hand within grabHandRadius of the robot's capsule catches it.")]
        public float grabActive = 0.35f;
        public float grabHandRadius = 16f;
        public float grabDamage = 100f;
        [Tooltip("Lift + struggle while held.")]
        public float grabHoldTime = 1.3f;
        [Tooltip("Robot feet this high above the street at the top of the lift.")]
        public float grabLiftHeight = 12f;
        public float grabThrowWindup = 0.45f;
        [Tooltip("Horizontal throw speed (m/s); with grabThrowDamping the robot flies ~60-100 m.")]
        public float grabThrowSpeed = 75f;
        public float grabThrowLift = 14f;
        [Tooltip("Air drag (1/s) of the thrown robot (the normal knockback uses the robot's own knockbackDamping).")]
        public float grabThrowDamping = 0.5f;
        public float grabThrowStun = 1.2f;
        [Tooltip("Max extra robot damage from hitting a building while thrown.")]
        public float grabImpactSelfDamageMax = 80f;
        [Tooltip("Scale on the building damage of the thrown robot's impact (knockback impact: damage ~ impact speed).")]
        public float grabImpactBuildingScale = 0.2f;
        [Tooltip("Throw direction search: a building between these distances (sideways preferred).")]
        public float grabThrowMinDist = 45f, grabThrowMaxDist = 110f;
        [Tooltip("Held robot pinned against buildings this long (s) -> the kaiju lets go at the last clear spot.")]
        public float grabBlockedRelease = 0.4f;
        [Tooltip("Opening after a missed grab.")]
        public float grabMissRecover = 1.8f;
        [Tooltip("After a grab ends the robot cannot be grabbed again for this long (on top of grabCooldown).")]
        public float grabReprotect = 4f;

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
        [Tooltip("Off: the kaiju never picks an attack by itself (attack lab); it only turns to face the robot.")]
        public bool autoAttack = true;

        [Header("Revision08")]
        [Tooltip("Bigger, brighter attack visuals (KaijuAttackFX: claw / tail trails, bursts, glowing rings, beam burst).")]
        public bool enhancedFx = false;
        [Tooltip("Robot hits start the robot's reaction in the contact frame: no hit-stop freeze on the kaiju's melee hits " +
                 "(the 35-80 ms freeze held the robot's hit pose / shove back), ram / grab react before the damage.")]
        public bool instantHitReaction = false;
        [Tooltip("Tactical attack choice (utility scores from distance, the robot's movement / air time / attacks, buildings " +
                 "in between, cooldowns, disabled limbs, recent attacks). Off: the earlier weighted random choice.")]
        public bool tacticalAI = false;
        [Tooltip("Tactical AI: near / mid range limits (m, capsule centre to centre). Claw reach ~45, ram 60-110.")]
        public float closeRange = 55f, midRange = 150f;
        [Tooltip("Tactical AI: the robot counts as fleeing after moving away faster than fleeSpeed (m/s) for fleeTime (s).")]
        public float fleeSpeed = 8f, fleeTime = 1.2f;
        [Tooltip("Tactical AI: score multipliers per attack family.")]
        public float meleeWeight = 1f, ramWeight = 1f, beamWeight = 1f;
        [Tooltip("Tactical AI: weight of the anti-air picks (beam / throw) while the robot is in the air.")]
        public float airWeight = 1.6f;
        [Tooltip("Tactical AI: score factor per use of the same attack among the last three (0.35 = strong variety).")]
        [Range(0f, 1f)] public float repeatPenalty = 0.35f;
        [Tooltip("Tactical AI: attacks scoring below this are not used (the kaiju keeps chasing / turning for a better one).")]
        public float minAttackScore = 0.6f;
        [Tooltip("Tactical AI: lead on a moving robot for the ram / throw, fraction of its velocity x travel time (never exact).")]
        [Range(0f, 1f)] public float leadFactor = 0.5f;
        public float maxLead = 35f;
        [Tooltip("Ram through buildings in the way (opens real holes, BuildingBreach) up to this many walls; 0 = stop at the first.")]
        public int ramBreakWalls = 0;

        [Header("Revision09")]
        [Tooltip("Revision09 kaiju: claw 2-hit (right-to-left clip, then a procedural left-to-right swipe), no ground slam / " +
                 "roar attacks, continuous body-slam break-through, grab throws along the kaiju's facing, debris warning marker.")]
        public bool r9Combat = false;
        [Tooltip("Second claw (left arm) wind-up / strike time (s).")]
        public float clawLeftWindup = 0.32f, clawLeftActive = 0.28f;
        [Tooltip("Pause between the first and the second claw (s).")]
        public float clawComboGap = 0.1f;
        [Tooltip("Second claw: the kaiju steps in this fast (m/s) during its wind-up / strike to follow the shoved robot (stops near it).")]
        public float clawLeftLunge = 30f;
        [Tooltip("Chance of the second claw after the first one hit / missed.")]
        [Range(0f, 1f)] public float clawComboChanceHit = 0.9f, clawComboChanceMiss = 0.45f;
        [Tooltip("Sideways part of the claw shove: the first swipe throws the robot to the kaiju's left, the second to its right.")]
        public float clawSideShove = 0.9f;
        [Tooltip("Body slam: the robot is thrown with this damping (lower = flies further into buildings) and building-impact scale.")]
        public float ramKnockDamping = 0.45f, ramKnockBuildingScale = 1.6f;
        [Tooltip("Body slam: stops when the way stays blocked this long (s) - walls that could not be opened.")]
        public float ramBlockedStop = 0.3f;
        [Tooltip("Body slam: blast at each wall it ploughs through (support damage).")]
        public float ramBreachDamage = 700f;

        [Header("Revision11")]
        [Tooltip("Revision11 attacks: low bone-driven body-slam crouch + harder acceleration + heavy robot flight into buildings, " +
                 "faster grab throw (heavy flight), crisp white-core beam with more building damage, always-large debris " +
                 "with the big red/white warning marker. Needs r9Combat.")]
        public bool r11Attacks = false;
        [Tooltip("Body slam: time to full speed (s) - shorter = harder acceleration.")]
        public float r11RamAccelTime = 0.1f;
        [Tooltip("Body slam crouch depth (0..1.3) driven on pelvis / spine / neck / legs / tail bones (KaijuRig.ramCrouch).")]
        [Range(0f, 1.3f)] public float r11RamCrouch = 1f;
        [Tooltip("Body slam hit: robot launch speed (m/s), lift, air damping, building-impact scale (heavy flight).")]
        public float r11RamKnockback = 165f, r11RamLift = 12f, r11RamKnockDamping = 0.22f, r11RamKnockBuildingScale = 2.2f;
        [Tooltip("Grab throw (heavy flight): robot speed (m/s), lift, air damping.")]
        public float r11GrabThrowSpeed = 135f, r11GrabThrowLift = 12f, r11GrabThrowDamping = 0.2f;
        [Tooltip("Heavy flight: max horizontal travel (m) before it brakes (map safety).")]
        public float r11FlightMaxTravel = 280f;
        [Tooltip("Beam: building / city damage multiplier (pieces and sections; robot damage / tracking unchanged). " +
                 "Revision12: 1.75 x 1.75 = 3.06 - a wall still stops the beam first, but the spot it rests on opens fast.")]
        public float r11BeamBuildingMultiplier = 3.0625f;
        [Tooltip("Beam: localized-damage radius around the bite (m) - sustained fire widens the hole.")]
        public float r11BeamHoleRadius = 8f;
        [Tooltip("Debris throw: only rubble at least this big (m, largest side) is picked; else a large spare chunk.")]
        public float r11DebrisMinSize = 13f, r11DebrisMaxSize = 40f;
        [Tooltip("Large spare chunk (concrete + steel) size (m), and the most a rubble copy may measure (scaled down).")]
        public float r11DebrisSize = 20f, r11DebrisMaxCarry = 26f;
        [Tooltip("Large debris hit: damage, knockback (m/s), building damage, blast radius.")]
        public float r11DebrisDamage = 170f, r11DebrisKnockback = 70f, r11DebrisBuildingDamage = 1100f, r11DebrisBlastRadius = 20f;

        /// <summary>The firing beam is chewing through cover between it and the robot (HUD hint).</summary>
        public bool BeamOnCover { get; private set; }

        /// <summary>Beam damage ticks applied to the city so far (lab readout).</summary>
        public int BeamCityTicks { get; private set; }

        /// <summary>Speed of the last / current body slam (m/s, attack lab readout).</summary>
        public float RamSpeedNow { get; private set; }
        /// <summary>Last grab throw: release point, direction, time (attack lab readout).</summary>
        public Vector3 LastThrowFrom { get; private set; }
        public Vector3 LastThrowDir { get; private set; }
        public float LastThrowTime { get; private set; } = -99f;
        /// <summary>Claw sequence the lab requests next: -1 normal (AI), 0 right only, 1 left only, 2 forced combo.</summary>
        [System.NonSerialized] public int labClawMode = -1;
        private float swingSide;

        /// <summary>Last tactical decision: scores of the candidates and the pick (attack lab readout).</summary>
        public string LastDecision { get; private set; } = "";
        /// <summary>Attack-lab debug hooks (null in battle): hit-test volumes (a, b, radius) and contacts with the robot.</summary>
        public static System.Action<Vector3, Vector3, float> DebugVolume;
        public static System.Action<Vector3> DebugContact;
        /// <summary>Time (Time.time) the current / last attack started and first touched the robot (attack lab readout).</summary>
        public float AttackStartTime { get; private set; } = -1f;
        public float FirstContactTime { get; private set; } = -1f;
        /// <summary>Walls the ram has broken through so far (smoke tests / lab readout).</summary>
        public int RamWallsBroken { get; private set; }

        /// <summary>An attack of this kaiju touched the robot (first-contact time + attack-lab marker).</summary>
        public void ReportContact(Vector3 point)
        {
            if (FirstContactTime < 0f) FirstContactTime = Time.time;
            DebugContact?.Invoke(point);
        }
        [Tooltip("Before the orb appears: the kaiju plants (walk fades out, body squares up to the robot).")]
        public float beamBrace = 0.45f;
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
        public float beamWorldDamage = 140f;
        [Tooltip("Multiplier on beam damage to section-based buildings (destructible pieces are unaffected). " +
                 "140 x 0.225 = ~32 per tick (~315/s): a section the beam rests on breaks within ~1 s, then the beam goes on.")]
        public float beamSectionDamageScale = 0.225f;
        public float beamPenetration = 1.5f;
        public float beamDetachBelowPower = 0.8f;
        [Tooltip("Damage per second to the player while fully exposed (~300 over the whole beam).")]
        public float beamPlayerDps = 120f;
        [Tooltip("Optional side-to-side sweep of the beam (deg). 0 = pure tracking.")]
        public float beamSweepDeg = 0f;
        [Tooltip("How fast the beam (and head) turns toward the robot, during the charge and while firing. " +
                 "A dash moves the robot faster than this sideways, so it can escape the beam.")]
        [Range(25f, 35f)] public float beamTrackDegPerSec = 30f;

        [Header("Ground Slam (near): expanding shockwave ring, jump / hover over it or dash through")]
        public float slamCooldown = 12f;
        [Tooltip("Telegraph: rears up, claw raised (attack1 clip timed so its down-strike lands at the slam).")]
        public float slamWindup = 1.0f;
        [Tooltip("Normalized attack1 time of the down-strike / stomp (measured: hand at ground level, foot planted).")]
        public float slamImpactU = 0.45f;
        public float slamCenterForward = 25f;
        public float slamDamage = 80f;
        public float slamStun = 0.35f;
        public float slamPush = 14f;
        public float slamRingSpeed = 55f;
        public float slamRingMaxRadius = 110f;
        public float slamRingWidth = 6f;
        [Tooltip("Robot feet higher than this above the ring = jumped over it (a normal jump peaks at ~16 m).")]
        public float slamHitHeight = 6f;
        public float slamBuildingDamage = 250f;
        [Tooltip("Ring radius up to which buildings take structural damage.")]
        public float slamBuildingRange = 45f;

        [Header("Debris Throw (mid / far): no lead, sidestep or hover out of the arc")]
        public float throwMinRange = 60f;
        public float throwMaxRange = 260f;
        public float throwCooldown = 11f;
        public float throwPickupTime = 0.6f;
        [Tooltip("Arm swing after the pickup (attack1 clip timed so the release lands at the end of it).")]
        public float throwWindup = 0.7f;
        public float throwReleaseU = 0.40f;
        [Tooltip("Settled rubble searched within this radius (in front of the kaiju); else a street slab is torn up.")]
        public float throwSearchRadius = 70f;
        public float throwChunkSize = 9f;
        public float throwDamage = 130f;
        public float throwKnockback = 40f;
        public float throwBuildingDamage = 600f;
        public float throwGravity = 35f;
        [Tooltip("Flight time per 100 m (clamped 1.0 .. 2.2 s): long enough to walk / dash out of the landing spot.")]
        public float throwTimePer100m = 0.8f;

        [Header("Roar (near pressure / counter): knockback all around")]
        public float roarRange = 65f;
        public float roarCooldown = 14f;
        [Tooltip("Cooldown at or below 50 % HP (roars more often when enraged).")]
        public float roarCooldownEnraged = 8f;
        public float roarWindup = 0.8f;
        public float roarHold = 1.0f;
        public float roarDamage = 50f;
        public float roarKnockback = 55f;
        public float roarLift = 10f;
        [Tooltip("Light damage to facades / props only (no large collapse).")]
        public float roarBuildingDamage = 120f;
        [Tooltip("Robot kept within close range this long -> roar wanted (pressure).")]
        public float roarPressureTime = 2.5f;
        [Tooltip("Damage taken within ~2 s above this -> roar wanted (counter).")]
        public float roarCounterDamage = 150f;

        [Header("Impacts on the robot (claw / tail push, see TryHit)")]
        [Tooltip("Claw / smash: short heavy shove (m/s), no loss of control.")]
        public float clawPush = 22f;
        [Tooltip("Tail: real knockback (m/s) with a short stun; can throw the robot into buildings.")]
        public float tailKnockback = 38f;
        public float tailKnockbackStun = 0.35f;

        [Header("Pushed by the robot (finisher / booster punch)")]
        [Tooltip("Push speed decay (1/s).")]
        public float pushDamping = 4f;
        [Tooltip("Pushed into a building faster than this: impact damage at the contact (once per push).")]
        public float pushImpactMinSpeed = 10f;
        [Tooltip("Wall damage per m/s at the contact (booster punch shove ~40 m/s -> ~240 at the impact point: a dent; a lost ground section would collapse the whole building).")]
        public float pushImpactDamagePerSpeed = 6f;


        [Header("Attack selection")]
        [Tooltip("Robot airborne longer than this: no ground slam / ram; beam and throw are preferred.")]
        public float airborneAvoidGround = 1.0f;
        [Tooltip("After the kaiju knocked the robot back, no further knockback / stun attack for this long (no stun-lock).")]
        public float knockbackLockout = 3f;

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
        private float nextRamTime, nextObstacleTime, nextGrabTime;
        private CowMeat.Player.PlayerRobotController heldRobot;
        private Vector3 heldValid;      // last held robot position whose capsule was clear of buildings
        private float heldBlockedTime;  // how long the wanted hold position has been inside a building
        private float nextSlamTime, nextThrowTime, nextRoarTime, knockLockUntil;
        private float robotAirTime, closeTime, recentDamage;
        private KaijuState lastAttack = KaijuState.Idle;
        private int repeatCount;
        private CowMeat.Player.PlayerRobotController cachedRobot;
        private Health cachedRobotFor;
        private Transform handR, handL;
        private KaijuWeakPoints weak;
        private float MoveFactor => weak ? weak.MoveFactor : 1f;
        private bool BothArmsOut => weak && weak.BothArmsDisabled;
        private bool AnyArmOut => weak && weak.AnyArmDisabled;
        private int LegsOut => weak ? weak.LegsDisabled : 0;
        /// <summary>Weak-point state (HUD / tests). Null without the animated model.</summary>
        public KaijuWeakPoints WeakPoints => weak;
        private KaijuThrownDebris heldChunk;
        private Vector3 pushVel;
        private bool pushImpactDone;
        private readonly HashSet<CowMeat.City.IDamageable> pushHits = new HashSet<CowMeat.City.IDamageable>();
        private readonly List<(KaijuState state, float weight)> options = new List<(KaijuState, float)>();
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
            if (beam) { beam.enhanced = enhancedFx; beam.crisp = r11Attacks; }
            // Loose debris never blocks the kaiju (Collider.excludeLayers, Unity 2022.2+).
            cc.excludeLayers = 1 << CombatLayers.Debris;
            nextBeamTime = Time.time + 4f;
            nextRamTime = Time.time + 6f;
            nextSlamTime = Time.time + 5f;
            nextThrowTime = Time.time + 8f;
            nextGrabTime = Time.time + 6f;
            nextRoarTime = Time.time + 10f;
            handR = FindDeep(transform, "Bip01 R Hand");
            if (rig && rig.animator && !GetComponent<KaijuLungeSync>()) gameObject.AddComponent<KaijuLungeSync>();
            handL = FindDeep(transform, "Bip01 L Hand");
            if (rig && rig.animator)
            {
                weak = GetComponent<KaijuWeakPoints>();
                if (!weak) weak = gameObject.AddComponent<KaijuWeakPoints>();
            }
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
            DropHeldRobot();
            if (Instance == this) Instance = null;
            if (Health != null)
            {
                Health.Damaged -= OnDamaged;
                Health.Died -= OnDied;
            }
        }

        private float baseCcHeight = -1f, appliedKneel;
        private Vector3 baseCcCenter, baseBlockerCenter;
        private CapsuleCollider torsoBlocker;

        /// <summary>
        /// Kneel (both legs out): the model sinks up to kneelDepth, so the controller capsule's top and the torso blocker
        /// come down by the same amount (bottom stays on the street: no ground penetration, no jump). Weak-point volumes
        /// are on bones and follow the model by themselves. Restored when the kaiju gets up.
        /// </summary>
        private void SyncKneelVolumes()
        {
            float off = rig && State != KaijuState.Dead ? rig.KneelOffset : 0f;
            if (Mathf.Abs(off - appliedKneel) < 0.05f) return;
            if (baseCcHeight < 0f) { baseCcHeight = cc.height; baseCcCenter = cc.center; }
            if (!torsoBlocker)
            {
                var b = transform.Find("TorsoBlocker");
                if (b) { torsoBlocker = b.GetComponent<CapsuleCollider>(); baseBlockerCenter = torsoBlocker.center; }
            }
            off = Mathf.Min(off, Mathf.Max(0f, baseCcHeight - cc.radius * 2f - 0.1f));
            appliedKneel = off;
            cc.height = baseCcHeight - off;
            cc.center = baseCcCenter - Vector3.up * off * 0.5f;
            if (torsoBlocker) torsoBlocker.center = baseBlockerCenter - Vector3.up * off;
        }

        private void LateUpdate() => SyncKneelVolumes();

        private bool haltedForBattleEnd;

        /// <summary>Battle over (robot destroyed / city lost): the kaiju stops where it is (no further attacks or city damage).</summary>
        private void HaltForBattleEnd()
        {
            if (haltedForBattleEnd && State == KaijuState.Idle) return;
            haltedForBattleEnd = true;
            StopAllCoroutines();
            extraMove = Vector3.zero;
            pushVel = Vector3.zero;
            if (beam) beam.HideAll();
            if (heldChunk) { heldChunk.Drop(); heldChunk = null; }
            DropHeldRobot();
            if (rig)
            {
                rig.armRaise = rig.armStrike = rig.tailLift = rig.tailCoil = rig.redFlash = rig.jawOpen = rig.beamRear = rig.aimWeight = 0f;
            }
            State = KaijuState.Idle;
        }

        // ------------------------------------------------------------------ defeat cinematic (Revision07)

        private bool cinematic;
        private float cinematicStall;
        /// <summary>The defeat cinematic drives the kaiju (no AI, no attacks; it walks / turns only when told).</summary>
        public bool InCinematic => cinematic;

        /// <summary>Stops everything in progress (same as the battle-end halt) and hands the body to the cinematic.</summary>
        public void BeginCinematic()
        {
            if (State == KaijuState.Dead) return;
            haltedForBattleEnd = false;
            HaltForBattleEnd();
            cinematic = true;
            if (Health != null) Health.Invulnerable = true; // missiles still in the air do nothing any more
        }

        /// <summary>
        /// One cinematic step toward <paramref name="destination"/> (flat): turns toward it, walks with the normal walk
        /// clip (Chase state drives the locomotion blend), stops within <paramref name="arriveRadius"/>. A building that
        /// stalls the capsule for a moment is walked through (controller off: the shot must not freeze). Returns the
        /// remaining flat distance.
        /// </summary>
        public float CinematicWalk(Vector3 destination, float speed, float arriveRadius, float dt)
        {
            if (!cinematic || State == KaijuState.Dead) return 0f;
            var to = Flat(destination - transform.position);
            float dist = to.magnitude;
            if (dist <= arriveRadius)
            {
                State = KaijuState.Idle;
                if (rig) rig.walk = 0f;
                return dist;
            }
            State = KaijuState.Chase;
            TurnToward(to, 120f, dt);
            float angle = Vector3.Angle(transform.forward, to);
            float sp = Mathf.Min(speed * Mathf.Clamp01(1.25f - angle / 90f), dist / Mathf.Max(dt, 1e-3f));
            var step = transform.forward * sp * dt;
            var before = transform.position;
            if (cc.enabled)
            {
                if (cc.isGrounded && verticalVel < 0f) verticalVel = -2f;
                else verticalVel -= gravity * dt;
                cc.Move(step + Vector3.up * verticalVel * dt);
                float moved = Flat(transform.position - before).magnitude;
                cinematicStall = moved < sp * dt * 0.3f ? cinematicStall + dt : 0f;
                if (cinematicStall > 0.5f) cc.enabled = false; // blocked: ghost through for the shot
            }
            else transform.position += step;
            if (rig) rig.walk = Mathf.Clamp01(sp / Mathf.Max(0.01f, walkSpeed) + 0.1f);
            return dist;
        }

        /// <summary>Stands (idle clip) and turns toward <paramref name="flatDir"/>; returns the remaining angle.</summary>
        public float CinematicFace(Vector3 flatDir, float degPerSec, float dt)
        {
            if (!cinematic) return 0f;
            State = KaijuState.Idle;
            if (rig) rig.walk = 0f;
            flatDir = Flat(flatDir);
            TurnToward(flatDir, degPerSec, dt);
            return flatDir.sqrMagnitude > 1e-4f ? Vector3.Angle(transform.forward, flatDir) : 0f;
        }

        /// <summary>Moves the body directly (cut between shots: places the kaiju where the approach should start).</summary>
        public void CinematicPlace(Vector3 position, Vector3 faceDir)
        {
            if (!cinematic) return;
            bool on = cc.enabled;
            cc.enabled = false;
            transform.position = position;
            faceDir = Flat(faceDir);
            if (faceDir.sqrMagnitude > 1e-4f) transform.rotation = Quaternion.LookRotation(faceDir.normalized, Vector3.up);
            cc.enabled = on;
        }

        private void Update()
        {
            if (State == KaijuState.Dead) return;
            if (cinematic) return; // the defeat cinematic moves the kaiju (CinematicWalk / CinematicFace)
            if (CombatGameManager.BattleOver) { HaltForBattleEnd(); return; }
            if (CombatGameManager.InputBlocked) return; // title / countdown / pause: no new attack is chosen before the fight
            float dt = Time.deltaTime;
            if (enragePending) TryBeginEnrage(); // Revision13: waits for a stun to end

            if (Time.time >= nextTargetSearch || (Target && Target.IsDead))
            {
                nextTargetSearch = Time.time + 0.5f;
                Target = Health.Find(Team.Player);
            }
            if (Time.time > staggerDecayTime) staggerAccum = 0f;
            recentDamage *= Mathf.Exp(-dt / 2f);
            var robot = Robot;
            robotAirTime = robot && robot.IsAirborne ? robotAirTime + dt : 0f;
            if (tacticalAI) ObserveRobot(dt);

            Vector3 horizontal = extraMove;
            if (State == KaijuState.Idle || State == KaijuState.Chase) horizontal += UpdateChase(dt);
            else if (State == KaijuState.Recover && r21Tempo) horizontal += RecoverDrift(dt); // Revision21: no frozen rests
            if (pushVel.sqrMagnitude > 0.01f)
            {
                horizontal += pushVel;
                // Shoved into a building hard enough: the wall takes the hit where the body met it (once per push).
                if (!pushImpactDone && BlockedByBuilding && pushVel.magnitude >= pushImpactMinSpeed)
                {
                    pushImpactDone = true;
                    float sp = pushVel.magnitude;
                    pushHits.Clear();
                    var bp = blockedPoint + Vector3.up * 15f; // body height at the contact
                    DestructionUtility.Explode(bp, 12f, sp * pushImpactDamagePerSpeed, 12f, CombatLayers.WorldMask, pushHits);                    var dm = DebrisManager.Instance;
                    dm.EmitCloud(bp, 10f, 4, 6f);
                    dm.EmitChunks(new Bounds(bp, Vector3.one * 10f), -pushVel.normalized * 4f + Vector3.up * 6f, 8f, 8);
                    CombatFX.Play(CombatFX.Sfx.Crash, bp, 1f, 0.85f);
                    KaijuShockwave.ShakeAt(bp, 1.6f, 0.35f);
                    pushVel *= 0.2f; // the wall stops the body
                }
                pushVel *= Mathf.Exp(-pushDamping * dt);
                if (pushVel.sqrMagnitude < 0.25f) pushVel = Vector3.zero;
            }

            if (cc.enabled)
            {
                if (cc.isGrounded && verticalVel < 0f) verticalVel = -2f;
                else verticalVel -= gravity * dt;
                var before = transform.position;
                cc.Move((horizontal + Vector3.up * verticalVel) * dt);
                UpdateStuck(horizontal, before, dt);
            }
            if (rig) rig.walk = State == KaijuState.Chase || (r21Tempo && State == KaijuState.Recover) ? Mathf.Clamp01(new Vector3(cc.velocity.x, 0f, cc.velocity.z).magnitude / Mathf.Max(0.01f, walkSpeed) + 0.1f) : 0f;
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
            TurnToward(to, turnSpeed * (r21Tempo && angle > 60f ? r21TurnBoost : 1f), dt); // R21: swings round faster to a flank
            if (!autoAttack) return Vector3.zero; // attack lab: attacks only on request

            // --- attack choice
            closeTime = dist < clawRange + 10f ? closeTime + dt : 0f;
            // Revision09 melee exchange: no new attack while recovering / during the robot's counter window
            bool mayAttack = CowMeat.Combat.MeleeExchange.KaijuMayAttack;
            if (mayAttack && dist < tailRange && angle > 70f && Time.time >= nextTailTime) { StartAttack(TailRoutine(), KaijuState.TailWindup); return Vector3.zero; }
            if (mayAttack && ChooseAttack(dist, angle)) return Vector3.zero;

            // --- move: walk forward while roughly facing the target. Buildings block the capsule; only while actually
            // pressed against one does the body push damage it (weakly). Staying blocked -> obstacle attack (UpdateStuck).
            if (dist <= stopDistance || angle > 75f) return Vector3.zero;
            float speed = walkSpeed * MoveFactor * Mathf.Clamp01(1.2f - angle / 75f); // disabled legs: slower
            if (r21Tempo && (dist > midRange || (tacticalAI && fleeTimer >= fleeTime))) speed *= r21PursuitScale; // R21: pursuit stride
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
            AttackStartTime = Time.time;
            FirstContactTime = -1f;
            StartCoroutine(routine);
        }
        private void StartAttack(IEnumerator routine, KaijuState kind)
        {
            recent[recentIndex++ % recent.Length] = kind;
            repeatCount = kind == lastAttack ? repeatCount + 1 : 0;
            lastAttack = kind;
            StartAttack(routine);
        }

        /// <summary>
        /// Weighted pick among the attacks that fit now. Near: claw, tail, ground slam (+ roar on pressure / counter).
        /// Mid: ram, throw. Far: beam, throw. Robot airborne for a while -> no slam / ram, beam and throw weigh more.
        /// Same attack again weighs 35 %, a third time in a row is excluded. No knockback / stun attack (ram, slam,
        /// throw, roar) while the knockback lockout runs. Returns true if an attack started.
        /// </summary>
        private bool ChooseAttack(float dist, float angle)
        {
            if (tacticalAI) return ChooseAttackTactical(dist, angle);
            float now = Time.time;
            var robot = Robot;
            bool airborne = robotAirTime > airborneAvoidGround;
            bool locked = now < knockLockUntil || (robot && robot.IsKnockedBack);
            bool enraged = Health.Ratio <= 0.5f;
            options.Clear();

            if (dist < clawRange && angle < 45f)
            {
                if (!BothArmsOut) Add(KaijuState.ClawWindup, (airborne ? 1f : 3f) * (AnyArmOut ? 0.6f : 1f)); // one arm left: claws less
                if (now >= nextTailTime) Add(KaijuState.TailWindup, 3f * tailRandomChance * (AnyArmOut ? 2f : 1f));
                if (!r9Combat && now >= nextSlamTime && !airborne && !locked && LegsOut < 2) Add(KaijuState.SlamWindup, 2f);
            }
            if (!r9Combat && now >= nextRoarTime && !locked && dist < roarRange * 0.85f && (closeTime > roarPressureTime || recentDamage > roarCounterDamage))
                Add(KaijuState.RoarWindup, (enraged ? 6f : 3f) * (AnyArmOut ? 1.5f : 1f));
            if (now >= nextBeamTime && angle < 50f && (dist > beamMinRange || (dist > beamLosMinRange && HasLineOfSight())))
                Add(KaijuState.BeamCharge, (airborne ? 4f : 2f) * (AnyArmOut || LegsOut > 0 ? 1.6f : 1f));
            if (now >= nextRamTime && !locked && !airborne && LegsOut == 0 && dist > ramMinRange && dist < ramMaxRange && angle < 20f && RamPathClear())
                Add(KaijuState.RamWindup, 2f);
            if (now >= nextGrabTime && !locked && !airborne && !BothArmsOut && dist < grabRange && angle < 35f && robot && robot.CanBeGrabbed)
                Add(KaijuState.GrabWindup, 2.2f * (AnyArmOut ? 0.5f : 1f)); // one arm left: grabs less
            if (now >= nextThrowTime && !locked && !BothArmsOut && dist > throwMinRange && dist < throwMaxRange && angle < 60f && HasLineOfSight())
                Add(KaijuState.ThrowPickup, airborne ? 3f : 1.5f);
            if (options.Count == 0) return false;

            float total = 0f;
            foreach (var o in options) total += o.weight;
            if (total <= 0f) return false;
            float r = Random.value * total;
            var pick = options[options.Count - 1].state;
            foreach (var o in options)
            {
                r -= o.weight;
                if (r <= 0f) { pick = o.state; break; }
            }
            switch (pick)
            {
                case KaijuState.ClawWindup: StartAttack(ClawRoutine(), pick); break;
                case KaijuState.TailWindup: StartAttack(TailRoutine(), pick); break;
                case KaijuState.SlamWindup: StartAttack(SlamRoutine(), pick); break;
                case KaijuState.RoarWindup: StartAttack(RoarRoutine(), pick); break;
                case KaijuState.BeamCharge: StartAttack(BeamRoutine(), pick); break;
                case KaijuState.RamWindup: StartAttack(RamRoutine(), pick); break;
                case KaijuState.ThrowPickup: StartAttack(ThrowRoutine(), pick); break;
                case KaijuState.GrabWindup: StartAttack(GrabRoutine(), pick); break;
            }
            return true;
        }

        private void Add(KaijuState s, float w)
        {
            if (s == lastAttack) w *= repeatCount >= 1 ? 0f : 0.35f; // never three times in a row
            if (w > 0f) options.Add((s, w));
        }

        /// <summary>
        /// Robot hit reaction: upper body sways away from <paramref name="dir"/> (strength ~0.5 jab .. 1.5 heavy) and an
        /// optional shove (m/s along dir) that really moves the capsule (CharacterController: stops at buildings, and a
        /// hard shove into one damages it). Does not interrupt the current attack (use Stun for that).
        /// </summary>
        /// <summary>
        /// Revision09: the robot's melee blow landed. Visible at once (torso bends away, head / shoulders shake, flash,
        /// burst at the contact); <paramref name="stagger"/> also interrupts the current attack for <paramref name="stun"/> s
        /// (never while holding the robot, kneeling, or already in a longer stagger). A giant: only a short shove.
        /// </summary>
        public void MeleeReaction(Vector3 dir, Vector3 point, float strength, bool stagger, float stun)
        {
            if (State == KaijuState.Dead || cinematic) return;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-4f) dir = -transform.forward;
            dir.Normalize();
            if (rig) { rig.HitKick(dir, strength); rig.Hit(Mathf.Clamp01(strength * 0.6f)); }
            if (enhancedFx) KaijuAttackFX.Burst(point, new Color(1f, 0.6f, 0.25f), 12f + 8f * strength, 0.14f);
            if (!stagger) { Push(dir * (2f + 2f * strength)); return; }
            bool holding = heldRobot != null || State == KaijuState.GrabHold || State == KaijuState.GrabThrow;
            bool down = rig && rig.kneel > 0.5f;
            if (holding || down || (State == KaijuState.Stagger)) { Push(dir * 3f); return; }
            Stun(stun, dir, 3f + 2f * strength);
        }

        public void TakeImpact(Vector3 dir, float sway, float pushSpeed)
        {
            if (State == KaijuState.Dead) return;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-4f) dir = -transform.forward;
            dir.Normalize();
            if (rig) rig.HitFrom(dir, sway);
            if (pushSpeed > 0f) Push(dir * pushSpeed);
        }

        private void Push(Vector3 v)
        {
            if (v.sqrMagnitude > pushVel.sqrMagnitude) pushVel = v; // strongest shove wins (no stacking)
            pushImpactDone = false;
        }

        /// <summary>An attack of this kaiju knocked / stunned the robot: no further knockback attack for a while.</summary>
        public void NotifyRobotKnockback() => knockLockUntil = Time.time + knockbackLockout;

        /// <summary>Test / debug hook: starts an attack now (ignores range and cooldown). Not used in normal play.</summary>
        /// <summary>
        /// Attack lab: whatever is running is cleanly cancelled (beam hidden, held robot / chunk dropped, pose reset), then
        /// the requested attack starts at once (cooldowns are not consulted: the attack routines are started directly).
        /// The normal fight's patterns / numbers are not touched.
        /// </summary>
        public bool LabStartAttack(KaijuState kind)
        {
            LabCancel();
            return DebugStartAttack(kind);
        }

        public void LabCancel()
        {
            if (State == KaijuState.Dead) return;
            StopAllCoroutines();
            extraMove = Vector3.zero;
            pushVel = Vector3.zero;
            if (beam) beam.HideAll();
            if (heldChunk) { heldChunk.Drop(); heldChunk = null; }
            DropHeldRobot();
            if (rig)
            {
                rig.armRaise = rig.armStrike = rig.tailLift = rig.tailCoil = rig.redFlash = rig.jawOpen = rig.spineGlow = 0f;
                rig.beamRear = 0f;
                rig.aimWeight = 0f;
            }
            State = KaijuState.Chase;
        }

        public bool DebugStartAttack(KaijuState kind)
        {
            if (State != KaijuState.Chase && State != KaijuState.Idle) return false;
            switch (kind)
            {
                case KaijuState.SlamWindup: StartAttack(SlamRoutine(), kind); return true;
                case KaijuState.ThrowPickup: StartAttack(ThrowRoutine(), kind); return true;
                case KaijuState.RoarWindup: StartAttack(RoarRoutine(), kind); return true;
                case KaijuState.ClawWindup: StartAttack(ClawSequence(), kind); return true;
                case KaijuState.TailWindup: StartAttack(TailRoutine(), kind); return true;
                case KaijuState.BeamCharge: StartAttack(BeamRoutine(), kind); return true;
                case KaijuState.RamWindup: StartAttack(RamRoutine(), kind); return true;
                case KaijuState.GrabWindup: if (BothArmsOut) return false; StartAttack(GrabRoutine(), kind); return true;
            }
            return false;
        }

        private CowMeat.Player.PlayerRobotController Robot
        {
            get
            {
                if (!HasTarget()) return null;
                if (cachedRobotFor != Target)
                {
                    cachedRobotFor = Target;
                    cachedRobot = Target.GetComponent<CowMeat.Player.PlayerRobotController>();
                }
                return cachedRobot;
            }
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
            if (BothArmsOut) yield return BashRoutine();
            else if (Random.value < 0.4f) yield return ClawRoutine();
            else yield return SmashRoutine();
        }

        /// <summary>Both arms disabled: lowers the head and rams the building in the way with the body (city only).</summary>
        private IEnumerator BashRoutine()
        {
            State = KaijuState.RamWindup;
            float t = 0f;
            while (t < 0.5f)
            {
                t += Time.deltaTime;
                float u = t / 0.5f;
                rig.beamRear = -0.7f * u;
                rig.redFlash = 0.5f + 0.5f * Mathf.Sin(t * 28f);
                extraMove = -transform.forward * 4f * (1f - u);
                yield return null;
            }
            State = KaijuState.Ram;
            rig.redFlash = 0f;
            cityHits.Clear();
            t = 0f;
            bool hit = false;
            while (t < 0.4f && !hit)
            {
                t += Time.deltaTime;
                extraMove = transform.forward * 28f;
                if (t > 0.08f && BlockedByBuilding) hit = true;
                yield return null;
            }
            extraMove = Vector3.zero;
            var p = hit ? blockedPoint : transform.position + transform.forward * 20f;
            foreach (float h in new[] { 8f, 24f, 40f })
                DestructionUtility.Explode(new Vector3(p.x, transform.position.y + h, p.z), smashRadius, smashDamage * 0.8f, 10f, CombatLayers.WorldMask, cityHits);
            DebrisManager.Instance.EmitCloud(p + Vector3.up * 10f, 12f, 5, 6f);
            CombatFX.Play(CombatFX.Sfx.Crash, p, 1f, 0.85f);
            KaijuShockwave.ShakeAt(p, 1.5f, 0.3f);
            rig.beamRear = 0f;
            yield return Recover(0.4f, 0.6f);
        }

        /// <summary>Claw hit volume offset: centred with both arms, toward the remaining arm with one.</summary>
        private float ClawSide()
        {
            if (!weak) return 0f;
            if (weak.ArmDisabled(false)) return -10f; // right arm out -> left arm swipe
            if (weak.ArmDisabled(true)) return 10f;
            return 0f;
        }

        // ------------------------------------------------------------------ weak-point reactions (KaijuWeakPoints)

        /// <summary>Head gauge full: big stagger with the head dropped; any beam is cancelled and locked out for a while.</summary>
        public void HeadStagger(float seconds, float beamLockout)
        {
            if (State == KaijuState.Dead) return;
            Stun(seconds, -transform.forward, 4f, 1f, false);
            nextBeamTime = Mathf.Max(nextBeamTime, Time.time + beamLockout);
        }

        /// <summary>An arm gave in: a jolt; anything that arm was holding is dropped.</summary>
        public void OnArmDisabled(bool left)
        {
            if (State == KaijuState.Dead) return;
            if (rig) rig.HitFrom(left ? transform.right : -transform.right, 1.4f);
            if (heldChunk) Stun(0.8f, -transform.forward, 3f);
        }

        /// <summary>Second leg gave in: falls to its knees for a long groggy, then stays low and slow.</summary>
        public void OnBothLegsDisabled(float downSeconds)
        {
            if (State == KaijuState.Dead) return;
            Stun(downSeconds, -transform.forward, 0f, 0.6f, true);
        }

        // ------------------------------------------------------------------ attacks

        private TrailRenderer[] clawTrails;

        /// <summary>Claw slash trails on both hands (white-hot core + red outer), created once.</summary>
        private void ClawTrails(bool on)
        {
            if (!enhancedFx || !handL || !handR) return;
            if (clawTrails == null)
                clawTrails = new[]
                {
                    KaijuAttackFX.Trail(handL, "ClawCore", Vector3.zero, 3.5f, 0.22f, Color.white, new Color(1f, 0.5f, 0.3f)),
                    KaijuAttackFX.Trail(handL, "ClawGlow", Vector3.zero, 12f, 0.3f, new Color(1f, 0.3f, 0.12f), new Color(0.6f, 0.05f, 0.05f)),
                    KaijuAttackFX.Trail(handR, "ClawCore", Vector3.zero, 3.5f, 0.22f, Color.white, new Color(1f, 0.5f, 0.3f)),
                    KaijuAttackFX.Trail(handR, "ClawGlow", Vector3.zero, 12f, 0.3f, new Color(1f, 0.3f, 0.12f), new Color(0.6f, 0.05f, 0.05f)),
                };
            foreach (var t in clawTrails) KaijuAttackFX.SetEmitting(t, on);
        }

        /// <summary>
        /// Claw attack. Revision09: right-to-left (attack1 clip), then - if the left arm works and the robot is still in
        /// front - a procedural left-to-right swipe (higher chance after a hit). One arm out: that arm's swipe is skipped.
        /// Older scenes: the single claw as before.
        /// </summary>
        private IEnumerator ClawSequence()
        {
            int mode = labClawMode;
            labClawMode = -1;
            if (!r9Combat) { yield return ClawRoutine(); yield break; }
            bool rightOk = !(weak && weak.ArmDisabled(false)), leftOk = !(weak && weak.ArmDisabled(true));
            bool doRight = rightOk && mode != 1, doLeft = leftOk && mode != 0;
            if (!doRight && !doLeft) { yield return Recover(); yield break; }
            if (doRight)
            {
                float contactBefore = FirstContactTime;
                yield return ClawRoutine(false);
                bool hit = FirstContactTime >= 0f && FirstContactTime != contactBefore;
                if (doLeft && mode != 2)
                {
                    // the second swipe only when it makes sense: robot still close and in front, by chance (more after a hit)
                    bool inReach = HasTarget() && FlatDistance() < clawRange * 1.25f && Vector3.Angle(transform.forward, Flat(Target.transform.position - transform.position)) < 75f;
                    doLeft = inReach && Random.value < (hit ? clawComboChanceHit : clawComboChanceMiss);
                }
                if (doLeft)
                {
                    float g = 0f;
                    while (g < clawComboGap) { g += Time.deltaTime; yield return null; }
                }
            }
            if (doLeft) yield return ClawLeftRoutine();
            yield return Recover();
        }

        /// <summary>Second claw: the left arm, procedurally (KaijuRig.swipeT), sweeping left to right; hit test on the hand path.</summary>
        private IEnumerator ClawLeftRoutine()
        {
            State = KaijuState.ClawLeftWindup;
            swingHits.Clear();
            swingSide = 1f;
            float t = 0f;
            while (t < clawLeftWindup)
            {
                t += Time.deltaTime;
                rig.swipeT = t / clawLeftWindup;
                rig.redFlash = 0.5f + 0.5f * Mathf.Sin(t * 30f);
                extraMove = FlatDistance() > stopDistance + 4f ? transform.forward * clawLeftLunge : Vector3.zero; // follow-up step
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed * 1.4f, Time.deltaTime);
                if (t > clawLeftWindup - 0.12f) ClawTrails(true);
                yield return null;
            }
            State = KaijuState.ClawLeft;
            rig.redFlash = 0f;
            if (enhancedFx && handL) KaijuAttackFX.Burst(handL.position, new Color(1f, 0.35f, 0.15f), 26f, 0.16f);
            cityHits.Clear();
            bool cityHit = false;
            t = 0f;
            while (t < clawLeftActive)
            {
                t += Time.deltaTime;
                rig.swipeT = 1f + t / clawLeftActive;
                extraMove = FlatDistance() > stopDistance + 4f ? transform.forward * clawLeftLunge * 0.6f : Vector3.zero;
                ClawHandSweep(clawRadius * 0.65f, clawDamage);
                if (!cityHit && t >= clawLeftActive * 0.5f)
                {
                    cityHit = true;
                    var f = transform.forward;
                    DestructionUtility.Explode(transform.position + f * clawReach + Vector3.up * 28f, 14f, clawBuildingDamage, 12f, CombatLayers.WorldMask, cityHits);
                }
                yield return null;
            }
            ClawTrails(false);
            extraMove = Vector3.zero;
            t = 0f;
            while (t < 0.3f) { t += Time.deltaTime; rig.swipeT = 2f + t / 0.3f; yield return null; }
            rig.swipeT = -1f;
            swingSide = 0f;
        }

        private IEnumerator ClawRoutine() => ClawRoutine(true);

        private IEnumerator ClawRoutine(bool recover)
        {
            swingSide = r9Combat ? -1f : 0f;
            State = KaijuState.ClawWindup;
            rig.armSide = Random.value < 0.5f ? -1f : 1f;
            swingHits.Clear(); // one robot hit per claw swing (windup end + active window)
            float t = 0f;
            while (t < clawWindup)
            {
                t += Time.deltaTime;
                rig.armRaise = Mathf.SmoothStep(0f, 1f, t / clawWindup);
                rig.redFlash = 0.5f + 0.5f * Mathf.Sin(t * 30f);
                if (t < clawWindup - 0.15f && HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed * 1.3f, Time.deltaTime);
                if (t > clawWindup - 0.1f) ClawHandSweep(clawRadius * 0.65f, clawDamage); // hand arriving (one hit per swing: swingHits)
                if (t > clawWindup - 0.18f) ClawTrails(true);
                yield return null;
            }

            State = KaijuState.Claw;
            if (enhancedFx && handL && handR)
            {
                var fast = (handR.position - prevHandR).sqrMagnitude >= (handL.position - prevHandL).sqrMagnitude ? handR : handL;
                KaijuAttackFX.Burst(fast.position, new Color(1f, 0.35f, 0.15f), 26f, 0.16f);
            }
            rig.redFlash = 0f;
            rig.armStrike = 1f;
            cityHits.Clear();
            bool cityHit = false;
            t = 0f;
            while (t < clawActive)
            {
                t += Time.deltaTime;
                var f = transform.forward;
                // Hit where the claw really is: the faster-moving hand bone, swept from its last position (no early /
                // late hit against a fixed volume). Fallback without bones: the old volume in front.
                if (!ClawHandSweep(clawRadius * 0.65f, clawDamage))
                {
                    var a = transform.position + f * clawReach + Vector3.up * 6f + transform.right * ClawSide();
                    var b = transform.position + f * clawReach + Vector3.up * 46f + transform.right * ClawSide();
                    HitPlayerCapsule(a, b, clawRadius, clawDamage, true);
                }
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
            ClawTrails(false);
            swingSide = 0f;
            if (recover) yield return Recover();
        }

        private Vector3 prevHandL, prevHandR;
        private float nextBreachFx;
        private int handSweepFrame = -10;

        /// <summary>Capsule from the striking hand's previous to current position (the faster of the two hands).</summary>
        private bool ClawHandSweep(float radius, float damage)
        {
            if (!handL || !handR) return false;
            var l = handL.position;
            var r = handR.position;
            if (Time.frameCount - handSweepFrame > 2) { prevHandL = l; prevHandR = r; } // first frame of a swing
            handSweepFrame = Time.frameCount;
            bool right = (r - prevHandR).sqrMagnitude >= (l - prevHandL).sqrMagnitude;
            var from = right ? prevHandR : prevHandL;
            var to = right ? r : l;
            prevHandL = l;
            prevHandR = r;
            HitPlayerCapsule(from, to, radius, damage, true);
            return true;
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
            if (enhancedFx) KaijuAttackFX.RangeRing(transform, tailRange, new Color(1f, 0.55f, 0.2f, 1f), tailWindup + tailSwingTime * 0.6f);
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
            float nextAir = 0f;
            TrailRenderer tipTrail = null, midTrail = null;
            if (enhancedFx && rig.tail != null && rig.tail.Length > 2)
            {
                tipTrail = KaijuAttackFX.Trail(rig.tail[rig.tail.Length - 1], "TailArc", Vector3.zero, 16f, 0.35f, new Color(1f, 0.9f, 0.75f), new Color(0.6f, 0.55f, 0.5f));
                midTrail = KaijuAttackFX.Trail(rig.tail[rig.tail.Length / 2], "TailArc", Vector3.zero, 12f, 0.3f, new Color(1f, 0.75f, 0.45f), new Color(0.5f, 0.45f, 0.4f));
                KaijuAttackFX.SetEmitting(tipTrail, true);
                KaijuAttackFX.SetEmitting(midTrail, true);
            }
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
                        if (segs[i]) HitPlayerSphere(segs[i].position, tailHitRadius + (segs.Length - i) * 0.5f, tailDamage, true, true);
                    if (t >= nextCity)
                    {
                        nextCity = t + 0.1f;
                        var tip = segs[segs.Length - 1];
                        var mid = segs[segs.Length / 2];
                        // Along the animated tail's path; each building / piece once per swing.
                        if (tip) DestructionUtility.Explode(tip.position, 10f, tailBuildingDamage, 14f, CombatLayers.WorldMask, cityHits);
                        if (mid) DestructionUtility.Explode(mid.position, 9f, tailBuildingDamage, 14f, CombatLayers.WorldMask, cityHits);
                    }
                    if (enhancedFx && t >= nextAir)
                    {
                        // air pressure: dust whipped off the street under the sweeping tail
                        nextAir = t + 0.05f;
                        var tip = segs[segs.Length - 1];
                        if (tip) DebrisManager.Instance.EmitDust(GroundPoint(tip.position) + Vector3.up * 2f, 9f, 3);
                    }
                }
                yield return null;
            }
            KaijuAttackFX.SetEmitting(tipTrail, false);
            KaijuAttackFX.SetEmitting(midTrail, false);
            rig.tailLift = 0f;
            rig.tailCoil = 0f;
            yield return Recover();
        }

        /// <summary>
        /// Charge orb centre: just in front of the mouth along the head -> mouth direction of the animated bones (follows
        /// every head movement, never buried in the jaw, never floating off where the beam aims).
        /// </summary>
        private Vector3 OrbPoint(float orbSize)
        {
            var head = HeadBone;
            if (!head) return Mouth.position + transform.forward * (orbSize * 0.42f + 0.8f);
            // Lizard biped head bone: -X runs from the skull out along the snout, +Y points under the jaw (measured).
            // The rig's "Mouth" marker sits off to the side of the jaw, so the snout is taken from the bone itself: the orb
            // rides on the animated head every frame, just in front of the open mouth.
            var dir = -head.right;
            var tip = head.position + dir * snoutLength + head.up * 1.5f;
            return tip + dir * (orbSize * 0.5f + 0.6f);
        }

        [Tooltip("Head bone -> snout tip distance (m) for the beam orb / beam origin.")]
        public float snoutLength = 9f;
        private Transform headBone;
        private Transform HeadBone => headBone ? headBone : (headBone = FindDeep(transform, "Bip01 Head"));

        private IEnumerator BeamRoutine()
        {
            State = KaijuState.BeamCharge;
            nextBeamTime = float.MaxValue; // set properly when the beam ends
            beam.HideAim(); // no aim laser / path preview: the growing orb and its light are the telegraph
            extraMove = Vector3.zero;
            pushVel = Vector3.zero;

            // --- 1) brace: the kaiju stops dead (no walking, no shove), squares up to the robot, jaw parts slightly.
            float t = 0f;
            while (t < beamBrace)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / beamBrace);
                extraMove = Vector3.zero;
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed, Time.deltaTime);
                rig.beamRear = 0.12f * u;
                rig.jawOpen = 0.15f * u;
                rig.spineGlow = 0.15f * u;
                yield return null;
            }

            // --- 2) charge: planted; only the head / upper body track the robot (body turns only past the head limit).
            // An energy orb forms in front of the mouth, grows and throbs while energy gathers.
            beam.BeginCharge(Mouth.position);
            Vector3 tracked = HasTarget() ? (TargetPoint() - Mouth.position).normalized : transform.forward;
            t = 0f;
            while (t < beamCharge)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / beamCharge);
                float pulse = 0.5f + 0.5f * Mathf.Sin(t * Mathf.Lerp(8f, 34f, u));
                extraMove = Vector3.zero;
                tracked = TrackTarget(tracked, Time.deltaTime);
                if (Mathf.Abs(Vector3.SignedAngle(Flat(transform.forward), Flat(tracked), Vector3.up)) > beamHeadYawLimit * 0.6f)
                    TurnToward(Flat(tracked), beamBodyTurnSpeed, Time.deltaTime);
                rig.aimDir = tracked;
                rig.aimWeight = 1f;
                rig.spineGlow = Mathf.Lerp(0.15f, 1f, u) * Mathf.Lerp(0.5f, 1f, pulse);
                rig.beamRear = 0.25f * Mathf.Clamp01(u * 3f);
                rig.jawOpen = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u * 1.6f));
                float orbSize = Mathf.Lerp(2f, beamOrbSize, Mathf.Sqrt(u)) * (0.9f + 0.2f * pulse);
                var orbPos = OrbPoint(orbSize);
                beam.ShowOrb(orbPos, orbSize, u, pulse, false);
                beam.SetMouthGlow(orbPos, u * (0.6f + 0.4f * pulse));
                beam.ChargeFx(orbPos, u);
                yield return null;
            }

            // --- 3) lock: aim frozen, full orb flickers white for a beat (last cue to dodge), then it fires.
            State = KaijuState.BeamLock;
            CombatFX.Play(CombatFX.Sfx.Charge, Mouth.position, 0.6f, 1.5f);
            t = 0f;
            while (t < beamLock)
            {
                t += Time.deltaTime;
                extraMove = Vector3.zero;
                rig.aimDir = tracked;
                rig.aimWeight = 1f;
                rig.jawOpen = 1f;
                rig.spineGlow = 1f;
                float lockSize = beamOrbSize * (1.05f + 0.12f * Mathf.Sin(t * 60f));
                var orbPos = OrbPoint(lockSize);
                beam.ShowOrb(orbPos, lockSize, 1f, 1f, true);
                beam.SetMouthGlow(orbPos, 1f);
                yield return null;
            }

            // --- fire: the beam leaves the orb at the mouth and keeps tracking the robot at beamTrackDegPerSec
            // (head + upper body turn; the body stays planted unless the head would twist past its limit).
            State = KaijuState.BeamFire;
            BeamOnCover = false;
            beam.BeginFire(OrbPoint(beamOrbSize));
            BgmDirector.Duck(0.6f, 0.35f); // Revision14: the beam cuts in over the music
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

                // The beam leaves from the orb's centre at the mouth (same point every frame as the orb).
                // Revision11: exactly where the charged orb sat (no jump between the charge and the fire)
                float fireOrb = beamOrbSize * (0.65f + 0.1f * Mathf.Sin(t * 50f));
                var origin = OrbPoint(r11Attacks ? beamOrbSize : beamOrbSize * 0.7f);
                beam.ShowOrb(origin, fireOrb, 1f, 1f, false);
                if (t >= nextTick)
                {
                    nextTick = t + beamTick;
                    DestructionUtility.BeamResult r;
                    // Revision11: more city damage per tick (pieces and sections alike) and a wider bite, so a beam resting on a
                    // wall keeps widening the hole; robot damage (BeamHitPlayer) and the tracking are unchanged
                    float cityMul = r11Attacks ? r11BeamBuildingMultiplier : 1f;
                    using (CowMeat.City.Building.Local(r11Attacks ? r11BeamHoleRadius : beamRadius + 1f)) // section buildings: the beam bores a hole where it rests
                        r = DestructionUtility.FireBeam(origin, dir, beamLength, beamRadius, beamWorldDamage * cityMul, beamPenetration,
                                                        CombatLayers.WorldMask, beamDetachBelowPower, beamSectionDamageScale);
                    BeamCityTicks++;
                    lastDist = Vector3.Distance(origin, r.end);
                    impactVisible = r.stopped;
                    // The robot is not in the world mask: if it stands in front of the world hit, the beam ends on it.
                    // Only what is in front of the beam's end is hit (cover behind a surviving wall works).
                    float robotDist = BeamHitPlayer(origin, dir, lastDist, beamPlayerDps * beamTick);
                    if (robotDist >= 0f && robotDist < lastDist)
                    {
                        lastDist = robotDist;
                        impactVisible = true;
                    }
                    // Revision14 (HUD hint): the beam is aimed at the robot but a building in between takes it
                    BeamOnCover = r.stopped && !(robotDist >= 0f) && HasTarget()
                                  && Vector3.Angle(dir, TargetPoint() - origin) < 8f && Vector3.Distance(origin, TargetPoint()) > lastDist + 5f;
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
                // Revision11: a real low crouch on the bones (knees bend, pelvis tips and sinks, spine / neck reach forward,
                // tail lifts for balance), reaching full depth early so the cue reads well before the charge
                if (r11Attacks) rig.ramCrouch = r11RamCrouch * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u * 1.7f));
                if (HasTarget()) TurnToward(Flat(AimPointWithLead(ramSpeed) - transform.position), turnSpeed * 1.5f, Time.deltaTime);
                extraMove = -transform.forward * 5f * (1f - u);
                if (enhancedFx && Time.frameCount % 4 == 0) DebrisManager.Instance.EmitDust(transform.position + Vector3.up * 2f, 14f, 2); // pawing the street
                if (r11Attacks && Time.frameCount % 3 == 0)
                {
                    // feet dig in: dust kicked back from both feet, growing toward the launch
                    var dm = DebrisManager.Instance;
                    dm.EmitDust(transform.position - transform.forward * 8f + transform.right * 9f + Vector3.up, 8f + 10f * u, 1);
                    dm.EmitDust(transform.position - transform.forward * 8f - transform.right * 9f + Vector3.up, 8f + 10f * u, 1);
                    if (u > 0.6f) CowMeat.Player.ThirdPersonCamera.Shake(0.25f * u, 0.06f);
                }
                yield return null;
            }
            rig.redFlash = 0f;
            if (r11Attacks)
            {
                // launch: the street bursts behind the feet, a pressure ring, heavy thud
                var lp = transform.position;
                DebrisManager.Instance.EmitCloud(lp - transform.forward * 12f + Vector3.up * 3f, 18f, 10, 14f);
                DebrisManager.Instance.EmitChips(lp - transform.forward * 10f, new Vector3(12f, 2f, 12f), 24);
                KaijuAttackFX.Ring(lp, 8f, 60f, 140f, new Color(0.9f, 0.8f, 0.65f, 0.9f), 4f, 1.5f, true);
                CombatFX.Play(CombatFX.Sfx.Heavy, lp + Vector3.up * 10f, 1f, 0.55f);
                KaijuShockwave.ShakeAt(lp, 1.4f, 0.3f);
            }

            State = KaijuState.Ram;
            int wallsBroken = 0;
            float nextBreach = 0f, blockedFor = 0f;
            float nextRamFx = 0f;
            var dir = Flat(transform.forward).normalized;
            swingHits.Clear();
            cityHits.Clear();
            bool hitRobot = false, hitWall = false;
            t = 0f;
            while (t < ramDuration)
            {
                t += Time.deltaTime;
                float speed = ramSpeed * Mathf.Clamp01(t / (r11Attacks ? Mathf.Max(0.02f, r11RamAccelTime) : 0.2f)) * Mathf.Clamp01((ramDuration - t) / 0.25f);
                if (r11Attacks) rig.ramCrouch = r11RamCrouch * 0.7f; // stays low through the charge
                RamSpeedNow = speed;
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
                    var robot = h.GetComponent<CowMeat.Player.PlayerRobotController>();
                    // Revision08: reaction + throw in the contact frame, before the damage event (as the claw does)
                    if (instantHitReaction && robot)
                    {
                        robot.MeleeHitReaction(point, dir);
                        // Revision09: a real throw along the charge - low damping, strong building impacts; it ends when
                        // the robot comes to rest (or hits something), not on a timer
                        if (r11Attacks)
                        {
                            // Revision11: a heavy flight - very fast, gravity / buildings end it (see PlayerRobotController.MarkHeavyFlight)
                            robot.ApplyKnockback(dir * r11RamKnockback + Vector3.up * r11RamLift, 0.9f, r11RamKnockDamping, r11RamKnockBuildingScale);
                            robot.MarkHeavyFlight(r11FlightMaxTravel);
                        }
                        else if (r9Combat) robot.ApplyKnockback(dir * ramKnockback + Vector3.up * ramLift, 0.9f, ramKnockDamping, ramKnockBuildingScale);
                        else robot.ApplyKnockback(dir * ramKnockback + Vector3.up * ramLift, 0.9f);
                        NotifyRobotKnockback();
                    }
                    h.ApplyDamage(ramDamage, point);
                    BgmDirector.Duck(0.58f, 0.15f); // Revision14
                    if (FirstContactTime < 0f) FirstContactTime = Time.time;
                    DebugContact?.Invoke(point);
                    CombatFX.Hit(point, new Color(1f, 0.4f, 0.15f), 2f, CombatFX.Sfx.Heavy);
                    if (enhancedFx) KaijuAttackFX.RobotImpact(point, new Color(1f, 0.45f, 0.15f), 2f);
                    if (!instantHitReaction) CombatFX.HitStop(0.08f);
                    CowMeat.Player.ThirdPersonCamera.Shake(2.2f, 0.4f);
                    if (!instantHitReaction && robot) { robot.ApplyKnockback(dir * ramKnockback + Vector3.up * ramLift, 0.9f); NotifyRobotKnockback(); }
                }
                if (hitRobot) break;
                if (enhancedFx && t >= nextRamFx)
                {
                    // speed: dust torn up around the feet, a pressure flash ahead of the head
                    nextRamFx = t + 0.05f;
                    var dm = DebrisManager.Instance;
                    dm.EmitCloud(transform.position - dir * 6f + Vector3.up * 3f, 12f, 2, 10f);
                    dm.EmitDust(transform.position + transform.right * 10f + Vector3.up, 6f, 1);
                    dm.EmitDust(transform.position - transform.right * 10f + Vector3.up, 6f, 1);
                }
                if (r9Combat)
                {
                    // Revision09: the charge opens everything in front of it every few frames (real openings + a blast on the
                    // supports), so one building does not stop it; only a wall that will not open stops it
                    if (t >= nextBreach)
                    {
                        nextBreach = t + 0.05f;
                        int broken = BreachAhead(dir);
                        if (broken > 0)
                        {
                            var bp = transform.position + dir * (cc.radius + 6f) + Vector3.up * 18f;
                            DestructionUtility.Explode(bp, 14f, ramBreachDamage, 16f, CombatLayers.WorldMask, cityHits);
                            if (Time.time >= nextBreachFx)
                            {
                                nextBreachFx = Time.time + 0.15f;
                                if (enhancedFx) KaijuAttackFX.BuildingImpact(bp, -dir, r11Attacks ? 2f : 1.5f);
                                if (r11Attacks)
                                {
                                    // Revision11: big slabs and a dust wall thrown off the facade it ploughs through
                                    var dm = DebrisManager.Instance;
                                    dm.EmitChunks(new Bounds(bp, new Vector3(18f, 26f, 8f)), dir * 22f + Vector3.up * 8f, 14f, 18);
                                    dm.EmitCloud(bp - dir * 6f, 18f, 8, 14f);
                                }
                                CombatFX.Play(CombatFX.Sfx.Crash, bp, 1f, Random.Range(0.75f, 0.9f));
                                KaijuShockwave.ShakeAt(bp, 1.6f, 0.25f);
                            }
                            wallsBroken++;
                            RamWallsBroken++;
                            blockedFor = 0f;
                        }
                    }
                    blockedFor = BlockedByBuilding ? blockedFor + Time.deltaTime : 0f;
                    if (t > 0.15f && blockedFor > ramBlockedStop) { hitWall = true; break; }
                    yield return null;
                    continue;
                }
                if (t > 0.15f && BlockedByBuilding)
                {
                    if (wallsBroken < ramBreakWalls && BreachAhead(dir) > 0)
                    {
                        // Revision08: the ram ploughs through (real openings), losing a little speed per wall
                        wallsBroken++;
                        RamWallsBroken++;
                        var bp = blockedPoint;
                        DestructionUtility.Explode(bp + Vector3.up * 12f, 14f, ramBuildingDamage * 0.5f, 14f, CombatLayers.WorldMask, cityHits);
                        if (enhancedFx) KaijuAttackFX.BuildingImpact(bp + Vector3.up * 14f, -dir, 1.6f);
                        CombatFX.Play(CombatFX.Sfx.Crash, bp, 1f, 0.8f);
                        KaijuShockwave.ShakeAt(bp, 1.8f, 0.3f);
                        blockedTime = -10f;
                        t = Mathf.Min(t, ramDuration * 0.6f); // keeps going after the breach
                        yield return null;
                        continue;
                    }
                    hitWall = true;
                    break;
                }
                yield return null;
            }
            extraMove = Vector3.zero;
            RamSpeedNow = 0f;
            rig.beamRear = 0f;
            rig.ramCrouch = 0f;

            if (hitWall)
            {
                var p = blockedPoint;
                DestructionUtility.Explode(p + Vector3.up * 10f, 16f, ramBuildingDamage, 14f, CombatLayers.WorldMask, cityHits);
                DestructionUtility.Explode(p + Vector3.up * 30f, 14f, ramBuildingDamage * 0.6f, 14f, CombatLayers.WorldMask, cityHits);
                DebrisManager.Instance.EmitCloud(p + Vector3.up * 10f, 12f, 6, 6f);
                if (enhancedFx) KaijuAttackFX.BuildingImpact(p + Vector3.up * 14f, -dir, 2f);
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
            yield return new WaitForSeconds(Random.Range(min, max) * RestScale * R21RestFactor(max)); // Revision13: shorter rests when enraged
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

        private void TryHit(Collider c, float damage, Vector3 from, bool parryable = false, bool strong = false)
        {
            var h = c.GetComponentInParent<Health>();
            if (h == null || !h.IsHostileTo(Team.Kaiju) || h.Invulnerable || swingHits.Contains(h)) return;
            swingHits.Add(h); // only after a real hit: dodging (i-frames) during the window does not consume the swing
            var point = c.ClosestPoint(from);
            var robot = h.GetComponent<CowMeat.Player.PlayerRobotController>();
            if (robot)
            {
                var shove = Flat(h.transform.position - transform.position);
                shove = shove.sqrMagnitude > 1e-3f ? shove.normalized : transform.forward;
                // Revision09: each claw direction throws the robot its own way (first swipe to the left, second to the right)
                if (r9Combat && swingSide != 0f) shove = (shove + transform.right * swingSide * clawSideShove).normalized;
                var ex = CowMeat.Combat.MeleeExchange.Instance;
                if (ex && ex.KaijuMeleeHit() == CowMeat.Combat.MeleeExchange.Reaction.Stagger) robot.ExchangeStun(ex.firstHitStun);
                // Reaction first, in the same frame as the contact: the hit pose / shove start with the damage flash.
                robot.MeleeHitReaction(point, shove);
                h.ApplyDamage(damage, point);
                if (FirstContactTime < 0f) FirstContactTime = Time.time;
                DebugContact?.Invoke(point);
                // Normal hit: short heavy shove; tail: real knockback (strong, can hit buildings), no stun-lock chains.
                if (strong && Time.time >= knockLockUntil)
                {
                    robot.ApplyKnockback(shove * tailKnockback + Vector3.up * 6f, tailKnockbackStun);
                    NotifyRobotKnockback();
                }
                else robot.ApplyHitImpulse(shove * clawPush);
                CombatFX.Hit(point, new Color(1f, 0.35f, 0.15f), 1.5f, CombatFX.Sfx.Heavy);
                if (enhancedFx) KaijuAttackFX.RobotImpact(point, strong ? new Color(0.85f, 0.8f, 0.6f) : new Color(1f, 0.35f, 0.15f), strong ? 1.3f : 1f);
                // The hit-stop froze the whole game (timeScale 0) right after the robot's reaction started: the hit pose
                // and the shove stood still for 35 ms. Revision08 drops it for robot hits (the flash / shake carry the weight).
                if (!instantHitReaction) CombatFX.HitStop(0.035f);
                return;
            }
            h.ApplyDamage(damage, point);
            CombatFX.Hit(point, new Color(1f, 0.35f, 0.15f), 1.5f, CombatFX.Sfx.Heavy);
            CombatFX.HitStop(0.06f);
        }

        private void HitPlayerSphere(Vector3 center, float radius, float damage, bool parryable = false, bool strong = false)
        {
            DebugVolume?.Invoke(center, center, radius);
            int n = Physics.OverlapSphereNonAlloc(center, radius, Buf, CombatLayers.KaijuAttackMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                TryHit(Buf[i], damage, center, parryable, strong);
                if (State == KaijuState.Stagger) return; // parried: this swing is over
            }
        }

        private void HitPlayerCapsule(Vector3 a, Vector3 b, float radius, float damage, bool parryable = false)
        {
            DebugVolume?.Invoke(a, b, radius);
            int n = Physics.OverlapCapsuleNonAlloc(a, b, radius, Buf, CombatLayers.KaijuAttackMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                TryHit(Buf[i], damage, (a + b) * 0.5f, parryable);
                if (State == KaijuState.Stagger) return; // parried: this swing is over
            }
        }

        /// <summary>
        /// Interrupts whatever the kaiju is doing (attack coroutines stop, beam / held debris / pose params are cleaned up)
        /// and staggers it for <paramref name="seconds"/>, pushed slightly along <paramref name="pushDir"/>.
        /// Used by the robot's parry and booster punch. Ignored once dead.
        /// </summary>
        public void Stun(float seconds, Vector3 pushDir) => Stun(seconds, pushDir, 10f);

        /// <summary>Stun with an explicit shove speed along pushDir (booster punch: strong, parry: light).</summary>
        public void Stun(float seconds, Vector3 pushDir, float pushSpeed) => Stun(seconds, pushDir, pushSpeed, 0f, false);

        /// <summary>Stun variant: <paramref name="headDown"/> 0..1 dips the head (head stagger), knockDown kneels.</summary>
        public void Stun(float seconds, Vector3 pushDir, float pushSpeed, float headDown, bool knockDown)
        {
            if (State == KaijuState.Dead) return;
            if (DeferStunDuringEnrage(seconds, pushDir, pushSpeed, headDown, knockDown)) return; // Revision13: after the roar
            bool wasBeam = IsBeamActive;
            StopAllCoroutines();
            extraMove = Vector3.zero;
            if (beam) beam.HideAll();
            if (wasBeam) nextBeamTime = Time.time + beamCooldown;
            if (heldChunk) { heldChunk.Drop(); heldChunk = null; }
            DropHeldRobot();
            if (rig)
            {
                rig.armRaise = rig.armStrike = rig.tailLift = rig.tailCoil = rig.redFlash = rig.jawOpen = rig.spineGlow = 0f;
                rig.beamRear = 0f;
                rig.aimWeight = 0f;
            }
            staggerAccum = 0f;
            pushDir.y = 0f;
            if (pushDir.sqrMagnitude < 1e-3f) pushDir = -transform.forward;
            pushDir.Normalize();
            if (rig) rig.HitFrom(pushDir, 1.2f);
            if (pushSpeed > 0f) Push(pushDir * pushSpeed);
            StartCoroutine(StunRoutine(seconds, headDown, knockDown));
        }

        private IEnumerator StunRoutine(float seconds, float headDown, bool knockDown)
        {
            State = KaijuState.Stagger; // KaijuRig plays the hit clip; the shove runs through pushVel
            if (knockDown && rig) rig.kneel = 1f;
            float t = 0f;
            while (t < seconds)
            {
                t += Time.deltaTime;
                if (rig)
                {
                    rig.redFlash = 0f;
                    // Head drops fast, comes back up in the last third.
                    if (headDown > 0f) rig.beamRear = -0.9f * headDown * Mathf.Clamp01(Mathf.Min(t / 0.25f, (seconds - t) / (seconds * 0.35f)));
                }
                yield return null;
            }
            if (rig)
            {
                rig.beamRear = 0f;
                if (knockDown) rig.kneel = 0.3f; // gets up, but stays low and slow on two broken legs
            }
            State = KaijuState.Chase;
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
            if (!hit.Invulnerable) ReportContact(point);
            return Mathf.Max(hitDist, 1f);
        }

        // ------------------------------------------------------------------ health reactions

        private void OnDamaged(float amount, Vector3 point)
        {
            if (State == KaijuState.Dead) return;
            if (rig) rig.Hit(amount / 150f);
            CheckEnrage(); // Revision13 phase 2
            recentDamage += amount;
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
            if (CowMeat.Combat.VictoryCinematic.HandlesKaijuDeath)
            {
                // Revision10: everything stops safely; the victory cinematic stages the collapse (no die clip, no blanket
                // crush of the block - it only damages what it really lands on)
                StopAllCoroutines();
                if (heldChunk) { heldChunk.Drop(); heldChunk = null; }
                DropHeldRobot();
                if (beam) beam.HideAll();
                extraMove = Vector3.zero;
                pushVel = Vector3.zero;
                RamSpeedNow = 0f;
                cc.enabled = false;
                State = KaijuState.Dead;
                if (rig)
                {
                    rig.walk = rig.armRaise = rig.armStrike = rig.spineGlow = rig.redFlash = rig.tailLift = rig.tailCoil = rig.beamRear = 0f;
                    rig.aimWeight = 0f;
                    rig.swipeT = -1f;
                }
                ClawTrails(false);
                return;
            }
            StopAllCoroutines();
            if (heldChunk) { heldChunk.Drop(); heldChunk = null; }
            DropHeldRobot();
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

        // ------------------------------------------------------------------ new attacks

        /// <summary>
        /// Ground Slam: ~1 s telegraph (rears up, red flash, claw raised; attack1 timed so its down-strike + stomp land at
        /// the slam), then a shockwave ring runs out along the ground from in front of the kaiju. The ring hits the robot
        /// only where it passes and only near the ground: jump / hover over it, or dash through it (i-frames).
        /// </summary>
        private IEnumerator SlamRoutine()
        {
            State = KaijuState.SlamWindup;
            nextSlamTime = Time.time + slamCooldown;
            CombatFX.Play(CombatFX.Sfx.Heavy, transform.position + Vector3.up * 30f, 0.7f, 0.5f);
            float t = 0f;
            while (t < slamWindup)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / slamWindup);
                rig.redFlash = 0.6f + 0.4f * Mathf.Sin(t * 26f);
                rig.beamRear = 0.7f * Mathf.SmoothStep(0f, 1f, u); // rears up before coming down
                rig.spineGlow = 0.6f * u;
                if (u < 0.6f && HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed, Time.deltaTime);
                yield return null;
            }

            State = KaijuState.Slam;
            rig.redFlash = 0f;
            rig.beamRear = -0.6f; // slams forward
            var center = GroundPoint(transform.position + transform.forward * slamCenterForward);
            cityHits.Clear();
            DestructionUtility.Explode(center + Vector3.up * 6f, 16f, slamBuildingDamage * 1.5f, 10f, CombatLayers.WorldMask, cityHits);
            var dm = DebrisManager.Instance;
            dm.EmitCloud(center + Vector3.up * 2f, 14f, 10, 16f);
            dm.EmitChunks(new Bounds(center, new Vector3(20f, 4f, 20f)), Vector3.up * 12f, 10f, 14);
            CombatFX.Play(CombatFX.Sfx.Crash, center, 1f, 0.7f);
            CombatFX.Play(CombatFX.Sfx.Heavy, center, 1f, 0.6f);
            KaijuShockwave.ShakeAt(center, 2.4f, 0.5f);
            KaijuShockwave.Spawn(this, center, new KaijuShockwave.Settings
            {
                startRadius = 6f, maxRadius = slamRingMaxRadius, speed = slamRingSpeed, width = slamRingWidth, hitHeight = slamHitHeight,
                damage = slamDamage, stun = slamStun, push = slamPush,
                buildingDamage = slamBuildingDamage, buildingRange = slamBuildingRange,
                color = enhancedFx ? new Color(1f, 0.7f, 0.3f, 1f) : new Color(1f, 0.75f, 0.45f, 0.9f),
                lineWidth = enhancedFx ? slamRingWidth : 5f, lineHeight = 1.5f, dust = true, glow = enhancedFx ? 2.2f : 0f,
            });
            if (enhancedFx)
            {
                // ground impact: white-hot flash, an energy ring racing just behind the damage band, heavy dust
                KaijuAttackFX.Burst(center + Vector3.up * 6f, new Color(1f, 0.75f, 0.4f), 60f, 0.3f);
                KaijuAttackFX.Burst(center + Vector3.up * 4f, Color.white, 26f, 0.15f, false);
                KaijuAttackFX.Ring(center, 4f, slamRingMaxRadius * 0.85f, slamRingSpeed * 0.9f, new Color(1f, 0.45f, 0.15f, 1f), 3f, 3.5f, false);
                dm.EmitCloud(center + Vector3.up * 3f, 26f, 14, 26f);
            }
            yield return new WaitForSeconds(0.4f);
            rig.beamRear = 0f;
            rig.spineGlow = 0f;
            yield return Recover(0.8f, 1.2f);
        }

        /// <summary>
        /// Debris Throw: lean down and pick up a settled rubble chunk nearby (a copy; the original is hidden, so nothing is
        /// counted twice) or tear up a street slab, raise it into the right hand, swing (attack1 timed so the release is
        /// at the end of the windup) and lob it on a ballistic arc at where the robot is at release (no lead).
        /// </summary>
        private IEnumerator ThrowRoutine()
        {
            State = KaijuState.ThrowPickup;
            nextThrowTime = Time.time + throwCooldown;
            var f = transform.forward;
            KaijuThrownDebris chunk;
            if (r11Attacks)
            {
                // Revision11: always a big piece - real rubble of a broken building first (small bits skipped), else a
                // large concrete + steel slab torn out of the street
                chunk = KaijuThrownDebris.FromRubble(transform.position + f * 30f, throwSearchRadius, r11DebrisMinSize, r11DebrisMaxSize, r11DebrisMaxCarry);
                if (!chunk)
                {
                    float side = Random.value < 0.5f ? -1f : 1f;
                    chunk = KaijuThrownDebris.LargeFallback(GroundPoint(transform.position + f * 30f + transform.right * side * 12f), r11DebrisSize);
                }
                chunk.large = true;
                chunk.radius = Mathf.Max(chunk.radius, Mathf.Clamp(r11DebrisSize * 0.4f, 6f, 14f));
                chunk.damage = r11DebrisDamage;
                chunk.knockback = r11DebrisKnockback;
                chunk.stun = 0.8f;
                chunk.buildingDamage = r11DebrisBuildingDamage;
                chunk.buildingRadius = r11DebrisBlastRadius;
            }
            else
            {
                chunk = KaijuThrownDebris.FromRubble(transform.position + f * 30f, throwSearchRadius, 4f, 22f);
                if (!chunk)
                {
                    float side = Random.value < 0.5f ? -1f : 1f;
                    chunk = KaijuThrownDebris.Fallback(GroundPoint(transform.position + f * 28f + transform.right * side * 10f), throwChunkSize);
                }
                chunk.damage = throwDamage;
                chunk.knockback = throwKnockback;
                chunk.buildingDamage = throwBuildingDamage;
            }
            chunk.gravity = throwGravity;
            heldChunk = chunk;
            var hand = weak && weak.ArmDisabled(false) ? (handL ? handL : Mouth) : (handR ? handR : Mouth);
            chunk.Hold(this, hand, throwPickupTime, Vector3.down * 2f);
            CombatFX.Play(CombatFX.Sfx.Crumble, chunk.transform.position, 0.8f, 0.8f);

            float t = 0f;
            while (t < throwPickupTime)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / throwPickupTime);
                rig.beamRear = -0.7f * Mathf.Sin(u * Mathf.PI); // bends down to it, comes back up
                rig.redFlash = 0.3f + 0.3f * Mathf.Sin(t * 20f);
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed, Time.deltaTime);
                yield return null;
            }

            State = KaijuState.ThrowWindup; // KaijuRig starts attack1 so the release is at the end of this windup
            t = 0f;
            while (t < throwWindup)
            {
                t += Time.deltaTime;
                rig.redFlash = 0.6f + 0.4f * Mathf.Sin(t * 30f);
                rig.beamRear = 0.3f * Mathf.Clamp01(t / throwWindup);
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed * 1.3f, Time.deltaTime);
                yield return null;
            }

            State = KaijuState.Throw;
            rig.redFlash = 0f;
            rig.beamRear = 0f;
            if (chunk)
            {
                var target = HasTarget() ? Target.transform.position + Vector3.up * 20f : transform.position + f * 150f;
                if (tacticalAI && HasTarget())
                {
                    // Revision08: part of the robot's motion (airborne: toward where it comes down), never an exact lead
                    float tf = Mathf.Clamp(Vector3.Distance(chunk.transform.position, target) / 100f * throwTimePer100m, 1.0f, 2.2f);
                    var lead = Vector3.ClampMagnitude(Flat(robotVel) * tf * leadFactor, maxLead);
                    target = Target.transform.position + lead;
                    target.y = (Robot && Robot.IsAirborne ? GroundPoint(target).y : Target.transform.position.y) + 20f;
                }
                float d = Vector3.Distance(chunk.transform.position, target);
                chunk.Launch(target, Mathf.Clamp(d / 100f * throwTimePer100m, 1.0f, 2.2f));
            }
            heldChunk = null;
            yield return new WaitForSeconds(0.3f);
            yield return Recover();
        }

        /// <summary>
        /// Grab &amp; throw: ~1 s reach telegraph (attack1 lunge carries the hand forward), catch window checked against the
        /// real hand bones (a disabled arm cannot catch; dash i-frames / knockback / reprotect dodge it), then the robot is
        /// held at the hand (kept outside the kaiju's body and above the street), lifted while it struggles, and thrown
        /// sideways toward a nearby building through the robot's knockback flight (which damages buildings on impact).
        /// A miss leaves a longer opening.
        /// </summary>
        private IEnumerator GrabRoutine()
        {
            State = KaijuState.GrabWindup; // KaijuRig: attack1 with its hit frame at the end of the windup
            nextGrabTime = Time.time + grabCooldown;
            CombatFX.Play(CombatFX.Sfx.Heavy, transform.position + Vector3.up * 30f, 0.7f, 0.75f);
            var robot = Robot;
            var robotHealth = robot ? robot.GetComponent<Health>() : null;
            bool dodged = false; // dash i-frames late in the reach / in the catch window = clean dodge
            float t = 0f;
            while (t < grabWindup)
            {
                t += Time.deltaTime;
                if (t > grabWindup - 0.15f && robotHealth && robotHealth.Invulnerable && !robot.IsKnockedBack) dodged = true;
                rig.redFlash = 0.5f + 0.5f * Mathf.Sin(t * 26f);
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed * 1.4f, Time.deltaTime);
                yield return null;
            }
            rig.redFlash = 0f;

            // Catch window: a working hand close enough to the robot's capsule.
            State = KaijuState.Grab;
            Transform hand = null;
            t = 0f;
            while (t < grabActive && !hand && !dodged)
            {
                t += Time.deltaTime;
                if (robotHealth && robotHealth.Invulnerable && !robot.IsKnockedBack) { dodged = true; break; }
                if (robot && robot.CanBeGrabbed)
                {
                    var col = robot.GetComponent<CharacterController>();
                    float best = grabHandRadius;
                    for (int s = 0; s < 2; s++)
                    {
                        var hb = s == 0 ? handR : handL;
                        if (!hb || (weak && weak.ArmDisabled(s == 1))) continue;
                        float d = Vector3.Distance(col.ClosestPoint(hb.position), hb.position);
                        if (d < best) { best = d; hand = hb; }
                    }
                }
                if (!hand) yield return null;
            }
            if (!hand)
            {
                yield return Recover(grabMissRecover, grabMissRecover + 0.4f); // whiffed: opening for the player
                yield break;
            }

            // Caught.
            State = KaijuState.GrabHold;
            heldRobot = robot;
            heldValid = robot.transform.position; // the standing robot was clear
            heldBlockedTime = 0f;
            robot.MeleeHitReaction(hand.position, Vector3.zero); // hit pose on the catch frame, before the hold takes over
            robot.BeginGrab();
            var rh = robot.GetComponent<Health>();
            rh.ApplyDamage(grabDamage, hand.position);
            CombatFX.Hit(hand.position, new Color(1f, 0.45f, 0.2f), 1.8f, CombatFX.Sfx.Heavy);
            if (FirstContactTime < 0f) FirstContactTime = Time.time;
            DebugContact?.Invoke(hand.position);
            if (enhancedFx) KaijuAttackFX.RobotImpact(hand.position, new Color(1f, 0.45f, 0.2f), 1.6f);
            if (!instantHitReaction) CombatFX.HitStop(0.07f);
            CowMeat.Player.ThirdPersonCamera.Shake(1.6f, 0.3f);
            Vector3 throwDir = FindThrowDir();
            t = 0f;
            float nextStruggle = 0.15f;
            Vector3 swingFrom = Vector3.zero;
            float swingRadius = 0f, swingY = 0f, swingAngle = 0f;
            while (t < grabHoldTime + grabThrowWindup)
            {
                if (!robot || !robot.IsGrabbed || heldRobot != robot) { heldRobot = null; yield return Recover(); yield break; } // died / released
                if (heldBlockedTime > grabBlockedRelease)
                {
                    // Pinned against buildings: let go at the last clear spot (no throw), opening for the player.
                    DropHeldRobot();
                    yield return Recover(grabMissRecover, grabMissRecover + 0.3f);
                    yield break;
                }
                t += Time.deltaTime;
                if (t >= grabHoldTime && State != KaijuState.GrabThrow)
                {
                    State = KaijuState.GrabThrow; // procedural (no attack1: its lunge would drag the kaiju ~40 m): swing round to the throw side
                    if (r9Combat) { var fw = Flat(transform.forward); throwDir = fw.sqrMagnitude > 1e-3f ? fw.normalized : throwDir; } // Revision09: where the kaiju faces
                    var off = Flat(robot.transform.position - transform.position);
                    swingFrom = off.sqrMagnitude > 1e-3f ? off.normalized : transform.forward;
                    swingRadius = Mathf.Max(off.magnitude, cc.radius + robot.GetComponent<CharacterController>().radius + 3f);
                    swingY = robot.transform.position.y;
                    swingAngle = Vector3.SignedAngle(swingFrom, throwDir, Vector3.up);
                    // Swing the way round that is clear of buildings; if neither is, throw straight out from where it is.
                    float other = swingAngle - Mathf.Sign(swingAngle) * 360f;
                    if (!ArcClear(robot, swingFrom, swingRadius, swingY, swingAngle))
                    {
                        if (Mathf.Abs(swingAngle) > 1f && ArcClear(robot, swingFrom, swingRadius, swingY, other)) swingAngle = other;
                        else { swingAngle = 0f; if (!r9Combat) throwDir = swingFrom; } // R9: still thrown forward, from where it is
                    }
                }
                float lift = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / (grabHoldTime * 0.6f)));
                rig.beamRear = State == KaijuState.GrabThrow ? 0.1f : 0.35f * lift; // rears up, lifting the robot
                if (State == KaijuState.GrabThrow)
                {
                    // Procedural swing (not the clip's hand path, which whips across the body): round the kaiju to the throw side.
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - grabHoldTime) / Mathf.Max(0.05f, grabThrowWindup)));
                    var dir = Quaternion.Euler(0f, swingAngle * u, 0f) * swingFrom;
                    var p = transform.position + dir * swingRadius;
                    p.y = Mathf.Max(GroundPoint(p).y + 2f, swingY + Mathf.Sin(u * Mathf.PI) * 4f);
                    PlaceHeld(robot, p, Quaternion.LookRotation(-dir));
                    rig.HitFrom(-dir, 0.5f * Time.deltaTime * 8f); // torso twists with the swing
                }
                else HoldRobotAt(robot, hand, lift);
                if (State == KaijuState.GrabHold && t >= nextStruggle)
                {
                    nextStruggle = t + Random.Range(0.22f, 0.35f);
                    robot.Struggle(hand.position);
                }
                yield return null;
            }

            // Release: knockback flight toward the building (shove away from the body first so it starts outside it).
            heldRobot = null;
            rig.beamRear = 0f;
            rig.HitFrom(-throwDir, 1.2f); // follow-through toward the throw
            var v = r11Attacks ? throwDir * r11GrabThrowSpeed + Vector3.up * r11GrabThrowLift : throwDir * grabThrowSpeed + Vector3.up * grabThrowLift;
            LastThrowFrom = robot.transform.position;
            LastThrowDir = throwDir;
            LastThrowTime = Time.time;
            robot.ThrowFromGrab(SafeReleasePoint(robot, throwDir), v, grabThrowStun, r11Attacks ? r11GrabThrowDamping : grabThrowDamping,
                                grabImpactSelfDamageMax, grabImpactBuildingScale, grabReprotect);
            if (r11Attacks)
            {
                // Revision11: heavy flight (lands by gravity / stops in a wall, never on a timer) + a violent release
                robot.MarkHeavyFlight(r11FlightMaxTravel);
                var rp = robot.transform.position;
                KaijuAttackFX.Burst(rp + Vector3.up * 28f, Color.white, 22f, 0.12f, false);
                DebrisManager.Instance.EmitCloud(rp + Vector3.up * 3f - throwDir * 6f, 18f, 8, 16f);
                KaijuAttackFX.Ring(rp, 6f, 50f, 160f, new Color(1f, 0.85f, 0.6f, 0.85f), 3f, 1.5f, true);
                CombatFX.Play(CombatFX.Sfx.Swing, rp + Vector3.up * 25f, 1f, 0.6f);
            }
            NotifyRobotKnockback();
            CombatFX.Play(CombatFX.Sfx.Heavy, hand.position, 1f, 0.7f);
            if (enhancedFx)
            {
                KaijuAttackFX.Burst(robot.transform.position + Vector3.up * 28f, new Color(1f, 0.7f, 0.4f), 36f, 0.2f);
                DebrisManager.Instance.EmitCloud(robot.transform.position + Vector3.up * 4f, 14f, 6, 14f);
            }
            CowMeat.Player.ThirdPersonCamera.Shake(2f, 0.35f);
            yield return Recover(0.7f, 1.0f);
        }

        /// <summary>Held robot: xz at the hand but outside the kaiju's body radius, feet lifted off the street.</summary>
        private void HoldRobotAt(CowMeat.Player.PlayerRobotController robot, Transform hand, float lift)
        {
            var rc = robot.GetComponent<CharacterController>();
            var center = transform.position;
            var off = Flat(hand.position - center);
            float minR = cc.radius + rc.radius + 3f;
            if (off.magnitude < minR) off = (off.sqrMagnitude > 1e-3f ? off.normalized : transform.forward) * minR;
            var p = center + off;
            float ground = GroundPoint(p).y;
            p.y = ground + grabLiftHeight * lift; // feet lifted off the street (the hand grips the upper body)
            var face = Flat(center - p);
            PlaceHeld(robot, p, face.sqrMagnitude > 1e-3f ? Quaternion.LookRotation(face) : robot.transform.rotation);
        }

        private const int GrabSolidMask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);

        /// <summary>Robot capsule (slightly slimmed) at feet position p overlaps a building / prop.</summary>
        private static bool HeldOverlaps(CharacterController rc, Vector3 p)
        {
            var c = p + rc.center;
            float r = rc.radius * 0.9f;
            float half = Mathf.Max(0f, rc.height * 0.5f - r);
            return Physics.CheckCapsule(c + Vector3.down * half, c + Vector3.up * half, r, GrabSolidMask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// Moves the held robot toward p but never into a building: the furthest clear point between the last clear
        /// position and p (4 steps) is used; a fully blocked move keeps it where it was and counts toward the release.
        /// </summary>
        private void PlaceHeld(CowMeat.Player.PlayerRobotController robot, Vector3 p, Quaternion rot)
        {
            var rc = robot.GetComponent<CharacterController>();
            if (!HeldOverlaps(rc, p)) { heldValid = p; heldBlockedTime = 0f; robot.HoldAt(p, rot); return; }
            heldBlockedTime += Time.deltaTime;
            for (int i = 3; i >= 1; i--)
            {
                var q = Vector3.Lerp(heldValid, p, i / 4f);
                if (!HeldOverlaps(rc, q)) { heldValid = q; break; }
            }
            robot.HoldAt(heldValid, rot);
        }

        /// <summary>Samples the throw swing arc (8 points) for building overlaps.</summary>
        private bool ArcClear(CowMeat.Player.PlayerRobotController robot, Vector3 from, float radius, float y, float angle)
        {
            var rc = robot.GetComponent<CharacterController>();
            for (int i = 1; i <= 8; i++)
            {
                var dir = Quaternion.Euler(0f, angle * i / 8f, 0f) * from;
                var p = transform.position + dir * radius;
                p.y = y;
                if (HeldOverlaps(rc, p)) return false;
            }
            return true;
        }

        /// <summary>Throw direction: a building 45-110 m away, preferably to the side (sideways throw); else a clear side.</summary>
        private Vector3 FindThrowDir()
        {
            const int BuildingMask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            var origin = transform.position + Vector3.up * 25f;
            Vector3 best = Vector3.zero, fallback = transform.right;
            float bestScore = -1f;
            for (int i = 0; i < 24; i++)
            {
                var dir = Quaternion.Euler(0f, i * 15f, 0f) * Vector3.forward;
                float side = 1f - Mathf.Abs(Vector3.Dot(dir, transform.forward)); // 1 = sideways
                if (!Physics.SphereCast(origin, 6f, dir, out var hit, grabThrowMaxDist, BuildingMask, QueryTriggerInteraction.Ignore))
                {
                    if (side > 0.9f) fallback = dir;
                    continue;
                }
                if (hit.distance < grabThrowMinDist) continue;
                bool building = hit.collider.GetComponentInParent<CowMeat.City.IDamageable>() is CowMeat.City.IDamageable d && !(d is Health);
                if (!building) continue;
                float score = side * 2f + 1f - Mathf.Abs(hit.distance - 75f) / 60f;
                if (score > bestScore) { bestScore = score; best = dir; }
            }
            return bestScore >= 0f ? best : Flat(fallback).normalized;
        }

        /// <summary>Release point: the held position, or pulled in toward the kaiju (same side) if it overlaps a building.</summary>
        private Vector3 SafeReleasePoint(CowMeat.Player.PlayerRobotController robot, Vector3 dir)
        {
            var rc = robot.GetComponent<CharacterController>();
            const int Solid = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            float minR = cc.radius + rc.radius + 3f;
            var p = robot.transform.position;
            for (int i = 0; i < 6; i++)
            {
                var c = p + rc.center;
                float half = Mathf.Max(0f, rc.height * 0.5f - rc.radius);
                if (!Physics.CheckCapsule(c + Vector3.down * half, c + Vector3.up * half, rc.radius, Solid, QueryTriggerInteraction.Ignore)) return p;
                var alt = transform.position + dir * minR; // closest spot on the throw side, just outside the body
                p = Vector3.Lerp(p, new Vector3(alt.x, p.y, alt.z), (i + 1) / 6f);
            }
            return p;
        }

        private void DropHeldRobot()
        {
            if (!heldRobot) return;
            var r = heldRobot;
            heldRobot = null;
            // Dropped at the last clear spot (never inside a building); it falls normally from there.
            var at = HeldOverlaps(r.GetComponent<CharacterController>(), r.transform.position) ? heldValid : r.transform.position;
            if (r.IsGrabbed) r.ThrowFromGrab(at, Vector3.zero, 0.3f, 1f, 0f, 1f, grabReprotect);
        }

        /// <summary>
        /// Roar: rears back with the jaw opening (~0.8 s telegraph), then a roar blast: robots within roarRange (also in
        /// the air) take damage and are pushed away through the knockback system; further away = no effect. Only light
        /// damage to facades / props around (no collapse).
        /// </summary>
        private IEnumerator RoarRoutine()
        {
            State = KaijuState.RoarWindup;
            nextRoarTime = Time.time + (Health.Ratio <= 0.5f ? roarCooldownEnraged : roarCooldown);
            closeTime = 0f;
            recentDamage = 0f;
            CombatFX.Play(CombatFX.Sfx.Charge, Mouth.position, 0.9f, 0.45f);
            float t = 0f;
            while (t < roarWindup)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / roarWindup);
                rig.beamRear = Mathf.SmoothStep(0f, 1f, u);
                rig.jawOpen = 0.5f * u;
                rig.spineGlow = u;
                rig.redFlash = 0.4f * (0.5f + 0.5f * Mathf.Sin(t * 22f));
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed, Time.deltaTime);
                yield return null;
            }

            State = KaijuState.Roar;
            rig.redFlash = 0f;
            rig.beamRear = -0.25f;
            rig.jawOpen = 1f;
            var c = GroundPoint(transform.position);
            CombatFX.Play(CombatFX.Sfx.Heavy, Mouth.position, 1f, 0.45f);
            CombatFX.Play(CombatFX.Sfx.Crash, Mouth.position, 0.8f, 0.6f);
            KaijuShockwave.ShakeAt(Mouth.position, 2f, 0.6f);
            var visual = new KaijuShockwave.Settings
            {
                startRadius = 10f, maxRadius = roarRange * 1.15f, speed = 120f, width = 0f, hitHeight = 0f,
                color = new Color(0.55f, 0.6f, 1f, 0.8f), lineWidth = 3f, dust = false,
            };
            visual.lineHeight = Mouth.position.y - c.y;
            KaijuShockwave.Spawn(this, c, visual);
            visual.lineHeight = 2f;
            visual.dust = true;
            visual.speed = 90f;
            visual.color = new Color(0.85f, 0.8f, 0.7f, 0.7f);
            KaijuShockwave.Spawn(this, c, visual);
            if (enhancedFx)
            {
                // Revision08: a blast of air from the throat - bright rings at mouth / chest / street height, a wide
                // translucent pressure band, flash at the jaws
                float mh = Mouth.position.y - c.y;
                KaijuAttackFX.Ring(c, 12f, roarRange * 1.2f, 130f, new Color(0.6f, 0.7f, 1f, 1f), 6f, mh, false);
                KaijuAttackFX.Ring(c, 8f, roarRange * 1.1f, 105f, new Color(0.75f, 0.8f, 1f, 1f), 5f, mh * 0.5f, false);
                KaijuAttackFX.Ring(c, 6f, roarRange, 85f, new Color(1f, 0.95f, 0.85f, 1f), 7f, 2f, true);
                KaijuAttackFX.Ring(c, 10f, roarRange * 1.3f, 70f, new Color(0.9f, 0.9f, 1f, 0.35f), 22f, mh * 0.7f, false);
                KaijuAttackFX.Burst(Mouth.position + transform.forward * 6f, new Color(0.3f, 0.35f, 0.55f), 18f, 0.18f);
            }

            // Robot: inside the range -> damage + push (falloff with distance); outside -> nothing.
            if (HasTarget() && !Target.Invulnerable)
            {
                var p = Target.transform.position;
                var flat = Flat(p - transform.position);
                float d = flat.magnitude;
                if (d <= roarRange && Mathf.Abs(p.y - c.y) < 80f)
                {
                    float k = Mathf.Lerp(1f, 0.5f, d / roarRange);
                    Target.ApplyDamage(roarDamage * k, p + Vector3.up * 25f);
                    ReportContact(p + Vector3.up * 25f);
                    var robot = Robot;
                    if (robot)
                    {
                        var dir = d > 1f ? flat / d : transform.forward;
                        robot.ApplyKnockback(dir * roarKnockback * k + Vector3.up * roarLift, 0.6f);
                        NotifyRobotKnockback();
                    }
                }
            }
            // Facades / props: light blasts on two rings around the kaiju.
            cityHits.Clear();
            foreach (float r in new[] { 28f, 42f })
                for (int i = 0; i < 12; i++)
                {
                    float a = i * Mathf.PI * 2f / 12f;
                    DestructionUtility.Explode(c + new Vector3(Mathf.Cos(a) * r, 10f, Mathf.Sin(a) * r), 6f, roarBuildingDamage, 4f, CombatLayers.WorldMask, cityHits);
                }

            t = 0f;
            while (t < roarHold)
            {
                t += Time.deltaTime;
                rig.spineGlow = 0.8f + 0.2f * Mathf.Sin(t * 40f);
                rig.jawOpen = 1f;
                yield return null;
            }
            rig.jawOpen = 0f;
            rig.beamRear = 0f;
            rig.spineGlow = 0f;
            yield return Recover(0.6f, 1.0f);
        }

        /// <summary>Street level under a point (rubble / buildings ignored).</summary>
        private static Vector3 GroundPoint(Vector3 p)
        {
            return Physics.Raycast(new Vector3(p.x, p.y + 60f, p.z), Vector3.down, out var hit, 200f, 1 << CombatLayers.Ground, QueryTriggerInteraction.Ignore)
                ? hit.point
                : new Vector3(p.x, 0f, p.z);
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
