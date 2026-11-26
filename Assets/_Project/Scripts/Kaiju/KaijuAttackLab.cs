using CowMeat.City;
using CowMeat.Combat;
using CowMeat.Player;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// KaijuAttackLab scene: on-screen buttons start any of the kaiju's 8 attacks at once (the real attack routines via
    /// KaijuController.LabStartAttack - cooldowns not consulted, fight patterns / numbers unchanged), plus test helpers:
    /// AI auto-attack on/off, repeat, reset kaiju / robot position, HP reset, building restore, robot invulnerable,
    /// overview camera. The robot stays fully playable (no game manager in this scene: no title, no end screen).
    /// </summary>
    public class KaijuAttackLab : MonoBehaviour
    {
        public Vector3 kaijuStart = new Vector3(0f, 0f, 45f);
        public Vector3 robotStart = new Vector3(0f, 0f, -25f);

        private KaijuController kaiju;
        private PlayerRobotController robot;
        private Health kh, rh;
        private KaijuState last = KaijuState.ClawWindup;
        private bool invulnerable, overview;
        private string status = "";
        private GUIStyle box, btn, label;
        private ThirdPersonCamera tpc;

        private static readonly (string name, KaijuState state)[] Attacks =
        {
            ("1  Claw", KaijuState.ClawWindup), ("2  Tail Sweep", KaijuState.TailWindup), ("3  Body Slam", KaijuState.RamWindup),
            ("4  Tracking Beam", KaijuState.BeamCharge), ("5  Ground Slam", KaijuState.SlamWindup), ("6  Debris Throw", KaijuState.ThrowPickup),
            ("7  Roar", KaijuState.RoarWindup), ("8  Grab & Throw", KaijuState.GrabWindup),
        };

        private void Start()
        {
            kaiju = FindObjectOfType<KaijuController>();
            robot = FindObjectOfType<PlayerRobotController>();
            kh = kaiju ? kaiju.GetComponent<Health>() : null;
            rh = robot ? robot.GetComponent<Health>() : null;
            if (kaiju) kaiju.autoAttack = false;
            tpc = Camera.main ? Camera.main.GetComponent<ThirdPersonCamera>() : null;
            ResetKaiju();
            ResetRobot();
        }

        private void Update()
        {
            if (invulnerable && rh) rh.Invulnerable = true;
            // Number keys = attack buttons (handy with the cursor locked).
            for (int i = 0; i < Attacks.Length; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) Run(Attacks[i].state);
            if (Input.GetKeyDown(KeyCode.R)) Run(last);
            if (overview && kaiju && robot && Camera.main)
            {
                var a = kaiju.transform.position;
                var b = robot.transform.position;
                var mid = (a + b) * 0.5f;
                var axis = b - a; axis.y = 0f;
                var side = Vector3.Cross(Vector3.up, axis.sqrMagnitude > 1f ? axis.normalized : Vector3.forward);
                float d = Mathf.Max(90f, axis.magnitude * 1.1f);
                var cp = mid + side * d + Vector3.up * 30f;
                Camera.main.transform.SetPositionAndRotation(cp, Quaternion.LookRotation(mid + Vector3.up * 25f - cp));
            }
        }

        private void Run(KaijuState s)
        {
            if (!kaiju || kaiju.IsDead) { status = "kaiju is dead - Reload Lab"; return; }
            last = s;
            bool ok = kaiju.LabStartAttack(s);
            status = ok ? $"{s}" : $"{s}: refused (e.g. both arms disabled for Grab)";
        }

        private void ResetKaiju()
        {
            if (!kaiju) return;
            kaiju.LabCancel();
            var cc = kaiju.GetComponent<CharacterController>();
            if (cc) cc.enabled = false;
            kaiju.transform.SetPositionAndRotation(kaijuStart, Quaternion.LookRotation(robotStart - kaijuStart));
            if (cc) cc.enabled = true;
        }

        private void ResetRobot()
        {
            if (!robot) return;
            var cc = robot.GetComponent<CharacterController>();
            if (cc) cc.enabled = false;
            robot.transform.SetPositionAndRotation(robotStart, Quaternion.LookRotation(kaijuStart - robotStart));
            if (cc) cc.enabled = true;
            if (tpc) tpc.SnapToTarget();
        }

        private void ResetHp()
        {
            if (kh && !kh.IsDead) kh.Configure(Team.Kaiju, kh.MaxHealth);
            if (rh && !rh.IsDead) rh.Configure(Team.Player, rh.MaxHealth);
        }

        private void RestoreBuildings()
        {
            int n = 0;
            foreach (var b in FindObjectsOfType<Building>())
                if (b.Sections.Length > 0) { b.ResetHealth(); n++; }
            status = $"{n} section buildings restored (piece-based buildings: Reload Lab)";
        }

        private void OnGUI()
        {
            if (box == null)
            {
                box = new GUIStyle(GUI.skin.box) { fontSize = 16, alignment = TextAnchor.UpperLeft };
                btn = new GUIStyle(GUI.skin.button) { fontSize = 16, fontStyle = FontStyle.Bold };
                label = new GUIStyle(GUI.skin.label) { fontSize = 15 };
            }
            float s = Mathf.Max(0.7f, Screen.height / 1080f);
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            var r = new Rect(16, 16, 300, 700);
            GUI.Box(r, "KAIJU ATTACK LAB", box);
            float y = r.y + 34;
            foreach (var a in Attacks)
            {
                if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 34), a.name, btn)) Run(a.state);
                y += 38;
            }
            y += 6;
            if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), "Repeat last  [R]", btn)) Run(last); y += 36;
            bool ai = kaiju && kaiju.autoAttack;
            if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), "AI auto attack: " + (ai ? "ON" : "OFF"), btn) && kaiju) kaiju.autoAttack = !ai; y += 34;
            if (GUI.Button(new Rect(r.x + 12, y, 134, 30), "Reset kaiju", btn)) ResetKaiju();
            if (GUI.Button(new Rect(r.x + 154, y, 134, 30), "Reset robot", btn)) ResetRobot(); y += 34;
            if (GUI.Button(new Rect(r.x + 12, y, 134, 30), "Reset HP", btn)) ResetHp();
            if (GUI.Button(new Rect(r.x + 154, y, 134, 30), "Restore bldgs", btn)) RestoreBuildings(); y += 34;
            if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), "Robot invulnerable: " + (invulnerable ? "ON" : "OFF"), btn))
            {
                invulnerable = !invulnerable;
                if (!invulnerable && rh) rh.Invulnerable = false;
            }
            y += 34;
            if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), "Overview camera: " + (overview ? "ON" : "OFF"), btn))
            {
                overview = !overview;
                if (tpc) tpc.enabled = !overview;
            }
            y += 34;
            if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), "Reload Lab", btn)) SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex >= 0 ? SceneManager.GetActiveScene().name : SceneManager.GetActiveScene().name);
            y += 38;
            string info = $"Kaiju: {(kaiju ? kaiju.State.ToString() : "-")}  HP {(kh ? kh.CurrentHealth.ToString("0") : "-")}\nRobot HP {(rh ? rh.CurrentHealth.ToString("0") : "-")}  dist {(kaiju && robot ? Vector3.Distance(kaiju.transform.position, robot.transform.position).ToString("0") : "-")} m\n{status}\nKeys 1-8 / R. Click the game view to steer the robot.";
            GUI.Label(new Rect(r.x + 12, y, r.width - 20, 110), info, label);
            GUI.matrix = m;
        }
    }
}
