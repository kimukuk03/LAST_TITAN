using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Title-screen "key art": the real kaiju and robot face each other in the avenue and their energy beams clash in
    /// the middle, seen from a low camera near the street looking up. Visual only — the kaiju AI is paused, the robot's
    /// input is blocked (CombatGameManager.InputBlocked), nothing is damaged. Begin() on the title, End() when the game
    /// starts: positions, rotations, camera control and the kaiju AI are restored exactly.
    /// </summary>
    public class TitleShowcase : MonoBehaviour
    {
        [Header("Camera (low angle)")]
        [Tooltip("Sideways distance of the camera from the line between the two fighters (m).")]
        public float cameraSide = 76f;
        public float cameraHeight = 2.5f;
        [Tooltip("Where the camera looks, above the clash point (m).")]
        public float lookHeight = 34f;
        public float fov = 60f;
        [Tooltip("Slow drift of the camera along the line (m) and its period (s).")]
        public float drift = 8f, driftPeriod = 14f;

        [Header("Beams")]
        public Color robotBeamColor = new Color(0.35f, 0.85f, 1f);
        [Tooltip("0 = clash at the robot, 1 = at the kaiju.")]
        [Range(0.2f, 0.8f)] public float clashAt = 0.5f;
        public float clashHeight = 40f;

        public bool Active { get; private set; }

        private PlayerRobotController robot;
        private KaijuController kaiju;
        private KaijuRig krig;
        private KaijuBeam kbeam;
        private ThirdPersonCamera tpc;
        private Camera cam;
        private Vector3 robotPos, kaijuPos;
        private Quaternion robotRot, kaijuRot, camRot;
        private Vector3 camPos;
        private float camFov;
        private bool kaijuWasEnabled, tpcWasEnabled;
        private LineRenderer coreL, coreR, glowL, glowR;
        private Transform clashCore, clashHalo;
        private Material clashMat, haloMat;
        private Light clashLight;
        private AudioSource hum;
        private float nextSparks;
        private static readonly int TintId = Shader.PropertyToID("_TintColor");

        public void Begin()
        {
            if (Active) return;
            robot = PlayerRobotController.Instance ? PlayerRobotController.Instance : FindObjectOfType<PlayerRobotController>();
            kaiju = FindObjectOfType<KaijuController>();
            cam = Camera.main;
            if (!robot || !kaiju || !cam) return;
            Active = true;
            krig = kaiju.GetComponent<KaijuRig>();
            kbeam = kaiju.GetComponentInChildren<KaijuBeam>(true);
            tpc = cam.GetComponent<ThirdPersonCamera>();

            robotPos = robot.transform.position; robotRot = robot.transform.rotation;
            kaijuPos = kaiju.transform.position; kaijuRot = kaiju.transform.rotation;
            camPos = cam.transform.position; camRot = cam.transform.rotation; camFov = cam.fieldOfView;
            kaijuWasEnabled = kaiju.enabled;
            kaiju.enabled = false; // AI paused (the rig keeps animating)
            if (tpc) { tpcWasEnabled = tpc.enabled; tpc.enabled = false; }

            // Face each other.
            var d = kaijuPos - robotPos; d.y = 0f;
            if (d.sqrMagnitude > 1f)
            {
                robot.transform.rotation = Quaternion.LookRotation(d);
                kaiju.transform.rotation = Quaternion.LookRotation(-d);
            }

            coreR = MakeLine("TitleBeamCoreR", 3.2f, Color.Lerp(robotBeamColor, Color.white, 0.6f));
            glowR = MakeLine("TitleBeamGlowR", 9f, new Color(robotBeamColor.r, robotBeamColor.g, robotBeamColor.b, 0.45f));
            coreL = MakeLine("TitleBeamCoreL", 3.2f, Color.Lerp(robotBeamColor, Color.white, 0.6f));
            glowL = MakeLine("TitleBeamGlowL", 9f, new Color(robotBeamColor.r, robotBeamColor.g, robotBeamColor.b, 0.45f));
            clashCore = MakeSphere("TitleClashCore", out clashMat);
            clashHalo = MakeSphere("TitleClashHalo", out haloMat);
            var lg = new GameObject("TitleClashLight");
            lg.transform.SetParent(transform, false);
            clashLight = lg.AddComponent<Light>();
            clashLight.type = LightType.Point;
            clashLight.range = 160f;
            clashLight.intensity = 6f;
            clashLight.color = Color.Lerp(robotBeamColor, kbeam ? kbeam.beamColor : Color.magenta, 0.5f);
            hum = CombatFX.StartLoop(CombatFX.Sfx.BeamLoop, transform, 0.22f);
        }

        public void End()
        {
            if (!Active) return;
            Active = false;
            if (hum) hum.Stop();
            if (kbeam) kbeam.HideAll();
            if (krig) { krig.jawOpen = 0f; krig.aimWeight = 0f; krig.spineGlow = 0f; krig.beamRear = 0f; }
            if (robot)
            {
                robot.transform.SetPositionAndRotation(robotPos, robotRot);
                var rr = robot.GetComponent<PlayerRobotRig>();
                if (rr) rr.ClearAim();
            }
            if (kaiju)
            {
                kaiju.transform.SetPositionAndRotation(kaijuPos, kaijuRot);
                kaiju.enabled = kaijuWasEnabled;
            }
            if (cam)
            {
                cam.transform.SetPositionAndRotation(camPos, camRot);
                cam.fieldOfView = camFov;
            }
            if (tpc) tpc.enabled = tpcWasEnabled;
            foreach (var lr in new[] { coreL, coreR, glowL, glowR }) if (lr) Destroy(lr.gameObject);
            if (clashCore) Destroy(clashCore.gameObject);
            if (clashHalo) Destroy(clashHalo.gameObject);
            if (clashLight) Destroy(clashLight.gameObject);
            if (clashMat) Destroy(clashMat);
            if (haloMat) Destroy(haloMat);
        }

        private void OnDisable() => End();

        private LineRenderer MakeLine(string n, float width, Color c)
        {
            var go = new GameObject(n);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = 2;
            lr.numCapVertices = 6;
            lr.startWidth = width;
            lr.endWidth = width * 1.2f;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            var sh = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Sprites/Default");
            lr.material = new Material(sh);
            if (lr.material.HasProperty(TintId)) lr.material.SetColor(TintId, new Color(0.5f, 0.5f, 0.5f, 0.5f));
            lr.startColor = c;
            lr.endColor = c;
            return lr;
        }

        private Transform MakeSphere(string n, out Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = n;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(transform, false);
            var r = go.GetComponent<Renderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            mat = new Material(Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Sprites/Default"));
            r.sharedMaterial = mat;
            return go.transform;
        }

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
            var side = Vector3.Cross(Vector3.up, axis);
            var clash = rp + axis * (len * clashAt) + Vector3.up * clashHeight
                        + Vector3.up * Mathf.Sin(t * 1.7f) * 1.2f + axis * Mathf.Sin(t * 0.9f) * 2.5f; // the struggle wavers

            // Camera: low, to the side, looking up at the clash; slow drift for life.
            var mid = rp + axis * (len * 0.5f);
            var cp = mid - side * cameraSide + axis * (Mathf.Sin(t * 2f * Mathf.PI / driftPeriod) * drift) + Vector3.up * cameraHeight;
            cam.transform.position = cp;
            cam.transform.rotation = Quaternion.LookRotation(mid + Vector3.up * lookHeight - cp);
            cam.fieldOfView = fov;

            // Kaiju: jaw open, head aimed at the clash, spine glowing, beam from the orb at the mouth.
            var mouth = krig && krig.mouth ? krig.mouth.position : kp + Vector3.up * 50f + axis * -10f;
            var kdir = (clash - mouth).normalized;
            if (krig)
            {
                krig.jawOpen = 1f;
                krig.aimDir = kdir;
                krig.aimWeight = 1f;
                krig.beamRear = 0.1f;
                krig.spineGlow = 0.85f + 0.15f * Mathf.Sin(t * 30f);
            }
            if (kbeam)
            {
                kbeam.ShowOrb(mouth + kdir * 5f, 9f * (0.9f + 0.1f * Mathf.Sin(t * 40f)), 1f, 1f, false);
                kbeam.ShowBeam(mouth, clash, false);
            }

            // Robot: both gun-arms fire a twin energy beam into the clash.
            var rr = robot.GetComponent<PlayerRobotRig>();
            if (rr) rr.SetAim(clash);
            var mR = robot.muzzle ? robot.muzzle.position : rp + Vector3.up * 38f + side * 9f;
            var mL = robot.muzzleLeft ? robot.muzzleLeft.position : rp + Vector3.up * 38f - side * 9f;
            float fl = Random.Range(0.85f, 1.15f);
            SetLine(coreR, mR, clash, fl); SetLine(glowR, mR, clash, fl);
            SetLine(coreL, mL, clash, fl); SetLine(glowL, mL, clash, fl);

            // Clash: two-coloured flare, throbbing light, sparks thrown off.
            float pulse = 0.5f + 0.5f * Mathf.Sin(t * 22f);
            var kc = kbeam ? kbeam.beamColor : new Color(0.55f, 0.45f, 1f);
            clashCore.position = clash;
            clashCore.localScale = Vector3.one * (12f + 3f * pulse) * fl;
            clashHalo.position = clash;
            clashHalo.localScale = Vector3.one * (22f + 5f * Mathf.Sin(t * 9f));
            SetTint(clashMat, Color.Lerp(Color.white, robotBeamColor, 0.25f), 0.9f);
            SetTint(haloMat, Color.Lerp(kc, robotBeamColor, 0.5f + 0.5f * Mathf.Sin(t * 3f)), 0.22f);
            clashLight.transform.position = clash;
            clashLight.intensity = 5f + 3f * pulse;
            if (t >= nextSparks)
            {
                nextSparks = t + 0.06f;
                CombatFX.Sparks(clash, Random.value < 0.5f ? kc : robotBeamColor, 6, 45f);
            }
        }

        private static void SetLine(LineRenderer lr, Vector3 a, Vector3 b, float flicker)
        {
            if (!lr) return;
            lr.SetPosition(0, a);
            lr.SetPosition(1, b);
            lr.widthMultiplier = flicker;
        }

        private static void SetTint(Material m, Color c, float a)
        {
            if (!m) return;
            if (m.HasProperty(TintId)) m.SetColor(TintId, new Color(c.r * 0.5f, c.g * 0.5f, c.b * 0.5f, a * 0.5f));
            else m.color = new Color(c.r, c.g, c.b, a);
        }
    }
}
