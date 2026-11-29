using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Title-screen key art, Revision21: the stand-off before the fight. A low camera just behind the titan's left
    /// shoulder: the titan fills the right foreground with its gun-arms raised at the kaiju, the kaiju looms in the
    /// avenue ahead (moved to <see cref="gap"/> m for the shot), hunched forward, breathing, head locked on the titan; every
    /// <see cref="roarEvery"/> s it rears and roars (jaw, spine glow, a dim light at the mouth, a distant roar). The left
    /// part of the frame stays calm street / sky for the menu column. Visual only - the kaiju AI is paused, the robot's
    /// input is blocked, nothing is damaged. Begin() on the title, End() when the game starts: positions, rotations, camera
    /// and the kaiju AI are restored exactly. (Revision15's beam-clash art was retired: it no longer matched the fight.)
    /// </summary>
    public class TitleShowcase : MonoBehaviour
    {
        [Header("Composition")]
        [Tooltip("Kaiju distance from the titan for the shot (m); restored when the game starts.")]
        public float gap = 150f;
        [Tooltip("Camera behind the titan along the titan->kaiju line, to its left, and its height (m).")]
        public float camBack = 58f, camSide = 30f, camHeight = 22f;
        [Tooltip("Look point: fraction of the way to the kaiju, its height, and a sideways shift (+ = right) that sets where the pair sits in the frame.")]
        [Range(0f, 1f)] public float lookAlong = 0.7f;
        public float lookHeight = 42f, lookSide = -14f;
        public float fov = 40f;
        [Tooltip("The titan aims this far (m) to the right of the kaiju: its raised gun-arm no longer covers the kaiju in the shot.")]
        public float aimSide = 38f;
        [Tooltip("Slow camera push / sway (m) and its period (s).")]
        public float drift = 2.5f, driftPeriod = 18f;

        [Header("Kaiju")]
        public float roarEvery = 11f;
        [Range(0f, 1f)] public float roarVolume = 0.35f;

        public bool Active { get; private set; }

        private PlayerRobotController robot;
        private KaijuController kaiju;
        private KaijuRig krig;
        private ThirdPersonCamera tpc;
        private Camera cam;
        private CharacterController kcc;
        private Vector3 robotPos, kaijuPos;
        private Quaternion robotRot, kaijuRot, camRot;
        private Vector3 camPos;
        private float camFov, t0, nextRoar;
        private bool kaijuWasEnabled, tpcWasEnabled;
        private Light mouthLight;

        public void Begin()
        {
            if (Active) return;
            robot = PlayerRobotController.Instance ? PlayerRobotController.Instance : FindObjectOfType<PlayerRobotController>();
            kaiju = FindObjectOfType<KaijuController>();
            cam = Camera.main;
            if (!robot || !kaiju || !cam) return;
            Active = true;
            krig = kaiju.GetComponent<KaijuRig>();
            kcc = kaiju.GetComponent<CharacterController>();
            tpc = cam.GetComponent<ThirdPersonCamera>();

            robotPos = robot.transform.position; robotRot = robot.transform.rotation;
            kaijuPos = kaiju.transform.position; kaijuRot = kaiju.transform.rotation;
            camPos = cam.transform.position; camRot = cam.transform.rotation; camFov = cam.fieldOfView;
            kaijuWasEnabled = kaiju.enabled;
            kaiju.enabled = false; // AI paused (the rig keeps animating)
            if (tpc) { tpcWasEnabled = tpc.enabled; tpc.enabled = false; }

            // the pair faces off down the avenue, the kaiju brought in to the framing distance
            var d = kaijuPos - robotPos; d.y = 0f;
            if (d.sqrMagnitude < 1f) d = robot.transform.forward;
            d.Normalize();
            var kp = robotPos + d * gap; kp.y = kaijuPos.y;
            bool on = kcc && kcc.enabled;
            if (kcc) kcc.enabled = false;
            kaiju.transform.SetPositionAndRotation(kp, Quaternion.LookRotation(-d));
            if (kcc) kcc.enabled = on;
            robot.transform.rotation = Quaternion.LookRotation(d);

            var lg = new GameObject("TitleMouthLight");
            lg.transform.SetParent(transform, false);
            mouthLight = lg.AddComponent<Light>();
            mouthLight.type = LightType.Point;
            mouthLight.range = 55f;
            mouthLight.intensity = 0f;
            var kb = kaiju.GetComponentInChildren<KaijuBeam>(true);
            mouthLight.color = kb ? kb.beamColor : new Color(0.75f, 0.45f, 1f);
            t0 = Time.unscaledTime;
            nextRoar = t0 + 3f;
        }

        public void End()
        {
            if (!Active) return;
            Active = false;
            if (krig) { krig.jawOpen = 0f; krig.aimWeight = 0f; krig.spineGlow = 0f; krig.beamRear = 0f; krig.armRaise = 0f; krig.ramCrouch = 0f; }
            if (robot)
            {
                robot.transform.SetPositionAndRotation(robotPos, robotRot);
                var rr = robot.GetComponent<PlayerRobotRig>();
                if (rr) rr.ClearAim();
            }
            if (kaiju)
            {
                bool on = kcc && kcc.enabled;
                if (kcc) kcc.enabled = false;
                kaiju.transform.SetPositionAndRotation(kaijuPos, kaijuRot);
                if (kcc) kcc.enabled = on;
                kaiju.enabled = kaijuWasEnabled;
            }
            if (cam)
            {
                cam.transform.SetPositionAndRotation(camPos, camRot);
                cam.fieldOfView = camFov;
            }
            if (tpc) tpc.enabled = tpcWasEnabled;
            if (mouthLight) Destroy(mouthLight.gameObject);
        }

        private void OnDisable() => End();

        private void LateUpdate()
        {
            if (!Active || !robot || !kaiju || !cam) return;
            float t = Time.unscaledTime;

            var rp = robot.transform.position;
            var kp = kaiju.transform.position;
            var axis = kp - rp; axis.y = 0f;
            float len = axis.magnitude;
            if (len < 1f) return;
            axis /= len;
            var right = Vector3.Cross(Vector3.up, axis);

            // camera: low, behind the titan's left shoulder; a slow push and sway keeps the frame alive
            float ph = Mathf.Sin((t - t0) * 2f * Mathf.PI / driftPeriod);
            var cp = rp - axis * (camBack - ph * drift) - right * (camSide + ph * drift * 0.5f) + Vector3.up * camHeight;
            // keep it out of buildings: pull in along a sphere cast from just behind the titan
            var pivot = rp - axis * 12f + Vector3.up * camHeight;
            var toCam = cp - pivot;
            if (Physics.SphereCast(pivot, 4f, toCam.normalized, out var hit, toCam.magnitude, CombatLayers.WorldMask & ~(1 << CombatLayers.Ground), QueryTriggerInteraction.Ignore))
                cp = pivot + toCam.normalized * Mathf.Max(2f, hit.distance - 2f);
            var look = rp + axis * (len * lookAlong) + right * lookSide + Vector3.up * lookHeight;
            cam.transform.position = cp;
            cam.transform.rotation = Quaternion.LookRotation(look - cp);
            cam.fieldOfView = fov;

            // titan: both gun-arms up at the kaiju's chest
            var rr = robot.GetComponent<PlayerRobotRig>();
            if (rr) rr.SetAim(kp + Vector3.up * 42f + right * aimSide);

            // kaiju: hunched forward, breathing, head on the titan; a roar every few seconds
            if (t >= nextRoar) { nextRoar = t + roarEvery; RoarSound(); }
            float since = roarEvery - (nextRoar - t);
            float env = since < 0.35f ? since / 0.35f : since < 1.6f ? 1f : Mathf.Clamp01(1f - (since - 1.6f) / 0.9f);
            float breathe = 0.5f + 0.5f * Mathf.Sin(t * 1.3f);
            if (krig)
            {
                var head = krig.mouth ? krig.mouth.position : kp + Vector3.up * 50f;
                krig.aimDir = ((rp + Vector3.up * 30f) - head).normalized;
                krig.aimWeight = 0.75f;
                krig.ramCrouch = 0.35f * (1f - env);
                krig.armRaise = 0.22f + 0.1f * breathe + 0.35f * env;
                krig.jawOpen = 0.08f + 0.06f * breathe + 0.86f * env;
                krig.beamRear = 0.4f * env;
                krig.spineGlow = 0.35f + 0.15f * breathe + 0.5f * env;
                krig.walk = 0f;
                if (mouthLight)
                {
                    mouthLight.transform.position = head;
                    mouthLight.intensity = 0.3f + 0.3f * breathe + 2f * env; // a glint at the jaw, not a wash over the street
                }
            }
        }

        private void RoarSound()
        {
            if (roarVolume <= 0f || !kaiju) return;
            CombatFX.Play(CombatFX.Sfx.Roar, kaiju.transform.position + Vector3.up * 50f, roarVolume, 0.9f);
        }
    }
}
