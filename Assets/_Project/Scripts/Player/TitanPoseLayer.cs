using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Revision07 titan pose layer (Medium Mech Striker rig: Shoulder -> UpperArm -> LowerArm (gun / fist, no hand bone),
    /// UpperLeg -> LowerLeg -> Foot -> Toe, rigidly skinned). Driven by PlayerRobotRig right after the Animator wrote the
    /// pose and the torso aim layer ran, so every clip still plays and only the listed bones get one corrected write per
    /// frame (AdditiveBone / AdditivePosition: no accumulation, frames the Animator skips are restored first).
    ///
    /// Arms (target directions in the robot's frame, blended by priority; the original FBX / clips are untouched):
    ///   idle     long arms down at the sides, shoulders ~12 deg out, elbows almost straight. The clip's own swing
    ///            (walk / idle breathing) is kept: only its mean posture is replaced (slow low-pass of the clip angles).
    ///   minigun  armpits ~25 deg open, elbows slightly bent, each forearm aimed at the cross-hair point; per-round kick.
    ///   Q hold   right fist cocked low and back, left arm guarding at the side, torso leaning in.
    ///   Q strike shoulder -> elbow -> wrist unfold in sequence, right arm ends pointing up, left arm swings back.
    ///   boost    damped spring on the robot's local acceleration + speed: arms trail back on ignition, swing forward
    ///            on the stop (mirrored for backward boosts, mild counter-roll sideways). No Rigidbody.
    /// Priority (higher wins, lower layers fade out): hit / knockback / grab / death  >  Q strike  >  X ultimate and the
    /// other dedicated attacks  >  punches / charge punch (clip as authored)  >  missile aim  >  minigun  >  boost
    /// inertia  >  idle.
    /// Legs: stance with the feet a shoulder width apart, hips turned out, soft knees, toes out; feet stay on their
    /// animated contact height (two-bone IK + small pelvis drop). Full in the standing idle, off while walking / running
    /// (the walk clip owns the legs), thrust stance while boosting, rear leg back under the Q uppercut.
    /// Arm proportions: uniform scale of the upper arm / forearm bones (+ forearm length along its own axis - it ends
    /// the chain, so nothing skews). Joints stay closed because every vertex is rigidly bound to one bone.
    /// </summary>
    [DisallowMultipleComponent]
    public class TitanPoseLayer : MonoBehaviour
    {
        [Header("Arm proportions (bone scale; FBX / meshes untouched)")]
        [Range(0.9f, 1.2f)] public float upperArmScale = 1.06f;
        [Range(0.9f, 1.2f)] public float forearmScale = 1.06f;
        [Tooltip("Extra forearm length along the forearm bone only (thickness unchanged).")]
        [Range(0.9f, 1.2f)] public float forearmLength = 1.04f;

        [Header("Idle arms")]
        public bool armPose = true;
        [Range(0f, 1f)] public float idleWeight = 0.9f;
        [Tooltip("Upper arm opened outward from straight down (deg).")]
        [Range(0f, 30f)] public float idleShoulderOut = 12f;
        [Tooltip("Upper arm swung forward from straight down (deg).")]
        [Range(-20f, 30f)] public float idleArmForward = 4f;
        [Range(0f, 45f)] public float idleElbowBend = 10f;
        [Tooltip("How much of the clip's own arm swing (walk, idle breathing) is kept on top of the idle posture.")]
        [Range(0f, 1.5f)] public float keepClipSwing = 1f;

        [Header("Minigun stance (RMB)")]
        [Range(10f, 40f)] public float fireShoulderOut = 25f;
        [Range(0f, 70f)] public float fireArmForward = 32f;
        [Tooltip("Per-round kick (deg) of the upper arm / forearm.")]
        public float fireKickUpper = 4f, fireKickFore = 9f;

        [Header("Q booster uppercut")]
        public float chargeTorsoLean = 12f;
        public float strikeTorsoLean = -6f;
        [Tooltip("Uppercut arm at the hit frame: angle from straight down toward forward / up (180 = straight up).")]
        [Range(120f, 175f)] public float uppercutArmRaise = 158f;

        [Header("Boost inertia (spring on the bones, no physics)")]
        public bool boostInertia = true;
        [Tooltip("Deg of arm swing per m/s^2 of the robot's acceleration (opposite to it).")]
        public float inertiaAccelGain = 0.045f;
        [Tooltip("Deg of steady arm trail per m/s of boost speed.")]
        public float inertiaSpeedGain = 0.11f;
        public float inertiaMaxAngle = 28f;
        [Range(0f, 1f)] public float inertiaSideFactor = 0.45f;
        public float inertiaFrequency = 8f;
        [Range(0.1f, 1f)] public float inertiaDamping = 0.42f;
        [Tooltip("Inertia outside the boost (walking): small, the clip owns the arms there.")]
        [Range(0f, 1f)] public float inertiaWalkFactor = 0.15f;

        [Header("Legs")]
        public bool legPose = true;
        [Tooltip("Leg spread from the hip (deg): feet move out to at least hip + leg length x sin(angle).")]
        [Range(0f, 15f)] public float legSpreadAngle = 9f;
        [Tooltip("Hip outward rotation (deg): knees point slightly out.")]
        [Range(0f, 15f)] public float hipOutwardRotation = 7f;
        [Tooltip("Knee bend kept at least this much in the stance (deg).")]
        [Range(0f, 25f)] public float kneeBend = 9f;
        [Range(0f, 15f)] public float toeOut = 7f;
        public float maxPelvisDrop = 2f;
        [Tooltip("Boost: thighs opened (deg) for a planted thrust stance.")]
        [Range(0f, 15f)] public float boostLegSpread = 5f;
        [Tooltip("Q uppercut: the left foot steps back this far (m) to brace the strike; the right one a little forward.")]
        public float uppercutRearStep = 7f;
        public float uppercutFrontStep = 2f;

        // ---------------------------------------------------------------- runtime
        private PlayerRobotRig rig;
        private PlayerRobotController ctrl;
        private bool ready;
        private Transform upperArmL, upperArmR, lowerArmL, lowerArmR;
        private AdditiveBone uaL, uaR, faL, faR;
        private Transform thighL, thighR, shinL, shinR, footL, footR, pelvis;
        private AdditiveBone thL, thR, shL, shR, ftL, ftR;
        private AdditivePosition pelvisPos;
        private float legLenL, legLenR, thighLen, shinLen;

        // layer weights (smoothed)
        private float wIdle, wFire, wCharge, wStrike, wAttack, wHit, wStance, wBoostLeg, wUpLeg, wInertia;
        // clip swing low-pass (per arm: sagittal angle, elbow bend)
        private float meanSagL, meanSagR, meanBendL, meanBendR;
        private bool meansInit;
        // inertia springs (deg): pitch (+ = arms back), roll (+ = toward robot right), and a lagging forearm spring
        private float sPitch, vPitch, sRoll, vRoll, sPitch2, vPitch2;
        private Vector3 lastPos, velSmooth, lastVel;
        private bool velInit;
        // uppercut timeline
        private float strikeT = -1f, strikeImpact = 0.14f;
        // cinematic (defeat) inputs
        [System.NonSerialized] public float cinematicKneeBuckle;
        private float twitch;
        private int twitchSeed;

        /// <summary>Extra torso pitch (deg, + = lean forward) the rig adds to its aim layer.</summary>
        public float TorsoPitch { get; private set; }

        public void Init(PlayerRobotRig owner, Transform modelRoot)
        {
            rig = owner;
            ctrl = GetComponent<PlayerRobotController>();
            upperArmL = Find(modelRoot, "UpperArm_L"); upperArmR = Find(modelRoot, "UpperArm_R");
            lowerArmL = Find(modelRoot, "LowerArm_L"); lowerArmR = Find(modelRoot, "LowerArm_R");
            thighL = Find(modelRoot, "UpperLeg_L"); thighR = Find(modelRoot, "UpperLeg_R");
            shinL = Find(modelRoot, "LowerLeg_L"); shinR = Find(modelRoot, "LowerLeg_R");
            footL = Find(modelRoot, "Foot_L"); footR = Find(modelRoot, "Foot_R");
            pelvis = Find(modelRoot, "LowerTorso");
            ready = upperArmL && upperArmR && lowerArmL && lowerArmR && thighL && thighR && shinL && shinR && footL && footR && pelvis;
            if (!ready)
            {
                Debug.LogWarning("[TitanPoseLayer] Medium Mech Striker bones not found: pose layer off.");
                return;
            }
            uaL = new AdditiveBone(upperArmL); uaR = new AdditiveBone(upperArmR);
            faL = new AdditiveBone(lowerArmL); faR = new AdditiveBone(lowerArmR);
            thL = new AdditiveBone(thighL); thR = new AdditiveBone(thighR);
            shL = new AdditiveBone(shinL); shR = new AdditiveBone(shinR);
            ftL = new AdditiveBone(footL); ftR = new AdditiveBone(footR);
            pelvisPos = new AdditivePosition(pelvis);
            thighLen = Vector3.Distance(thighL.position, shinL.position);
            shinLen = Vector3.Distance(shinL.position, footL.position);
            legLenL = thighLen + shinLen;
            legLenR = Vector3.Distance(thighR.position, shinR.position) + Vector3.Distance(shinR.position, footR.position);
            lastPos = transform.position;
        }

        private static Transform Find(Transform t, string n)
        {
            if (t.name == n) return t;
            foreach (Transform c in t)
            {
                var r = Find(c, n);
                if (r) return r;
            }
            return null;
        }

        /// <summary>Q released: the uppercut timeline starts (hit frame <paramref name="impactTime"/> s from now).</summary>
        public void BeginUppercut(float impactTime)
        {
            strikeT = 0f;
            strikeImpact = Mathf.Max(0.05f, impactTime);
        }

        /// <summary>Defeat cinematic: short convulsion of the limbs (sparks / the stomp).</summary>
        public void Twitch(float amount)
        {
            twitch = Mathf.Max(twitch, amount);
            twitchSeed++;
        }

        private void ApplyArmScale()
        {
            if (!ready) return;
            float u = Mathf.Max(0.01f, upperArmScale);
            var s = Vector3.one * u;
            upperArmL.localScale = s;
            upperArmR.localScale = s;
            float f = forearmScale / u;
            var fs = new Vector3(f, f * forearmLength, f);
            lowerArmL.localScale = fs;
            lowerArmR.localScale = fs;
        }

        // ================================================================== main entry (alive)

        /// <summary>Called by PlayerRobotRig after the Animator and the torso aim layer. recoil = per-arm minigun kick 0..1.</summary>
        public void Apply(float dt, float recoilL, float recoilR)
        {
            if (!ready || dt <= 0f) return;
            ApplyArmScale();
            UpdateWeights(dt);
            UpdateInertia(dt);
            if (legPose) ApplyLegs(dt);
            if (armPose) ApplyArms(dt, recoilL, recoilR);
        }

        /// <summary>Dying / dead (death clip playing): arm proportions kept, cinematic knee buckle + convulsions only.</summary>
        public void ApplyCollapsed(float dt)
        {
            if (!ready) return;
            ApplyArmScale();
            strikeT = -1f;
            wIdle = wFire = wCharge = wStrike = wStance = wBoostLeg = wUpLeg = wInertia = 0f;
            TorsoPitch = 0f;
            twitch = Mathf.MoveTowards(twitch, 0f, dt * 2.5f);
            float b = Mathf.Clamp01(cinematicKneeBuckle);
            if (b <= 0.001f && twitch <= 0.001f) return;
            var right = transform.right;
            var fwd = transform.forward;
            // Left knee gives way first: thigh forward, shin folds back (knee drops toward the street).
            thL.Begin(); shL.Begin(); thR.Begin(); uaL.Begin(); uaR.Begin(); faL.Begin(); faR.Begin();
            thighL.rotation = Quaternion.AngleAxis(-28f * b, right) * thighL.rotation;
            shinL.rotation = Quaternion.AngleAxis(55f * b, right) * shinL.rotation;
            thighR.rotation = Quaternion.AngleAxis(-8f * b, right) * thighR.rotation;
            if (twitch > 0.001f)
            {
                var rnd = new System.Random(twitchSeed * 7919 + Mathf.FloorToInt(Time.time * 30f));
                float R() => (float)rnd.NextDouble() * 2f - 1f;
                float k = twitch * 9f;
                upperArmL.rotation = Quaternion.AngleAxis(R() * k, right) * Quaternion.AngleAxis(R() * k, fwd) * upperArmL.rotation;
                upperArmR.rotation = Quaternion.AngleAxis(R() * k, right) * Quaternion.AngleAxis(R() * k, fwd) * upperArmR.rotation;
                lowerArmL.rotation = Quaternion.AngleAxis(R() * k * 1.4f, right) * lowerArmL.rotation;
                lowerArmR.rotation = Quaternion.AngleAxis(R() * k * 1.4f, right) * lowerArmR.rotation;
                thighR.rotation = Quaternion.AngleAxis(R() * k * 0.5f, right) * thighR.rotation;
            }
            thL.Commit(); shL.Commit(); thR.Commit(); uaL.Commit(); uaR.Commit(); faL.Commit(); faR.Commit();
        }

        // ================================================================== weights / priorities

        private static float Approach(float w, float target, float rate, float dt) => Mathf.MoveTowards(w, target, rate * dt);

        private void UpdateWeights(float dt)
        {
            bool hasCtrl = ctrl;
            bool knocked = hasCtrl && (ctrl.IsKnockedBack || ctrl.IsGrabbed);
            bool hit = knocked || rig.HitReactionActive;
            bool qHold = hasCtrl && ctrl.IsBoostPunching && !ctrl.UltimateActive;
            bool ult = hasCtrl && ctrl.UltimateActive;
            if (strikeT >= 0f)
            {
                strikeT += dt;
                if (strikeT > strikeImpact + 0.7f || ult) strikeT = -1f;
            }
            bool strike = strikeT >= 0f;
            // Strike pose held through the hit + a short hold, then it fades back out (~0.3 s).
            bool strikeOn = strike && strikeT < strikeImpact + 0.36f;
            bool attackClip = (rig.AttackClipActive && !strike && !qHold) || ult || (hasCtrl && ctrl.IsCharging);
            bool missile = hasCtrl && ctrl.IsMissileAiming;
            bool fire = hasCtrl && ctrl.IsAiming && !missile;
            bool airborne = rig.IsAirborne;
            bool dashing = hasCtrl && ctrl.IsDashing;
            float speed = rig.HorizontalSpeed;

            wHit = Approach(wHit, hit ? 1f : 0f, hit ? 14f : 4f, dt);
            wStrike = Approach(wStrike, strikeOn ? 1f : 0f, strikeOn ? 30f : 3.4f, dt);
            wCharge = Approach(wCharge, qHold ? 1f : 0f, qHold ? 9f : (strike ? 30f : 5f), dt);
            wAttack = Approach(wAttack, attackClip ? 1f : 0f, attackClip ? 22f : 5f, dt);
            wFire = Approach(wFire, fire ? 1f : 0f, fire ? 7f : 3.5f, dt);
            wIdle = Approach(wIdle, airborne ? 0.55f : 1f, 3f, dt);

            // legs
            bool standing = !airborne && !dashing && !hit && !qHold && rig.IsGrounded;
            float stand = standing ? 1f - Mathf.Clamp01((speed - 1.5f) / 7f) : 0f;
            if (rig.KickActive) stand = 0f; // the kick clip owns its legs
            wStance = Approach(wStance, stand, 4f, dt);
            wBoostLeg = Approach(wBoostLeg, dashing ? (airborne ? 0.6f : 1f) : 0f, 6f, dt);
            float upLeg = strikeOn ? 1f : qHold ? 0.35f : 0f;
            wUpLeg = Approach(wUpLeg, upLeg, strikeOn ? 14f : 3f, dt);

            bool boosting = dashing || (hasCtrl && ctrl.IsSliding);
            // full at once on ignition (the kick of the thrust must register), slow fade after the slide
            wInertia = Approach(wInertia, boostInertia ? (boosting ? 1f : inertiaWalkFactor) : 0f, boosting ? 40f : 2f, dt);

            TorsoPitch = (chargeTorsoLean * wCharge + strikeTorsoLean * wStrike) * (1f - wHit) - sPitch * 0.12f * wInertia;
        }

        // ================================================================== boost inertia

        private void UpdateInertia(float dt)
        {
            dt = Mathf.Min(dt, 0.05f);
            var p = transform.position;
            var v = (p - lastPos) / dt;
            lastPos = p;
            v.y = 0f;
            if (!velInit) { velSmooth = v; lastVel = v; velInit = true; }
            if (v.magnitude > 400f) v = velSmooth; // teleport / depenetration spike
            velSmooth = Vector3.Lerp(velSmooth, v, 1f - Mathf.Exp(-25f * dt));
            var acc = (velSmooth - lastVel) / dt;
            lastVel = velSmooth;
            var lv = transform.InverseTransformDirection(velSmooth);
            var la = transform.InverseTransformDirection(acc);
            float boost = Mathf.Clamp01(wInertia);
            // accelerating forward / moving forward -> arms trail back (+); braking -> they swing forward (-)
            float tPitch = Mathf.Clamp(la.z * inertiaAccelGain + lv.z * inertiaSpeedGain * Mathf.Clamp01((lv.magnitude - 40f) / 40f), -inertiaMaxAngle, inertiaMaxAngle) * boost;
            float tRoll = Mathf.Clamp(-la.x * inertiaAccelGain * inertiaSideFactor - lv.x * inertiaSpeedGain * 0.3f * Mathf.Clamp01((Mathf.Abs(lv.x) - 40f) / 40f),
                                      -inertiaMaxAngle * 0.5f, inertiaMaxAngle * 0.5f) * boost;
            Spring(ref sPitch, ref vPitch, tPitch, inertiaFrequency, inertiaDamping, dt);
            Spring(ref sRoll, ref vRoll, tRoll, inertiaFrequency, inertiaDamping, dt);
            Spring(ref sPitch2, ref vPitch2, sPitch, inertiaFrequency * 0.8f, inertiaDamping, dt); // forearm lags the upper arm
        }

        private static void Spring(ref float x, ref float v, float target, float freq, float damp, float dt)
        {
            float w = freq;
            v += (w * w * (target - x) - 2f * damp * w * v) * dt;
            x += v * dt;
            if (float.IsNaN(x) || Mathf.Abs(x) > 90f) { x = Mathf.Clamp(target, -90f, 90f); v = 0f; }
        }

        // ================================================================== arms

        /// <summary>Robot-frame direction: down, opened outward by <paramref name="outDeg"/> (side +1 right / -1 left),
        /// swung forward by <paramref name="fwdDeg"/> (90 = straight forward, 180 = straight up).</summary>
        private Vector3 Dir(float outDeg, float fwdDeg, float side)
        {
            // swing in the sagittal plane, then tilt toward the robot's side (also correct once the arm points up)
            var v = Quaternion.AngleAxis(-fwdDeg, Vector3.right) * Vector3.down;
            float o = outDeg * Mathf.Deg2Rad;
            var local = (v * Mathf.Cos(o) + Vector3.right * (side * Mathf.Sin(o))).normalized;
            return transform.rotation * local;
        }

        /// <summary>Forearm direction = the upper-arm direction flexed forward by <paramref name="bend"/> deg (elbow hinge).</summary>
        private Vector3 Flex(Vector3 upper, float bend)
        {
            var fwd = transform.forward;
            var axis = Vector3.Cross(upper, fwd);
            if (axis.sqrMagnitude < 1e-5f) axis = Vector3.Cross(upper, transform.up);
            return Quaternion.AngleAxis(bend, axis.normalized) * upper;
        }

        /// <summary>Signed forward angle of a direction from straight down in the sagittal plane (deg).</summary>
        private float Sagittal(Vector3 worldDir)
        {
            var l = Quaternion.Inverse(transform.rotation) * worldDir;
            return Mathf.Atan2(l.z, -l.y) * Mathf.Rad2Deg;
        }

        private static float Smooth01(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        private Vector3 FistPoint(Transform lower) => lower.TransformPoint(new Vector3(0f, 2.75f, 0f));

        private void ApplyArms(float dt, float recoilL, float recoilR)
        {
            float lowSup = Mathf.Max(Mathf.Max(wAttack, wHit), Mathf.Max(wStrike, wCharge)); // what overrides the base layers
            float qSup = wHit; // only hit / death reactions override the Q poses
            if (lowSup >= 0.999f && wStrike <= 0.001f && wCharge <= 0.001f && recoilL <= 0.01f && recoilR <= 0.01f) return; // clip as authored

            uaL.Begin(); uaR.Begin(); faL.Begin(); faR.Begin();
            if (!meansInit)
            {
                meansInit = true;
                meanSagL = meanSagR = idleArmForward;
                meanBendL = meanBendR = idleElbowBend;
            }
            SolveArm(-1f, upperArmL, lowerArmL, recoilL, lowSup, qSup, dt, ref meanSagL, ref meanBendL);
            SolveArm(1f, upperArmR, lowerArmR, recoilR, lowSup, qSup, dt, ref meanSagR, ref meanBendR);
            uaL.Commit(); uaR.Commit(); faL.Commit(); faR.Commit();
        }

        private void SolveArm(float side, Transform upper, Transform lower, float recoil, float lowSup, float qSup, float dt,
                              ref float meanSag, ref float meanBend)
        {
            Vector3 shoulder = upper.position, elbow = lower.position;
            float upperLen = Vector3.Distance(shoulder, elbow);
            if (upperLen < 1e-3f) return;
            var animUpper = (elbow - shoulder) / upperLen;
            var animFore = (FistPoint(lower) - elbow).normalized;
            var right = transform.right;
            var fwd = transform.forward;

            // clip swing = deviation of the clip from its own slow mean (kept on top of the new posture)
            float sag = Sagittal(animUpper);
            float bend = Vector3.Angle(animUpper, animFore);
            float k = 1f - Mathf.Exp(-dt / 1.2f);
            meanSag = Mathf.Lerp(meanSag, sag, k);
            meanBend = Mathf.Lerp(meanBend, bend, k);
            float swing = Mathf.Clamp((sag - meanSag) * keepClipSwing, -40f, 40f);
            float bendSwing = Mathf.Clamp((bend - meanBend) * keepClipSwing, -30f, 40f);

            Vector3 u = animUpper, f = animFore;

            // 8. idle posture
            float wI = wIdle * idleWeight * (1f - lowSup);
            if (wI > 0.001f)
            {
                var iu = Dir(idleShoulderOut, idleArmForward + swing, side);
                var ifo = Flex(iu, Mathf.Clamp(idleElbowBend + bendSwing, 0f, 120f));
                u = Vector3.Slerp(u, iu, wI);
                f = Vector3.Slerp(f, ifo, wI);
            }
            // 6. minigun: armpits open, forearms on the cross-hair point
            float wF = wFire * (1f - lowSup);
            if (wF > 0.001f && ctrl)
            {
                var fu = Dir(fireShoulderOut, fireArmForward, side);
                var elbowNew = shoulder + fu * upperLen;
                var aim = ctrl.AimPoint - elbowNew;
                var ff = aim.sqrMagnitude > 1f && Vector3.Dot(aim.normalized, fwd) > 0.15f ? aim.normalized : Flex(fu, 70f);
                u = Vector3.Slerp(u, fu, wF);
                f = Vector3.Slerp(f, ff, wF);
            }
            // 4. Q hold: right fist cocked low / back, left arm guarding at the side
            float wC = wCharge * (1f - qSup);
            if (wC > 0.001f)
            {
                Vector3 cu, cf;
                if (side > 0f) { cu = Dir(16f, -32f, side); cf = Flex(cu, 105f); }
                else { cu = Dir(18f, 22f, side); cf = Flex(cu, 95f); }
                u = Vector3.Slerp(u, cu, wC);
                f = Vector3.Slerp(f, cf, wC);
            }
            // 2. Q strike: shoulder leads, elbow and wrist unfold after it; right arm ends pointing up
            float wS = wStrike * (1f - qSup);
            if (wS > 0.001f)
            {
                float t = Mathf.Max(0f, strikeT);
                float pu = Smooth01(t / (strikeImpact * 0.85f));
                float pf = Smooth01((t - strikeImpact * 0.3f) / (strikeImpact * 0.7f));
                Vector3 su, sf;
                if (side > 0f)
                {
                    su = Dir(Mathf.Lerp(16f, 9f, pu), Mathf.Lerp(-32f, uppercutArmRaise, pu), side);
                    sf = Flex(su, Mathf.Lerp(105f, 8f, pf));
                }
                else
                {
                    su = Dir(Mathf.Lerp(18f, 22f, pu), Mathf.Lerp(22f, -42f, pu), side);
                    sf = Flex(su, Mathf.Lerp(95f, 18f, pf));
                }
                u = Vector3.Slerp(u, su, wS);
                f = Vector3.Slerp(f, sf, wS);
            }

            // 7. boost inertia (on whatever pose resulted; faded under the dedicated attacks)
            float wN = wInertia * (1f - Mathf.Max(lowSup, wFire * 0.6f));
            if (wN > 0.001f)
            {
                var rot = Quaternion.AngleAxis(sPitch * wN, right) * Quaternion.AngleAxis(sRoll * wN, fwd);
                u = rot * u;
                f = Quaternion.AngleAxis((sPitch2 * 0.45f) * wN, right) * (rot * f);
            }

            // no hyper-extended elbow: the forearm never bends behind the upper arm's hinge plane
            var flexDir = Vector3.ProjectOnPlane(fwd, u);
            if (flexDir.sqrMagnitude > 1e-4f)
            {
                flexDir.Normalize();
                float d = Vector3.Dot(f, flexDir);
                if (d < -0.05f) f = (f - flexDir * (d + 0.05f)).normalized;
            }

            // write: upper arm, then the forearm from where the upper arm took it; minigun kick on top
            float kick = recoil * (1f - Mathf.Max(wStrike, wCharge));
            upper.rotation = Quaternion.AngleAxis(-kick * fireKickUpper, right) * Quaternion.FromToRotation(animUpper, u) * upper.rotation;
            var elbow2 = lower.position;
            var curFore = (FistPoint(lower) - elbow2).normalized;
            lower.rotation = Quaternion.AngleAxis(-kick * fireKickFore, right) * Quaternion.FromToRotation(curFore, f) * lower.rotation;
        }

        // ================================================================== legs

        private void ApplyLegs(float dt)
        {
            float ws = wStance, wb = wBoostLeg, wu = wUpLeg;
            if (ws <= 0.001f && wb <= 0.001f && wu <= 0.001f) return;
            pelvisPos.Begin();
            thL.Begin(); thR.Begin(); shL.Begin(); shR.Begin(); ftL.Begin(); ftR.Begin();

            var root = transform.position;
            var right = transform.right;
            var fwd = transform.forward;
            var up = Vector3.up;
            var footRotL = footL.rotation;
            var footRotR = footR.rotation;

            // --- foot targets on their animated contact height (stance spread / uppercut brace)
            float ik = Mathf.Max(ws, wu);
            Vector3 tL = footL.position, tR = footR.position;
            if (ik > 0.001f)
            {
                tL = FootTarget(-1f, thighL, footL, legLenL, root, right, fwd, ws, wu);
                tR = FootTarget(1f, thighR, footR, legLenR, root, right, fwd, ws, wu);

                // pelvis drop so the knees keep a soft bend - at least kneeBend, and most of the clip's own bend (the
                // wider stance would otherwise straighten them); never raises the clip's pelvis
                float bendL = Mathf.Max(kneeBend, KneeAngle(thighL, shinL, footL) * 0.9f) + 14f * wu;
                float bendR = Mathf.Max(kneeBend, KneeAngle(thighR, shinR, footR) * 0.9f) + 14f * wu;
                float d = Mathf.Max(Drop(thighL.position, tL, LegReach(bendL)), Drop(thighR.position, tR, LegReach(bendR)));
                d = Mathf.Clamp(d, 0f, maxPelvisDrop) * ik;
                if (d > 1e-3f) pelvisPos.Apply(-up * d);

                TwoBoneIK.Solve(thighL, shinL, footL, tL, 1f, hipOutwardRotation * ws);   // left: + = knee out
                TwoBoneIK.Solve(thighR, shinR, footR, tR, 1f, -hipOutwardRotation * ws);  // right: - = knee out
            }

            // --- boost thrust stance (feet are off the street in the dash clip): thighs open, knees a little softer
            if (wb > 0.001f)
            {
                thighL.rotation = Quaternion.AngleAxis(-boostLegSpread * wb, fwd) * thighL.rotation;
                thighR.rotation = Quaternion.AngleAxis(boostLegSpread * wb, fwd) * thighR.rotation;
                shinL.rotation = Quaternion.AngleAxis(8f * wb, right) * shinL.rotation;
                shinR.rotation = Quaternion.AngleAxis(8f * wb, right) * shinR.rotation;
            }

            // --- feet: back to their animated world orientation (soles flat), toes turned out
            footL.rotation = Quaternion.AngleAxis(-toeOut * ws, up) * footRotL;
            footR.rotation = Quaternion.AngleAxis(toeOut * ws, up) * footRotR;

            thL.Commit(); thR.Commit(); shL.Commit(); shR.Commit(); ftL.Commit(); ftR.Commit();
        }

        private Vector3 FootTarget(float side, Transform thigh, Transform foot, float legLen, Vector3 root, Vector3 right, Vector3 fwd, float ws, float wu)
        {
            var f = foot.position;
            float lat = Vector3.Dot(f - root, right);
            float hipLat = Vector3.Dot(thigh.position - root, right);
            float wantLat = side * Mathf.Max(side * lat, side * hipLat + legLen * Mathf.Sin(legSpreadAngle * Mathf.Deg2Rad));
            var t = f + right * ((wantLat - lat) * ws);
            // uppercut brace: left foot steps back, right foot a little forward
            t += fwd * ((side < 0f ? -uppercutRearStep : uppercutFrontStep) * wu);
            t.y = f.y;
            return t;
        }

        private static float KneeAngle(Transform hip, Transform knee, Transform ankle) =>
            Vector3.Angle(knee.position - hip.position, ankle.position - knee.position);

        /// <summary>Hip -> ankle distance with the knee bent by <paramref name="bendDeg"/>.</summary>
        private float LegReach(float bendDeg) =>
            Mathf.Sqrt(thighLen * thighLen + shinLen * shinLen + 2f * thighLen * shinLen * Mathf.Cos(Mathf.Clamp(bendDeg, 0f, 90f) * Mathf.Deg2Rad));

        private static float Drop(Vector3 hip, Vector3 target, float maxDist)
        {
            float v = hip.y - target.y;
            float h = new Vector2(hip.x - target.x, hip.z - target.z).magnitude;
            if (maxDist <= h) return 0f;
            return Mathf.Max(0f, v - Mathf.Sqrt(maxDist * maxDist - h * h));
        }
    }
}
