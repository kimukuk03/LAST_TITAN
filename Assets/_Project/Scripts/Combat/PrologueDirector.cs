using System.Collections;
using CowMeat.Destruction;
using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// LAST TITAN prologue (~28 s, LastTitan_Prologue scene = the battle city). A plain coroutine of camera cuts over the
    /// existing models / animations / FX - no cutscene framework:
    ///   1  A damaged red titan is struck by the kaiju's claw and falls (death clip, dust, impact).
    ///   2  Low dolly past the destroyed titans at the battle start area (TitanWreck: smoke, sparks, torn-off arm).
    ///   3  The city's defence wall is broken (pre-split wall pieces); the kaiju walks in through the gap, low angle, roars.
    ///   4  The last titan (the player's robot) turns toward it - "LAST TITAN" - fade into the battle.
    /// Space / Esc skips. The battle scene is then loaded with the title skipped (countdown starts at once).
    /// The kaiju / robot here are this scene's own scripted copies (AI and controls disabled), nothing is carried over.
    /// </summary>
    public class PrologueDirector : MonoBehaviour
    {
        [Tooltip("Battle scene loaded at the end / on skip.")]
        public string battleScenePath = "Assets/_Project/Scenes/CombatCity_Revision03.unity";
        public Vector3 wallCenter = new Vector3(0f, 0f, 262f);

        private Camera cam;
        private KaijuController kaiju;
        private KaijuRig krig;
        private PlayerRobotController robot;
        private TitanWreck redTitan;
        private float fade = 1f, fadeTarget = 0f;
        private string caption = "";
        private float captionAlpha, titleAlpha;
        private bool leaving;
        private Vector3 fallPivot;
        private Quaternion fallRot;
        private Vector3 shake;
        private float shakeAmp;
        private GUIStyle capStyle, titleStyle;

        private void Start()
        {
            cam = Camera.main;
            kaiju = FindObjectOfType<KaijuController>();
            krig = kaiju ? kaiju.GetComponent<KaijuRig>() : null;
            robot = FindObjectOfType<PlayerRobotController>();
            // Scripted actors: no AI, no player control, camera driven here.
            if (kaiju) { kaiju.enabled = false; var kcc = kaiju.GetComponent<CharacterController>(); if (kcc) kcc.enabled = false; }
            if (robot) { robot.enabled = false; }
            var tpc = cam ? cam.GetComponent<ThirdPersonCamera>() : null;
            if (tpc) tpc.enabled = false;
            KaijuWeakPointMarkers.Hidden = true; // no gameplay markers in the cinematic
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = false;
            Time.timeScale = 1f;
            StartCoroutine(Run());
        }

        private void Update()
        {
            if (!leaving && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Return)))
                StartCoroutine(Leave(0.35f));
            fade = Mathf.MoveTowards(fade, fadeTarget, Time.deltaTime / 0.45f);
            shakeAmp = Mathf.MoveTowards(shakeAmp, 0f, Time.deltaTime * 3f);
            shake = Random.insideUnitSphere * shakeAmp;
        }

        // ------------------------------------------------------------------ helpers

        private void SetKaijuState(KaijuState s)
        {
            if (kaiju) typeof(KaijuController).GetProperty("State").SetValue(kaiju, s);
        }

        private void Cam(Vector3 pos, Vector3 look, float fov)
        {
            if (!cam) return;
            cam.transform.position = pos + shake;
            cam.transform.rotation = Quaternion.LookRotation(look - pos);
            cam.fieldOfView = fov;
        }

        private IEnumerator Shot(float seconds, System.Func<float, (Vector3 pos, Vector3 look, float fov)> path, System.Action<float> each = null)
        {
            float t = 0f;
            while (t < seconds)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / seconds);
                each?.Invoke(u);
                var c = path(u);
                Cam(c.pos, c.look, c.fov);
                yield return null;
            }
        }

        private IEnumerator Cut(string text)
        {
            fadeTarget = 1f;
            yield return new WaitForSeconds(0.4f);
            caption = text;
            captionAlpha = text.Length > 0 ? 1f : 0f;
            fadeTarget = 0f;
        }

        private void Impact(Vector3 p, float size)
        {
            var dm = DebrisManager.Instance;
            if (dm)
            {
                dm.EmitCollapseCloud(p, new Vector3(size, size * 0.4f, size));
                dm.EmitChunks(new Bounds(p + Vector3.up * 3f, Vector3.one * size), Vector3.up * 8f, 10f, 14);
            }
            CombatFX.Play(CombatFX.Sfx.Thump, p, 1f, 0.7f);
            CombatFX.Play(CombatFX.Sfx.Crash, p, 0.9f, 0.8f);
            shakeAmp = 2.5f;
        }

        // ------------------------------------------------------------------ sequence

        private IEnumerator Run()
        {
            yield return null;
            var k0 = new Vector3(0f, 0f, 175f);

            // 1 -------------------------------------------------- a titan falls
            caption = "THE TITANS FELL ONE BY ONE";
            captionAlpha = 1f;
            fadeTarget = 0f;
            if (kaiju) { kaiju.transform.SetPositionAndRotation(k0, Quaternion.LookRotation(Vector3.back)); SetKaijuState(KaijuState.Idle); }
            redTitan = SpawnTitan(new Vector3(0f, 0f, 128f), Quaternion.LookRotation(Vector3.forward), new Color(0.75f, 0.22f, 0.18f), TitanWreck.Pose.Standing);
            var redAnim = redTitan ? redTitan.GetComponentInChildren<Animator>() : null;
            fallPivot = redTitan ? redTitan.transform.position : Vector3.zero;
            fallRot = redTitan ? redTitan.transform.rotation : Quaternion.identity;
            bool struck = false, landed = false;
            float t1 = 0f;
            // low on the avenue, south of the duel, looking up the street at the titan and the kaiju
            yield return Shot(6.5f, u => (new Vector3(-14f + 6f * u, 3f, 70f + 8f * u), new Vector3(0f, 32f, 150f), 55f), u =>
            {
                t1 = u * 6.5f;
                if (t1 > 0.6f && kaiju && krig && t1 < 0.7f) SetKaijuState(KaijuState.ClawWindup); // claw clip (rig times it)
                if (t1 > 1.2f && t1 < 1.3f) SetKaijuState(KaijuState.Claw);
                if (!struck && t1 > 1.5f)
                {
                    struck = true;
                    var hp = redTitan.transform.position + Vector3.up * 38f;
                    CombatFX.Hit(hp, new Color(1f, 0.4f, 0.15f), 3f, CombatFX.Sfx.Heavy);
                    CombatFX.Sparks(hp, new Color(1f, 0.7f, 0.3f), 40, 50f);
                    shakeAmp = 1.6f;
                    if (redAnim) { redAnim.SetTrigger("HitFront"); }
                }
                if (struck && t1 > 2.0f) SetKaijuState(KaijuState.Idle);
                // Topples over sideways from the heels (procedural, independent of the animator's state machine):
                // slow at first, then gravity takes it; dust and impact when it hits the street.
                if (struck && redTitan)
                {
                    float f = Mathf.Clamp01((t1 - 1.9f) / 1.6f);
                    float ang = 84f * f * f;
                    var tr = redTitan.transform;
                    tr.SetPositionAndRotation(fallPivot, fallRot);
                    // falls sideways across the street (away from the camera's line of sight)
                    tr.RotateAround(fallPivot + fallRot * new Vector3(4f, 0f, 0f), fallRot * Vector3.forward, -ang);
                }
                if (!landed && t1 > 3.5f) { landed = true; Impact(fallPivot + (fallRot * Vector3.right) * 30f, 24f); }
            });

            // 2 -------------------------------------------------- the fallen
            yield return Cut("EVERY TITAN SENT AGAINST IT WAS DESTROYED");
            yield return Shot(6f, u => (Vector3.Lerp(new Vector3(-20f, 4f, -10f), new Vector3(20f, 5f, -100f), u),
                                        Vector3.Lerp(new Vector3(-52f, 8f, -50f), new Vector3(52f, 8f, -70f), Mathf.SmoothStep(0f, 1f, u)), 62f));

            // 3 -------------------------------------------------- the wall is broken, it comes in
            yield return Cut("THE WALL HAS FALLEN");
            var kStart = wallCenter + new Vector3(0f, 0f, 60f);
            var kEnd = wallCenter + new Vector3(0f, 0f, -55f);
            if (kaiju) { kaiju.transform.SetPositionAndRotation(kStart, Quaternion.LookRotation(Vector3.back)); SetKaijuState(KaijuState.Chase); }
            bool roared = false;
            yield return Shot(8f, u => (wallCenter + new Vector3(28f, 2.5f, -95f), (kaiju ? kaiju.transform.position : kEnd) + Vector3.up * 42f, 58f), u =>
            {
                if (!kaiju) return;
                float walk = Mathf.Clamp01(u / 0.72f);
                kaiju.transform.position = Vector3.Lerp(kStart, kEnd, walk);
                if (Random.value < 0.15f && DebrisManager.Instance)
                    DebrisManager.Instance.EmitDust(kaiju.transform.position + new Vector3(Random.Range(-15f, 15f), 1f, 10f), 8f, 3);
                if (walk >= 1f && !roared)
                {
                    roared = true;
                    SetKaijuState(KaijuState.RoarWindup);
                    CombatFX.Play(CombatFX.Sfx.Roar, kaiju.transform.position + Vector3.up * 45f, 1f, 0.75f);
                    shakeAmp = 2f;
                }
                if (krig && roared)
                {
                    float r = Mathf.Clamp01((u - 0.72f) / 0.15f);
                    krig.beamRear = Mathf.Lerp(0f, 0.9f, r);
                    krig.jawOpen = r;
                    krig.spineGlow = r;
                }
            });
            if (krig) { krig.beamRear = 0f; krig.jawOpen = 0f; krig.spineGlow = 0f; }
            SetKaijuState(KaijuState.Idle);

            // 4 -------------------------------------------------- the last titan
            yield return Cut("ONE TITAN REMAINS");
            if (robot)
            {
                var r0 = robot.transform.rotation;
                var toKaiju = kaiju ? kaiju.transform.position - robot.transform.position : Vector3.forward;
                toKaiju.y = 0f;
                var r1 = Quaternion.LookRotation(toKaiju.sqrMagnitude > 1f ? toKaiju : Vector3.forward);
                robot.transform.rotation = r1 * Quaternion.Euler(0f, 150f, 0f); // starts facing away
                var start = robot.transform.rotation;
                var rp = robot.transform.position;
                yield return Shot(6f, u => (rp + Quaternion.LookRotation(toKaiju) * new Vector3(-22f, 3f, -38f), rp + Vector3.up * 40f + toKaiju.normalized * 30f, 60f), u =>
                {
                    robot.transform.rotation = Quaternion.Slerp(start, r1, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u / 0.45f)));
                    titleAlpha = Mathf.Clamp01((u - 0.4f) / 0.2f);
                    captionAlpha = Mathf.Clamp01(1f - u * 3f);
                });
            }
            yield return Leave(0.8f);
        }

        private TitanWreck SpawnTitan(Vector3 pos, Quaternion rot, Color tint, TitanWreck.Pose pose)
        {
            if (!robot) return null;
            var model = robot.transform.Find("Model");
            if (!model) return null;
            var go = Instantiate(model.gameObject, pos, rot);
            go.name = "Prologue_RedTitan";
            var w = go.AddComponent<TitanWreck>();
            w.pose = pose;
            w.tint = tint;
            w.scorch = 0.3f;
            w.hideRightArm = false;
            w.smoke = true;
            w.sparks = true;
            w.ApplyPose();
            return w;
        }

        private void OnDestroy() => KaijuWeakPointMarkers.Hidden = false;

        private IEnumerator Leave(float fadeTime)
        {
            if (leaving) yield break;
            leaving = true;
            fadeTarget = 1f;
            yield return new WaitForSeconds(fadeTime);
            CombatGameManager.EnterBattle(battleScenePath);
        }

        private void OnGUI()
        {
            if (capStyle == null)
            {
                capStyle = new GUIStyle(GUI.skin.label) { fontSize = 30, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 140, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            }
            float s = Mathf.Max(0.5f, Screen.height / 1080f);
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float W = Screen.width / s, H = Screen.height / s;
            var o = GUI.color;
            // letterbox bars
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, W, 90), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, H - 90, W, 90), Texture2D.whiteTexture);
            GUI.color = Color.white; // text colours come from the styles
            if (captionAlpha > 0f && caption.Length > 0)
            {
                capStyle.normal.textColor = new Color(0f, 0f, 0f, 0.7f * captionAlpha);
                GUI.Label(new Rect(2, H - 150, W, 50), caption, capStyle);
                capStyle.normal.textColor = new Color(0.85f, 0.92f, 1f, captionAlpha);
                GUI.Label(new Rect(0, H - 152, W, 50), caption, capStyle);
            }
            if (titleAlpha > 0f)
            {
                titleStyle.normal.textColor = new Color(0f, 0f, 0f, 0.6f * titleAlpha);
                GUI.Label(new Rect(5, H * 0.18f + 5, W, 180), CombatGameManager.GameTitle, titleStyle);
                titleStyle.normal.textColor = new Color(1f, 0.75f, 0.3f, titleAlpha);
                GUI.Label(new Rect(0, H * 0.18f, W, 180), CombatGameManager.GameTitle, titleStyle);
            }
            var hint = new GUIStyle(capStyle) { fontSize = 18, alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Normal };
            hint.normal.textColor = new Color(1f, 1f, 1f, 0.55f);
            GUI.Label(new Rect(0, H - 60, W - 40, 30), "SPACE / ESC  skip", hint);
            if (fade > 0.001f)
            {
                GUI.color = new Color(0f, 0f, 0f, fade);
                GUI.DrawTexture(new Rect(0, 0, W, H), Texture2D.whiteTexture);
            }
            GUI.color = o;
            GUI.matrix = m;
        }
    }
}
