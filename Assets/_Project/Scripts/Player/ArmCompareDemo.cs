using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Test scene helper (ArmLengthCompare.unity): display-only robots (no PlayerRobotController) play the punch combo
    /// in sync. At each impact the real melee hit sphere (same formula as PlayerRobotController.DoMeleeHit, with the
    /// robot's own reach / height / bonus values) flashes as a translucent ball, and a small red marker shows where the
    /// fist actually is, so the visual reach and the damage volume can be compared.
    /// Keys: Space pause / resume, 1 / 2 / 3 single jab R / jab L / kick, A / D orbit, W / S zoom, Q / E height.
    /// </summary>
    public class ArmCompareDemo : MonoBehaviour
    {
        public PlayerRobotRig[] robots;
        public string[] labels;
        [Tooltip("Prefab controllers the melee settings are read from (reach, height, radius, windup, bonuses).")]
        public PlayerRobotController[] settingsFrom;
        public Camera cam;
        public float comboStep = 0.5f, comboPause = 1.4f;

        private const float FistCenterY = 2.75f; // fist / gun head centre in LowerArm space (base mesh)
        private bool paused;
        private int combo;
        private float timer = 1f;
        private readonly float[] impactAt = new float[8];
        private GameObject[] spheres, fists;
        private float orbit, dist = 135f, camHeight = 48f;
        private GUIStyle style;

        private void Start()
        {
            int n = robots.Length;
            spheres = new GameObject[n];
            fists = new GameObject[n];
            var sphereMat = Transparent(new Color(1f, 0.55f, 0.1f, 0.28f));
            var fistMat = Transparent(new Color(1f, 0.1f, 0.1f, 0.9f));
            for (int i = 0; i < n; i++)
            {
                spheres[i] = Marker("HitSphere" + i, sphereMat);
                fists[i] = Marker("Fist" + i, fistMat);
                fists[i].transform.localScale = Vector3.one * 3f;
            }
            if (cam)
            {
                var flat = cam.transform.position; flat.y = 0f;
                orbit = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
            }
        }

        private static Material Transparent(Color c)
        {
            var m = new Material(Shader.Find("Legacy Shaders/Transparent/Diffuse")) { color = c };
            return m;
        }

        private static GameObject Marker(string name, Material m)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = name;
            Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().sharedMaterial = m;
            go.SetActive(false);
            return go;
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.Space)) paused = !paused;
            for (int k = 0; k < 3; k++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + k)) Hit(k);

            if (!paused)
            {
                timer -= Time.deltaTime;
                if (timer <= 0f)
                {
                    Hit(combo);
                    combo = (combo + 1) % 3;
                    timer = combo == 0 ? comboPause : comboStep;
                }
            }

            for (int i = 0; i < robots.Length; i++)
            {
                if (impactAt[i] <= 0f) continue;
                float age = Time.time - impactAt[i];
                bool show = age >= 0f && age < 0.3f;
                spheres[i].SetActive(show);
                fists[i].SetActive(show && lastCombo < 2);
                if (age > 0.3f) impactAt[i] = 0f;
            }
            UpdateCamera();
        }

        private int lastCombo;

        private void Hit(int c)
        {
            lastCombo = c;
            for (int i = 0; i < robots.Length; i++)
            {
                var s = settingsFrom[Mathf.Min(i, settingsFrom.Length - 1)];
                robots[i].Punch(c, s.meleeWindup);
                impactAt[i] = Time.time + s.meleeWindup;
                StartCoroutine(PlaceAtImpact(i, c, s));
            }
        }

        private System.Collections.IEnumerator PlaceAtImpact(int i, int c, PlayerRobotController s)
        {
            yield return new WaitForSeconds(s.meleeWindup);
            yield return new WaitForEndOfFrame(); // after RobotArmExtender / Animator: final pose of the impact frame
            var t = robots[i].transform;
            bool jab = c < 2;
            float side = c == 1 ? -s.punchSideOffset : c == 0 ? s.punchSideOffset : 6f;
            var center = t.position + t.forward * (s.meleeReach + (jab ? s.punchReachBonus : 0f)) + t.right * side
                         + Vector3.up * (s.meleeHeight + (jab ? s.punchHeightBonus : 0f));
            spheres[i].transform.position = center;
            spheres[i].transform.localScale = Vector3.one * s.meleeRadius * 2f;
            if (jab)
            {
                var arm = FindDeep(t, c == 1 ? "LowerArm_L" : "LowerArm_R");
                var ext = t.GetComponent<RobotArmExtender>();
                float extra = 0f;
                var muzzle = FindDeep(t, "Muzzle");
                if (ext && muzzle) extra = muzzle.localPosition.y - 3.30f; // the gun head moved with the forearm stretch
                if (arm) fists[i].transform.position = arm.TransformPoint(0f, FistCenterY + extra, 0f);
            }
        }

        private void UpdateCamera()
        {
            if (!cam) return;
            if (Input.GetKey(KeyCode.A)) orbit -= 60f * Time.deltaTime;
            if (Input.GetKey(KeyCode.D)) orbit += 60f * Time.deltaTime;
            if (Input.GetKey(KeyCode.W)) dist = Mathf.Max(40f, dist - 60f * Time.deltaTime);
            if (Input.GetKey(KeyCode.S)) dist = Mathf.Min(400f, dist + 60f * Time.deltaTime);
            if (Input.GetKey(KeyCode.Q)) camHeight = Mathf.Max(5f, camHeight - 30f * Time.deltaTime);
            if (Input.GetKey(KeyCode.E)) camHeight = Mathf.Min(200f, camHeight + 30f * Time.deltaTime);
            var focus = new Vector3(0f, 28f, 10f);
            var dir = Quaternion.Euler(0f, orbit, 0f) * Vector3.forward;
            cam.transform.position = focus + dir * dist + Vector3.up * (camHeight - 28f);
            cam.transform.LookAt(focus);
        }

        private void OnGUI()
        {
            if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            style.normal.textColor = Color.white;
            if (cam)
                for (int i = 0; i < robots.Length && i < labels.Length; i++)
                {
                    var p = cam.WorldToScreenPoint(robots[i].transform.position + Vector3.up * 58f);
                    if (p.z > 0f) GUI.Label(new Rect(p.x - 220f, Screen.height - p.y - 14f, 440f, 28f), labels[i], style);
                }
            GUI.Label(new Rect(10, 10, 900, 24),
                      "Space pause | 1 jab R  2 jab L  3 kick | A/D orbit  W/S zoom  Q/E height | orange = damage sphere, red = fist", GUI.skin.label);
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
    }
}
