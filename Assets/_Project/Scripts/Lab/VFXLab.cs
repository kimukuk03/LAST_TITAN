using System.Collections;
using System.Collections.Generic;
using System.IO;
using CowMeat.City;
using CowMeat.Combat;
using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CowMeat.Lab
{
    /// <summary>
    /// Test/VFXLab scene only (Revision13): one place to trigger and look at any effect / pose without playing a battle.
    ///  A  Titan HP: slider 0..100 % + presets (100 / 70 / 40 / 10 / 1 / 0). The damage smoke / sparks follow at once.
    ///     0 % is a preview of the look (the robot is never killed here; the battle defeat flow never starts).
    ///  B  Effects: titan boost / Q ignition / Q dash / minigun / 20 cm cannon / 12 missiles / melee / damage smoke /
    ///     sparks; kaiju claw / tail / body slam / beam / debris throw / grab & throw / enrage (phase 2).
    ///     The real game code runs them (simulated input, KaijuController.LabStartAttack); cooldowns / gauges are refilled
    ///     here and the robot takes no damage (hits, reactions and knockbacks still happen).
    ///  C  Poses: idle, minigun stance, ground / air boost, Q ignition / dash / strike, hit reaction, death (+ freeze /
    ///     slow motion to hold a pose). TitanPoseLayer does the posing as in battle.
    ///  D  Cameras: front / side / back / follow / free orbit (right-drag + wheel); the cursor stays free for the panel.
    ///  E  Auto capture: an effect run with CAPTURE on saves 4 shots (before / start / peak / end) + a metadata .txt to
    ///     &lt;project&gt;/Captures/VFXLab (outside Assets, git-ignored).
    ///  F  Scripting API for automated checks (Unity MCP execute_code): VFXLab.Instance.Run("beam", true), SetHp(0.4f),
    ///     SetCamera("side"), Pose("air"), LastCaptures.
    /// Nothing here exists in the battle scenes.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class VFXLab : MonoBehaviour
    {
        public static VFXLab Instance { get; private set; }

        public Vector3 robotStart = new Vector3(0f, 0f, -25f);
        public Vector3 kaijuStart = new Vector3(0f, 0f, 45f);
        [Tooltip("Captures go to <project>/<captureFolder> (outside Assets).")]
        public string captureFolder = "Captures/VFXLab";

        private PlayerRobotController robot;
        private PlayerRobotRig rig;
        private Health rh, kh;
        private KaijuController kaiju;
        private RobotDamageFX dmgFx;
        private RobotLinkedCannon cannon;
        private ThirdPersonCamera tpc;

        private enum Cam { Follow, Front, Side, Back, Free }
        private Cam cam = Cam.Side;
        private bool camOnKaiju;
        private float freeYaw = 35f, freePitch = 15f, freeDist = 230f;
        private bool uiMode = true, captureOn = true, noDamage = true;
        private float hpSlider = 1f;
        private bool hpZeroPreview;
        private string status = "ready", running = "";
        private Rect panel;
        private GUIStyle box, btn, small, lbl;
        private Vector2 scroll;
        private readonly List<string> lastCaptures = new List<string>();
        /// <summary>Files written by the last captured run (png + txt).</summary>
        public IReadOnlyList<string> LastCaptures => lastCaptures;
        public bool Busy => running != "";

        private struct Fx { public string id, label; public bool kaiju; public float dur, peak; }
        private static readonly Fx[] Effects =
        {
            new Fx { id = "boost", label = "Boost (ground)", dur = 1.4f, peak = 0.5f },
            new Fx { id = "qignite", label = "Q ignition", dur = 0.7f, peak = 0.38f },
            new Fx { id = "qdash", label = "Q dash + strike", dur = 1.8f, peak = 0.75f },
            new Fx { id = "minigun", label = "Minigun", dur = 1.6f, peak = 0.8f },
            new Fx { id = "cannon", label = "Minigun + cannon", dur = 2.1f, peak = 1.52f }, // the real cadence: tell, then the shot at 1.5 s
            new Fx { id = "missiles", label = "Missiles x12", dur = 2.6f, peak = 0.5f },
            new Fx { id = "melee", label = "Melee jab", dur = 0.9f, peak = 0.25f },
            new Fx { id = "smoke", label = "Damage smoke (25%)", dur = 3f, peak = 2.2f },
            new Fx { id = "sparks", label = "Electric sparks", dur = 1.2f, peak = 0.03f },
            new Fx { id = "collapse", label = "Building collapse", dur = 4f, peak = 1.3f },
            new Fx { id = "claw", label = "Kaiju claw", kaiju = true, dur = 1.8f, peak = 0.7f },
            new Fx { id = "tail", label = "Kaiju tail", kaiju = true, dur = 2.2f, peak = 1.1f },
            new Fx { id = "ram", label = "Body slam", kaiju = true, dur = 2.6f, peak = 0.75f },
            new Fx { id = "beam", label = "Beam charge + fire", kaiju = true, dur = 4.6f, peak = 3.0f },
            new Fx { id = "debris", label = "Debris throw", kaiju = true, dur = 3.6f, peak = 1.45f },
            new Fx { id = "grab", label = "Grab & throw", kaiju = true, dur = 3.9f, peak = 2.0f },
            new Fx { id = "enrage", label = "Enrage (phase 2)", kaiju = true, dur = 2.9f, peak = 1.2f },
        };

        private static readonly string[] Poses = { "idle", "minigun", "ground", "air", "qignite", "qdash", "qstrike", "hit", "death" };

        // ------------------------------------------------------------------ setup

        private void Awake()
        {
            Instance = this;
            KaijuAttackFX.LabRangeRings = true; // R15: reach rings in labs only
            if (!GetComponent<SoundTestPanel>()) gameObject.AddComponent<SoundTestPanel>(); // R18: sound A/B panel
        }

        private void Start()
        {
            robot = FindObjectOfType<PlayerRobotController>();
            rig = robot ? robot.GetComponent<PlayerRobotRig>() : null;
            rh = robot ? robot.GetComponent<Health>() : null;
            kaiju = FindObjectOfType<KaijuController>();
            kh = kaiju ? kaiju.GetComponent<Health>() : null;
            cannon = robot ? robot.GetComponent<RobotLinkedCannon>() : null;
            tpc = Camera.main ? Camera.main.GetComponent<ThirdPersonCamera>() : null;
            if (kaiju) { kaiju.autoAttack = false; kaiju.enrageEnabled = false; } // the lab triggers phase 2 by button only
            if (rh) rh.DamageModifier = (a, p) => noDamage ? 0f : a; // hits / reactions happen, HP stays where the slider put it
            if (robot) robot.rapidMissiles = true; // as in the battle: F hold -> lock -> 12-missile stream
            ThirdPersonCamera.ExternalCursorFree = () => uiMode;
            ResetActors();
        }

        private void OnDestroy()
        {
            KaijuAttackFX.LabRangeRings = false;
            ThirdPersonCamera.ExternalCursorFree = null;
            BgmDirector.Forced = null;
            if (Instance == this) Instance = null;
        }

        private void LateUpdate()
        {
            if (robot) dmgFx = dmgFx ? dmgFx : robot.GetComponent<RobotDamageFX>();
            if (Input.GetKeyDown(KeyCode.Tab)) uiMode = !uiMode;
            if (tpc) tpc.enabled = cam == Cam.Follow;
            if (cam != Cam.Follow) UpdateCamera();
        }

        // ------------------------------------------------------------------ scripting API (also used by the buttons)

        /// <summary>Titan HP as a ratio 0..1 (0 = a preview of the 0 % look; the robot keeps 1 HP and never dies here).</summary>
        public void SetHp(float ratio)
        {
            ratio = Mathf.Clamp01(ratio);
            hpSlider = ratio;
            hpZeroPreview = ratio <= 0f;
            if (rh) rh.SetHealthForTesting(rh.MaxHealth * ratio);
            if (dmgFx) dmgFx.previewRatio = hpZeroPreview ? 0f : (float?)null;
            status = $"titan HP {ratio * 100f:0}%";
        }

        public void SetCamera(string mode)
        {
            switch (mode.ToLowerInvariant())
            {
                case "follow": cam = Cam.Follow; break;
                case "front": cam = Cam.Front; break;
                case "side": cam = Cam.Side; break;
                case "back": cam = Cam.Back; break;
                default: cam = Cam.Free; break;
            }
            if (cam == Cam.Follow && tpc) tpc.SnapToTarget();
        }

        /// <summary>Camera looks at the kaiju (true) or the titan (false).</summary>
        public void FocusKaiju(bool k) => camOnKaiju = k;

        /// <summary>Runs an effect by id (see Effects); capture = save before / start / peak / end shots.</summary>
        public bool Run(string id, bool capture)
        {
            if (Busy) return false;
            foreach (var e in Effects)
                if (e.id == id) { StartCoroutine(RunFx(e, capture)); return true; }
            status = "unknown effect " + id;
            return false;
        }

        public void ResetActors()
        {
            StopAllCoroutines();
            running = "";
            ClearSims();
            Time.timeScale = 1f;
            if (kaiju)
            {
                kaiju.LabCancel();
                var kcc = kaiju.GetComponent<CharacterController>();
                if (kcc) kcc.enabled = false;
                kaiju.transform.SetPositionAndRotation(kaijuStart, Quaternion.LookRotation(robotStart - kaijuStart));
                if (kcc) kcc.enabled = true;
            }
            if (robot)
            {
                var cc = robot.GetComponent<CharacterController>();
                if (cc) cc.enabled = false;
                robot.transform.SetPositionAndRotation(robotStart, Quaternion.LookRotation(kaijuStart - robotStart));
                if (cc) cc.enabled = true;
                if (tpc) tpc.SnapToTarget();
            }
            if (kh && !kh.IsDead) kh.Configure(Team.Kaiju, kh.MaxHealth);
            Refill();
        }

        // ------------------------------------------------------------------ helpers

        private const System.Reflection.BindingFlags NP = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

        private void SetPrivate(object o, string field, object value)
        {
            var f = o.GetType().GetField(field, NP);
            if (f != null) f.SetValue(o, value);
        }

        /// <summary>Lab-only refill: BOOST full, Q / missile cooldowns cleared, missile rack full (no effect on battles).</summary>
        private void Refill()
        {
            if (!robot) return;
            SetPrivate(robot, "boost", robot.MaxBoost);
            SetPrivate(robot, "boostLocked", false);
            SetPrivate(robot, "punchCooldownTimer", 0f);
            SetPrivate(robot, "missileCooldownTimer", 0f);
            SetPrivate(robot, "missileAmmo", robot.missileMaxAmmo);
        }

        private void ClearSims()
        {
            if (!robot) return;
            robot.simFire = robot.simShift = robot.simSpace = robot.simPunchHeld = robot.simMissileHeld = robot.simMeleeHeld = false;
            robot.simPunch = robot.simMissile = false;
            robot.simMissilePart = null;
            robot.simMove = Vector2.zero;
        }

        private Vector3 KaijuChest => kaiju ? kaiju.transform.position + Vector3.up * 32f : robotStart + Vector3.forward * 80f;

        private void Face(Vector3 p)
        {
            var to = p - robot.transform.position;
            to.y = 0f;
            if (to.sqrMagnitude > 1f) robot.transform.rotation = Quaternion.LookRotation(to);
        }

        // ------------------------------------------------------------------ effects

        private IEnumerator RunFx(Fx e, bool capture)
        {
            running = e.label;
            lastCaptures.Clear();
            Refill();
            if (e.kaiju && kaiju) kaiju.LabCancel();
            string stamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
            float t0 = Time.time;
            if (capture) Capture(e, stamp, "0_before", 0f);
            yield return null;
            yield return null; // the before shot is written at the end of a frame
            t0 = Time.time;
            // aimed weapons aim through the play camera's centre (as in battle): use the follow camera behind the titan
            // for these runs, facing the kaiju, then give the chosen camera back
            var camBefore = cam;
            bool aimed = e.id == "minigun" || e.id == "cannon";
            if (aimed)
            {
                Face(KaijuChest);
                cam = Cam.Follow;
                if (tpc) { tpc.enabled = true; tpc.SnapToTarget(); }
            }
            StartFx(e);
            bool startShot = false, peakShot = false, endShot = false;
            while (Time.time - t0 < e.dur)
            {
                float t = Time.time - t0;
                UpdateFx(e, t);
                // one screenshot per frame (Unity keeps only the last request of a frame)
                if (capture && !startShot && t >= 0.05f) { startShot = true; Capture(e, stamp, "1_start", t); }
                else if (capture && startShot && !peakShot && t >= e.peak) { peakShot = true; Capture(e, stamp, "2_peak", t); }
                else if (capture && peakShot && !endShot && t >= e.dur - 0.12f) { endShot = true; Capture(e, stamp, "3_end", t); }
                yield return null;
            }
            ClearSims();
            if (aimed) cam = camBefore;
            if (e.id == "smoke" && !hpZeroPreview) SetHp(hpSlider);
            running = "";
            status = e.label + " done" + (capture ? $"  ({lastCaptures.Count} files)" : "");
        }

        private void StartFx(Fx e)
        {
            switch (e.id)
            {
                case "boost": robot.simShift = true; robot.simMove = new Vector2(0f, 1f); break;
                case "qignite": case "qdash": Face(KaijuChest); robot.simPunch = true; robot.simPunchHeld = true; break;
                case "minigun": Face(KaijuChest); robot.simFire = true; break;
                case "cannon": Face(KaijuChest); robot.simFire = true; if (!cannon) status = "no RobotLinkedCannon on the titan"; break;
                case "collapse": CollapseNearestBuilding(); break;
                case "missiles": robot.simMissilePart = KaijuWeakPoints.Part.Body; robot.simMissileHeld = true; break;
                case "melee": Face(KaijuChest); SetPrivate(robot, "meleeBufferTimer", 0.3f); break;
                case "smoke": if (rh) rh.SetHealthForTesting(rh.MaxHealth * 0.25f); if (dmgFx) dmgFx.previewRatio = null; break;
                case "sparks": if (dmgFx) dmgFx.LabBurst(3); break;
                case "claw": kaiju.labClawMode = 2; kaiju.LabStartAttack(KaijuState.ClawWindup); break;
                case "tail": kaiju.LabStartAttack(KaijuState.TailWindup); break;
                case "ram": kaiju.LabStartAttack(KaijuState.RamWindup); break;
                case "beam": kaiju.LabStartAttack(KaijuState.BeamCharge); break;
                case "debris": kaiju.LabStartAttack(KaijuState.ThrowPickup); break;
                case "grab": kaiju.LabStartAttack(KaijuState.GrabWindup); break;
                case "enrage": kaiju.ForceEnrage(); BgmDirector.Forced = BgmDirector.Track.Enraged; break;
            }
        }

        private void UpdateFx(Fx e, float t)
        {
            switch (e.id)
            {
                case "qignite": if (t > 0.42f) robot.simPunchHeld = false; break; // released just before launch: ignition only
                case "qdash": if (t > 1.2f) robot.simPunchHeld = false; break;
                case "sparks": if (dmgFx && Mathf.Repeat(t, 0.3f) < Time.deltaTime) dmgFx.LabBurst(2 + (int)(t * 3f) % 2); break;
            }
        }

        /// <summary>Lab: brings down the section building nearest to the titan (ground floor blast, the city code does the rest).</summary>
        private void CollapseNearestBuilding()
        {
            Building best = null;
            float bd = float.MaxValue;
            foreach (var b in FindObjectsOfType<Building>())
            {
                if (b.Sections.Length == 0 || b.CurrentHealth <= 0f) continue;
                float d = Vector3.Distance(b.transform.position, robot.transform.position);
                if (d > 40f && d < bd) { bd = d; best = b; }
            }
            if (!best) { status = "no section building left (Reload Lab)"; return; }
            collapseFocus = best.transform;
            var p = best.transform.position + Vector3.up * 6f;
            for (int i = 0; i < 4; i++)
                CowMeat.Destruction.DestructionUtility.Explode(p + Random.insideUnitSphere * 8f, 22f, 6000f, 20f, CombatLayers.WorldMask);
            status = "collapse: " + best.name;
        }

        private Transform collapseFocus;

        // ------------------------------------------------------------------ poses

        /// <summary>Holds a pose for inspection (use Freeze / Slow to look at it).</summary>
        public void Pose(string p)
        {
            StopAllCoroutines();
            running = "";
            ClearSims();
            Refill();
            Time.timeScale = 1f;
            switch (p)
            {
                case "idle": break;
                case "minigun": Face(KaijuChest); robot.simFire = true; break;
                case "ground": robot.simShift = true; robot.simMove = new Vector2(1f, 0f); break;
                case "air": StartCoroutine(AirPose()); break;
                case "qignite": Face(KaijuChest); robot.simPunch = true; robot.simPunchHeld = true; StartCoroutine(FreezeAfter(0.35f)); break;
                case "qdash": Face(KaijuChest); robot.simPunch = true; robot.simPunchHeld = true; StartCoroutine(FreezeAfter(0.75f)); break;
                case "qstrike":
                    // put the kaiju in reach so the contact strike fires, freeze on the blow
                    if (kaiju)
                    {
                        var kcc = kaiju.GetComponent<CharacterController>();
                        kcc.enabled = false;
                        kaiju.transform.position = robot.transform.position + robot.transform.forward * 75f;
                        kcc.enabled = true;
                    }
                    Face(KaijuChest); robot.simPunch = true; robot.simPunchHeld = true; StartCoroutine(FreezeAfter(0.8f));
                    break;
                case "hit": if (rig) rig.MeleeHit(robot.transform.position + robot.transform.forward * 40f + Vector3.up * 30f); StartCoroutine(FreezeAfter(0.12f)); break;
                case "death": if (rig) rig.Collapse(); status = "death pose: Reload Lab to stand the titan up again"; break;
            }
            if (p != "death") status = "pose: " + p;
        }

        private IEnumerator AirPose()
        {
            robot.simSpace = true;
            yield return new WaitForSeconds(0.6f);
            robot.simShift = true;
            robot.simMove = new Vector2(0f, 1f);
        }

        private IEnumerator FreezeAfter(float s)
        {
            yield return new WaitForSeconds(s);
            Time.timeScale = 0f;
            status += "  (frozen - Normal to continue)";
        }

        // ------------------------------------------------------------------ camera

        private void UpdateCamera()
        {
            var c = Camera.main;
            if (!c || !robot) return;
            if (collapseFocus && running.StartsWith("Building"))
            {
                // the collapsing building from behind the titan's shoulder
                var fp = collapseFocus.position + Vector3.up * 30f;
                var away = robot.transform.position - collapseFocus.position; away.y = 0f;
                var cpos = robot.transform.position + away.normalized * 70f + Vector3.up * 60f;
                c.transform.SetPositionAndRotation(cpos, Quaternion.LookRotation(fp - cpos));
                return;
            }
            var target = camOnKaiju && kaiju ? kaiju.transform : robot.transform;
            var focus = target.position + Vector3.up * (camOnKaiju ? 32f : 30f);
            var f = target.forward; f.y = 0f; f.Normalize();
            var r = Vector3.Cross(Vector3.up, f);
            float d = camOnKaiju ? 170f : 120f;
            Vector3 cp;
            switch (cam)
            {
                // front / back three-quarter views (30 deg off the axis) so the other fighter never hides the subject
                case Cam.Front: cp = focus + (f * 0.87f + r * 0.5f) * d + Vector3.up * 12f; break;
                case Cam.Back: cp = focus - (f * 0.87f - r * 0.5f) * d + Vector3.up * 22f; break;
                case Cam.Side when !camOnKaiju:
                    // titan close-up from its side (damage smoke / sparks / weapons read at this distance)
                    cp = focus + r * 90f + Vector3.up * 8f - f * 10f;
                    break;
                case Cam.Side:
                    // from the side of the titan-kaiju line, both in frame
                    var a = robot.transform.position; var b = kaiju ? kaiju.transform.position : a + f * 80f;
                    var mid = (a + b) * 0.5f; var ax = b - a; ax.y = 0f;
                    var side = Vector3.Cross(Vector3.up, ax.sqrMagnitude > 1f ? ax.normalized : f);
                    cp = mid + side * Mathf.Max(150f, ax.magnitude * 1.2f) + Vector3.up * 35f;
                    focus = mid + Vector3.up * 28f;
                    break;
                default:
                    if (Input.GetMouseButton(1))
                    {
                        freeYaw += Input.GetAxis("Mouse X") * 4f;
                        freePitch = Mathf.Clamp(freePitch - Input.GetAxis("Mouse Y") * 3f, -5f, 80f);
                    }
                    freeDist = Mathf.Clamp(freeDist * (1f - Input.mouseScrollDelta.y * 0.1f), 40f, 800f);
                    cp = focus + Quaternion.Euler(freePitch, freeYaw, 0f) * Vector3.back * freeDist;
                    break;
            }
            // never inside / behind a building: pull the camera in front of whatever blocks the view
            var toCam = cp - focus;
            const int Solid = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            if (Physics.SphereCast(focus, 3f, toCam.normalized, out var block, toCam.magnitude, Solid, QueryTriggerInteraction.Ignore))
                cp = focus + toCam.normalized * Mathf.Max(25f, block.distance - 4f);
            c.transform.SetPositionAndRotation(cp, Quaternion.LookRotation(focus - cp));
        }

        // ------------------------------------------------------------------ capture

        private string CaptureDir()
        {
            var root = Directory.GetParent(Application.dataPath).FullName; // the project folder (Assets' parent)
            var dir = Path.Combine(root, captureFolder);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private void Capture(Fx e, string stamp, string tag, float t)
        {
            var dir = CaptureDir();
            string baseName = $"{stamp}_{e.id}_{tag}";
            var png = Path.Combine(dir, baseName + ".png");
            hideUiFrame = Time.frameCount;
            ScreenCapture.CaptureScreenshot(png);
            var txt = Path.Combine(dir, baseName + ".txt");
            File.WriteAllText(txt,
                $"effect: {e.label} ({e.id})\nshot: {tag} at +{t:0.00}s of {e.dur:0.00}s (peak {e.peak:0.00}s)\n" +
                $"titan HP: {(rh ? rh.Ratio * 100f : 0f):0.0}%{(hpZeroPreview ? " (0% preview)" : "")}  damage level {(dmgFx ? dmgFx.Level : 0)}\n" +
                $"kaiju: {(kaiju ? kaiju.State.ToString() : "-")} enraged={(kaiju && kaiju.IsEnraged)} HP {(kh ? kh.CurrentHealth : 0f):0}\n" +
                $"camera: {cam}{(camOnKaiju ? " (kaiju)" : "")} pos {Camera.main.transform.position:F0} fov {Camera.main.fieldOfView:0}\n" +
                $"timeScale {Time.timeScale:0.00}  realtime {System.DateTime.Now:HH:mm:ss.fff}  game time {Time.time:0.00}\n" +
                $"bgm: {(BgmDirector.Instance ? BgmDirector.Instance.Current.ToString() : "-")}\n");
            lastCaptures.Add(png);
            lastCaptures.Add(txt);
        }

        // ------------------------------------------------------------------ UI

        private int hideUiFrame = -1;

        private void OnGUI()
        {
            if (Time.frameCount == hideUiFrame) return; // capture frame: clean image without the panel
            if (box == null)
            {
                box = new GUIStyle(GUI.skin.box) { fontSize = 15, alignment = TextAnchor.UpperLeft };
                btn = new GUIStyle(GUI.skin.button) { fontSize = 13, fontStyle = FontStyle.Bold };
                small = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true };
                lbl = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold };
            }
            float s = Mathf.Max(0.7f, Screen.height / 1080f);
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float H = Screen.height / s;
            var r = new Rect(12, 12, 330, H - 24);
            panel = new Rect(r.x * s, r.y * s, r.width * s, r.height * s);
            GUI.Box(r, "VFX & ANIMATION LAB", box);
            float y = r.y + 28, x = r.x + 10, w = r.width - 20;

            // A. HP
            GUI.Label(new Rect(x, y, w, 20), $"TITAN HP  {(rh ? rh.Ratio * 100f : 0f):0}%{(hpZeroPreview ? " (0% preview)" : "")}   level {(dmgFx ? dmgFx.Level : 0)}", lbl); y += 20;
            float ns = GUI.HorizontalSlider(new Rect(x, y + 4, w, 16), hpSlider, 0f, 1f);
            if (Mathf.Abs(ns - hpSlider) > 0.001f) SetHp(ns);
            y += 22;
            float[] presets = { 1f, 0.7f, 0.4f, 0.1f, 0.01f, 0f };
            for (int i = 0; i < presets.Length; i++)
                if (GUI.Button(new Rect(x + i * (w / 6f), y, w / 6f - 3, 24), $"{presets[i] * 100f:0}", btn)) SetHp(presets[i]);
            y += 30;
            noDamage = GUI.Toggle(new Rect(x, y, w * 0.5f, 20), noDamage, " titan takes no damage");
            captureOn = GUI.Toggle(new Rect(x + w * 0.5f, y, w * 0.5f, 20), captureOn, " auto capture");
            y += 24;

            // B. effects (two columns)
            GUI.Label(new Rect(x, y, w, 20), "EFFECTS  (titan | kaiju)", lbl); y += 20;
            float colW = w * 0.5f - 2;
            int ti = 0, ki = 0;
            float yStart = y;
            foreach (var e in Effects)
            {
                float cx = e.kaiju ? x + colW + 4 : x;
                float cy = yStart + (e.kaiju ? ki++ : ti++) * 26;
                GUI.enabled = !Busy;
                if (GUI.Button(new Rect(cx, cy, colW, 24), e.label, btn)) Run(e.id, captureOn);
                GUI.enabled = true;
            }
            y = yStart + Mathf.Max(ti, ki) * 26 + 6;
            if (GUI.Button(new Rect(x, y, colW, 24), "Reset kaiju phase 1", btn) && kaiju) { kaiju.ResetEnrage(); BgmDirector.Forced = null; status = "kaiju back to phase 1"; }
            if (GUI.Button(new Rect(x + colW + 4, y, colW, 24), "Reset positions", btn)) ResetActors();
            y += 30;

            // C. poses + time
            GUI.Label(new Rect(x, y, w, 20), "POSES", lbl); y += 20;
            for (int i = 0; i < Poses.Length; i++)
                if (GUI.Button(new Rect(x + (i % 3) * (w / 3f), y + (i / 3) * 26, w / 3f - 3, 24), Poses[i], btn)) Pose(Poses[i]);
            y += ((Poses.Length + 2) / 3) * 26 + 2;
            if (GUI.Button(new Rect(x, y, w / 3f - 3, 24), "Freeze", btn)) Time.timeScale = 0f;
            if (GUI.Button(new Rect(x + w / 3f, y, w / 3f - 3, 24), "Slow 0.25", btn)) Time.timeScale = 0.25f;
            if (GUI.Button(new Rect(x + 2 * w / 3f, y, w / 3f - 3, 24), "Normal", btn)) { Time.timeScale = 1f; ClearSims(); }
            y += 30;

            // D. camera
            GUI.Label(new Rect(x, y, w, 20), $"CAMERA  {cam}{(camOnKaiju ? " / kaiju" : " / titan")}", lbl); y += 20;
            string[] cams = { "front", "side", "back", "follow", "free" };
            for (int i = 0; i < cams.Length; i++)
                if (GUI.Button(new Rect(x + i * (w / 5f), y, w / 5f - 3, 24), cams[i], btn)) SetCamera(cams[i]);
            y += 26;
            if (GUI.Button(new Rect(x, y, w, 24), camOnKaiju ? "Look at: KAIJU (click: titan)" : "Look at: TITAN (click: kaiju)", btn)) camOnKaiju = !camOnKaiju;
            y += 30;

            // music check
            GUI.Label(new Rect(x, y, w, 20), $"MUSIC  {(BgmDirector.Instance ? BgmDirector.Instance.Current.ToString() : "-")}", lbl); y += 20;
            string[] tracks = { "off", "prologue", "battle", "enraged", "victory", "defeat" };
            for (int i = 0; i < tracks.Length; i++)
                if (GUI.Button(new Rect(x + (i % 3) * (w / 3f), y + (i / 3) * 26, w / 3f - 3, 24), tracks[i], btn))
                    BgmDirector.Forced = (BgmDirector.Track)i;
            y += 56;

            if (GUI.Button(new Rect(x, y, w * 0.5f - 2, 24), uiMode ? "Play [Tab]" : "UI [Tab]", btn)) uiMode = !uiMode;
            if (GUI.Button(new Rect(x + w * 0.5f + 2, y, w * 0.5f - 2, 24), "Reload Lab", btn)) { Time.timeScale = 1f; SceneManager.LoadScene(SceneManager.GetActiveScene().name); }
            y += 30;
            GUI.Label(new Rect(x, y, w, r.yMax - y - 4), (Busy ? "running: " + running + "\n" : "") + status +
                      (lastCaptures.Count > 0 ? "\nlast capture: " + Path.GetFileName(lastCaptures[lastCaptures.Count - 2]) : "") +
                      $"\ncaptures -> {captureFolder}/", small);
            GUI.matrix = m;
        }
    }
}
