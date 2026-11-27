using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Robot combat skills (second part of PlayerRobotController):
    ///  Q  Booster Uppercut: costs gauge, ignition windup, straight thrust (auto-aims at the kaiju inside a cone), rising
    ///     uppercut that throws the kaiju's head / upper body back and staggers it. Buildings on the path are broken
    ///     through (wall panels / destructible pieces in the robot's cross-section are knocked out; the robot only keeps
    ///     going where the space really opened - anything left still blocks it). X (ultimate) keeps the old wall stop.
    ///  F  Missiles: hold = aim mode (robot plants, camera holds, cursor picks a weak-point marker, LOCKED after a short
    ///     hover), release = 2 missiles at the locked part (body if none).
    ///  F  Missiles: missileCount homing missiles from the shoulders (RobotMissiles pool).
    /// Movement still goes through the single CharacterController.Move of Update; knockback / death cancel everything.
    /// </summary>
    public partial class PlayerRobotController
    {
        private enum PunchPhase { None, Windup, Charge, Strike, Recovery }

        [Header("Booster Uppercut (Q hold)")]
        [Tooltip("Q held: BOOST per second while the thrust lasts (no extra cost on press). Release / empty gauge = uppercut.")]
        public float boostPunchDrainPerSec = 25f;
        [Tooltip("Steering of the held thrust toward the camera direction (deg/s).")]
        public float boostPunchSteer = 70f;
        [Tooltip("Time from the release to the uppercut's hit frame (s).")]
        public float uppercutStrikeTime = 0.14f;
        [Tooltip("Minimum BOOST needed to start (the hold then drains per second).")]
        public float boostPunchCost = 25f;
        public float boostPunchDamage = 220f;
        public float boostPunchCooldown = 5f;
        [Tooltip("Ignition: the robot plants and the thrusters flare before the charge.")]
        public float boostPunchWindup = 0.15f;
        public float boostPunchSpeed = 150f;
        [Tooltip("Max charge time (distance = speed x time, ~70 m).")]
        public float boostPunchDuration = 0.45f;
        public float boostPunchRecovery = 0.3f;
        public float boostPunchReach = 16f;
        public float boostPunchHeight = 34f;
        public float boostPunchRadius = 14f;
        [Tooltip("Kaiju stagger on hit (s).")]
        public float boostPunchStun = 0.6f;
        [Tooltip("Blast at the wall contact (radius below): punches a hole, does not level a whole building.")]
        public float boostPunchBuildingDamage = 500f;
        public float boostPunchBuildingRadius = 8f;
        [Tooltip("Shove on the kaiju (m/s, decays): moves it several metres; into a building = wall impact.")]
        public float boostPunchPush = 40f;
        [Tooltip("The thrust turns toward the kaiju if it is within this angle of the view direction and in range.")]
        public float boostPunchAutoAimAngle = 35f;
        public float boostPunchAutoAimRange = 150f;

        [Header("Q contact strike (Revision08)")]
        [Tooltip("On: the Q thrust strikes only when the kaiju comes within reach (X's strike motion, see PlayerRobotRig." +
                 "ContactStrike); releasing Q / running out of BOOST out of reach just ends the thrust (no swing at the air). " +
                 "Off: the earlier uppercut on release.")]
        public bool qContactStrike = false;
        [Tooltip("Time from the strike trigger to the fist landing (s).")]
        public float qStrikeTime = 0.16f;
        [Tooltip("Strike trigger reach ahead: fraction of the distance the thrust covers during qStrikeTime (the punch is " +
                 "thrown slightly before contact so the fist lands as the body arrives).")]
        [Range(0f, 1.5f)] public float qStrikeLookahead = 0.7f;
        [Tooltip("Extra reach of the hit volume for the contact strike (the clip's fist ends well ahead of the chest).")]
        public float qStrikeReachBonus = 8f;
        [Tooltip("After the hit frame the fist stays out this long (clip plateau): contact in this window still lands.")]
        public float qStrikeGrace = 0.12f;
        private bool qContactStriking;

        [Header("Q ignition charge (Revision11)")]
        [Tooltip("On: Q first plants the robot and builds booster pressure (coiled torso, low stance, feet braced, mint " +
                 "energy gathering in the nozzles) for qIgnitionTime, then launches. Releasing Q during it cancels safely " +
                 "(no strike, no BOOST spent). Off: the earlier short ignition (boostPunchWindup).")]
        public bool qIgnition = false;
        [Tooltip("Ignition / charge time before the thrust (s).")]
        [Range(0.2f, 1f)] public float qIgnitionTime = 0.5f;
        [Tooltip("Cooldown left after a cancelled ignition (s) - the full cooldown only starts with a real launch.")]
        public float qIgnitionCancelCooldown = 0.35f;
        [Tooltip("Thrust speed multiplier for the first moments after the launch (the launch kick).")]
        public float qLaunchKick = 1.25f;
        private bool qIgniting;
        private float qIgniteT;
        private float nextIgniteFx;

        /// <summary>Revision11 Q ignition in progress (planted, building pressure).</summary>
        public bool IsQIgniting => qIgniting && punchPhase == PunchPhase.Windup;
        /// <summary>Ignition progress 0..1 (pose layer / booster FX).</summary>
        public float QIgnition01 => IsQIgniting ? Mathf.Clamp01(qIgniteT / Mathf.Max(0.05f, qIgnitionTime)) : 0f;
        /// <summary>Time since the last Q launch (booster launch blast / kick), large when none.</summary>
        public float QLaunchAge { get; private set; } = 99f;

        [Header("Charge punch (LMB hold)")]
        [Tooltip("Hold LMB this long to start charging (a click still plays the normal combo at once).")]
        public float chargeStartHold = 0.5f;
        [Tooltip("Total hold time for a full charge (from the press).")]
        public float chargeFullHold = 1.5f;
        public float chargeMinDamage = 120f, chargeMaxDamage = 300f;
        public float chargeReach = 24f, chargeRadius = 17f;
        public float chargeBuildingDamage = 420f, chargeBuildingRadius = 9f;
        public float chargeWindup = 0.12f;

        [Header("Ultimate (X)")]
        public float ultimateMax = 100f;
        [Tooltip("Gauge per point of damage the robot deals to the kaiju (~1250 damage for a full gauge).")]
        public float ultimatePerDamage = 0.08f;
        public float ultimateWindup = 0.6f, ultimateSpeed = 190f, ultimateDuration = 0.6f;
        public float ultimateDamage = 600f, ultimateStun = 1.4f, ultimatePush = 70f;
        public float ultimateBuildingDamage = 800f, ultimateBuildingRadius = 10f;

        [Header("Debug")]
        [Tooltip("Debug mode (testing only, keep OFF): the ultimate gauge stays full, so X can be used again as soon as the " +
                 "previous ultimate ends. Also toggled in play with F9; the HUD shows DEBUG while it is on.")]
        public bool debugInfiniteUltimate = false;
        public bool DebugInfiniteUltimate => debugInfiniteUltimate;
        private bool debugUltimatePrev;

        [Header("Missile aim (F hold)")]
        [Tooltip("Hover a weak-point marker this long while F is held to lock it.")]
        public float missileLockTime = 0.3f;
        [Tooltip("Melee one-blow wall break radius (m): jab / finisher / charge punch (full charge) / uppercut / ultimate.")]
        public float jabBreakRadius = 3.5f, finisherBreakRadius = 5f, chargeBreakRadius = 8f, uppercutBreakRadius = 7f, ultimateBreakRadius = 11f;

        [Header("Missiles (F)")]
        [Tooltip("Missiles per salvo, split evenly over the locked weak points.")]
        public int missileCount = 12;
        public float missileDamage = 25f;
        public float missileBuildingDamage = 90f;
        public float missileCooldown = 12f;
        public float missileSpeed = 140f;
        [Tooltip("Homing turn rate (deg/s): smooth arcs, no sharp turns.")]
        public float missileTurnRate = 90f;
        public float missileLifetime = 5f;

        [Header("Rapid missiles (Revision06): F hold -> 0.2 s lock -> automatic stream")]
        [Tooltip("On: F hold aims, a marker held under the cursor locks, missiles stream at the lock while F is held (ammo rack). Off: the earlier salvo-on-release.")]
        public bool rapidMissiles = false;
        public int missileMaxAmmo = 12;
        [Tooltip("Seconds between missiles in the stream.")]
        public float missileFireInterval = 0.06f;
        [Tooltip("Seconds to reload one missile (12 x 1 s = the former 12 s cooldown).")]
        public float missileReloadInterval = 1f;
        [Tooltip("Cursor over a marker this long locks it.")]
        public float rapidLockTime = 0.2f;
        [Tooltip("Most missiles one F hold can fire (release and press again for more).")]
        public int missilesPerHold = 12;

        private PunchPhase punchPhase;
        private float punchTimer, punchCooldownTimer, punchSpeedNow;
        private Vector3 punchDir;
        private bool punchHit;
        private float missileCooldownTimer;
        private bool charging, ultimateActive, chargeFired;
        private float lmbHeld, chargeLevel, chargeWindupTimer, ultimate;
        private bool chargeFullFlashed;
        private GameObject chargeGlow;
        private Light chargeLight;
        private bool battleOverHandled;

        // ---------------- HUD / read-only ----------------
        public bool BoostPunchActive => punchPhase != PunchPhase.None;
        public bool IsBoostPunching => punchPhase == PunchPhase.Windup || punchPhase == PunchPhase.Charge;
        public float BoostPunchCooldown01 => Mathf.Clamp01(punchCooldownTimer / Mathf.Max(0.01f, boostPunchCooldown));
        public float MissileCooldown01 => Mathf.Clamp01(missileCooldownTimer / Mathf.Max(0.01f, missileCooldown));
        public float BoostPunchCooldownLeft => Mathf.Max(0f, punchCooldownTimer);
        public float MissileCooldownLeft => Mathf.Max(0f, missileCooldownTimer);
        public bool IsCharging => charging;
        public float ChargeLevel01 => chargeLevel;
        public float Ultimate01 => Mathf.Clamp01(ultimate / Mathf.Max(1f, ultimateMax));
        public bool UltimateReady => ultimate >= ultimateMax;
        public bool UltimateActive => ultimateActive && punchPhase != PunchPhase.None;

        /// <summary>Damage the robot dealt to the kaiju (all attacks report it): fills the ultimate gauge.</summary>
        public void GainUltimate(float damage)
        {
            if (dead || ultimateActive) return;
            ultimate = Mathf.Min(ultimateMax, ultimate + damage * ultimatePerDamage);
        }

        // Automation seam (smoke tests): OR-ed with the keyboard, never serialized.
        [System.NonSerialized] public bool simPunch, simMissile, simUltimate; // one-shot presses, cleared when read
        [System.NonSerialized] public bool simMeleeHeld;
        /// <summary>Automation seam: F held (aim mode) and an optional part chosen without the mouse.</summary>
        [System.NonSerialized] public bool simMissileHeld;
        /// <summary>Automation seam: Q held (hold thrust).</summary>
        [System.NonSerialized] public bool simPunchHeld;
        private bool qHeld;
        private float qHoldTime;
        private Quaternion lastCamYaw = Quaternion.identity;
        /// <summary>Q thrust held (BOOST drains per second).</summary>
        public bool IsUppercutHolding => punchPhase == PunchPhase.Charge && !ultimateActive;
        [System.NonSerialized] public CowMeat.Kaiju.KaijuWeakPoints.Part? simMissilePart;

        /// <summary>F held: missile aim mode (camera holds still, cursor free for picking a marker).</summary>
        public static bool MissileAiming { get; private set; }
        private bool missileAimActive, missileHeldPrev;
        private float aimHover, aimSmokeTimer;
        private CowMeat.Kaiju.KaijuWeakPoints.Part? hoverPart;
        private readonly List<CowMeat.Kaiju.KaijuWeakPoints.Part> lockedParts = new List<CowMeat.Kaiju.KaijuWeakPoints.Part>();
        /// <summary>Parts locked in the current missile aim (HUD).</summary>
        public IReadOnlyList<CowMeat.Kaiju.KaijuWeakPoints.Part> LockedParts => lockedParts;
        public bool IsMissileAiming => missileAimActive;

        // ---------------- rapid missiles (ammo rack) ----------------
        private int missileAmmo = -1;
        private float missileReloadTimer, missileFireTimer;
        private int missilesFiredThisHold, rapidIndex;
        private CowMeat.Kaiju.KaijuWeakPoints.Part? rapidTarget;
        public int MissileAmmo { get { if (missileAmmo < 0) missileAmmo = Mathf.Max(0, missileMaxAmmo); return missileAmmo; } }
        /// <summary>Progress of the missile being reloaded (0..1); 0 when the rack is full.</summary>
        public float MissileReload01 => MissileAmmo >= missileMaxAmmo ? 0f : Mathf.Clamp01(missileReloadTimer / Mathf.Max(0.01f, missileReloadInterval));
        public CowMeat.Kaiju.KaijuWeakPoints.Part? RapidTarget => rapidTarget;
        public int MissilesFiredThisHold => missilesFiredThisHold;

        private void UpdateSkills(float dt, Quaternion camYaw, bool mouseActive)
        {
            if (punchCooldownTimer > 0f) punchCooldownTimer -= dt;
            if (missileCooldownTimer > 0f) missileCooldownTimer -= dt;
            QLaunchAge += dt;
            bool punchPressed = (Input.GetKeyDown(KeyCode.Q) || simPunch) && !ExchangeStunned;
            qHeld = Input.GetKey(KeyCode.Q) || simPunchHeld || (simPunch && punchPhase == PunchPhase.None);
            lastCamYaw = camYaw;
            bool missilePressed = simMissile;
            bool ultimatePressed = (Input.GetKeyDown(KeyCode.X) || simUltimate) && !ExchangeStunned;
            simPunch = simMissile = simUltimate = false;
            if (Input.GetKeyDown(KeyCode.F9)) debugInfiniteUltimate = !debugInfiniteUltimate;
            if (debugUltimatePrev && !debugInfiniteUltimate) ultimate = 0f; // leaving debug mode: no free gauge carried over
            debugUltimatePrev = debugInfiniteUltimate;

            // Battle over (victory / defeat screen): everything in progress ends, nothing new starts.
            if (CombatGameManager.BattleOver)
            {
                if (!battleOverHandled) { battleOverHandled = true; CancelSkills(); }
                return;
            }

            // --- Charge punch (LMB hold, standing) ---
            UpdateCharge(dt, mouseActive);

            // --- Ultimate (X) ---
            if (DebugInfiniteUltimate) ultimate = ultimateMax; // debug mode: always ready (F9 / inspector)
            if (ultimatePressed && UltimateReady && punchPhase == PunchPhase.None && !charging) StartUltimate(camYaw);

            // --- Booster punch ---
            if (punchPressed && punchPhase == PunchPhase.None && punchCooldownTimer <= 0f && !boostLocked && Boost >= boostPunchCost && !charging && !missileAimActive)
                StartBoostPunch(camYaw);
            if (BoostPunchActive) UpdateBoostPunch(dt);

            // --- Missiles ---
            if (missilePressed && missileCooldownTimer <= 0f && !UltimateActive) FireMissiles(camYaw, new List<CowMeat.Kaiju.KaijuWeakPoints.Part> { CowMeat.Kaiju.KaijuWeakPoints.Part.Body }); // automation one-shot
            if (rapidMissiles)
            {
                UpdateMissileAmmo(dt);
                UpdateRapidMissiles(dt, Input.GetKey(KeyCode.F) || simMissileHeld, camYaw);
            }
            else UpdateMissileAim(dt, Input.GetKey(KeyCode.F) || simMissileHeld, camYaw);
        }

        /// <summary>Knockback / death: every skill state ends at once (the knockback owns the movement).</summary>
        private void CancelSkills()
        {
            if (qIgniting) { qIgniting = false; if (punchCooldownTimer > qIgnitionCancelCooldown) punchCooldownTimer = qIgnitionCancelCooldown; }
            if (punchPhase != PunchPhase.None) punchPhase = PunchPhase.None;
            qContactStriking = false;
            ultimateActive = false;
            CancelCharge();
            EndMissileAim();
        }

        // ================================================================== charge punch

        /// <summary>
        /// LMB press still queues the normal jab at once (combo unchanged). Held past chargeStartHold, the combo is
        /// cancelled and the robot plants and charges (fist glows brighter, energy gathers) up to chargeFullHold;
        /// releasing fires one heavy straight. Dash / knockback / boost punch cancel it.
        /// </summary>
        private void UpdateCharge(float dt, bool mouseActive)
        {
            bool held = (mouseActive && Input.GetMouseButton(0)) || simMeleeHeld;
            if (chargeWindupTimer > 0f)
            {
                chargeWindupTimer -= dt;
                if (chargeWindupTimer <= 0f) FireCharge();
                return;
            }
            if (charging)
            {
                if (dashing || BoostPunchActive) { CancelCharge(); return; }
                lmbHeld += dt;
                chargeLevel = Mathf.Clamp01((lmbHeld - chargeStartHold) / Mathf.Max(0.05f, chargeFullHold - chargeStartHold));
                ChargeFx();
                if (!held) ReleaseCharge();
                return;
            }
            if (held && !BoostPunchActive && !dashing)
            {
                lmbHeld += dt;
                // Start charging once held long enough and the current jab has landed (no half-cut swing).
                if (lmbHeld >= chargeStartHold && meleePhase != MeleePhase.Windup && meleePhase != MeleePhase.Active)
                {
                    charging = true;
                    chargeFired = false;
                    chargeFullFlashed = false;
                    meleePhase = MeleePhase.None;
                    meleeBufferTimer = 0f;
                    comboIndex = 0;
                }
            }
            else lmbHeld = 0f;
        }

        private void ChargeFx()
        {
            var fist = muzzle ? muzzle.position : transform.position + transform.forward * 12f + Vector3.up * 34f;
            if (!chargeGlow)
            {
                chargeGlow = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                chargeGlow.name = "ChargeGlow";
                chargeGlow.layer = 2;
                Destroy(chargeGlow.GetComponent<Collider>());
                var r = chargeGlow.GetComponent<Renderer>();
                r.sharedMaterial = new Material(Shader.Find("Sprites/Default")) { name = "ChargeGlow" };
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                chargeLight = new GameObject("ChargeLight").AddComponent<Light>();
                chargeLight.transform.SetParent(chargeGlow.transform, false);
                chargeLight.type = LightType.Point;
                chargeLight.color = new Color(0.5f, 0.8f, 1f);
                chargeLight.shadows = LightShadows.None;
            }
            chargeGlow.SetActive(true);
            chargeGlow.transform.position = fist;
            float pulse = 0.9f + 0.1f * Mathf.Sin(Time.time * Mathf.Lerp(10f, 40f, chargeLevel));
            chargeGlow.transform.localScale = Vector3.one * Mathf.Lerp(2f, 7f, chargeLevel) * pulse;
            chargeGlow.GetComponent<Renderer>().sharedMaterial.color = new Color(0.55f, 0.85f, 1f, Mathf.Lerp(0.25f, 0.85f, chargeLevel));
            chargeLight.intensity = Mathf.Lerp(1f, 6f, chargeLevel);
            chargeLight.range = Mathf.Lerp(15f, 45f, chargeLevel);
            CombatFX.Charge(fist, new Color(0.55f, 0.85f, 1f), 0.3f + 0.7f * chargeLevel);
            if (chargeLevel >= 1f && !chargeFullFlashed)
            {
                chargeFullFlashed = true;
                CombatFX.Flash(fist, new Color(0.7f, 0.9f, 1f), 12f, 70f, 0.15f);
                CombatFX.Play(CombatFX.Sfx.Charge, fist, 1f, 1.6f);
            }
        }

        private void ReleaseCharge()
        {
            charging = false;
            lmbHeld = 0f;
            if (rig) rig.Punch(0, chargeWindup); // right straight, hit frame at the end of the windup
            chargeWindupTimer = chargeWindup;
        }

        private void CancelCharge()
        {
            charging = false;
            chargeWindupTimer = 0f;
            lmbHeld = 0f;
            chargeLevel = 0f;
            if (chargeGlow) chargeGlow.SetActive(false);
        }

        /// <summary>Charged straight: one hit per kaiju (weak point first), wall contact only, big ring + stagger.</summary>
        private void FireCharge()
        {
            if (chargeFired) return;
            chargeFired = true;
            float k = chargeLevel;
            float damage = Mathf.Lerp(chargeMinDamage, chargeMaxDamage, k);
            if (chargeGlow) chargeGlow.SetActive(false);
            var f = transform.forward;
            var center = transform.position + f * chargeReach + Vector3.up * meleeHeight;
            bool hit = false;
            int n = Physics.OverlapSphereNonAlloc(center, chargeRadius, OverlapBuffer, CombatLayers.KaijuMask, QueryTriggerInteraction.Collide);
            CowMeat.Kaiju.KaijuPart.PickPerKaiju(OverlapBuffer, n, center, Team.Player, MeleeTargets);
            foreach (var (target, c) in MeleeTargets)
            {
                var point = c.ClosestPoint(center);
                target.ApplyDamage(damage, point);
                GainUltimate(damage);
                var kc = c.GetComponentInParent<CowMeat.Kaiju.KaijuController>();
                if (kc)
                {
                    var ex = MeleeExchange.Instance;
                    // Revision09: a heavy blow - big visible reaction; it counts in the exchange (armoured kaiju: no stagger)
                    var re = ex ? ex.PlayerMeleeHit() : MeleeExchange.Reaction.Stagger;
                    if (ex) kc.MeleeReaction(f, point, 1.6f + 0.6f * k, false, 0f);
                    bool armored = re == MeleeExchange.Reaction.Armored && !MeleeExchange.PlayerHasCounter; // kaiju's counter: no interrupt
                    if (!armored)
                    {
                        if (k >= 0.9f) kc.Stun(0.7f, f, 22f);
                        else kc.TakeImpact(f, 1.6f, 14f * k);
                    }
                }
                CombatFX.Hit(point, new Color(0.6f, 0.85f, 1f), 1.6f + 1.6f * k, CombatFX.Sfx.Heavy);
                CombatFX.Flash(point, new Color(0.7f, 0.9f, 1f), 8f + 8f * k, 70f, 0.12f);
                hit = true;
            }
            // Building: the first wall surface along the arm only (never through the wall).
            var chest = transform.position - f * 2f;
            chest.y = center.y;
            const int BuildingMask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            if (Physics.SphereCast(chest, 5f, f, out var wall, chargeReach + chargeRadius * 0.5f, BuildingMask, QueryTriggerInteraction.Ignore))
            {
                using (Building.Local(chargeBuildingRadius + 4f, Mathf.Lerp(jabBreakRadius, chargeBreakRadius, k), f))
                    DestructionUtility.Explode(wall.point, chargeBuildingRadius, chargeBuildingDamage * Mathf.Lerp(0.4f, 1f, k), 16f, CombatLayers.WorldMask,
                                               null, false, f * 14f + Vector3.up * 3f); // wall pieces break off along the punch
                var dm = DebrisManager.Instance;
                dm.EmitChips(wall.point, Vector3.one * 4f, 16);
                dm.EmitDust(wall.point + wall.normal * 3f, 6f, 10);
                CombatFX.Play(CombatFX.Sfx.Crash, wall.point, 1f, 0.9f);
                hit = true;
            }
            // Shockwave ring at the fist (visual only) + feel.
            var ground = new Vector3(center.x, transform.position.y, center.z);
            CowMeat.Kaiju.KaijuShockwave.Spawn(null, ground, new CowMeat.Kaiju.KaijuShockwave.Settings
            {
                startRadius = 4f, maxRadius = 25f + 30f * k, speed = 90f, color = new Color(0.6f, 0.85f, 1f, 0.9f),
                lineWidth = 3f, lineHeight = center.y - ground.y, dust = true,
            });
            CombatFX.HitStop(hit ? 0.06f + 0.06f * k : 0.03f);
            ThirdPersonCamera.Shake(1.2f + 2f * k, 0.3f);
            chargeLevel = 0f;
        }

        // ================================================================== ultimate (reuses the booster punch charge)

        private void StartUltimate(Quaternion camYaw)
        {
            ultimate = 0f; // spent even on a miss
            ultimateActive = true;
            StartBoostPunchCore(camYaw);
            punchTimer = ultimateWindup;
            if (rig) rig.Punch(0, ultimateWindup + ultimateDuration * 0.35f);
            CombatFX.Play(CombatFX.Sfx.Charge, transform.position + Vector3.up * 35f, 1f, 0.8f);
            ThirdPersonCamera.Shake(1f, 0.4f);
        }

        // ================================================================== booster punch

        private float PunchWindup => ultimateActive ? ultimateWindup : boostPunchWindup;
        private float PunchDuration => ultimateActive ? ultimateDuration : boostPunchDuration;
        private float PunchSpeed => ultimateActive ? ultimateSpeed : boostPunchSpeed;
        private float PunchDamage => ultimateActive ? ultimateDamage : boostPunchDamage;
        private float PunchStun => ultimateActive ? ultimateStun : boostPunchStun;
        private float PunchPush => ultimateActive ? ultimatePush : boostPunchPush;
        private float PunchBuildingDamage => ultimateActive ? ultimateBuildingDamage : boostPunchBuildingDamage;
        private float PunchBuildingRadius => ultimateActive ? ultimateBuildingRadius : boostPunchBuildingRadius;

        private void StartBoostPunch(Quaternion camYaw)
        {
            ultimateActive = false;
            boostIdleTimer = 0f; // regeneration waits like after any boost use (the hold drains per second, no upfront cost)
            qHoldTime = 0f;
            punchCooldownTimer = boostPunchCooldown;
            StartBoostPunchCore(camYaw);
            if (qIgnition)
            {
                // Revision11: planted ignition first (the thrust starts when it completes; Q released = cancel)
                qIgniting = true;
                qIgniteT = 0f;
                nextIgniteFx = 0f;
                punchTimer = qIgnitionTime;
            }
        }

        private void StartBoostPunchCore(Quaternion camYaw)
        {
            meleePhase = MeleePhase.None;
            meleeBufferTimer = 0f;
            if (dashing) dashing = false;
            hovering = false;

            // Direction: view forward, bent toward the kaiju when it is roughly in front and in range.
            var dir = camYaw * Vector3.forward;
            var k = Health.Find(Team.Kaiju);
            if (k && !k.IsDead)
            {
                var to = k.transform.position - transform.position;
                to.y = 0f;
                if (to.magnitude < boostPunchAutoAimRange && Vector3.Angle(dir, to) < boostPunchAutoAimAngle) dir = to.normalized;
            }
            dir.y = 0f;
            punchDir = dir.sqrMagnitude > 1e-4f ? dir.normalized : transform.forward;
            punchPhase = PunchPhase.Windup;
            punchTimer = PunchWindup;
            punchHit = false;
            punchSpeedNow = 0f;
            HitSet.Clear();
            transform.rotation = Quaternion.LookRotation(punchDir, Vector3.up);
            // Q: the uppercut itself is played on release (Strike); the held thrust shows the booster flames.
            breachedThisPunch = 0;
            CombatFX.Play(CombatFX.Sfx.Shot, transform.position + Vector3.up * 35f, 0.8f, 0.45f);
            ThirdPersonCamera.Shake(0.6f, 0.15f);
        }

        // ================================================================== Q ignition (Revision11)

        /// <summary>Q released during the ignition: the pressure vents, no thrust / strike, nothing spent, short cooldown.</summary>
        private void CancelQIgnition()
        {
            qIgniting = false;
            punchPhase = PunchPhase.None;
            punchTimer = 0f;
            punchSpeedNow = 0f;
            if (punchCooldownTimer > qIgnitionCancelCooldown) punchCooldownTimer = qIgnitionCancelCooldown;
            foreach (var n in BoosterNozzles()) RobotMissiles.Smoke(n, 3, 4f, Vector3.up * 3f - transform.forward * 2f); // vented pressure
            CombatFX.Play(CombatFX.Sfx.Shot, transform.position + Vector3.up * 35f, 0.35f, 0.4f);
        }

        private Vector3[] nozzleBuf = new Vector3[2];
        private Vector3[] BoosterNozzles()
        {
            nozzleBuf[0] = transform.TransformPoint(new Vector3(-4f, 34f, -10f));
            nozzleBuf[1] = transform.TransformPoint(new Vector3(4f, 34f, -10f));
            return nozzleBuf;
        }

        /// <summary>
        /// Ignition build-up (u 0..1): mint / white energy converges on the nozzles, the street dust is blown back under
        /// the robot, the camera trembles harder and harder, the charge sound rises - clearly not a plain Shift boost.
        /// </summary>
        private void IgnitionFx(float u)
        {
            // the robot faces where the thrust will go (view + auto-aim), so the coil reads toward the target
            var d = LaunchDirection(lastCamYaw);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(d, Vector3.up), 360f * Time.deltaTime);
            punchDir = d;
            if (Time.time < nextIgniteFx) return;
            nextIgniteFx = Time.time + Mathf.Lerp(0.09f, 0.035f, u);
            var mint = new Color(0.55f, 1f, 0.85f);
            foreach (var n in BoosterNozzles())
            {
                CombatFX.Charge(n, Color.Lerp(mint, Color.white, 0.3f + 0.5f * u), 0.35f + 0.65f * u);
                if (u > 0.35f) CombatFX.Sparks(n - transform.forward * 2f, Color.Lerp(mint, Color.white, u), Mathf.RoundToInt(2 + 6 * u), 18f + 30f * u);
            }
            if (cc && cc.isGrounded)
                DebrisManager.Instance.EmitDust(transform.position - transform.forward * 10f + Vector3.up * 1.5f, 8f + 14f * u, u > 0.5f ? 2 : 1);
            ThirdPersonCamera.Shake(0.15f + 0.55f * u, 0.08f);
            if (qIgniteT < Time.deltaTime * 1.5f) CombatFX.Play(CombatFX.Sfx.Charge, transform.position + Vector3.up * 35f, 0.9f, 1.25f);
        }

        /// <summary>Thrust direction: view forward, bent toward the kaiju when it is roughly in front and in range.</summary>
        private Vector3 LaunchDirection(Quaternion camYaw)
        {
            var dir = camYaw * Vector3.forward;
            var k = Health.Find(Team.Kaiju);
            if (k && !k.IsDead)
            {
                var to = k.transform.position - transform.position;
                to.y = 0f;
                if (to.magnitude < boostPunchAutoAimRange && Vector3.Angle(dir, to) < boostPunchAutoAimAngle) dir = to.normalized;
            }
            dir.y = 0f;
            return dir.sqrMagnitude > 1e-4f ? dir.normalized : transform.forward;
        }

        /// <summary>Ignition complete: a hard launch - white-hot blast at the nozzles, dust ring, heavy shake, kick in speed.</summary>
        private void LaunchFromIgnition()
        {
            qIgniting = false;
            QLaunchAge = 0f;
            punchDir = LaunchDirection(lastCamYaw);
            transform.rotation = Quaternion.LookRotation(punchDir, Vector3.up);
            var mint = new Color(0.6f, 1f, 0.9f);
            foreach (var n in BoosterNozzles())
            {
                CombatFX.Flash(n - transform.forward * 3f, Color.Lerp(mint, Color.white, 0.5f), 10f, 60f, 0.12f);
                CombatFX.Sparks(n - transform.forward * 3f, new Color(1f, 0.8f, 0.45f), 26, 70f);
                RobotMissiles.Smoke(n - transform.forward * 4f, 6, 6f, -transform.forward * 12f);
            }
            var ground = transform.position + Vector3.up * 1f;
            DebrisManager.Instance.EmitCloud(ground - transform.forward * 8f, 16f, 8, 14f);
            CowMeat.Kaiju.KaijuShockwave.Spawn(null, transform.position, new CowMeat.Kaiju.KaijuShockwave.Settings
            {
                startRadius = 6f, maxRadius = 55f, speed = 140f, color = new Color(0.6f, 1f, 0.9f, 0.85f),
                lineWidth = 3f, lineHeight = 1.5f, dust = true,
            });
            CombatFX.Play(CombatFX.Sfx.Boom, transform.position + Vector3.up * 30f, 0.8f, 1.35f);
            CombatFX.Play(CombatFX.Sfx.Shot, transform.position + Vector3.up * 35f, 1f, 0.5f);
            ThirdPersonCamera.Shake(1.8f, 0.3f);
            punchSpeedNow = PunchSpeed * 0.6f; // leaves the blocks hard
        }

        private void UpdateBoostPunch(float dt)
        {
            punchTimer -= dt;
            switch (punchPhase)
            {
                case PunchPhase.Windup:
                    if (qIgniting && !ultimateActive)
                    {
                        // Revision11 ignition: Q released / gauge gone -> safe cancel (no strike, nothing spent)
                        if (!qHeld || boostLocked || Boost <= 0f) { CancelQIgnition(); break; }
                        qIgniteT += dt;
                        IgnitionFx(QIgnition01);
                    }
                    if (punchTimer <= 0f)
                    {
                        if (qIgniting && !ultimateActive) LaunchFromIgnition();
                        punchPhase = PunchPhase.Charge;
                        punchTimer = PunchDuration;
                    }
                    break;
                case PunchPhase.Charge:
                    if (ultimateActive)
                    {
                        if (!punchHit) BoostPunchHitCheck();
                        if (punchPhase == PunchPhase.Charge && punchTimer <= 0f) EndBoostPunchCharge(false);
                        break;
                    }
                    // Q held: keep thrusting (BOOST drains in UpdateBoostGauge), steer toward the view, plough through
                    // buildings; release / empty gauge / time cap -> uppercut.
                    qHoldTime += dt;
                    var want = lastCamYaw * Vector3.forward;
                    want.y = 0f;
                    if (want.sqrMagnitude > 1e-3f)
                    {
                        punchDir = Vector3.RotateTowards(punchDir, want.normalized, boostPunchSteer * Mathf.Deg2Rad * dt, 0f);
                        punchDir.y = 0f;
                        punchDir.Normalize();
                        transform.rotation = Quaternion.LookRotation(punchDir, Vector3.up);
                    }
                    BreakThroughAhead(dt);
                    if (qContactStrike)
                    {
                        // Revision08: strike only on reaching the kaiju; out of reach, release / empty gauge just ends it.
                        if (KaijuInStrikeRange()) BeginContactStrike();
                        else if (!qHeld || boostLocked || Boost <= 0f) EndBoostPunchCharge(false);
                        break;
                    }
                    // Only two ways to the uppercut: Q released, or BOOST empty. No time limit, no auto-strike when blocked.
                    if (!qHeld || boostLocked || Boost <= 0f) BeginUppercutStrike();
                    break;
                case PunchPhase.Strike:
                    if (punchTimer <= 0f)
                    {
                        if (qContactStriking) ContactStrikeHit();
                        else UppercutStrikeHit();
                    }
                    break;
                case PunchPhase.Recovery:
                    if (punchTimer <= 0f) { punchPhase = PunchPhase.None; ultimateActive = false; }
                    break;
            }
        }

        private Vector3 BoostPunchVelocity(float dt)
        {
            switch (punchPhase)
            {
                case PunchPhase.Windup:
                    return Vector3.MoveTowards(horizontalVelocity, Vector3.zero, 400f * dt); // plant before the thrust
                case PunchPhase.Charge:
                    // Revision11: the launch kick - a short over-speed right after the ignition, settling to the thrust speed
                    float want = PunchSpeed * (QLaunchAge < 0.18f ? qLaunchKick : 1f);
                    punchSpeedNow = Mathf.MoveTowards(punchSpeedNow, want, PunchSpeed / 0.06f * dt);
                    return punchDir * punchSpeedNow;
                case PunchPhase.Strike: // brakes into the swing (the momentum carries the fist)
                    // Q contact strike: the thrust keeps carrying the body into the blow (the kaiju's body stops it)
                    punchSpeedNow = qContactStriking ? Mathf.MoveTowards(punchSpeedNow, PunchSpeed * 0.8f, PunchSpeed * 2f * dt)
                                                     : Mathf.MoveTowards(punchSpeedNow, PunchSpeed * 0.35f, PunchSpeed * 4f * dt);
                    return punchDir * punchSpeedNow;
                default: // recovery: bleed off what is left (a hit / wall already cut the speed)
                    return Vector3.MoveTowards(horizontalVelocity, Vector3.zero, deceleration * dt);
            }
        }

        private void BoostPunchHitCheck()
        {
            var center = transform.position + punchDir * (boostPunchReach + (qContactStriking ? qStrikeReachBonus : 0f)) + Vector3.up * boostPunchHeight;
            int n = Physics.OverlapSphereNonAlloc(center, boostPunchRadius, OverlapBuffer, CombatLayers.KaijuMask, QueryTriggerInteraction.Collide);
            // One hit per punch per kaiju (a weak-point part beats the body; many colliders never damage twice).
            CowMeat.Kaiju.KaijuPart.PickPerKaiju(OverlapBuffer, n, center, Team.Player, MeleeTargets);
            foreach (var (target, c) in MeleeTargets)
            {
                if (!HitSet.Add(target)) continue;
                var point = c.ClosestPoint(center);
                target.ApplyDamage(PunchDamage, point);
                GainUltimate(PunchDamage);
                var kc = c.GetComponentInParent<CowMeat.Kaiju.KaijuController>();
                // Uppercut: head and upper body thrown back (negative head-down = reared up), short stagger.
                if (kc) { if (ultimateActive) kc.Stun(PunchStun, punchDir, PunchPush); else kc.Stun(PunchStun, punchDir, PunchPush, -1.2f, false); }
                // Revision09: strong blows show a big body reaction (their own stun stays; not counted in the 2-hit exchange)
                if (kc && MeleeExchange.Instance) kc.MeleeReaction(punchDir, point, ultimateActive ? 2.2f : 2f, false, 0f);
                if (!ultimateActive) CombatFX.Sparks(point + Vector3.up * 4f, new Color(1f, 0.85f, 0.5f), 24, 60f);
                if (ultimateActive) UltimateBlast(point);
                CombatFX.Hit(point, new Color(1f, 0.6f, 0.2f), 2.6f, CombatFX.Sfx.Heavy);
                CombatFX.Flash(point, new Color(1f, 0.75f, 0.4f), 10f, 70f, 0.12f);
                CombatFX.Sparks(point, new Color(1f, 0.8f, 0.45f), 30, 45f);
                DebrisManager.Instance.EmitDust(point, 6f, 8);
                CombatFX.HitStop(0.1f);
                ThirdPersonCamera.Shake(3f, 0.35f);
                EndBoostPunchCharge(true);
                return;
            }
        }

        /// <summary>The charge ran into something solid (CharacterController side contact): stop there, blast a building.</summary>
        private void BoostPunchWall()
        {
            if (punchPhase != PunchPhase.Charge && punchPhase != PunchPhase.Strike) return;
            // Q held and something stops the thrust (kaiju body, a wall that did not open): no uppercut - the thrust keeps
            // pushing and BreakThroughAhead keeps breaking the wall in front every frame; release Q to strike.
            if (!ultimateActive)
            {
                if (punchPhase == PunchPhase.Charge) punchSpeedNow = Mathf.Min(punchSpeedNow, PunchSpeed * 0.5f);
                return;
            }
            var target = sideHitCollider.GetComponentInParent<IDamageable>();
            bool building = target != null && !(target is Health);
            var p = sideHitPoint + Vector3.up * Mathf.Max(0f, boostPunchHeight - (sideHitPoint.y - transform.position.y)) * 0.5f;
            if (building)
            {
                using (Building.Local(PunchBuildingRadius + 4f, ultimateActive ? ultimateBreakRadius : uppercutBreakRadius, punchDir))
                    DestructionUtility.Explode(p, PunchBuildingRadius, PunchBuildingDamage, 14f, CombatLayers.WorldMask, null, false, punchDir * 18f + Vector3.up * 4f);
                if (ultimateActive) UltimateBlast(p);
                var dm = DebrisManager.Instance;
                dm.EmitDust(p, 8f, 14);
                dm.EmitChips(p, Vector3.one * 5f, 16);
                dm.EmitChunks(new Bounds(p, Vector3.one * 8f), -punchDir * 6f, 8f, 8);
                CombatFX.Play(CombatFX.Sfx.Crash, p, 1f, 0.9f);
            }
            CombatFX.Hit(sideHitPoint, new Color(1f, 0.7f, 0.4f), 1.8f, CombatFX.Sfx.Heavy);
            ThirdPersonCamera.Shake(2.2f, 0.3f);
            EndBoostPunchCharge(true);
        }

        /// <summary>Ultimate impact: big explosion, dust / debris ring, long hit-stop, heavy shake.</summary>
        private void UltimateBlast(Vector3 p)
        {
            var c = new Color(1f, 0.7f, 0.35f);
            CombatFX.Hit(p, c, 4f, CombatFX.Sfx.Heavy);
            CombatFX.Flash(p, new Color(1f, 0.85f, 0.6f), 16f, 120f, 0.25f);
            CombatFX.Sparks(p, c, 60, 70f);
            CombatFX.Play(CombatFX.Sfx.Crash, p, 1f, 0.7f);
            CombatFX.Play(CombatFX.Sfx.Boom, p, 1f, 0.8f);
            var dm = DebrisManager.Instance;
            dm.EmitCloud(p, 14f, 10, 16f);
            dm.EmitChunks(new Bounds(p, Vector3.one * 16f), Vector3.up * 10f, 14f, 16);
            var ground = new Vector3(p.x, transform.position.y, p.z);
            CowMeat.Kaiju.KaijuShockwave.Spawn(null, ground, new CowMeat.Kaiju.KaijuShockwave.Settings
            {
                startRadius = 6f, maxRadius = 90f, speed = 110f, color = new Color(1f, 0.75f, 0.4f, 0.9f),
                lineWidth = 5f, lineHeight = 2f, dust = true,
            });
            CombatFX.HitStop(0.16f);
            ThirdPersonCamera.Shake(4f, 0.5f);
        }

        private void EndBoostPunchCharge(bool impact)
        {
            punchHit = impact;
            punchPhase = PunchPhase.Recovery;
            punchTimer = boostPunchRecovery;
            // Impact: the robot stops at the target (small recoil); a miss slides on with inertia.
            if (impact) horizontalVelocity = -punchDir * 8f;
            else slideTimer = dashSlideTime;
        }

        /// <summary>The kaiju (body or a weak-point part) inside the punch volume a little ahead of the thrust.</summary>
        private bool KaijuInStrikeRange()
        {
            float look = Mathf.Max(punchSpeedNow, PunchSpeed * 0.5f) * qStrikeTime * qStrikeLookahead;
            var center = transform.position + punchDir * (boostPunchReach + look) + Vector3.up * boostPunchHeight;
            int n = Physics.OverlapSphereNonAlloc(center, boostPunchRadius, OverlapBuffer, CombatLayers.KaijuMask, QueryTriggerInteraction.Collide);
            CowMeat.Kaiju.KaijuPart.PickPerKaiju(OverlapBuffer, n, center, Team.Player, MeleeTargets);
            return MeleeTargets.Count > 0;
        }

        /// <summary>Q reached the kaiju: X's strike motion, the hit frame qStrikeTime later (the thrust keeps carrying the body in).</summary>
        private void BeginContactStrike()
        {
            punchPhase = PunchPhase.Strike;
            punchTimer = qStrikeTime;
            punchCooldownTimer = boostPunchCooldown;
            qContactStriking = true;
            HitSet.Clear();
            if (rig) rig.ContactStrike(qStrikeTime);
            CombatFX.Play(CombatFX.Sfx.Swing, transform.position + Vector3.up * 35f, 1f, 0.75f);
        }

        /// <summary>Fist out: one hit per kaiju (Q damage / stun unchanged); if it slipped away meanwhile, the swing just ends.</summary>
        private void ContactStrikeHit()
        {
            BoostPunchHitCheck(); // hit: damage + stun + FX, ends in Recovery
            if (punchPhase != PunchPhase.Strike) { qContactStriking = false; return; }
            // fist still out (clip plateau): keep testing for a moment, then the swing is over
            if (punchTimer <= -qStrikeGrace) { qContactStriking = false; EndBoostPunchCharge(false); }
        }

        /// <summary>Q released (or gauge empty): the thrust brakes and the fist swings up - hit frame after uppercutStrikeTime.</summary>
        private void BeginUppercutStrike()
        {
            punchPhase = PunchPhase.Strike;
            punchTimer = uppercutStrikeTime;
            punchCooldownTimer = boostPunchCooldown;
            HitSet.Clear();
            if (rig) rig.Uppercut(uppercutStrikeTime);
            CombatFX.Play(CombatFX.Sfx.Swing, transform.position + Vector3.up * 35f, 1f, 0.7f);
        }

        /// <summary>The uppercut's hit frame: kaiju in reach -> uppercut hit (head thrown up, stagger); a wall in front -> one-blow breach.</summary>
        private void UppercutStrikeHit()
        {
            BoostPunchHitCheck(); // kaiju: damage + stun(head up) + FX, ends in Recovery
            if (punchPhase != PunchPhase.Strike) return;
            var fist = transform.position + punchDir * (boostPunchReach + 4f) + Vector3.up * boostPunchHeight;
            const int Solid = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            var chest = transform.position + Vector3.up * boostPunchHeight - punchDir * 2f;
            if (Physics.SphereCast(chest, 5f, punchDir, out var wall, boostPunchReach + 10f, Solid, QueryTriggerInteraction.Ignore))
            {
                using (Building.Local(PunchBuildingRadius + 4f, uppercutBreakRadius, punchDir + Vector3.up * 0.5f))
                    DestructionUtility.Explode(wall.point, PunchBuildingRadius, PunchBuildingDamage, 14f, CombatLayers.WorldMask, null, false, punchDir * 16f + Vector3.up * 10f);
                CombatFX.Hit(wall.point, new Color(1f, 0.7f, 0.4f), 2f, CombatFX.Sfx.Heavy);
                ThirdPersonCamera.Shake(2.2f, 0.3f);
            }
            EndBoostPunchCharge(false);
        }

        // ================================================================== Q building breakthrough

        private static readonly Collider[] BreachBuffer = new Collider[256];
        private static readonly HashSet<Building> BreachBuildings = new HashSet<Building>();
        private int breachedThisPunch;
        private float nextBreachFx;

        /// <summary>
        /// Every charge frame: the box the robot's body will sweep through next (its width / height, a few metres ahead) is
        /// cleared. Destructible pieces in it are pulverized (dust + chunks), section buildings lose the wall / roof panels
        /// in it (real openings, BuildingBreach). Colliders are never ignored: whatever is still there afterwards stops the
        /// robot as before (CharacterController), so it only passes where the way actually opened.
        /// </summary>
        private void BreakThroughAhead(float dt)
        {
            if (!cc) return;
            float r = cc.radius, h = cc.height;
            float ahead = Mathf.Max(punchSpeedNow, PunchSpeed * 0.6f) * dt + 5f;
            var center = transform.position + Vector3.up * (h * 0.5f + 1f) + punchDir * (r + ahead * 0.5f);
            var half = new Vector3(r + 2f, h * 0.5f + 3f, ahead * 0.5f + 0.5f);
            var rot = Quaternion.LookRotation(punchDir);
            const int Solid = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            int n = Physics.OverlapBoxNonAlloc(center, half, BreachBuffer, rot, Solid, QueryTriggerInteraction.Ignore);
            if (n == 0) return;

            var region = new Bounds(center, Vector3.zero);
            for (int i = 0; i < 8; i++)
                region.Encapsulate(center + rot * new Vector3((i & 1) == 0 ? -half.x : half.x, (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z));

            BreachBuildings.Clear();
            int broken = 0;
            for (int i = 0; i < n; i++)
            {
                var c = BreachBuffer[i];
                if (!c) continue;
                var piece = c.GetComponent<DestructiblePiece>();
                if (piece)
                {
                    if (piece.IsIntact && piece.Structure.DamagePiece(piece, piece.Health + 1f, punchDir * 20f + Vector3.up * 4f, true)) broken++;
                    continue;
                }
                var b = c.GetComponentInParent<Building>();
                if (b) BreachBuildings.Add(b);
            }
            BuildingBreach.IgnoreForRubble = cc; // its own rubble never stops the robot mid-breach
            foreach (var b in BreachBuildings) broken += BuildingBreach.For(b).Breach(region, punchDir);
            BuildingBreach.IgnoreForRubble = null;
            if (broken == 0) return;

            breachedThisPunch += broken;
            var front = transform.position + punchDir * (r + 3f) + Vector3.up * h * 0.5f;
            var dm = DebrisManager.Instance;
            dm.EmitDust(front, 10f, 10);
            dm.EmitChunks(new Bounds(front, new Vector3(r * 2f, h, 6f)), punchDir * 18f + Vector3.up * 5f, 10f, 12);
            dm.EmitChips(front, Vector3.one * 8f, 12);
            if (Time.time >= nextBreachFx)
            {
                nextBreachFx = Time.time + 0.12f;
                CombatFX.Play(CombatFX.Sfx.Crash, front, 1f, Random.Range(0.8f, 0.95f));
                ThirdPersonCamera.Shake(1.8f, 0.2f);
            }
            punchSpeedNow *= 0.93f; // ploughing through costs a little speed
        }

        // ================================================================== missile aim (F hold)

        private void UpdateMissileAim(float dt, bool held, Quaternion camYaw)
        {
            bool canStart = missileCooldownTimer <= 0f && !UltimateActive && !BoostPunchActive && !charging && !knockedBack && !grabbed && !dead;
            if (!missileAimActive)
            {
                if (held && !missileHeldPrev && canStart) BeginMissileAim();
            }
            else if (!held)
            {
                var parts = new List<CowMeat.Kaiju.KaijuWeakPoints.Part>(lockedParts);
                if (parts.Count == 0) parts.Add(simMissilePart ?? CowMeat.Kaiju.KaijuWeakPoints.Part.Body);
                EndMissileAim();
                FireMissiles(camYaw, parts);
            }
            else
            {
                // Hover a marker with the cursor; holding it there a moment locks it.
                var mk = CowMeat.Kaiju.KaijuWeakPointMarkers.Instance;
                var h = simMissilePart ?? (mk ? mk.Pick(Input.mousePosition) : null);
                if (h != null && h == hoverPart) aimHover += dt;
                else { hoverPart = h; aimHover = 0f; }
                // Each hovered marker (0.3 s) is ADDED to the lock list; re-hovering a locked one does nothing.
                if (hoverPart != null && aimHover >= missileLockTime && !lockedParts.Contains(hoverPart.Value))
                {
                    lockedParts.Add(hoverPart.Value);
                    CombatFX.PlayUI(CombatFX.Sfx.UI, 0.8f, 1.3f + 0.08f * lockedParts.Count);
                }
                CowMeat.Kaiju.KaijuWeakPointMarkers.Hover = hoverPart;
                CowMeat.Kaiju.KaijuWeakPointMarkers.LockedSet = lockedParts;

                // Launch stance: face the kaiju, body aims at the chosen part; pods vent white smoke.
                var k = Health.Find(Team.Kaiju);
                if (k)
                {
                    var to = k.transform.position - transform.position;
                    to.y = 0f;
                    if (to.sqrMagnitude > 1f)
                        transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(to), turnSpeed * dt);
                    var aimAt = mk && lockedParts.Count > 0 ? mk.PartCenter(lockedParts[lockedParts.Count - 1]) : null;
                    if (rig) rig.SetAim(aimAt ?? k.transform.position + Vector3.up * 40f);
                }
                aimSmokeTimer -= dt;
                if (aimSmokeTimer <= 0f)
                {
                    aimSmokeTimer = 0.12f;
                    for (int side = -1; side <= 1; side += 2)
                        RobotMissiles.Smoke(transform.TransformPoint(new Vector3(side * 9f, 47f, -3f)), 1, 3.5f, Vector3.up * 2f - transform.forward);
                }
            }
            missileHeldPrev = held;
        }

        private void BeginMissileAim()
        {
            missileAimActive = true;
            MissileAiming = true;
            hoverPart = null;
            lockedParts.Clear();
            aimHover = 0f;
            aimSmokeTimer = 0f;
            meleePhase = MeleePhase.None;
            meleeBufferTimer = 0f;
            if (dashing) EndDash();
            CowMeat.Kaiju.KaijuWeakPointMarkers.AimMode = true;
            CowMeat.Kaiju.KaijuWeakPointMarkers.SalvoSize = Mathf.Max(1, missileCount);
            CombatFX.PlayUI(CombatFX.Sfx.UI, 0.6f, 1.1f);
        }

        private void EndMissileAim()
        {
            if (!missileAimActive) return;
            missileAimActive = false;
            MissileAiming = false;
            CowMeat.Kaiju.KaijuWeakPointMarkers.AimMode = false;
            CowMeat.Kaiju.KaijuWeakPointMarkers.Hover = null;
            CowMeat.Kaiju.KaijuWeakPointMarkers.LockedSet = null;
        }

        // ================================================================== rapid missiles (Revision06)

        /// <summary>One missile back in the rack per reload interval.</summary>
        private void UpdateMissileAmmo(float dt)
        {
            if (MissileAmmo >= missileMaxAmmo) { missileReloadTimer = 0f; return; }
            missileReloadTimer += dt;
            if (missileReloadTimer >= missileReloadInterval)
            {
                missileReloadTimer -= missileReloadInterval;
                missileAmmo = Mathf.Min(missileMaxAmmo, missileAmmo + 1);
            }
        }

        /// <summary>
        /// F held: aim mode (robot plants, camera holds, cursor free). A marker kept under the cursor for rapidLockTime
        /// becomes THE target; from then on missiles stream at missileFireInterval while F stays held - at most
        /// missilesPerHold per hold, and never more than the rack holds. Locking another marker re-targets the missiles
        /// fired after that (those in flight keep theirs). Releasing F stops the stream. A target arm / leg that gets
        /// disabled switches the stream to the body; a dead kaiju stops it.
        /// </summary>
        private void UpdateRapidMissiles(float dt, bool held, Quaternion camYaw)
        {
            var kH = Health.Find(Team.Kaiju);
            var w = kH ? kH.GetComponent<CowMeat.Kaiju.KaijuWeakPoints>() : null;
            bool canStart = MissileAmmo > 0 && !UltimateActive && !BoostPunchActive && !charging && !knockedBack && !grabbed && !dead;
            if (!missileAimActive)
            {
                if (held && !missileHeldPrev && canStart)
                {
                    BeginMissileAim();
                    missilesFiredThisHold = 0;
                    missileFireTimer = 0f;
                    rapidTarget = null;
                    CowMeat.Kaiju.KaijuWeakPointMarkers.LockProgress = 0f;
                }
            }
            else if (!held) EndMissileAim();
            else
            {
                var mk = CowMeat.Kaiju.KaijuWeakPointMarkers.Instance;
                var h = simMissilePart ?? (mk ? mk.Pick(Input.mousePosition) : null);
                if (h != null && h == hoverPart) aimHover += dt;
                else { hoverPart = h; aimHover = 0f; }
                bool lockable = hoverPart != null && !(w && w.IsDisabled(hoverPart.Value));
                if (lockable && hoverPart != rapidTarget && aimHover >= rapidLockTime)
                {
                    rapidTarget = hoverPart;
                    lockedParts.Clear();
                    lockedParts.Add(rapidTarget.Value);
                    CombatFX.PlayUI(CombatFX.Sfx.UI, 0.85f, 1.45f);
                }
                if (rapidTarget != null && w && w.IsDisabled(rapidTarget.Value))
                {
                    rapidTarget = CowMeat.Kaiju.KaijuWeakPoints.Part.Body; // limb gone: keep hitting something that counts
                    lockedParts.Clear();
                    lockedParts.Add(rapidTarget.Value);
                }
                CowMeat.Kaiju.KaijuWeakPointMarkers.LockProgress = !lockable ? 0f : hoverPart == rapidTarget ? 1f : Mathf.Clamp01(aimHover / Mathf.Max(0.01f, rapidLockTime));
                CowMeat.Kaiju.KaijuWeakPointMarkers.Hover = hoverPart;
                CowMeat.Kaiju.KaijuWeakPointMarkers.LockedSet = lockedParts;

                // launch stance (same as the salvo aim)
                if (kH)
                {
                    var to = kH.transform.position - transform.position;
                    to.y = 0f;
                    if (to.sqrMagnitude > 1f)
                        transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(to), turnSpeed * dt);
                    var aimAt = mk && rapidTarget != null ? mk.PartCenter(rapidTarget.Value) : null;
                    if (rig) rig.SetAim(aimAt ?? kH.transform.position + Vector3.up * 40f);
                }
                aimSmokeTimer -= dt;
                if (aimSmokeTimer <= 0f)
                {
                    aimSmokeTimer = 0.12f;
                    for (int side = -1; side <= 1; side += 2)
                        RobotMissiles.Smoke(transform.TransformPoint(new Vector3(side * 9f, 47f, -3f)), 1, 3.5f, Vector3.up * 2f - transform.forward);
                }

                // the stream
                bool kaijuAlive = kH && !kH.IsDead;
                if (rapidTarget != null && kaijuAlive && missilesFiredThisHold < missilesPerHold)
                {
                    missileFireTimer -= dt;
                    while (missileFireTimer <= 0f && missilesFiredThisHold < missilesPerHold)
                    {
                        if (MissileAmmo <= 0) { missilesFiredThisHold = missilesPerHold; break; } // rack empty: this hold is done
                        FireOneMissile(rapidTarget.Value, camYaw);
                        missileAmmo--;
                        missilesFiredThisHold++;
                        missileFireTimer += Mathf.Max(0.01f, missileFireInterval);
                    }
                }
            }
            missileHeldPrev = held;
        }

        /// <summary>One missile of the stream: alternating shoulder pods, its own spread direction, flame + white smoke.</summary>
        private void FireOneMissile(CowMeat.Kaiju.KaijuWeakPoints.Part part, Quaternion camYaw)
        {
            var k = Health.Find(Team.Kaiju);
            Transform target = k && !k.IsDead ? k.transform : null;
            var w = target ? target.GetComponent<CowMeat.Kaiju.KaijuWeakPoints>() : null;
            var mk = CowMeat.Kaiju.KaijuWeakPointMarkers.Instance;
            Collider[] partCols = null;
            Vector3? partCenter = null;
            var list = w ? w.PartColliders(part) : null;
            if (list != null && list.Count > 0)
            {
                partCols = new Collider[list.Count];
                for (int i = 0; i < list.Count; i++) partCols[i] = list[i];
                partCenter = mk ? mk.PartCenter(part) : null;
            }
            int index = rapidIndex++;
            float side = index % 2 == 0 ? -1f : 1f;
            var fwd = transform.forward;
            var from = transform.TransformPoint(new Vector3(side * 9f, 46f + (index / 2 % 3) * 1.2f, -2f));
            var launchDir = (fwd * Random.Range(0.3f, 0.75f) + Vector3.up * Random.Range(0.45f, 0.95f)
                             + transform.right * side * Random.Range(0.25f, 0.85f)).normalized;
            if (target)
            {
                var to = (partCenter ?? target.position + Vector3.up * 25f) - from;
                float near = Mathf.Clamp01(1f - (new Vector2(to.x, to.z).magnitude - 40f) / 80f);
                launchDir = Vector3.Slerp(launchDir, (to.normalized + transform.right * side * 0.25f).normalized, near * 0.7f);
            }
            var aim = target ? Vector3.zero : transform.position + (camYaw * Vector3.forward) * 400f + Vector3.up * 30f;
            RobotMissiles.Launch(from, launchDir, target, aim, missileSpeed * Random.Range(0.92f, 1.08f), missileTurnRate, missileLifetime,
                                 missileDamage, missileBuildingDamage, 0f, partCols);
            RobotMissiles.Smoke(from, 3, 4.5f, Vector3.up * 2f - fwd);                    // white launch smoke
            CombatFX.Flash(from + launchDir * 2f, new Color(1f, 0.6f, 0.25f), 5f, 26f, 0.05f); // pod flame
            CombatFX.Sparks(from + launchDir * 2f, new Color(1f, 0.7f, 0.3f), 4, 18f);
            CombatFX.Play(CombatFX.Sfx.Missile, from, 0.4f, Random.Range(1.05f, 1.25f));
            ThirdPersonCamera.Shake(0.18f, 0.06f);
        }

        // ================================================================== missiles

        /// <summary>Missiles per locked part for a salvo of <paramref name="total"/> (as even as possible, first parts first).</summary>
        public static int[] Distribute(int total, int targets)
        {
            var r = new int[Mathf.Max(1, targets)];
            for (int i = 0; i < total; i++) r[i % r.Length]++;
            return r;
        }

        /// <summary>
        /// Salvo of missileCount (12) missiles split evenly over the locked parts. Alternating left / right pods, short
        /// stagger, each launched on its own spread direction (fan) before homing on its part, so they visibly spread and
        /// converge on the targets. Each part's own capsules are its homing / fuse target.
        /// </summary>
        private void FireMissiles(Quaternion camYaw, List<CowMeat.Kaiju.KaijuWeakPoints.Part> parts)
        {
            missileCooldownTimer = missileCooldown;
            var k = Health.Find(Team.Kaiju);
            Transform target = k && !k.IsDead ? k.transform : null;
            var w = target ? target.GetComponent<CowMeat.Kaiju.KaijuWeakPoints>() : null;
            var mk = CowMeat.Kaiju.KaijuWeakPointMarkers.Instance;
            int n = Mathf.Max(1, missileCount);
            var counts = Distribute(n, parts.Count);
            var fwd = transform.forward;
            var aim = target ? Vector3.zero : (aimHoldTimer > 0f ? aimPoint : transform.position + (camYaw * Vector3.forward) * 400f + Vector3.up * 30f);
            int index = 0;
            for (int t = 0; t < parts.Count; t++)
            {
                Collider[] partCols = null;
                Vector3? partCenter = null;
                var list = w ? w.PartColliders(parts[t]) : null;
                if (list != null && list.Count > 0)
                {
                    partCols = new Collider[list.Count];
                    for (int i = 0; i < list.Count; i++) partCols[i] = list[i];
                    partCenter = mk ? mk.PartCenter(parts[t]) : null;
                }
                for (int j = 0; j < counts[t]; j++, index++)
                {
                    float side = index % 2 == 0 ? -1f : 1f;
                    // Shoulder pods, alternating; each missile its own fan direction (up / out / sideways).
                    var from = transform.TransformPoint(new Vector3(side * 9f, 46f + (index / 2 % 3) * 1.2f, -2f));
                    float fan = (index / 2) / Mathf.Max(1f, n / 2f - 1f); // 0..1 across the pairs
                    var launchDir = (fwd * Mathf.Lerp(0.35f, 0.75f, fan) + Vector3.up * Mathf.Lerp(0.95f, 0.45f, fan)
                                     + transform.right * side * Mathf.Lerp(0.25f, 0.8f, Random.value)).normalized;
                    if (target)
                    {
                        // Close target: launch flatter / more toward it (no high loop it cannot turn out of). Far: unchanged.
                        var to = (partCenter ?? target.position + Vector3.up * 25f) - from;
                        float near = Mathf.Clamp01(1f - (new Vector2(to.x, to.z).magnitude - 40f) / 80f);
                        launchDir = Vector3.Slerp(launchDir, (to.normalized + transform.right * side * 0.25f).normalized, near * 0.7f);
                    }
                    RobotMissiles.Launch(from, launchDir, target, aim, missileSpeed * Random.Range(0.92f, 1.08f), missileTurnRate, missileLifetime,
                                         missileDamage, missileBuildingDamage, index * 0.07f, partCols);
                }
            }
            for (int side = -1; side <= 1; side += 2)
                RobotMissiles.Smoke(transform.TransformPoint(new Vector3(side * 9f, 46f, -2f)), 14, 7f, Vector3.up * 2f); // launch clouds
            CombatFX.Play(CombatFX.Sfx.Missile, transform.position + Vector3.up * 45f, 0.9f, 0.8f);
            ThirdPersonCamera.Shake(0.5f, 0.2f);
        }
    }
}
