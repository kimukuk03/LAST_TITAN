using System.Collections;
using CowMeat.Destruction;
using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision04 prologue (LastTitan_Prologue_R4): ONE continuous camera move, no cuts.
    ///   - Low angle on the red titan facing the kaiju in front of the broken wall.
    ///   - The kaiju's claw: the impact is the frame its hand bone actually reaches the titan's chest (distance-based,
    ///     the titan stands at claw reach so the hand stops at the armour, not through it): sparks, shock flash, dust.
    ///   - Reaction on the real bones (layered after the Animator): upper torso snaps back along the blow, pelvis tilts,
    ///     legs buckle while the titan staggers back; then the robot's own death clip takes it to the ground; impact
    ///     dust + shake when the pelvis hits the street. (No whole-body spin.)
    ///   - The same camera move then glides past the fallen titan and reveals the other wrecks one by one, ending on
    ///     the kaiju in front of the breached wall (it faces the titans throughout, roars at the end).
    /// Then the battle scene loads and plays the last-titan entrance (BattleIntro) - no countdown. Space / Esc skips.
    /// </summary>
    public class PrologueDirectorR4 : MonoBehaviour
    {
        public string battleScenePath = "Assets/_Project/Scenes/CombatCity_Revision04.unity";
        public Vector3 kaijuPos = new Vector3(10f, 0f, 222f);

        private Camera cam;
        private KaijuController kaiju;
        private KaijuRig krig;
        private Transform handL, handR;
        private GameObject titan;
        private Animator titanAnim;
        private Transform tUpper, tLower, tLegL, tLegR;
        private float hitTime = -1f, fallTime = -1f, landTime = -1f;
        private Vector3 titanStart, titanFwd, staggerOffset;
        private float fade = 1f, fadeTarget = 0f, captionAlpha, shakeAmp;
        private string caption = "";
        private bool leaving;
        private GUIStyle capStyle;

        private void Start()
        {
            cam = Camera.main;
            kaiju = FindObjectOfType<KaijuController>();
            krig = kaiju ? kaiju.GetComponent<KaijuRig>() : null;
            var robot = FindObjectOfType<PlayerRobotController>();
            if (kaiju)
            {
                kaiju.enabled = false;
                var kcc = kaiju.GetComponent<CharacterController>();
                if (kcc) kcc.enabled = false;
                handL = Find(kaiju.transform, "Bip01 L Hand");
                handR = Find(kaiju.transform, "Bip01 R Hand");
            }
            if (robot) robot.enabled = false;
            var tpc = cam ? cam.GetComponent<ThirdPersonCamera>() : null;
            if (tpc) tpc.enabled = false;
            KaijuWeakPointMarkers.Hidden = true;
            Cursor.visible = false;
            Time.timeScale = 1f;
            SpawnActors(robot);
            StartCoroutine(Run());
        }

        private void OnDestroy() => KaijuWeakPointMarkers.Hidden = false;

        private static Transform Find(Transform t, string n)
        {
            if (t.name == n) return t;
            foreach (Transform c in t) { var r = Find(c, n); if (r) return r; }
            return null;
        }

        private void SetKaijuState(KaijuState s)
        {
            if (kaiju) typeof(KaijuController).GetProperty("State").SetValue(kaiju, s);
        }

        // ------------------------------------------------------------------ actors

        private void SpawnActors(PlayerRobotController robot)
        {
            if (kaiju) kaiju.transform.SetPositionAndRotation(kaijuPos, Quaternion.LookRotation(Vector3.back));
            var model = robot ? robot.transform.Find("Model") : null;
            if (!model) return;
            // red titan at the claw's reach (+ its chest half-depth): the hand stops at the armour
            float reach = kaiju ? kaiju.clawReach + 7f : 33f;
            titanStart = kaijuPos + Vector3.back * reach;
            titanFwd = Vector3.forward;
            titan = Instantiate(model.gameObject, titanStart, Quaternion.LookRotation(titanFwd));
            titan.name = "Prologue_RedTitan";
            var w = titan.AddComponent<TitanWreck>();
            w.pose = TitanWreck.Pose.Standing; w.tint = new Color(0.78f, 0.22f, 0.18f); w.scorch = 0.3f; w.smoke = true; w.sparks = true;
            w.ApplyPose();
            titanAnim = titan.GetComponentInChildren<Animator>();
            if (titanAnim) { titanAnim.applyRootMotion = false; titanAnim.SetBool("Grounded", true); }
            tUpper = Find(titan.transform, "UpperTorso");
            tLower = Find(titan.transform, "LowerTorso");
            tLegL = Find(titan.transform, "UpperLeg_L");
            tLegR = Find(titan.transform, "UpperLeg_R");

            // the earlier fallen: revealed one by one by the camera move (scene decoration, no physics)
            Wreck(model, new Vector3(34f, 0f, 196f), 200f, TitanWreck.Pose.Leaning, new Color(0.55f, 0.55f, 0.6f), true, false);
            Wreck(model, new Vector3(-36f, 0f, 205f), 120f, TitanWreck.Pose.Fallen, new Color(0.35f, 0.55f, 0.3f), false, true);
            Wreck(model, new Vector3(28f, 0f, 238f), -40f, TitanWreck.Pose.Fallen, new Color(0.85f, 0.55f, 0.2f), true, false);
            Wreck(model, new Vector3(-31f, 0f, 178f), 75f, TitanWreck.Pose.ArmOnly, new Color(0.35f, 0.55f, 0.3f), false, false);
        }

        private static void Wreck(Transform model, Vector3 pos, float yaw, TitanWreck.Pose pose, Color tint, bool hideL, bool hideR)
        {
            var go = Instantiate(model.gameObject, pos, Quaternion.Euler(0f, yaw, 0f));
            var w = go.AddComponent<TitanWreck>();
            w.pose = pose; w.tint = tint; w.hideLeftArm = hideL; w.hideRightArm = hideR; w.scorch = 0.45f;
            w.ApplyPose();
        }

        // ------------------------------------------------------------------ sequence

        private IEnumerator Run()
        {
            yield return null;
            fadeTarget = 0f;
            caption = "THE TITANS FELL ONE BY ONE";
            captionAlpha = 1f;
            float t = 0f, total = 19f;
            bool clawStarted = false, roared = false;
            while (t < total)
            {
                t += Time.deltaTime;

                // kaiju claw: windup at 1.4 s (the rig times the clip's hit frame to the end of the windup)
                if (!clawStarted && t > 1.4f) { clawStarted = true; SetKaijuState(KaijuState.ClawWindup); }
                if (clawStarted && hitTime < 0f) CheckClawContact(t);
                if (hitTime > 0f && t - hitTime > 0.5f && kaiju && kaiju.State != KaijuState.Idle && !roared) SetKaijuState(KaijuState.Idle);
                if (hitTime > 0f && fallTime < 0f && t - hitTime > 1.25f) BeginFall(t);
                if (fallTime > 0f && landTime < 0f) CheckLanding(t);

                if (t > 7.5f && captionAlpha > 0f && caption.StartsWith("THE TITANS")) { caption = "EVERY TITAN SENT AGAINST IT WAS DESTROYED"; }
                if (t > 13.5f && caption.StartsWith("EVERY")) caption = "THE WALL HAS FALLEN";
                if (!roared && t > 15.5f)
                {
                    roared = true;
                    SetKaijuState(KaijuState.RoarWindup);
                    if (kaiju) CombatFX.Play(CombatFX.Sfx.Roar, kaiju.transform.position + Vector3.up * 45f, 1f, 0.75f);
                    shakeAmp = Mathf.Max(shakeAmp, 1.8f);
                }
                if (krig)
                {
                    float r = roared ? Mathf.Clamp01((t - 15.5f) / 0.6f) : 0f;
                    krig.beamRear = 0.9f * r; krig.jawOpen = r; krig.spineGlow = r;
                }
                CameraMove(t);
                if (t > total - 0.6f) fadeTarget = 1f;
                yield return null;
            }
            Leave();
        }

        /// <summary>Impact = the frame a kaiju hand reaches the titan's chest (fallback: shortly after the windup).</summary>
        private void CheckClawContact(float t)
        {
            if (!titan) return;
            var chest = tUpper ? tUpper.position : titan.transform.position + Vector3.up * 30f;
            float d = float.MaxValue;
            Vector3 contact = chest;
            foreach (var h in new[] { handL, handR })
            {
                if (!h) continue;
                float dh = Vector3.Distance(h.position, chest);
                if (dh < d) { d = dh; contact = h.position; }
            }
            bool late = kaiju && t > 1.4f + kaiju.clawWindup + 0.35f;
            if (d > 14f && !late) return;
            hitTime = t;
            SetKaijuState(KaijuState.Claw);
            var dir = (chest - contact); dir.y = 0f;
            staggerOffset = (dir.sqrMagnitude > 0.1f ? dir.normalized : Vector3.back) ;
            var p = Vector3.Lerp(contact, chest, 0.5f);
            CombatFX.Hit(p, new Color(1f, 0.45f, 0.15f), 3.2f, CombatFX.Sfx.Heavy);
            CombatFX.Flash(p, new Color(1f, 0.75f, 0.45f), 14f, 90f, 0.15f);
            CombatFX.Sparks(p, new Color(1f, 0.75f, 0.35f), 60, 60f);
            var dm = DebrisManager.Instance;
            if (dm) { dm.EmitCloud(titan.transform.position + Vector3.up * 2f, 10f, 4, 8f); dm.EmitDust(p, 6f, 10); }
            KaijuShockwave.ShakeAt(p, 1.5f, 0.3f);
            shakeAmp = 2.2f;
            if (titanAnim) titanAnim.SetTrigger("HitFront");
        }

        private void BeginFall(float t)
        {
            fallTime = t;
            if (titanAnim) { titanAnim.SetBool("Grounded", true); titanAnim.SetBool("Dead", true); }
        }

        private void CheckLanding(float t)
        {
            float pelvis = tLower ? tLower.position.y : 0f;
            if (pelvis < 9f || t - fallTime > 2.6f)
            {
                landTime = t;
                var p = tLower ? new Vector3(tLower.position.x, 0.5f, tLower.position.z) : titan.transform.position;
                var dm = DebrisManager.Instance;
                if (dm)
                {
                    dm.EmitCollapseCloud(p, new Vector3(20f, 8f, 20f));
                    dm.EmitChunks(new Bounds(p + Vector3.up * 2f, Vector3.one * 14f), Vector3.up * 8f, 10f, 16);
                }
                CombatFX.Play(CombatFX.Sfx.Thump, p, 1f, 0.7f);
                CombatFX.Play(CombatFX.Sfx.Crash, p, 0.9f, 0.8f);
                KaijuShockwave.ShakeAt(p, 2f, 0.4f);
                shakeAmp = 2.6f;
            }
        }

        /// <summary>Bone reaction on top of the animation: blow snaps the torso back, pelvis tilts, legs buckle; the
        /// titan staggers back a few metres before the death clip takes over.</summary>
        private void LateUpdate()
        {
            if (!titan || hitTime < 0f) return;
            float k = ReactionClock();
            if (k < 0f) return;
            float snap = Mathf.Exp(-k * 4f) * Mathf.Clamp01(k / 0.08f);   // sharp peak right after the hit
            float hold = Mathf.Clamp01(k / 0.3f) * Mathf.Clamp01((1.6f - k) / 0.5f); // stays bent while staggering
            var right = titan.transform.right;
            if (tUpper) tUpper.rotation = Quaternion.AngleAxis(-(32f * snap + 14f * hold), right) * tUpper.rotation;
            if (tLower) tLower.rotation = Quaternion.AngleAxis(-(10f * snap + 6f * hold), right) * Quaternion.AngleAxis(6f * Mathf.Sin(k * 9f) * hold, titan.transform.forward) * tLower.rotation;
            // legs buckle alternately (stumbling back)
            if (tLegL) tLegL.rotation = Quaternion.AngleAxis(14f * hold * Mathf.Max(0f, Mathf.Sin(k * 7f)), right) * tLegL.rotation;
            if (tLegR) tLegR.rotation = Quaternion.AngleAxis(14f * hold * Mathf.Max(0f, -Mathf.Sin(k * 7f)), right) * tLegR.rotation;
            // stagger back along the blow before the fall (ease-out, ~9 m)
            float back = 9f * (1f - Mathf.Exp(-k * 2.2f));
            titan.transform.position = titanStart + staggerOffset * back;
        }

        private float clockStart = -1f;
        private float ReactionClock()
        {
            if (clockStart < 0f) clockStart = Time.time;
            return Time.time - clockStart;
        }

        // ------------------------------------------------------------------ the one-take camera

        private static readonly float[] Keys = { 0f, 2.2f, 5.5f, 8.5f, 11.5f, 14.5f, 19f };
        private static readonly Vector3[] Pos =
        {
            // low on the west side of the avenue, well clear of where the red titan falls (it stands at x = +10)
            new Vector3(-17f, 3f, 104f), new Vector3(-16f, 3.5f, 112f), new Vector3(-17f, 4.5f, 124f), new Vector3(-19f, 6f, 150f),
            new Vector3(-17f, 9f, 168f), new Vector3(-16f, 12f, 150f), new Vector3(-14f, 14f, 132f), // rises over the fallen titan: kaiju + wall beyond
        };

        private void CameraMove(float t)
        {
            if (!cam) return;
            int i = 0;
            while (i < Keys.Length - 2 && t > Keys[i + 1]) i++;
            float u = Mathf.Clamp01((t - Keys[i]) / (Keys[i + 1] - Keys[i]));
            u = u * u * (3f - 2f * u);
            var p0 = Pos[Mathf.Max(0, i - 1)]; var p1 = Pos[i]; var p2 = Pos[i + 1]; var p3 = Pos[Mathf.Min(Pos.Length - 1, i + 2)];
            var pos = CatmullRom(p0, p1, p2, p3, u);

            // what the lens follows along the move
            var titanTorso = tUpper ? tUpper.position : titanStart + Vector3.up * 30f;
            var duel = (titanStart + kaijuPos) * 0.5f + Vector3.up * 34f;
            var kaijuHead = kaijuPos + Vector3.up * 38f;
            Vector3 look;
            if (t < 2.2f) look = duel;
            else if (t < 5.5f) look = Vector3.Lerp(duel, titanTorso, Mathf.SmoothStep(0f, 1f, (t - 2.2f) / 1.2f));
            else if (t < 8.5f) look = Vector3.Lerp(titanTorso, new Vector3(-31f, 3f, 178f), Mathf.SmoothStep(0f, 1f, (t - 5.5f) / 3f));     // torn arm
            else if (t < 11.5f) look = Vector3.Lerp(new Vector3(-31f, 3f, 178f), new Vector3(-36f, 8f, 205f), Mathf.SmoothStep(0f, 1f, (t - 8.5f) / 3f)); // fallen green
            else if (t < 14.5f) look = Vector3.Lerp(new Vector3(-36f, 8f, 205f), new Vector3(34f, 20f, 196f), Mathf.SmoothStep(0f, 1f, (t - 11.5f) / 3f)); // leaning grey
            else look = Vector3.Lerp(new Vector3(34f, 20f, 196f), kaijuHead, Mathf.SmoothStep(0f, 1f, (t - 14.5f) / 2f));               // kaiju + wall

            shakeAmp = Mathf.MoveTowards(shakeAmp, 0f, Time.deltaTime * 3f);
            var sh = Random.insideUnitSphere * shakeAmp * 0.35f;
            cam.transform.SetPositionAndRotation(pos + sh, Quaternion.LookRotation(look - pos));
            cam.fieldOfView = 58f;
        }

        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        // ------------------------------------------------------------------ exit / UI

        private void Update()
        {
            fade = Mathf.MoveTowards(fade, fadeTarget, Time.deltaTime / 0.45f);
            if (!leaving && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Return))) Leave();
        }

        private void Leave()
        {
            if (leaving) return;
            leaving = true;
            fadeTarget = 1f;
            StopAllCoroutines();
            StartCoroutine(LoadAfter(0.35f));
        }

        private IEnumerator LoadAfter(float s)
        {
            yield return new WaitForSeconds(s);
            CombatGameManager.EnterBattle(battleScenePath);
        }

        private void OnGUI()
        {
            if (capStyle == null) capStyle = new GUIStyle(GUI.skin.label) { fontSize = 30, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            float s = Mathf.Max(0.5f, Screen.height / 1080f);
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float W = Screen.width / s, H = Screen.height / s;
            var o = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, W, 90), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, H - 90, W, 90), Texture2D.whiteTexture);
            GUI.color = Color.white;
            if (captionAlpha > 0f && caption.Length > 0)
            {
                capStyle.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
                GUI.Label(new Rect(2, H - 150, W, 50), caption, capStyle);
                capStyle.normal.textColor = new Color(0.85f, 0.92f, 1f, 1f);
                GUI.Label(new Rect(0, H - 152, W, 50), caption, capStyle);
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
