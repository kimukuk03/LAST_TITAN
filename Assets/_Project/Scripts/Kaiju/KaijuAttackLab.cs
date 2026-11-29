using System.Collections.Generic;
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
    ///
    /// r8Features (KaijuAttackLab_R8 only): picking an attack turns the AI off so only that attack runs; camera presets
    /// (follow / side / front / free orbit: right-drag + wheel); UI mode (Tab, on at start) keeps the cursor free for the
    /// buttons - a click in the game view outside the panel returns to play; the kaiju's live hit-test volumes (yellow,
    /// red when touching the robot) and contact points are drawn; the attack's phase (TELEGRAPH / ACTIVE / RECOVER / END)
    /// with the time of the first contact; the tactical AI's last decision. None of this exists in the battle scenes.
    /// </summary>
    [DefaultExecutionOrder(-100)] // before ThirdPersonCamera: a click that leaves UI mode relocks the cursor in the same frame
    public class KaijuAttackLab : MonoBehaviour
    {
        public Vector3 kaijuStart = new Vector3(0f, 0f, 45f);
        public Vector3 robotStart = new Vector3(0f, 0f, -25f);
        [Tooltip("Revision08 lab tools (KaijuAttackLab_R8).")]
        public bool r8Features = false;
        [Tooltip("Revision09 attack list / readouts (KaijuAttackLab_R9): claw variants, no ground slam / roar, exchange state, " +
                 "body-slam speed, grab-throw direction. Needs r8Features.")]
        public bool r9Features = false;
        [Tooltip("Revision11 readouts (KaijuAttackLab_R11): robot flight speed / building impacts after the body slam and grab " +
                 "throw, beam city ticks, debris size. Needs r9Features.")]
        public bool r11Features = false;

        private KaijuController kaiju;
        private PlayerRobotController robot;
        private Health kh, rh;
        private KaijuState last = KaijuState.ClawWindup;
        private int lastIndex = -1;
        private float ramPeak;
        private bool invulnerable, overview;
        private string status = "";
        private GUIStyle box, btn, label, small;
        private ThirdPersonCamera tpc;

        private struct Entry { public string name; public KaijuState state; public int claw; }
        private static readonly Entry[] AttacksR9 =
        {
            new Entry { name = "Claw  Right > Left", state = KaijuState.ClawWindup, claw = 0 },
            new Entry { name = "Claw  Left > Right", state = KaijuState.ClawWindup, claw = 1 },
            new Entry { name = "Claw  2-Hit Combo", state = KaijuState.ClawWindup, claw = 2 },
            new Entry { name = "Tail Sweep", state = KaijuState.TailWindup, claw = -1 },
            new Entry { name = "Fast Body Slam", state = KaijuState.RamWindup, claw = -1 },
            new Entry { name = "Tracking Beam", state = KaijuState.BeamCharge, claw = -1 },
            new Entry { name = "Debris Throw", state = KaijuState.ThrowPickup, claw = -1 },
            new Entry { name = "Grab & Throw", state = KaijuState.GrabWindup, claw = -1 },
        };

        private static readonly (string name, KaijuState state)[] Attacks =
        {
            ("1  Claw", KaijuState.ClawWindup), ("2  Tail Sweep", KaijuState.TailWindup), ("3  Body Slam", KaijuState.RamWindup),
            ("4  Tracking Beam", KaijuState.BeamCharge), ("5  Ground Slam", KaijuState.SlamWindup), ("6  Debris Throw", KaijuState.ThrowPickup),
            ("7  Roar", KaijuState.RoarWindup), ("8  Grab & Throw", KaijuState.GrabWindup),
        };

        // ---- r8
        private enum CamMode { Follow, Side, Front, Free }
        private CamMode camMode = CamMode.Follow;
        private bool uiMode, showDebug = true;
        private float freeYaw = 30f, freePitch = 18f, freeDist = 230f;
        private Rect panelScreen;
        private struct Vol { public Vector3 a, b; public float r, t; public bool hit; }
        private readonly List<Vol> vols = new List<Vol>();
        private readonly List<(Vector3 p, float t)> contacts = new List<(Vector3, float)>();
        private string phase = "READY", lastPhase = "READY", timeline = "";
        private float telegraphEnd = -1f, activeEnd = -1f;
        private Material glMat;

        private void Start()
        {
            KaijuAttackFX.LabRangeRings = true; // Revision15: attack-reach rings are a lab aid only
            kaiju = FindObjectOfType<KaijuController>();
            robot = FindObjectOfType<PlayerRobotController>();
            kh = kaiju ? kaiju.GetComponent<Health>() : null;
            rh = robot ? robot.GetComponent<Health>() : null;
            if (kaiju) kaiju.autoAttack = false;
            tpc = Camera.main ? Camera.main.GetComponent<ThirdPersonCamera>() : null;
            ResetKaiju();
            ResetRobot();
            if (r8Features)
            {
                uiMode = true;
                ThirdPersonCamera.ExternalCursorFree = () => uiMode;
                KaijuController.DebugVolume = (a, b, r) => vols.Add(new Vol { a = a, b = b, r = r, t = Time.time });
                KaijuController.DebugContact = p =>
                {
                    contacts.Add((p, Time.time));
                    if (vols.Count > 0) { var v = vols[vols.Count - 1]; v.hit = true; vols[vols.Count - 1] = v; }
                };
            }
        }

        private void OnDestroy()
        {
            KaijuAttackFX.LabRangeRings = false;
            // never leak the lab's hooks into a battle scene loaded afterwards
            ThirdPersonCamera.ExternalCursorFree = null;
            KaijuController.DebugVolume = null;
            KaijuController.DebugContact = null;
        }

        private void Update()
        {
            if (invulnerable && rh) rh.Invulnerable = true;
            // Number keys = attack buttons (handy with the cursor locked).
            if (r9Features)
            {
                for (int i = 0; i < AttacksR9.Length; i++)
                    if (Input.GetKeyDown(KeyCode.Alpha1 + i)) RunR9(i);
                if (Input.GetKeyDown(KeyCode.R) && lastIndex >= 0) RunR9(lastIndex);
                if (kaiju && kaiju.State == KaijuState.Ram) ramPeak = Mathf.Max(ramPeak, kaiju.RamSpeedNow);
            }
            else
            {
                for (int i = 0; i < Attacks.Length; i++)
                    if (Input.GetKeyDown(KeyCode.Alpha1 + i)) Run(Attacks[i].state);
                if (Input.GetKeyDown(KeyCode.R)) Run(last);
            }
            if (r8Features) UpdateR8();
            else if (overview) SideCamera();
        }

        private void UpdateR8()
        {
            if (Input.GetKeyDown(KeyCode.Tab)) uiMode = !uiMode;
            // a click in the game view outside the panel goes back to playing (the camera relocks on the same click)
            if (uiMode && Input.GetMouseButtonDown(0))
            {
                var mp = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                if (!panelScreen.Contains(mp)) uiMode = false;
            }
            if (tpc) tpc.enabled = camMode == CamMode.Follow;
            switch (camMode)
            {
                case CamMode.Side: SideCamera(); break;
                case CamMode.Front: FrontCamera(); break;
                case CamMode.Free: FreeCamera(); break;
            }
            UpdatePhase();
            float now = Time.time;
            vols.RemoveAll(v => now - v.t > 0.35f);
            contacts.RemoveAll(c => now - c.t > 2f);
        }

        // ------------------------------------------------------------------ cameras

        private void SideCamera()
        {
            if (!kaiju || !robot || !Camera.main) return;
            var a = kaiju.transform.position;
            var b = robot.transform.position;
            var mid = (a + b) * 0.5f;
            var axis = b - a; axis.y = 0f;
            var side = Vector3.Cross(Vector3.up, axis.sqrMagnitude > 1f ? axis.normalized : Vector3.forward);
            float d = Mathf.Max(90f, axis.magnitude * 1.1f);
            var cp = mid + side * d + Vector3.up * 30f;
            Camera.main.transform.SetPositionAndRotation(cp, Quaternion.LookRotation(mid + Vector3.up * 25f - cp));
        }

        /// <summary>From in front of the kaiju, slightly to the side, framing its whole body and the robot.</summary>
        private void FrontCamera()
        {
            if (!kaiju || !Camera.main) return;
            var k = kaiju.transform;
            var cp = k.position + k.forward * 190f + k.right * 70f + Vector3.up * 45f;
            Camera.main.transform.SetPositionAndRotation(cp, Quaternion.LookRotation(k.position + Vector3.up * 35f - cp));
        }

        /// <summary>Orbit around the kaiju: right-drag rotates, wheel zooms (UI mode: the robot ignores the mouse).</summary>
        private void FreeCamera()
        {
            if (!kaiju || !Camera.main) return;
            if (Input.GetMouseButton(1))
            {
                freeYaw += Input.GetAxis("Mouse X") * 4f;
                freePitch = Mathf.Clamp(freePitch - Input.GetAxis("Mouse Y") * 3f, 2f, 80f);
            }
            freeDist = Mathf.Clamp(freeDist * (1f - Input.mouseScrollDelta.y * 0.1f), 60f, 700f);
            var target = kaiju.transform.position + Vector3.up * 30f;
            var cp = target + Quaternion.Euler(freePitch, freeYaw, 0f) * Vector3.back * freeDist;
            Camera.main.transform.SetPositionAndRotation(cp, Quaternion.LookRotation(target - cp));
        }

        // ------------------------------------------------------------------ attack phase readout

        private static string Heading(Vector3 d)
        {
            d.y = 0f;
            return d.sqrMagnitude < 1e-4f ? "-" : $"{Mathf.Repeat(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, 360f):0}deg";
        }

        private static string PhaseOf(KaijuState s)
        {
            switch (s)
            {
                case KaijuState.Idle: case KaijuState.Chase: return "END";
                case KaijuState.Recover: return "RECOVER";
                case KaijuState.ClawWindup: case KaijuState.TailWindup: case KaijuState.BeamCharge: case KaijuState.BeamLock:
                case KaijuState.RamWindup: case KaijuState.SlamWindup: case KaijuState.ThrowPickup: case KaijuState.ThrowWindup:
                case KaijuState.RoarWindup: case KaijuState.GrabWindup: case KaijuState.ClawLeftWindup:
                    return "TELEGRAPH";
                case KaijuState.Stagger: case KaijuState.Dead: return s.ToString().ToUpper();
            }
            return "ACTIVE";
        }

        private void UpdatePhase()
        {
            if (!kaiju) return;
            phase = PhaseOf(kaiju.State);
            float t0 = kaiju.AttackStartTime;
            if (phase != lastPhase)
            {
                if (lastPhase == "TELEGRAPH") telegraphEnd = Time.time;
                if (lastPhase == "ACTIVE") activeEnd = Time.time;
                lastPhase = phase;
                if (phase == "TELEGRAPH" && t0 >= 0f && Time.time - t0 < 0.1f) { telegraphEnd = activeEnd = -1f; }
            }
            string Rel(float t) => t >= 0f && t0 >= 0f && t >= t0 ? $"+{t - t0:0.00}s" : "-";
            timeline = $"telegraph -> {Rel(telegraphEnd)}   active -> {Rel(activeEnd)}   first contact {Rel(kaiju.FirstContactTime)}";
        }

        // ------------------------------------------------------------------ debug volumes (GL)

        private void OnRenderObject()
        {
            bool throwLine = r9Features && kaiju && Time.time - kaiju.LastThrowTime < 6f;
            if (!r8Features || !showDebug || (vols.Count == 0 && contacts.Count == 0 && !throwLine)) return;
            if (Camera.current != Camera.main) return;
            if (!glMat)
            {
                glMat = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
                glMat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            }
            glMat.SetPass(0);
            GL.PushMatrix();
            GL.Begin(GL.LINES);
            float now = Time.time;
            foreach (var v in vols)
            {
                float a = 1f - (now - v.t) / 0.35f;
                GL.Color(v.hit ? new Color(1f, 0.2f, 0.15f, a) : new Color(1f, 0.9f, 0.2f, a * 0.8f));
                Circle(v.a, v.r, Vector3.up); Circle(v.a, v.r, Vector3.right); Circle(v.a, v.r, Vector3.forward);
                if ((v.b - v.a).sqrMagnitude > 0.01f)
                {
                    Circle(v.b, v.r, Vector3.up); Circle(v.b, v.r, Vector3.right); Circle(v.b, v.r, Vector3.forward);
                    foreach (var o in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
                    { GL.Vertex(v.a + o * v.r); GL.Vertex(v.b + o * v.r); }
                }
            }
            if (throwLine)
            {
                // the real throw direction from the release point (cyan) and the kaiju's facing at that moment (white)
                GL.Color(new Color(0.2f, 1f, 1f, 1f));
                var a0 = kaiju.LastThrowFrom + Vector3.up * 2f;
                GL.Vertex(a0); GL.Vertex(a0 + kaiju.LastThrowDir * 160f);
                GL.Vertex(a0 + kaiju.LastThrowDir * 160f); GL.Vertex(a0 + kaiju.LastThrowDir * 150f + Vector3.Cross(Vector3.up, kaiju.LastThrowDir) * 6f);
                GL.Color(new Color(1f, 1f, 1f, 0.6f));
                var k0 = kaiju.transform.position + Vector3.up * 2f;
                GL.Vertex(k0); GL.Vertex(k0 + kaiju.transform.forward * 80f);
            }
            foreach (var c in contacts)
            {
                float a = 1f - (now - c.t) / 2f;
                GL.Color(new Color(1f, 0.1f, 0.1f, a));
                for (int i = 0; i < 3; i++)
                {
                    var ax = i == 0 ? Vector3.right : i == 1 ? Vector3.up : Vector3.forward;
                    GL.Vertex(c.p - ax * 8f); GL.Vertex(c.p + ax * 8f);
                }
            }
            GL.End();
            GL.PopMatrix();
        }

        private static void Circle(Vector3 c, float r, Vector3 n)
        {
            var u = Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            var w = Vector3.Cross(n, u);
            const int Seg = 20;
            for (int i = 0; i < Seg; i++)
            {
                float a0 = i * Mathf.PI * 2f / Seg, a1 = (i + 1) * Mathf.PI * 2f / Seg;
                GL.Vertex(c + (u * Mathf.Cos(a0) + w * Mathf.Sin(a0)) * r);
                GL.Vertex(c + (u * Mathf.Cos(a1) + w * Mathf.Sin(a1)) * r);
            }
        }

        // ------------------------------------------------------------------ actions

        private void RunR9(int i)
        {
            var e = AttacksR9[i];
            lastIndex = i;
            if (kaiju) kaiju.labClawMode = e.claw;
            if (e.state == KaijuState.RamWindup) ramPeak = 0f;
            Run(e.state);
            status = e.name + (status.Contains("refused") ? "  (refused)" : "");
        }

        private void Run(KaijuState s)
        {
            if (!kaiju || kaiju.IsDead) { status = "kaiju is dead - Reload Lab"; return; }
            last = s;
            if (r8Features) kaiju.autoAttack = false; // only the chosen attack runs
            bool ok = kaiju.LabStartAttack(s);
            status = ok ? $"{s}" : $"{s}: refused (e.g. both arms disabled for Grab)";
            if (ok && r8Features) { contacts.Clear(); timeline = "telegraph..."; telegraphEnd = activeEnd = -1f; }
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
                small = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
            }
            float s = Mathf.Max(0.7f, Screen.height / 1080f);
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            var r = new Rect(16, 16, 300, r8Features ? 820 : 700);
            panelScreen = new Rect(r.x * s, r.y * s, r.width * s, r.height * s);
            GUI.Box(r, r11Features ? "KAIJU ATTACK LAB  R11" : r9Features ? "KAIJU ATTACK LAB  R9" : r8Features ? "KAIJU ATTACK LAB  R8" : "KAIJU ATTACK LAB", box);
            float y = r.y + 34;
            if (r9Features)
            {
                for (int i = 0; i < AttacksR9.Length; i++)
                {
                    if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 34), $"{i + 1}  {AttacksR9[i].name}", btn)) RunR9(i);
                    y += 38;
                }
                y += 6;
                string rl = lastIndex >= 0 ? "REPEAT LAST: " + AttacksR9[lastIndex].name.ToUpper() : "REPEAT LAST ATTACK  (none yet)";
                if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), rl + "  [R]", new GUIStyle(btn) { fontSize = 13 }) && lastIndex >= 0) RunR9(lastIndex);
                y += 36;
            }
            else
            {
                foreach (var a in Attacks)
                {
                    if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 34), a.name, btn)) Run(a.state);
                    y += 38;
                }
                y += 6;
                if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), "Repeat last  [R]", btn)) Run(last); y += 36;
            }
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
            if (r8Features)
            {
                if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), "Camera: " + camMode.ToString().ToUpper() + "  (click: next)", btn))
                    camMode = (CamMode)(((int)camMode + 1) % 4);
                y += 34;
                if (GUI.Button(new Rect(r.x + 12, y, 134, 30), "Debug: " + (showDebug ? "ON" : "OFF"), btn)) showDebug = !showDebug;
                if (GUI.Button(new Rect(r.x + 154, y, 134, 30), uiMode ? "Play  [Tab]" : "UI  [Tab]", btn)) uiMode = !uiMode;
                y += 34;
            }
            else
            {
                if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), "Overview camera: " + (overview ? "ON" : "OFF"), btn))
                {
                    overview = !overview;
                    if (tpc) tpc.enabled = !overview;
                }
                y += 34;
            }
            if (GUI.Button(new Rect(r.x + 12, y, r.width - 24, 30), "Reload Lab", btn)) SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex >= 0 ? SceneManager.GetActiveScene().name : SceneManager.GetActiveScene().name);
            y += 38;
            string info = $"Kaiju: {(kaiju ? kaiju.State.ToString() : "-")}  HP {(kh ? kh.CurrentHealth.ToString("0") : "-")}\nRobot HP {(rh ? rh.CurrentHealth.ToString("0") : "-")}  dist {(kaiju && robot ? Vector3.Distance(kaiju.transform.position, robot.transform.position).ToString("0") : "-")} m\n{status}";
            info += r8Features ? "\nKeys 1-8 / R.  Tab: UI <-> play.  Free cam: right-drag / wheel." : "\nKeys 1-8 / R. Click the game view to steer the robot.";
            GUI.Label(new Rect(r.x + 12, y, r.width - 20, 110), info, label);
            if (r8Features) DrawR8Readout();
            GUI.matrix = m;
        }

        private void DrawR8Readout()
        {
            if (!kaiju) return;
            float W = Screen.width / Mathf.Max(0.7f, Screen.height / 1080f);
            var rr = new Rect(W * 0.5f - 330, 16, 660, r11Features ? 172 : r9Features ? 148 : 96);
            GUI.Box(rr, GUIContent.none, box);
            var pc = phase == "TELEGRAPH" ? new Color(1f, 0.8f, 0.2f) : phase == "ACTIVE" ? new Color(1f, 0.3f, 0.2f) : phase == "RECOVER" ? new Color(0.5f, 0.8f, 1f) : Color.white;
            var old = GUI.color;
            GUI.color = pc;
            GUI.Label(new Rect(rr.x + 12, rr.y + 6, 640, 26), $"{kaiju.State}   [{phase}]" + (kaiju.FirstContactTime >= kaiju.AttackStartTime && kaiju.FirstContactTime >= 0f && Time.time - kaiju.FirstContactTime < 1.5f ? "   CONTACT!" : ""),
                      new GUIStyle(label) { fontSize = 20, fontStyle = FontStyle.Bold });
            GUI.color = old;
            GUI.Label(new Rect(rr.x + 12, rr.y + 34, 640, 22), timeline, small);
            GUI.Label(new Rect(rr.x + 12, rr.y + 56, 640, 40), kaiju.tacticalAI ? "AI: " + kaiju.LastDecision : "AI: random weights (tactical off)", small);
            if (r9Features)
            {
                var ex = MeleeExchange.Instance;
                GUI.Label(new Rect(rr.x + 12, rr.y + 92, 640, 22), ex ? ex.Describe() : "exchange: (no MeleeExchange)", small);
                string throwInfo = Time.time - kaiju.LastThrowTime < 6f ? $"grab throw dir {Heading(kaiju.LastThrowDir)} (kaiju facing {Heading(kaiju.transform.forward)})" : "grab throw: -";
                GUI.Label(new Rect(rr.x + 12, rr.y + 114, 640, 22), $"body slam speed {kaiju.RamSpeedNow:0} m/s (peak {ramPeak:0})   walls broken {kaiju.RamWallsBroken}   {throwInfo}", small);
                if (r11Features && robot)
                {
                    string flight = robot.IsHeavyKnock ? $"FLYING {robot.KnockVelocity.magnitude:0} m/s" : "landed";
                    GUI.Label(new Rect(rr.x + 12, rr.y + 138, 640, 22),
                        $"robot flight: {flight}   peak {robot.KnockPeakSpeed:0} m/s   bldg impacts {robot.KnockBuildingImpacts} (last {robot.LastKnockImpactSpeed:0} m/s)   beam city ticks {kaiju.BeamCityTicks}", small);
                }
            }
        }
    }
}
