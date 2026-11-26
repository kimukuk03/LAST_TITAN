using System.Collections;
using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Last-titan entrance at the start of the battle scene (after the prologue; replaces the old 3-s countdown).
    /// Runs in the real battle scene with the real robot / kaiju, so it ends exactly on the play camera:
    ///   1  Ground-level low angle; the robot walks into frame (scripted walk = real walk clip) and stamps down -
    ///      dust and a small ground jolt at each footfall.
    ///   2  The camera pulls back and up: legs, torso, head; the kaiju far ahead, facing the titan. "LAST TITAN".
    ///   3  Blend from the cinematic pose into the third-person camera; when it has settled, control and the kaiju AI
    ///      start together (CombatGameManager.BeginBattleFromIntro). Space / Esc / Enter: quick blend and start.
    /// During it the kaiju only turns to face the robot (InputBlocked: no attack is chosen).
    /// </summary>
    [DefaultExecutionOrder(1000)] // after ThirdPersonCamera.LateUpdate: the blend reads its pose
    public class BattleIntro : MonoBehaviour
    {
        public float walkIn = 26f, walkSpeed = 9f;

        private CombatGameManager gm;
        private PlayerRobotController robot;
        private KaijuController kaiju;
        private ThirdPersonCamera tpc;
        private Camera cam;
        private Vector3 startPos, fwd, right;
        private Transform footL, footR;
        private float prevL, prevR, velL, velR, lastStep;
        private bool blending, skipped, done;
        private Vector3 blendFromPos;
        private Quaternion blendFromRot;
        private float blendFromFov, blendT, blendTime = 1.2f;
        private float titleAlpha;
        private GUIStyle titleStyle;

        public void Begin(CombatGameManager owner)
        {
            gm = owner;
            robot = PlayerRobotController.Instance ? PlayerRobotController.Instance : FindObjectOfType<PlayerRobotController>();
            kaiju = FindObjectOfType<KaijuController>();
            cam = Camera.main;
            tpc = cam ? cam.GetComponent<ThirdPersonCamera>() : null;
            if (!robot || !cam) { Finish(); return; }
            StartCoroutine(Run());
        }

        private static Transform Find(Transform t, string n)
        {
            if (t.name == n) return t;
            foreach (Transform c in t) { var r = Find(c, n); if (r) return r; }
            return null;
        }

        private IEnumerator Run()
        {
            startPos = robot.transform.position;
            var toK = kaiju ? kaiju.transform.position - startPos : robot.transform.forward;
            toK.y = 0f;
            fwd = toK.sqrMagnitude > 1f ? toK.normalized : Vector3.forward;
            right = Vector3.Cross(Vector3.up, fwd);
            footL = Find(robot.transform, "Foot_L");
            footR = Find(robot.transform, "Foot_R");
            if (tpc) tpc.enabled = false;

            // robot starts out of frame behind its start point and walks in
            var cc = robot.GetComponent<CharacterController>();
            if (cc) cc.enabled = false;
            robot.transform.SetPositionAndRotation(startPos - fwd * walkIn, Quaternion.LookRotation(fwd));
            if (cc) cc.enabled = true;
            if (footL) prevL = footL.position.y;
            if (footR) prevR = footR.position.y;

            // 1 -- ground level, beside where the last steps land; the foot enters from the left of the frame
            var groundCam = startPos + right * 13f + fwd * 4f + Vector3.up * 1.1f;
            var groundLook = startPos - fwd * 3f + Vector3.up * 3.5f;
            float t = 0f;
            robot.ScriptedMove = fwd * walkSpeed;
            while (!skipped)
            {
                t += Time.deltaTime;
                float left = Vector3.Dot(startPos - robot.transform.position, fwd);
                if (left <= 0.5f) { robot.ScriptedMove = Vector3.zero; if (t > 1f) break; }
                else robot.ScriptedMove = fwd * walkSpeed * Mathf.Clamp01(left / 4f + 0.35f);
                SetCam(groundCam, groundLook, 62f);
                FaceKaiju();
                Footfalls();
                if (t > 7f) break; // safety
                yield return null;
            }
            robot.ScriptedMove = Vector3.zero;

            // 2 -- pull back and up: legs, body, head; the kaiju far ahead facing it
            var endPos = startPos - fwd * 34f + right * 16f + Vector3.up * 18f;
            float pull = 0f;
            while (!skipped && pull < 4.2f)
            {
                pull += Time.deltaTime;
                float u = Mathf.SmoothStep(0f, 1f, pull / 4.2f);
                var p = Vector3.Lerp(groundCam, endPos, u);
                var look = Vector3.Lerp(groundLook, startPos + Vector3.up * 34f + fwd * 60f, u);
                SetCam(p, look, Mathf.Lerp(62f, 58f, u));
                titleAlpha = Mathf.Clamp01((pull - 1.4f) / 0.4f) * Mathf.Clamp01((3.9f - pull) / 0.4f);
                FaceKaiju();
                Footfalls();
                yield return null;
            }
            titleAlpha = 0f;

            // 3 -- blend into the play camera, then the fight starts
            BeginBlend(skipped ? 0.6f : 1.2f);
        }

        private void Update()
        {
            if (!done && !skipped && !blending && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Return)))
            {
                skipped = true;
                StopAllCoroutines();
                robot.ScriptedMove = Vector3.zero;
                var cc = robot.GetComponent<CharacterController>();
                if (cc) cc.enabled = false;
                robot.transform.SetPositionAndRotation(startPos, Quaternion.LookRotation(fwd));
                if (cc) cc.enabled = true;
                titleAlpha = 0f;
                BeginBlend(0.6f);
            }
        }

        private void BeginBlend(float time)
        {
            blending = true;
            blendT = 0f;
            blendTime = time;
            blendFromPos = cam.transform.position;
            blendFromRot = cam.transform.rotation;
            blendFromFov = cam.fieldOfView;
            if (tpc) { tpc.enabled = true; tpc.SnapToTarget(); }
        }

        private void LateUpdate()
        {
            if (!blending || done) return;
            // ThirdPersonCamera has placed the camera this frame (it runs first): ease from the cinematic pose into it.
            blendT += Time.deltaTime;
            float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(blendT / blendTime));
            var tp = cam.transform.position;
            var tr = cam.transform.rotation;
            float tf = cam.fieldOfView;
            cam.transform.SetPositionAndRotation(Vector3.Lerp(blendFromPos, tp, u), Quaternion.Slerp(blendFromRot, tr, u));
            cam.fieldOfView = Mathf.Lerp(blendFromFov, tf, u);
            FaceKaiju();
            if (blendT >= blendTime) Finish();
        }

        private void Finish()
        {
            done = true;
            blending = false;
            if (robot) robot.ScriptedMove = Vector3.zero;
            if (tpc) tpc.enabled = true;
            if (gm) gm.BeginBattleFromIntro();
            enabled = false;
        }

        private void SetCam(Vector3 pos, Vector3 look, float fov)
        {
            cam.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(look - pos));
            cam.fieldOfView = fov;
        }

        /// <summary>The kaiju squares up to the titan (it does not attack during the entrance).</summary>
        private void FaceKaiju()
        {
            if (!kaiju || !robot) return;
            var d = robot.transform.position - kaiju.transform.position;
            d.y = 0f;
            if (d.sqrMagnitude > 1f)
                kaiju.transform.rotation = Quaternion.RotateTowards(kaiju.transform.rotation, Quaternion.LookRotation(d), 40f * Time.deltaTime);
        }

        /// <summary>A foot coming down and stopping near the street: dust ring, a thud and a small jolt.</summary>
        private void Footfalls()
        {
            Step(footL, ref prevL, ref velL);
            Step(footR, ref prevR, ref velR);
        }

        private void Step(Transform foot, ref float prev, ref float vel)
        {
            if (!foot) return;
            float y = foot.position.y;
            float v = (y - prev) / Mathf.Max(1e-4f, Time.deltaTime);
            bool landed = vel < -2f && v > -0.5f && y - robot.transform.position.y < 4.5f;
            prev = y;
            vel = v;
            if (!landed || Time.time - lastStep < 0.25f) return;
            lastStep = Time.time;
            var p = new Vector3(foot.position.x, robot.transform.position.y + 0.3f, foot.position.z);
            var dm = Destruction.DebrisManager.Instance;
            if (dm) { dm.EmitDust(p, 5f, 10); dm.EmitChips(p, new Vector3(4f, 0.5f, 4f), 6); }
            CombatFX.Play(CombatFX.Sfx.Thump, p, 0.9f, Random.Range(0.85f, 1f));
            ThirdPersonCamera.Shake(0.5f, 0.15f);
            var c = cam.transform.position;
            cam.transform.position = c + Vector3.up * 0.25f; // ground jolt at the lens
        }

        private void OnGUI()
        {
            if (titleAlpha <= 0f) return;
            if (titleStyle == null) titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 120, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            float s = Mathf.Max(0.5f, Screen.height / 1080f);
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float W = Screen.width / s, H = Screen.height / s;
            titleStyle.normal.textColor = new Color(0f, 0f, 0f, 0.6f * titleAlpha);
            GUI.Label(new Rect(5, H * 0.16f + 5, W, 170), CombatGameManager.GameTitle, titleStyle);
            titleStyle.normal.textColor = new Color(1f, 0.75f, 0.3f, titleAlpha);
            GUI.Label(new Rect(0, H * 0.16f, W, 170), CombatGameManager.GameTitle, titleStyle);
            GUI.matrix = m;
        }
    }
}
