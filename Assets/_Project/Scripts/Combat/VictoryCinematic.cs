using CowMeat.Destruction;
using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision10 victory cinematic (on the CombatGameManager object; the manager starts it when the kaiju dies and shows
    /// the unchanged VICTORY result when it calls back). ~9 s + log:
    ///   A  the last blow: the kaiju's torso is thrown back (KaijuRig hit kick + rear), the head shakes, a short pained roar;
    ///      low camera on the reeling giant.
    ///   B  one knee gives way (thigh / calf bone correction, body sinks), arms flail for balance, it leans forward and
    ///      topples - a fall pivoted at the feet, knees folding, arms reaching for the street - until the chest bone really
    ///      reaches the street (no fixed angle: no floating, no sinking). Impact: hit-stop, a ring of dust along the body,
    ///      chips thrown out along the fall, heavy thud, shake; dust keeps drifting down. It stays down (animator frozen
    ///      on the last pose; the die clip is not used - it falls backward and slides the body ~50 m).
    ///      The fall direction is picked before the fall: clear of buildings and away from the titan (the kaiju turns
    ///      toward it while it reels), so it does not crush intact blocks or the robot.
    ///   C  the last titan: low-angle hero shot with the fallen kaiju and the city behind it, the sky clearing
    ///      (WeatherDirector victory blend started at the death), smoke / sparks drifting off the robot.
    ///   Log  KAIJU SIGNAL LOST / HOSTILE TARGET NEUTRALIZED / CITY DEFENSE COMPLETE / MISSION ACCOMPLISHED.
    /// Space / Esc skips (the kaiju is put straight into its final fallen pose).
    /// </summary>
    [DefaultExecutionOrder(1000)] // after the Animator, KaijuRig and ThirdPersonCamera: owns the camera and the bones
    public class VictoryCinematic : MonoBehaviour
    {
        public static VictoryCinematic Instance { get; private set; }
        /// <summary>The kaiju's death is staged here: KaijuController leaves its collapse to this component.</summary>
        public static bool HandlesKaijuDeath => Instance && Instance.isActiveAndEnabled;
        public static bool Running => Instance && Instance.running;
        public static bool Played => Instance && Instance.started;

        [Header("Timing (s)")]
        public float reelTime = 0.85f, roarTime = 0.8f, buckleTime = 1.0f, maxFallTime = 1.6f, settleTime = 1.3f, heroTime = 3.6f;
        public float logInterval = 0.6f, logHold = 1.4f;

        [Header("Fall")]
        [Tooltip("Largest forward tilt (deg) - the fall normally stops earlier, when the chest reaches the street.")]
        public float maxFallAngle = 86f;
        [Tooltip("Chest bone height above the street at contact (m): the body's half thickness.")]
        public float chestClearance = 8f;
        [Tooltip("Tail bend toward the street during the fall, as a fraction of the fall angle (sign = bend direction).")]
        public float tailDrop = 1.5f;
        [Tooltip("Body sink while the knee buckles (m).")]
        public float buckleSink = 5f;
        [Tooltip("Fall-direction probe: clear length (m) needed in front of the body.")]
        public float fallClearLength = 70f;

        [Header("Log")]
        public string[] victoryLog = { "KAIJU SIGNAL LOST", "HOSTILE TARGET NEUTRALIZED", "CITY DEFENSE COMPLETE", "MISSION ACCOMPLISHED" };

        private enum Step { Idle, Reel, Roar, Buckle, Fall, Settle, Hero, Log, Done }
        private Step step = Step.Idle;
        private bool running, started;
        private System.Action onDone;
        private float stepT, totalT;

        private KaijuController kaiju;
        private KaijuRig rig;
        private PlayerRobotController robot;
        private Transform kRoot, thighL, thighR, calfL, calfR, upperL, upperR, spine, head, neck, handL, handR;
        /// <summary>Arm reach of the fallen pose per arm (1 = full); eased by SettleOnStreet so a hand never ends under the street.</summary>
        private float finalArmsL = 1f, finalArmsR = 1f;
        private AdditiveBone thLB, thRB, caLB, caRB, upLB, upRB, spB, nkB;
        private Transform[] tail;
        private AdditiveBone[] tailB;

        // fall geometry
        private Vector3 fallDir, pivot, rootStartPos;
        private string fallProbe = "";
        private Quaternion rootStartRot, rootTurnedRot;
        private float yawStart, yawTarget, sink, angle, angleVel;
        private bool impactDone;
        private float nextDust;

        // camera
        private Camera cam;
        private Vector3 camPos, camLookS, camFromPos;
        private Quaternion camFromRot;
        private float camFov = 45f, camFromFov = 60f, shakeAmp, shakeT, blendIn;
        private int shot;

        // overlay
        private float letterbox, fade, logStart = -1f, finishedAt = -1f;
        private GUIStyle logStyle, hintStyle;
        private Texture2D white;

        private void OnEnable() => Instance = this;
        private void OnDisable() { if (Instance == this) Instance = null; }

        // ================================================================== start

        public void Begin(KaijuController k, System.Action done)
        {
            if (started) return;
            started = running = true;
            onDone = done;
            kaiju = k;
            rig = k ? k.rig : null;
            robot = PlayerRobotController.Instance;
            cam = Camera.main;
            if (!kaiju || !rig) { step = Step.Hero; stepT = heroTime; return; }
            kRoot = kaiju.transform;
            thighL = Find(kRoot, "Bip01 L Thigh"); thighR = Find(kRoot, "Bip01 R Thigh");
            calfL = Find(kRoot, "Bip01 L Calf"); calfR = Find(kRoot, "Bip01 R Calf");
            upperL = Find(kRoot, "Bip01 L UpperArm"); upperR = Find(kRoot, "Bip01 R UpperArm");
            handL = Find(kRoot, "Bip01 L Hand"); handR = Find(kRoot, "Bip01 R Hand"); finalArmsL = finalArmsR = 1f;
            spine = Find(kRoot, "Bip01 Spine1");
            head = rig.head ? rig.head : Find(kRoot, "Bip01 Head");
            thLB = new AdditiveBone(thighL); thRB = new AdditiveBone(thighR);
            caLB = new AdditiveBone(calfL); caRB = new AdditiveBone(calfR);
            upLB = new AdditiveBone(upperL); upRB = new AdditiveBone(upperR);
            spB = new AdditiveBone(spine);
            neck = rig.neck ? rig.neck : Find(kRoot, "Bip01 Neck");
            nkB = new AdditiveBone(neck);
            tail = rig.tail ?? new Transform[0];
            tailB = new AdditiveBone[tail.Length];
            for (int i = 0; i < tail.Length; i++) tailB[i] = new AdditiveBone(tail[i]);

            rootStartPos = kRoot.position;
            rootStartRot = kRoot.rotation;
            fallDir = PickFallDirection();
            yawStart = kRoot.eulerAngles.y;
            yawTarget = Quaternion.LookRotation(fallDir).eulerAngles.y;
            rootTurnedRot = Quaternion.Euler(0f, yawTarget, 0f);

            // the last blow: torso thrown back away from the titan
            var blow = robot ? Flat(kRoot.position - robot.transform.position) : -kRoot.forward;
            if (blow.sqrMagnitude < 1e-3f) blow = -kRoot.forward;
            rig.HitKick(blow.normalized, 2.2f);
            rig.Hit(1f);
            rig.beamRear = 0.9f;
            rig.jawOpen = 0.5f;
            var chest = spine ? spine.position : kRoot.position + Vector3.up * 40f;
            CombatFX.Hit(chest, new Color(1f, 0.65f, 0.3f), 3f, CombatFX.Sfx.Heavy);
            CombatFX.Sparks(chest, new Color(1f, 0.8f, 0.45f), 50, 60f);

            if (cam)
            {
                camFromPos = cam.transform.position;
                camFromRot = cam.transform.rotation;
                camFromFov = cam.fieldOfView;
            }
            SetupShotA();
            Next(Step.Reel);
        }

        private static Transform Find(Transform t, string n)
        {
            if (!t) return null;
            if (t.name == n) return t;
            foreach (Transform c in t)
            {
                var r = Find(c, n);
                if (r) return r;
            }
            return null;
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        /// <summary>
        /// Fall direction: clear of buildings for the body's length and away from the titan, as close to the kaiju's own
        /// facing as possible (it only has to turn a little while it reels).
        /// </summary>
        private Vector3 PickFallDirection()
        {
            var fwd = Flat(kRoot.forward).normalized;
            var toRobot = robot ? Flat(robot.transform.position - kRoot.position) : -fwd;
            float robotDist = toRobot.magnitude;
            toRobot = robotDist > 1f ? toRobot / robotDist : -fwd;
            const int mask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            Vector3 best = Quaternion.AngleAxis(90f, Vector3.up) * toRobot;
            float bestScore = float.NegativeInfinity;
            var sbd = new System.Text.StringBuilder();
            for (int i = 0; i < 16; i++)
            {
                var d = Quaternion.AngleAxis(i * 22.5f, Vector3.up) * fwd;
                // how far the lying body's zone (a capsule along d, a few metres up) stays free of buildings - in 10 m
                // steps, so colliders the probe starts inside are found too (a sweep misses those)
                float clear = 0f;
                for (float L = 15f; L <= fallClearLength; L += 10f)
                {
                    var a = kRoot.position + d * 10f + Vector3.up * 9f;
                    var b = kRoot.position + d * L + Vector3.up * 9f;
                    if (Physics.CheckCapsule(a, b, 9f, mask, QueryTriggerInteraction.Ignore)) break;
                    clear = L;
                }
                // the titan must not be under it
                float along = Vector3.Dot(d, toRobot) * robotDist;
                float lateral = Mathf.Sqrt(Mathf.Max(0f, robotDist * robotDist - along * along));
                bool robotUnder = robot && along > -10f && along < fallClearLength + 15f && lateral < 30f;
                float score = clear * 2f - Vector3.Angle(fwd, d) * 0.25f - (robotUnder ? 1000f : 0f);
                sbd.Append($"{i * 22.5f:0}:{clear:0}{(robotUnder ? "R" : "")} ");
                if (score > bestScore) { bestScore = score; best = d; }
            }
            fallProbe = sbd.ToString();
            return best;
        }

        // ================================================================== update

        private void Update()
        {
            if (!running) return;
            float dt = Time.deltaTime;
            stepT += dt;
            totalT += Time.unscaledDeltaTime;
            if (totalT > 0.4f && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Escape))) { Skip(); return; }

            switch (step)
            {
                case Step.Reel:
                    rig.beamRear = Mathf.Lerp(0.9f, 0.6f, stepT / reelTime);
                    if (stepT > 0.3f && stepT - dt <= 0.3f) rig.HitKick(Random.insideUnitSphere, 1.2f); // head shake
                    if (stepT >= reelTime)
                    {
                        CombatFX.Play(CombatFX.Sfx.Roar, head ? head.position : kRoot.position + Vector3.up * 50f, 1f, 1.25f); // short, pained
                        Next(Step.Roar);
                    }
                    break;
                case Step.Roar:
                    rig.jawOpen = 1f;
                    rig.beamRear = 0.55f + 0.1f * Mathf.Sin(stepT * 22f);
                    if (stepT >= roarTime) { Next(Step.Buckle); SetupShotB(); CombatFX.Play(CombatFX.Sfx.Heavy, kRoot.position, 0.8f, 0.6f); }
                    break;
                case Step.Buckle:
                    rig.jawOpen = Mathf.Lerp(1f, 0.4f, stepT / buckleTime);
                    rig.beamRear = Mathf.Lerp(0.55f, -0.35f, stepT / buckleTime); // head drops
                    if (stepT >= buckleTime) Next(Step.Fall);
                    break;
                case Step.Fall:
                    rig.beamRear = -0.5f;
                    rig.tailLift = 0.4f;
                    if (impactDone || stepT >= maxFallTime) Next(Step.Settle);
                    break;
                case Step.Settle:
                    rig.jawOpen = Mathf.MoveTowards(rig.jawOpen, 0.25f, dt * 0.5f);
                    rig.spineGlow = 0f;
                    if (Time.time >= nextDust && stepT < settleTime)
                    {
                        nextDust = Time.time + 0.2f;
                        DebrisManager.Instance.EmitDust(BodyPoint(Random.value) + Random.insideUnitSphere * 8f, 10f, 2);
                    }
                    if (stepT > 0.5f && rig.animator && rig.animator.speed > 0f) rig.animator.speed = 0f; // stays down on its last pose
                    if (stepT >= settleTime) { Next(Step.Hero); SetupShotC(); }
                    break;
                case Step.Hero:
                    RobotAfterglow();
                    if (stepT >= heroTime * 0.7f) fade = Mathf.MoveTowards(fade, 0.72f, Time.unscaledDeltaTime * 0.9f);
                    if (stepT >= heroTime) { logStart = Time.unscaledTime; Next(Step.Log); }
                    break;
                case Step.Log:
                    fade = Mathf.MoveTowards(fade, 0.78f, Time.unscaledDeltaTime);
                    if (Time.unscaledTime - logStart >= (victoryLog.Length - 1) * logInterval + logHold) Finish();
                    break;
            }
        }

        private void Next(Step s)
        {
            step = s;
            stepT = 0f;
        }

        private void Skip()
        {
            if (kaiju && step <= Step.Fall)
            {
                // straight into the final fallen pose
                blendIn = 1f;
                PoseKaiju(1f, 1f, 1f, true);
                if (rig && rig.animator) rig.animator.speed = 0f;
            }
            fade = 0.78f;
            logStart = Time.unscaledTime - 99f;
            Finish();
        }

        private void Finish()
        {
            if (step == Step.Done) return;
            step = Step.Done;
            running = false;
            finishedAt = Time.unscaledTime;
            var cb = onDone;
            onDone = null;
            cb?.Invoke();
        }

        // ================================================================== kaiju body

        private Vector3 BodyPoint(float u)
        {
            var a = kRoot ? kRoot.position : Vector3.zero;
            var b = head ? head.position : a + fallDir * 50f;
            var p = Vector3.Lerp(a, b, u);
            p.y = rootStartPos.y + 2f;
            return p;
        }

        private void LateUpdate()
        {
            if (!started) return;
            float dt = Time.deltaTime;
            if (kaiju && step != Step.Done && step != Step.Idle && step < Step.Hero) DriveKaiju(dt);
            else if (kaiju && impactDone) PoseKaiju(1f, 1f, 1f, false); // hold the fallen pose (bones re-applied over the frozen clip)
            UpdateCamera();
        }

        private float buckleW, fallW, armW;

        private void DriveKaiju(float dt)
        {
            float turnU = step == Step.Reel ? Mathf.Clamp01(stepT / reelTime) * 0.4f
                        : step == Step.Roar ? 0.4f + 0.4f * Mathf.Clamp01(stepT / roarTime)
                        : step == Step.Buckle ? 0.8f + 0.2f * Mathf.Clamp01(stepT / buckleTime) : 1f;
            buckleW = step >= Step.Buckle ? (step == Step.Buckle ? Mathf.SmoothStep(0f, 1f, stepT / buckleTime) : 1f) : 0f;
            armW = step >= Step.Roar ? Mathf.Min(1f, armW + dt * 2f) : 0f;
            if (step == Step.Fall && !impactDone)
            {
                // gravity-like topple about the feet, accelerating with the angle
                angleVel += (80f + angle * 7.7f) * dt; // deg/s^2, faster as it goes over
                angle = Mathf.Min(maxFallAngle, angle + angleVel * dt);
                fallW = Mathf.Clamp01(angle / 60f);
            }
            PoseKaiju(turnU, buckleW, armW, false);
            if (step == Step.Fall && !impactDone)
            {
                // contact: the chest really reaches the street (or the angle limit)
                float chestY = spine ? spine.position.y : 99f, headY = head ? head.position.y : 99f;
                if (chestY <= rootStartPos.y + chestClearance || headY <= rootStartPos.y + 2f || angle >= maxFallAngle) { Impact(); SettleOnStreet(); }
            }
        }

        /// <summary>Root turn / sink / topple + leg, arm and spine corrections over whatever the frozen / live clip gives.</summary>
        private void PoseKaiju(float turnU, float buckle, float arms, bool snapFinal)
        {
            if (snapFinal && !impactDone)
            {
                // skipped: tip the body over step by step until the chest / head really reaches the street
                snapFinal = false;
                for (float a = angle; a <= maxFallAngle; a += 2f)
                {
                    angle = a;
                    PoseKaiju(1f, 1f, 1f, false);
                    float chestY = spine ? spine.position.y : 99f, headY = head ? head.position.y : 99f;
                    if (chestY <= rootStartPos.y + chestClearance || headY <= rootStartPos.y + 2f) break;
                }
                Impact();
                SettleOnStreet();
            }
            if (snapFinal || impactDone) { turnU = 1f; buckle = 1f; arms = 1f; }
            float armsL = impactDone ? finalArmsL : arms, armsR = impactDone ? finalArmsR : arms;
            var yawRot = Quaternion.Slerp(rootStartRot, rootTurnedRot, Mathf.SmoothStep(0f, 1f, turnU));
            sink = buckleSink * buckle;
            // pivot at the feet line: the body rotates about the street point just ahead of the feet
            var right = yawRot * Vector3.right;
            var fwd = yawRot * Vector3.forward;
            var pivotPt = rootStartPos + fwd * 6f;
            var tilt = Quaternion.AngleAxis(angle, right);
            var basePos = rootStartPos + Vector3.down * sink;
            kRoot.SetPositionAndRotation(pivotPt + tilt * (basePos - pivotPt), tilt * yawRot);
            float roll = 6f * buckle * (1f - Mathf.Clamp01(angle / 40f)); // leans onto the failing (left) leg first
            if (roll > 0.01f) kRoot.rotation = Quaternion.AngleAxis(roll, fwd) * kRoot.rotation;

            var r = kRoot.right;
            var f = kRoot.forward;
            float fall = Mathf.Clamp01(angle / 60f);
            thLB.Begin(); thRB.Begin(); caLB.Begin(); caRB.Begin(); upLB.Begin(); upRB.Begin(); spB.Begin();
            // left knee gives way first, the right one follows in the fall
            if (thighL) thighL.rotation = Quaternion.AngleAxis(-38f * buckle - 15f * fall, r) * thighL.rotation;
            if (calfL) calfL.rotation = Quaternion.AngleAxis(52f * buckle + 10f * fall, r) * calfL.rotation;
            if (thighR) thighR.rotation = Quaternion.AngleAxis(-12f * buckle - 30f * fall, r) * thighR.rotation;
            if (calfR) calfR.rotation = Quaternion.AngleAxis(15f * buckle + 40f * fall, r) * calfR.rotation;
            // arms: flail for balance, then reach for the street
            float flail = Mathf.Sin(Time.time * 7f) * (1f - fall);
            if (upperL) upperL.rotation = Quaternion.AngleAxis(-(25f + 20f * flail) * armsL, f) * Quaternion.AngleAxis(-(20f + 45f * fall) * armsL, r) * upperL.rotation;
            if (upperR) upperR.rotation = Quaternion.AngleAxis((25f - 20f * flail) * armsR, f) * Quaternion.AngleAxis(-(20f + 45f * fall) * armsR, r) * upperR.rotation;
            // spine curls forward into the fall
            if (spine) spine.rotation = Quaternion.AngleAxis(12f * fall, r) * spine.rotation;
            // the head comes up off the street as the body goes down (no face-plant propping the chest up)
            nkB.Begin();
            float neckLift = Mathf.Clamp((angle - 45f) * 1.4f, 0f, 48f);
            if (neck && neckLift > 0f) neck.rotation = Quaternion.AngleAxis(-neckLift, r) * neck.rotation;
            nkB.Commit();
            // the tail, which the forward tilt would point at the sky, follows the body down
            for (int i = 0; i < tail.Length; i++)
            {
                if (!tail[i]) continue;
                tailB[i].Begin();
                float a = (i == 0 ? 0.42f : 0.58f / Mathf.Max(1, tail.Length - 1)) * angle * tailDrop;
                tail[i].rotation = Quaternion.AngleAxis(-a, r) * tail[i].rotation;
                tailB[i].Commit();
            }
            thLB.Commit(); thRB.Commit(); caLB.Commit(); caRB.Commit(); upLB.Commit(); upRB.Commit(); spB.Commit();
        }


        /// <summary>
        /// Final polish: the topple is integrated per frame and accelerates, so one long frame could carry it far past the
        /// contact check (measured: 76 deg, head 9 m and the left hand 20 m under the street). Back the tilt off until the
        /// head and chest rest on the street, then ease the reaching arms in until both hands are above it.
        /// </summary>
        private void SettleOnStreet()
        {
            float gy = rootStartPos.y;
            for (int i = 0; i < 60 && angle > 30f; i++)
            {
                float hy = head ? head.position.y : 99f, cy = spine ? spine.position.y : 99f;
                if (hy >= gy + 1f && cy >= gy + chestClearance * 0.5f) break;
                angle -= 1f;
                PoseKaiju(1f, 1f, 1f, false);
            }
            // only the arm whose hand is under the street is eased in (the other keeps its reach)
            for (int i = 0; i < 8; i++)
            {
                bool lowL = handL && handL.position.y < gy + 0.5f && finalArmsL > 0.2f;
                bool lowR = handR && handR.position.y < gy + 0.5f && finalArmsR > 0.2f;
                if (!lowL && !lowR) break;
                if (lowL) finalArmsL = Mathf.Max(0.2f, finalArmsL - 0.1f);
                if (lowR) finalArmsR = Mathf.Max(0.2f, finalArmsR - 0.1f);
                PoseKaiju(1f, 1f, 1f, false);
            }
        }

        private void Impact()
        {
            if (impactDone) return;
            impactDone = true;
            var dm = DebrisManager.Instance;
            var a = BodyPoint(0.2f);
            var b = BodyPoint(1f);
            for (int i = 0; i <= 5; i++)
            {
                var p = Vector3.Lerp(a, b, i / 5f);
                dm.EmitCloud(p, 16f, 8, 18f);
                dm.EmitDust(p, 14f, 8);
            }
            dm.EmitChips(b, new Vector3(16f, 3f, 16f), 30);
            dm.EmitChunks(new Bounds(b, new Vector3(18f, 4f, 18f)), fallDir * 14f + Vector3.up * 10f, 12f, 16);
            KaijuShockwave.Spawn(null, new Vector3(b.x, rootStartPos.y + 0.5f, b.z), new KaijuShockwave.Settings
            {
                startRadius = 8f, maxRadius = 90f, speed = 80f, color = new Color(0.85f, 0.8f, 0.7f, 0.7f),
                lineWidth = 4f, lineHeight = 1.5f, dust = true,
            });
            CombatFX.Play(CombatFX.Sfx.Heavy, b, 1f, 0.45f);
            CombatFX.Play(CombatFX.Sfx.Crash, b, 1f, 0.6f);
            CombatFX.Play(CombatFX.Sfx.Thump, b, 1f, 0.55f);
            // only what it actually lands on (no blanket crush of the block): a light blast at the head / chest if a
            // building is really there
            const int mask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            if (Physics.CheckSphere(b + Vector3.up * 6f, 10f, mask, QueryTriggerInteraction.Ignore))
                DestructionUtility.Explode(b + Vector3.up * 6f, 10f, 600f, 10f, CombatLayers.WorldMask);
            CombatFX.HitStop(0.09f);
            shakeAmp = Mathf.Max(shakeAmp, 2.6f);
            rig.HitKick(fallDir, 1.2f);
        }

        // ================================================================== titan

        private float nextGlow;

        /// <summary>Post-battle smoke and the odd spark drifting off the titan's backpack / shoulders.</summary>
        private void RobotAfterglow()
        {
            if (!robot || Time.time < nextGlow) return;
            nextGlow = Time.time + Random.Range(0.12f, 0.3f);
            var t = robot.transform;
            RobotMissiles.Smoke(t.TransformPoint(new Vector3(Random.Range(-7f, 7f), 44f, -6f)), 1, 4f, Vector3.up * 3f);
            if (Random.value < 0.35f)
                CombatFX.Sparks(t.TransformPoint(new Vector3(Random.Range(-10f, 10f), Random.Range(25f, 45f), 2f)), new Color(1f, 0.8f, 0.45f), 8, 18f);
        }

        // ================================================================== camera

        private Vector3 KaijuChest() => spine ? spine.position : kRoot ? kRoot.position + Vector3.up * 40f : Vector3.zero;

        private static float GroundY(Vector3 p)
        {
            if (Physics.Raycast(new Vector3(p.x, 400f, p.z), Vector3.down, out var hit, 800f, 1 << CombatLayers.Ground, QueryTriggerInteraction.Ignore))
                return hit.point.y;
            return 0f;
        }

        private static Vector3 ClampCam(Vector3 from, Vector3 to)
        {
            var d = to - from;
            const int mask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            if (d.sqrMagnitude > 1f && Physics.SphereCast(from, 2.5f, d.normalized, out var hit, d.magnitude, mask, QueryTriggerInteraction.Ignore))
                return from + d.normalized * Mathf.Max(10f, hit.distance - 3f);
            return to;
        }

        /// <summary>
        /// Camera on one side of <paramref name="axis"/> through <paramref name="center"/>: the side with the clearer view
        /// that does not put the titan between the lens and the subject.
        /// </summary>
        private Vector3 PickSide(Vector3 center, Vector3 axis, float dist, float height, float back)
        {
            var side = Vector3.Cross(Vector3.up, axis).normalized;
            Vector3 best = center + side * dist;
            float bestScore = float.NegativeInfinity;
            foreach (float s in new[] { 1f, -1f })
            {
                var p = center + side * dist * s - axis * back;
                p.y = GroundY(p) + height;
                var c = ClampCam(center + Vector3.up * 10f, p);
                float score = Vector3.Distance(center, c) - (TitanBlocks(c, center) ? 500f : 0f);
                if (score > bestScore) { bestScore = score; best = c; }
            }
            return best;
        }

        /// <summary>The titan (capsule ~12 m wide, 50 m tall) stands in the line of sight cam -> target.</summary>
        private bool TitanBlocks(Vector3 camP, Vector3 target)
        {
            if (!robot) return false;
            var r = robot.transform.position;
            var a = Flat(camP); var b = Flat(target); var q = Flat(r);
            var ab = b - a;
            float t = Mathf.Clamp01(Vector3.Dot(q - a, ab) / Mathf.Max(1e-3f, ab.sqrMagnitude));
            return t > 0.02f && t < 0.98f && Vector3.Distance(a + ab * t, q) < 18f;
        }

        /// <summary>A: low, from the titan's side of the kaiju, the whole reeling giant in frame.</summary>
        private void SetupShotA()
        {
            if (!cam) return;
            var axis = Flat(kRoot.position - (robot ? robot.transform.position : kRoot.position - kRoot.forward * 50f)).normalized;
            camPos = PickSide(kRoot.position, axis, 95f, 7f, 70f);
            camLookS = KaijuChest();
            camFov = 50f;
            shot = 1;
            blendIn = 0f;
        }

        /// <summary>B: across the fall line, a little behind the kaiju, the knee and the body hitting the street.</summary>
        private void SetupShotB()
        {
            if (!cam) return;
            var mid = rootStartPos + fallDir * 30f;
            camPos = BestView(mid, rootStartPos + Vector3.up * 35f, rootStartPos + fallDir * 55f + Vector3.up * 6f);
            camFov = 50f;
            shot = 2;
        }

        /// <summary>
        /// Camera for the collapse: around the fall's middle, preferring a view across the fall line, low; it must see
        /// both the standing chest and the landing zone (no building in between), not stand inside anything, and never
        /// have the titan in front of the lens. Falls back to a raised view over the rooftops.
        /// </summary>
        private Vector3 BestView(Vector3 mid, Vector3 seeA, Vector3 seeB)
        {
            const int mask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            Vector3 best = mid - fallDir * 60f + Vector3.up * 80f;
            float bestScore = float.NegativeInfinity;
            foreach (float dist in new[] { 135f, 110f, 160f, 90f })
                foreach (float h in new[] { 10f, 22f, 40f })
                    for (int i = 0; i < 12; i++)
                    {
                        var d = Quaternion.AngleAxis(i * 30f, Vector3.up) * fallDir;
                        var p = mid + d * dist;
                        p.y = GroundY(p) + h;
                        if (Physics.CheckSphere(p, 3f, mask, QueryTriggerInteraction.Ignore)) continue;
                        if (Physics.Linecast(p, seeA, mask, QueryTriggerInteraction.Ignore) || Physics.Linecast(p, seeB, mask, QueryTriggerInteraction.Ignore)) continue;
                        if (TitanBlocks(p, mid) || TitanBlocks(p, seeB)) continue;
                        float across = 1f - Mathf.Abs(Vector3.Dot(d, fallDir)); // 1 = side-on
                        float score = across * 60f - h * 0.6f - Mathf.Abs(dist - 135f) * 0.2f;
                        if (score > bestScore) { bestScore = score; best = p; }
                    }
            return best;
        }

        /// <summary>C: the last titan, low angle, the fallen kaiju behind it under the clearing sky.</summary>
        private void SetupShotC()
        {
            if (!cam || !robot) return;
            var rp = robot.transform.position;
            var body = BodyPoint(0.5f);
            var toK = Flat(body - rp);
            toK = toK.sqrMagnitude > 1f ? toK.normalized : robot.transform.forward;
            var side = Vector3.Cross(Vector3.up, toK);
            // far enough for the whole titan, off to the side so the fallen kaiju shows beside it, lens near the street
            var p = rp - toK * 88f + side * 38f;
            p.y = GroundY(p) + 4f;
            camPos = ClampCam(rp + Vector3.up * 20f, p);
            camFov = 50f;
            shot = 3;
            // the titan turns to look over its fallen enemy
            heroYaw = Quaternion.LookRotation(toK);
        }

        private Quaternion heroYaw;

        private void UpdateCamera()
        {
            if (!cam || shot == 0) return;
            float udt = Time.unscaledDeltaTime;
            Vector3 look;
            if (shot == 1) look = KaijuChest();
            else if (shot == 2) look = Vector3.Lerp(rootStartPos + Vector3.up * 30f, BodyPoint(0.6f) + Vector3.up * 8f, Mathf.Clamp01(angle / 60f));
            else
            {
                var rp = robot ? robot.transform.position : Vector3.zero;
                look = Vector3.Lerp(rp + Vector3.up * 30f, BodyPoint(0.5f) + Vector3.up * 12f, 0.22f); // titan, a little toward the kaiju
                camPos += (Vector3.Cross(Vector3.up, Flat(look - camPos)).normalized * 3.5f + Vector3.up * 1.2f) * udt; // slow arc / rise
                if (robot && step == Step.Hero)
                    robot.transform.rotation = Quaternion.RotateTowards(robot.transform.rotation, heroYaw, 40f * Time.deltaTime);
            }
            camLookS = Vector3.Lerp(camLookS, look, 1f - Mathf.Exp(-6f * udt));
            shakeAmp = Mathf.MoveTowards(shakeAmp, 0f, udt * 4f);
            shakeT += udt * 30f;
            var jolt = new Vector3(Mathf.PerlinNoise(shakeT, 0.2f) - 0.5f, Mathf.PerlinNoise(0.6f, shakeT) - 0.5f, 0f) * shakeAmp * 2f;
            var rot = Quaternion.LookRotation((camLookS - camPos).normalized, Vector3.up);
            if (shot == 1 && blendIn < 1f)
            {
                // from the battle camera into the first shot
                blendIn = Mathf.Min(1f, blendIn + udt / 0.6f);
                float e = blendIn * blendIn * (3f - 2f * blendIn);
                cam.transform.SetPositionAndRotation(Vector3.Lerp(camFromPos, camPos, e) + jolt, Quaternion.Slerp(camFromRot, rot, e));
                cam.fieldOfView = Mathf.Lerp(camFromFov, camFov, e);
                return;
            }
            cam.transform.SetPositionAndRotation(camPos + jolt, rot);
            cam.fieldOfView = camFov;
        }

        // ================================================================== overlay

        private void OnGUI()
        {
            if (!started) return;
            GUI.depth = 5; // under the result panel
            if (!white) { white = new Texture2D(1, 1); white.SetPixel(0, 0, Color.white); white.Apply(); }
            float W = Screen.width, H = Screen.height, s = H / 1080f;
            var old = GUI.color;
            letterbox = Mathf.MoveTowards(letterbox, running ? 1f : 0f, Time.unscaledDeltaTime * 2f);
            float bar = H * 0.1f * letterbox * letterbox * (3f - 2f * letterbox);
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, W, bar), white);
            GUI.DrawTexture(new Rect(0, H - bar, W, bar), white);
            if (fade > 0f)
            {
                GUI.color = new Color(0f, 0f, 0f, fade);
                GUI.DrawTexture(new Rect(0, 0, W, H), white);
            }
            if (logStart >= 0f)
            {
                if (logStyle == null) logStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
                logStyle.fontSize = Mathf.RoundToInt(34 * s);
                float t = Time.unscaledTime - logStart;
                float alpha = finishedAt >= 0f ? Mathf.Clamp01(1f - (Time.unscaledTime - finishedAt) / 0.5f) : 1f;
                float x = W * 0.5f - 320f * s, y0 = H * 0.5f - victoryLog.Length * 26f * s;
                for (int i = 0; i < victoryLog.Length; i++)
                {
                    float lt = t - i * logInterval;
                    if (lt < 0f) break;
                    string line = victoryLog[i];
                    int n = Mathf.Clamp(Mathf.FloorToInt(lt * 45f), 0, line.Length);
                    bool last = i == victoryLog.Length - 1;
                    GUI.color = last ? new Color(0.45f, 1f, 0.6f, alpha) : new Color(0.55f, 0.95f, 0.9f, alpha * 0.92f);
                    string shown = "> " + line.Substring(0, n) + (n < line.Length || (last && Mathf.Repeat(t, 0.8f) < 0.4f) ? "_" : "");
                    GUI.Label(new Rect(x, y0 + i * 52f * s, 900f * s, 50f * s), shown, logStyle);
                }
            }
            if (running && totalT > 0.4f)
            {
                if (hintStyle == null) hintStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight };
                hintStyle.fontSize = Mathf.RoundToInt(18 * s);
                GUI.color = new Color(1f, 1f, 1f, 0.55f);
                GUI.Label(new Rect(W - 420f * s, H - 60f * s, 380f * s, 30f * s), "SPACE / ESC  SKIP", hintStyle);
            }
            GUI.color = old;
        }

        /// <summary>Smoke-test readout.</summary>
        public string DebugState => $"step={step} t={stepT:0.00} probe=[{fallProbe}] angle={angle:0.0} impact={impactDone} fallDir={fallDir:F2} chestY={(spine ? spine.position.y : -1f):0.0} headY={(head ? head.position.y : -1f):0.0}";
    }
}
