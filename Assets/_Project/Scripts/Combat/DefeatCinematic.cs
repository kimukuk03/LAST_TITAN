using CowMeat.Destruction;
using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision07 defeat cinematic (on the CombatGameManager object; the manager starts it from End(Defeat) and shows
    /// the unchanged DEFEAT result when it calls back).
    ///
    /// Robot destroyed (~8 s + log):
    ///   A  the killing blow: hit clip + torso flinch, sparks / smoke from the chest armour; the left knee buckles first
    ///      (pose-layer bone correction on top of the death clip), the titan falls (b2DeathFallDown1) and hits the street
    ///      (dust ring, impact sound, shake). It stays down (death pose, controller frozen).
    ///   B  the kaiju drops everything, looks down at the wreck (head aim) and walks up to it (walk clip), camera low on
    ///      the street looking up at both. Its right foot lifts (two-bone IK on thigh / calf, over the idle clip).
    ///   C  stomp: the foot comes down on the real chest surface (highest point of the baked chassis mesh around the
    ///      torso bones, so it neither stops in the air nor sinks through the robot); metal crash, sparks, smoke, dust,
    ///      shake, the limbs convulse and go still; fade to black.
    ///   Log  TITAN SYSTEM OFFLINE / PILOT SIGNAL LOST / CITY DEFENSE FAILED / MISSION FAILED, line by line.
    /// City lost (robot still standing - nobody is killed): red alarm, darkening, its own log, then DEFEAT.
    /// Space / Esc skips to the result. Restart / Title reload the scene, nothing here survives it.
    /// </summary>
    [DefaultExecutionOrder(1000)] // after the Animator, the rigs and ThirdPersonCamera: owns the camera and the stomp IK
    public class DefeatCinematic : MonoBehaviour
    {
        public static DefeatCinematic Instance { get; private set; }
        /// <summary>The robot's death is staged here: PlayerRobotController leaves the collapse to this component.</summary>
        public static bool HandlesRobotDeath => Instance && Instance.isActiveAndEnabled && Instance.robotCinematic;
        /// <summary>A defeat sequence is running (HUD hidden, result held back).</summary>
        public static bool Running => Instance && Instance.running;
        /// <summary>A defeat sequence ran in this scene (the result is drawn over its black screen).</summary>
        public static bool Played => Instance && Instance.started;

        [Tooltip("Robot HP 0: stagger, fall, kaiju stomp, log. Off = the robot collapses at once as before.")]
        public bool robotCinematic = true;

        [Header("Timing (s)")]
        public float staggerTime = 0.55f;
        [Tooltip("Death clip: time from the collapse to the body hitting the street.")]
        public float fallImpactTime = 1.25f;
        public float approachMaxTime = 2.6f;
        public float liftTime = 1.0f;
        public float holdTime = 0.3f;
        public float stompTime = 0.17f;
        public float pressTime = 0.75f;
        public float fadeTime = 0.9f;
        public float logInterval = 0.6f;
        public float logHold = 1.3f;

        [Header("Stomp")]
        [Tooltip("Kaiju stops with the stomp point this far ahead of it (m) ...")]
        public float stompForward = 17f;
        [Tooltip("... and this far to its right (the right foot stomps).")]
        public float stompSide = 6f;
        [Tooltip("Foot raised this high above the chest (m).")]
        public float liftHeight = 15f;
        public float approachSpeed = 40f;
        [Tooltip("Farther than this, the kaiju is placed at this distance at the cut to the low shot.")]
        public float maxApproachDistance = 150f;
        [Tooltip("Fallback chest height above the torso bone when the mesh probe fails (m).")]
        public float chestFallback = 4f;

        [Header("Log")]
        public string[] robotLog = { "TITAN SYSTEM OFFLINE", "PILOT SIGNAL LOST", "CITY DEFENSE FAILED", "MISSION FAILED" };
        public string[] cityLog = { "CITY DAMAGE CRITICAL", "CIVILIAN ZONES LOST", "CITY DEFENSE FAILED", "MISSION FAILED" };

        private enum Step { Idle, Stagger, Fall, Approach, Lift, Hold, Stomp, Press, Fade, Log, Done }
        private Step step = Step.Idle;
        private bool running, started, cityMode;
        private System.Action onDone;
        private float stepT, totalT;

        // actors
        private PlayerRobotController robot;
        private PlayerRobotRig robotRig;
        private TitanPoseLayer pose;
        private Transform upperTorso, lowerTorso, chassis;
        private KaijuController kaiju;
        private KaijuRig kaijuRig;
        private Transform kThigh, kCalf, kFoot, kToe0, kToe1, kHead;
        private AdditiveBone kThighB, kCalfB, kFootB;

        // stomp geometry
        private Vector3 contact, approachDir, standPoint, liftTop, footTarget, soleOffset;
        private float footHeight = 4f;
        private float probeTop = float.NaN;
        /// <summary>Smoke-test readout: chest contact point, mesh-probe height, kaiju foot position.</summary>
        public string DebugState => $"step={step} t={stepT:0.00} contact={contact:F1} probe={probeTop:0.0} foot={(kFoot ? kFoot.position.ToString("F1") : "-")} fade={fade:0.00}";
        private Vector3 liftFrom;
        private float ikWeight;
        private bool impactDone, fallImpactDone, robotDown;

        // camera
        private Camera cam;
        private bool camOwned;
        private Vector3 camPos, camLook, camLookSmooth;
        private float camFov = 45f, shakeAmp, shakeT;
        private int shot;

        // overlay
        private float fade, letterbox, logStart = -1f, finishedAt = -1f;
        private float nextSmoke, nextSpark;
        private GUIStyle logStyle, hintStyle;
        private Texture2D white;

        private void OnEnable() => Instance = this;
        private void OnDisable() { if (Instance == this) Instance = null; }

        // ================================================================== start

        /// <summary>Starts the sequence for this defeat cause; <paramref name="done"/> runs when the result should show.</summary>
        public void Begin(bool robotDestroyed, System.Action done)
        {
            if (started) return; // one defeat per battle
            started = running = true;
            onDone = done;
            cityMode = !robotDestroyed || !robotCinematic;
            Time.timeScale = 1f;
            robot = PlayerRobotController.Instance;
            robotRig = robot ? robot.rig : null;
            pose = robot ? robot.GetComponent<TitanPoseLayer>() : null;
            kaiju = KaijuController.Instance;
            kaijuRig = kaiju ? kaiju.rig : null;
            if (robot)
            {
                var h = robot.Health;
                if (h) h.Invulnerable = true;
            }

            if (cityMode)
            {
                step = Step.Fade;
                stepT = 0f;
                CombatFX.PlayUI(CombatFX.Sfx.Alarm, 0.9f, 0.8f);
                return;
            }

            if (!robot || !robotRig || !robotRig.animator || !kaiju || kaiju.IsDead)
            {
                // nothing to stage: plain collapse, straight to the log
                if (robotRig) robotRig.Collapse();
                step = Step.Fade;
                stepT = 0f;
                return;
            }
            var model = robotRig.animator.transform;
            upperTorso = Find(model, "UpperTorso");
            lowerTorso = Find(model, "LowerTorso");
            foreach (var smr in robot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (smr.name.Contains("Chassis")) chassis = smr.transform;
            kThigh = Find(kaiju.transform, "Bip01 R Thigh");
            kCalf = Find(kaiju.transform, "Bip01 R Calf");
            kFoot = Find(kaiju.transform, "Bip01 R Foot");
            kToe0 = Find(kaiju.transform, "Bip01 R Toe0");
            kToe1 = Find(kaiju.transform, "Bip01 R Toe1");
            kHead = kaijuRig && kaijuRig.head ? kaijuRig.head : Find(kaiju.transform, "Bip01 Head");
            kThighB = new AdditiveBone(kThigh);
            kCalfB = new AdditiveBone(kCalf);
            kFootB = new AdditiveBone(kFoot);

            kaiju.BeginCinematic();
            cam = Camera.main;
            camOwned = cam;

            // A: the killing blow
            var from = kaiju.transform.position + Vector3.up * 30f;
            robotRig.KnockbackHit(from);
            var chest = ChestPoint();
            CombatFX.Hit(chest, new Color(1f, 0.65f, 0.3f), 2.4f, CombatFX.Sfx.Heavy);
            CombatFX.Play(CombatFX.Sfx.Crash, chest, 1f, 1.15f);
            CombatFX.Sparks(chest, new Color(1f, 0.8f, 0.45f), 40, 50f);
            DebrisManager.Instance.EmitCloud(chest, 6f, 6, 6f);
            AddShake(2.2f);
            SetupShotA();
            step = Step.Stagger;
            stepT = 0f;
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

        private Vector3 ChestPoint()
        {
            if (upperTorso && lowerTorso) return Vector3.Lerp(lowerTorso.position, upperTorso.position, 0.7f);
            return robot ? robot.transform.position + Vector3.up * 30f : Vector3.zero;
        }

        // ================================================================== update

        private void Update()
        {
            if (!running) return;
            float dt = Time.deltaTime;
            stepT += dt;
            totalT += dt;

            if (totalT > 0.3f && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Escape))) { Skip(); return; }

            switch (step)
            {
                case Step.Stagger:
                    RobotFx(1f);
                    if (stepT > 0.22f && stepT - dt <= 0.22f)
                        CombatFX.Sparks(ChestPoint() + Random.insideUnitSphere * 4f, new Color(1f, 0.75f, 0.4f), 30, 40f);
                    if (stepT >= staggerTime)
                    {
                        robotRig.Collapse();
                        CombatFX.Play(CombatFX.Sfx.Heavy, robot.transform.position, 0.7f, 0.7f);
                        Next(Step.Fall);
                    }
                    break;

                case Step.Fall:
                    RobotFx(0.8f);
                    if (pose)
                    {
                        // left knee gives way first, then the death clip takes the body down
                        float b = stepT < 0.25f ? stepT / 0.25f : stepT < 0.6f ? 1f : Mathf.Clamp01(1f - (stepT - 0.6f) / 0.6f);
                        pose.cinematicKneeBuckle = b;
                    }
                    if (!fallImpactDone && stepT >= fallImpactTime)
                    {
                        fallImpactDone = true;
                        var p = ChestPoint();
                        var ground = new Vector3(p.x, robot.transform.position.y, p.z);
                        var dm = DebrisManager.Instance;
                        dm.EmitCloud(ground + Vector3.up * 2f, 22f, 14, 18f);
                        dm.EmitDust(ground + Vector3.up, 20f, 18);
                        dm.EmitChips(ground, new Vector3(14f, 2f, 14f), 18);
                        CombatFX.Play(CombatFX.Sfx.Heavy, ground, 1f, 0.6f);
                        CombatFX.Play(CombatFX.Sfx.Crash, ground, 1f, 0.75f);
                        CombatFX.Play(CombatFX.Sfx.Thump, ground, 1f, 0.8f);
                        AddShake(3.2f);
                    }
                    if (stepT >= fallImpactTime + 0.55f || stepT > 3.5f)
                    {
                        if (pose) pose.cinematicKneeBuckle = 0f;
                        robot.FreezeForCinematic();
                        robotDown = true;
                        ComputeStomp();
                        SetupShotB();
                        Next(Step.Approach);
                    }
                    break;

                case Step.Approach:
                    RobotFx(0.5f);
                    LookAtWreck(0.85f);
                    {
                        float left = kaiju.CinematicWalk(standPoint, approachSpeed, 2f, dt);
                        if (left <= 2f || stepT >= approachMaxTime)
                        {
                            float ang = kaiju.CinematicFace(FaceDir(), 160f, dt);
                            if (ang < 4f || stepT >= approachMaxTime + 0.6f)
                            {
                                CombatFX.Play(CombatFX.Sfx.Roar, kaiju.transform.position + Vector3.up * 50f, 1f, 0.8f);
                                Next(Step.Lift);
                            }
                        }
                    }
                    break;

                case Step.Lift:
                    RobotFx(0.4f);
                    LookAtWreck(1f);
                    kaiju.CinematicFace(FaceDir(), 60f, dt);
                    if (kaijuRig) { kaijuRig.jawOpen = stepT < liftTime * 0.8f ? 1f : 0.3f; kaijuRig.beamRear = 0.35f; }
                    if (stepT >= liftTime) Next(Step.Hold);
                    break;

                case Step.Hold:
                    LookAtWreck(1f);
                    if (stepT >= holdTime) { Next(Step.Stomp); CombatFX.Play(CombatFX.Sfx.Swing, liftTop, 1f, 0.55f); }
                    break;

                case Step.Stomp:
                    LookAtWreck(1f);
                    if (kaijuRig) kaijuRig.beamRear = Mathf.Lerp(0.35f, -0.1f, stepT / stompTime);
                    if (stepT >= stompTime) { Impact(); Next(Step.Press); }
                    break;

                case Step.Press:
                    LookAtWreck(1f);
                    if (stepT > 0.18f && stepT - dt <= 0.18f) SparkBurst(0.7f);
                    if (stepT > 0.42f && stepT - dt <= 0.42f) { SparkBurst(0.45f); if (pose) pose.Twitch(0.6f); }
                    if (Time.time >= nextSmoke) { nextSmoke = Time.time + 0.12f; DebrisManager.Instance.EmitCloud(contact + Random.insideUnitSphere * 4f, 4f, 1, 4f); }
                    if (stepT >= pressTime * 0.5f) fade = Mathf.Clamp01(fade + dt / fadeTime);
                    if (stepT >= pressTime) Next(Step.Fade);
                    break;

                case Step.Fade:
                    if (!cityMode && robotDown) LookAtWreck(1f);
                    fade = Mathf.Clamp01(fade + dt / (cityMode ? 1.6f : fadeTime));
                    if (cityMode) fade = Mathf.Min(fade, 0.92f);
                    if ((cityMode && stepT >= 1.1f) || (!cityMode && fade >= 1f))
                    {
                        logStart = Time.unscaledTime;
                        Next(Step.Log);
                    }
                    break;

                case Step.Log:
                    if (cityMode) fade = Mathf.MoveTowards(fade, 0.92f, dt);
                    var lines = cityMode ? cityLog : robotLog;
                    if (Time.unscaledTime - logStart >= (lines.Length - 1) * logInterval + logHold) Finish();
                    break;
            }
        }

        private void Next(Step s)
        {
            step = s;
            stepT = 0f;
            if (s == Step.Lift)
            {
                liftFrom = kFoot ? kFoot.position : liftTop;
                MeasureFoot();
            }
        }

        private void Skip()
        {
            if (!cityMode)
            {
                if (robotRig && !robotRig.IsCollapsing) robotRig.Collapse();
                if (pose) pose.cinematicKneeBuckle = 0f;
            }
            fade = cityMode ? 0.92f : 1f;
            logStart = Time.unscaledTime - 99f; // all lines shown
            Finish();
        }

        private void Finish()
        {
            if (step == Step.Done) return;
            step = Step.Done;
            running = false;
            finishedAt = Time.unscaledTime;
            if (kaijuRig) { kaijuRig.jawOpen = 0f; kaijuRig.beamRear = 0f; }
            var cb = onDone;
            onDone = null;
            cb?.Invoke();
        }

        // ================================================================== robot FX

        private void RobotFx(float amount)
        {
            if (!robot) return;
            var chest = ChestPoint();
            if (Time.time >= nextSmoke)
            {
                nextSmoke = Time.time + Mathf.Lerp(0.4f, 0.12f, amount);
                DebrisManager.Instance.EmitCloud(chest + Random.insideUnitSphere * 3f, 3f, 1, 3f);
            }
            if (Time.time >= nextSpark)
            {
                nextSpark = Time.time + Random.Range(0.12f, 0.35f) / Mathf.Max(0.2f, amount);
                var sp = chest + Random.insideUnitSphere * 6f;
                CombatFX.Sparks(sp, new Color(1f, 0.78f, 0.4f), Random.Range(8, 18), 30f);
                if (Random.value < 0.35f) CombatFX.Flash(sp, new Color(1f, 0.7f, 0.4f), 3f, 22f, 0.05f);
            }
        }

        private void SparkBurst(float k)
        {
            CombatFX.Sparks(contact + Vector3.up * 2f, new Color(1f, 0.8f, 0.45f), Mathf.RoundToInt(50 * k), 55f);
            CombatFX.Flash(contact, new Color(1f, 0.7f, 0.4f), 8f * k, 50f, 0.08f);
            CombatFX.Play(CombatFX.Sfx.Parry, contact, 0.6f * k, Random.Range(0.6f, 0.75f));
        }

        // ================================================================== stomp

        private Vector3 FaceDir()
        {
            // face so that the stomp point is stompForward ahead / stompSide to the right
            var to = contact - kaiju.transform.position;
            to.y = 0f;
            float d = to.magnitude;
            if (d < 1f) return approachDir;
            float yaw = Mathf.Asin(Mathf.Clamp(stompSide / d, -1f, 1f)) * Mathf.Rad2Deg;
            return Quaternion.AngleAxis(-yaw, Vector3.up) * (to / d);
        }

        /// <summary>
        /// Chest contact point on the fallen robot: highest vertex of the baked chassis mesh within a few metres of the
        /// torso (so the foot lands on the armour, never in the air or inside it); the kaiju's stand point from it.
        /// </summary>
        private void ComputeStomp()
        {
            var c = ChestPoint();
            float top = float.NegativeInfinity;
            var smr = chassis ? chassis.GetComponent<SkinnedMeshRenderer>() : null;
            if (smr)
            {
                var mesh = new Mesh();
                smr.BakeMesh(mesh, true); // baked with the renderer's scale: only position + rotation remain
                var m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                var verts = mesh.vertices;
                for (int i = 0; i < verts.Length; i++)
                {
                    var w = m.MultiplyPoint3x4(verts[i]);
                    float dx = w.x - c.x, dz = w.z - c.z;
                    if (dx * dx + dz * dz <= 36f && w.y > top) top = w.y;
                }
                Destroy(mesh);
                probeTop = top;
            }
            if (float.IsInfinity(top) || top < c.y - 3f || top > c.y + 16f) top = c.y + chestFallback;
            contact = new Vector3(c.x, top, c.z);

            var k = kaiju.transform.position;
            approachDir = contact - k;
            approachDir.y = 0f;
            float dist = approachDir.magnitude;
            approachDir = dist > 1f ? approachDir / dist : kaiju.transform.forward;
            if (dist > maxApproachDistance)
            {
                var p = contact - approachDir * maxApproachDistance;
                p.y = k.y;
                kaiju.CinematicPlace(p, approachDir);
            }
            var rightDir = Vector3.Cross(Vector3.up, approachDir);
            standPoint = contact - approachDir * stompForward - rightDir * stompSide;
            standPoint.y = k.y;
        }

        /// <summary>Sole geometry of the (idle) right foot: ankle height above the sole and the ankle -> sole centre offset.</summary>
        private void MeasureFoot()
        {
            if (!kFoot) return;
            float sole = kaiju.transform.position.y;
            var mid = kFoot.position;
            if (kToe0 && kToe1)
            {
                mid = (kToe0.position + kToe1.position) * 0.5f;
                sole = Mathf.Min(kToe0.position.y, kToe1.position.y);
            }
            footHeight = Mathf.Clamp(kFoot.position.y - sole, 1f, 10f);
            var soleCentre = Vector3.Lerp(kFoot.position, mid, 0.5f);
            soleOffset = kFoot.position - soleCentre;
            soleOffset.y = 0f;
            liftTop = contact + soleOffset + Vector3.up * (footHeight + liftHeight) - approachDir * 3f;
        }

        private Vector3 ContactFoot() => contact + soleOffset + Vector3.up * (footHeight * 0.8f);

        private void Impact()
        {
            if (impactDone) return;
            impactDone = true;
            var dm = DebrisManager.Instance;
            CombatFX.Hit(contact, new Color(1f, 0.7f, 0.35f), 3f, CombatFX.Sfx.Heavy);
            CombatFX.Play(CombatFX.Sfx.Crash, contact, 1f, 0.7f);
            CombatFX.Play(CombatFX.Sfx.Parry, contact, 1f, 0.55f); // metal
            CombatFX.Play(CombatFX.Sfx.Boom, contact, 0.8f, 0.7f);
            CombatFX.Sparks(contact + Vector3.up * 2f, new Color(1f, 0.82f, 0.45f), 80, 70f);
            CombatFX.Flash(contact, new Color(1f, 0.75f, 0.45f), 12f, 80f, 0.12f);
            var ground = new Vector3(contact.x, robot.transform.position.y, contact.z);
            dm.EmitCloud(ground + Vector3.up * 2f, 26f, 16, 22f);
            dm.EmitDust(ground + Vector3.up, 22f, 20);
            dm.EmitCloud(contact + Vector3.up * 3f, 6f, 8, 8f); // smoke out of the chest
            dm.EmitChips(contact, new Vector3(8f, 3f, 8f), 20);
            KaijuShockwave.Spawn(null, ground + Vector3.up * 0.5f, new KaijuShockwave.Settings
            {
                startRadius = 6f, maxRadius = 70f, speed = 90f, color = new Color(0.85f, 0.8f, 0.7f, 0.6f),
                lineWidth = 3f, lineHeight = 2f, dust = true,
            });
            AddShake(4.5f);
            if (pose) pose.Twitch(1f);
            if (robotRig) robotRig.Flash();
        }

        private void LookAtWreck(float w)
        {
            if (!kaijuRig || !kHead) return;
            kaijuRig.aimDir = (contact - kHead.position).normalized;
            kaijuRig.aimWeight = w;
        }

        private static float EaseInOut(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }

        private void LateUpdate()
        {
            if (!started) return;
            float dt = Time.deltaTime;
            StompIK(dt);
            UpdateCamera(dt);
        }

        /// <summary>Right foot IK over the kaiju's idle clip: lift, hold, stomp, press (after KaijuRig's layers).</summary>
        private void StompIK(float dt)
        {
            if (!kThigh || !kCalf || !kFoot || !kaiju) return;
            float want = 0f;
            Vector3 target = kFoot.position;
            switch (step)
            {
                case Step.Lift:
                    want = 1f;
                    target = Vector3.Lerp(liftFrom, liftTop, EaseInOut(stepT / liftTime));
                    break;
                case Step.Hold:
                    want = 1f;
                    target = liftTop + Vector3.up * Mathf.Sin(stepT * 9f) * 0.4f;
                    break;
                case Step.Stomp:
                    want = 1f;
                    float u = Mathf.Clamp01(stepT / stompTime);
                    target = Vector3.Lerp(liftTop, ContactFoot(), u * u);
                    break;
                case Step.Press:
                case Step.Fade:
                case Step.Log:
                case Step.Done:
                    if (!impactDone) return;
                    want = 1f;
                    float grind = step == Step.Press ? Mathf.Sin(stepT * 20f) * 0.25f * (1f - stepT / Mathf.Max(0.01f, pressTime)) : 0f;
                    target = ContactFoot() + Vector3.down * (0.4f + grind);
                    break;
            }
            ikWeight = Mathf.MoveTowards(ikWeight, want, dt * 6f);
            if (ikWeight <= 0.001f) return;
            kThighB.Begin(); kCalfB.Begin(); kFootB.Begin();
            var footRot = kFoot.rotation;
            TwoBoneIK.Solve(kThigh, kCalf, kFoot, Vector3.Lerp(kFoot.position, target, ikWeight), 1f);
            // sole: the animated (flat) orientation, toes tipped up while the foot is raised
            float toesUp = step == Step.Lift ? 18f * EaseInOut(stepT / liftTime) : step == Step.Hold ? 18f : step == Step.Stomp ? 18f * (1f - stepT / stompTime) : 0f;
            kFoot.rotation = Quaternion.AngleAxis(-toesUp * ikWeight, kaiju.transform.right) * footRot;
            kThighB.Commit(); kCalfB.Commit(); kFootB.Commit();
        }

        // ================================================================== camera

        private void AddShake(float a) { shakeAmp = Mathf.Max(shakeAmp, a); }

        private void SetupShotA()
        {
            if (!camOwned) return;
            var r = ChestPoint();
            var toR = robot.transform.position - kaiju.transform.position;
            toR.y = 0f;
            toR = toR.sqrMagnitude > 1f ? toR.normalized : robot.transform.forward;
            var side = Vector3.Cross(Vector3.up, toR);
            // the side with the clearer view
            var a = r + side * 95f + Vector3.up * 6f + toR * 25f;
            var b = r - side * 95f + Vector3.up * 6f + toR * 25f;
            var pos = Clearance(r, a) >= Clearance(r, b) ? a : b;
            camPos = ClampCam(r, pos);
            camLook = camLookSmooth = r;
            camFov = 42f;
            shot = 1;
        }

        private void SetupShotB()
        {
            if (!camOwned) return;
            var side = Vector3.Cross(Vector3.up, approachDir);
            // low on the street, off to the side of the wreck and a little past it: the foot, the chest under it and
            // the kaiju towering over both all in frame
            // the kaiju's right side (the stomping leg) unless a building is in the way
            var a = contact + approachDir * 12f + side * 58f;
            var b = contact + approachDir * 12f - side * 58f;
            float ca = Clearance(contact, a), cb = Clearance(contact, b);
            var pos = ca >= Vector3.Distance(contact, a) * 0.8f || ca >= cb ? a : b;
            pos.y = GroundY(pos) + 7f; // still low (the kaiju towers ~60 m), high enough to see the foot on the chest
            camPos = ClampCam(contact + Vector3.up * 2f, pos);
            camLookSmooth = camLook = Vector3.Lerp(contact, KaijuHead(), 0.5f);
            camFov = 62f;
            shot = 2;
        }

        private Vector3 KaijuHead() => kHead ? kHead.position : kaiju ? kaiju.transform.position + Vector3.up * 55f : contact;

        private static float Clearance(Vector3 from, Vector3 to)
        {
            var d = to - from;
            const int mask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            return Physics.SphereCast(from, 2f, d.normalized, out var hit, d.magnitude, mask, QueryTriggerInteraction.Ignore) ? hit.distance : d.magnitude + 1f;
        }

        private static Vector3 ClampCam(Vector3 from, Vector3 to)
        {
            var d = to - from;
            const int mask = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            if (Physics.SphereCast(from, 2f, d.normalized, out var hit, d.magnitude, mask, QueryTriggerInteraction.Ignore))
                return from + d.normalized * Mathf.Max(8f, hit.distance - 2f);
            return to;
        }

        private static float GroundY(Vector3 p)
        {
            if (Physics.Raycast(new Vector3(p.x, 400f, p.z), Vector3.down, out var hit, 800f, 1 << CombatLayers.Ground, QueryTriggerInteraction.Ignore))
                return hit.point.y;
            return 0f;
        }

        private void UpdateCamera(float dt)
        {
            if (!camOwned || !cam || shot == 0) return;
            if (shot == 1)
            {
                var r = ChestPoint();
                camLook = r;
                camPos += (r - camPos).normalized * 5f * dt; // slow push in
            }
            else
            {
                float k = step == Step.Stomp || step == Step.Press ? 0.32f : 0.45f;
                camLook = Vector3.Lerp(contact + Vector3.up * 4f, KaijuHead(), k);
            }
            camLookSmooth = Vector3.Lerp(camLookSmooth, camLook, 1f - Mathf.Exp(-6f * dt));
            shakeAmp = Mathf.MoveTowards(shakeAmp, 0f, dt * 5f);
            shakeT += dt * 32f;
            var jolt = new Vector3(Mathf.PerlinNoise(shakeT, 0.3f) - 0.5f, Mathf.PerlinNoise(0.7f, shakeT) - 0.5f, Mathf.PerlinNoise(shakeT, 2.1f) - 0.5f) * (shakeAmp * 1.6f);
            var rot = Quaternion.LookRotation((camLookSmooth - camPos).normalized, Vector3.up);
            cam.transform.SetPositionAndRotation(camPos + jolt, rot);
            cam.fieldOfView = camFov;
        }

        // ================================================================== overlay

        private void OnGUI()
        {
            if (!started) return;
            GUI.depth = 5; // under the result panel (CombatGameManager draws at depth 0)
            if (!white) { white = new Texture2D(1, 1); white.SetPixel(0, 0, Color.white); white.Apply(); }
            float W = Screen.width, H = Screen.height;
            float s = H / 1080f;
            var old = GUI.color;

            if (!cityMode)
            {
                letterbox = Mathf.MoveTowards(letterbox, running ? 1f : 0f, Time.unscaledDeltaTime * 2f);
                float bar = H * 0.1f * EaseInOut(letterbox);
                GUI.color = Color.black;
                GUI.DrawTexture(new Rect(0, 0, W, bar), white);
                GUI.DrawTexture(new Rect(0, H - bar, W, bar), white);
            }
            else if (running || fade > 0f)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f);
                GUI.color = new Color(0.8f, 0.05f, 0.03f, (running ? 0.22f : 0.1f) * pulse);
                GUI.DrawTexture(new Rect(0, 0, W, H), white);
            }
            if (fade > 0f)
            {
                GUI.color = new Color(0f, 0f, 0f, fade);
                GUI.DrawTexture(new Rect(0, 0, W, H), white);
            }

            // system log
            if (logStart >= 0f)
            {
                if (logStyle == null)
                {
                    logStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
                    hintStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight };
                }
                logStyle.fontSize = Mathf.RoundToInt(34 * s);
                var lines = cityMode ? cityLog : robotLog;
                float t = Time.unscaledTime - logStart;
                float after = finishedAt >= 0f ? Time.unscaledTime - finishedAt : 0f;
                float alpha = Mathf.Clamp01(1f - after / 0.5f);
                float x = W * 0.5f - 300f * s, y0 = H * 0.5f - lines.Length * 26f * s;
                for (int i = 0; i < lines.Length; i++)
                {
                    float lt = t - i * logInterval;
                    if (lt < 0f) break;
                    string line = lines[i];
                    int n = Mathf.Clamp(Mathf.FloorToInt(lt * 45f), 0, line.Length);
                    bool last = i == lines.Length - 1;
                    var c = last ? new Color(1f, 0.28f, 0.2f, alpha) : new Color(1f, 0.72f, 0.3f, alpha * 0.92f);
                    string shown = "> " + line.Substring(0, n) + (n < line.Length || (last && Mathf.Repeat(t, 0.8f) < 0.4f) ? "_" : "");
                    GUI.color = c;
                    GUI.Label(new Rect(x, y0 + i * 52f * s, 900f * s, 50f * s), shown, logStyle);
                }
            }
            if (running && totalT > 0.3f)
            {
                if (hintStyle == null) hintStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight };
                hintStyle.fontSize = Mathf.RoundToInt(18 * s);
                GUI.color = new Color(1f, 1f, 1f, 0.55f);
                GUI.Label(new Rect(W - 420f * s, H - 60f * s, 380f * s, 30f * s), "SPACE / ESC  SKIP", hintStyle);
            }
            GUI.color = old;
        }
    }
}
