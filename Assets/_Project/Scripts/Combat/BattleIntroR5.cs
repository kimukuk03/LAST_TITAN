using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision05 battle entrance (scene C, right after the prologue's single cut). No title text.
    ///   1  Street-level side shot beside where the blue titan's left foot will land. The foot swings in from out of
    ///      frame and plants - ONE step: the walk clip is scrubbed over exactly one left-foot swing (measured phases
    ///      0.06 -> 0.57) while the body advances so the right (support) foot stays planted. Contact: heavy thud, dust,
    ///      lens jolt. A short beat, then (Revision15) the settle: the body carries on over the planted foot, the rear
    ///      foot comes up and the titan stops in the game's standing stance (rig + pose layer on) - no held mid-stride.
    ///   2  The camera travels back and up past the leg, the torso and the head, the kaiju far ahead facing the titan,
    ///      and arrives exactly on the third-person camera's pose (position, rotation, FOV computed by the camera
    ///      itself), so there is no jump when it takes over. Control and the kaiju AI start on that frame.
    /// Space / Esc / Enter: short blend from wherever the shot is into the play camera.
    /// </summary>
    [DefaultExecutionOrder(1000)] // after the Animator and ThirdPersonCamera
    public class BattleIntroR5 : MonoBehaviour
    {
        public float stepTime = 1.35f, holdTime = 0.2f, revealTime = 3.4f;
        [Tooltip("Revision15 settle after the planted step: the body carries on over the planted foot, the rear foot comes " +
                 "up and the titan stops in the game's own standing stance (rig + pose layer on), as the camera rises (s).")]
        public float settleTime = 1.1f;
        [Tooltip("Distance the body carries on during the settle, as a fraction of the step's advance.")]
        [Range(0f, 1f)] public float settleStride = 0.5f;
        private const float N0 = 0.06f, N1 = 0.57f, LockEnd = 0.40f; // walk-cycle phases (measured)
        private Vector3 stepEnd;   // root when the step plants (startPos minus the settle carry)
        private float settleAdv;
        private bool settling;

        private CombatGameManager gm;
        private PlayerRobotController robot;
        private MonoBehaviour rig;
        private Animator anim;
        private CharacterController cc;
        private KaijuController kaiju;
        private ThirdPersonCamera tpc;
        private Camera cam;
        private Transform footL, footR;
        private Vector3 startPos, fwd, right, stepStart, land, groundPos, groundLook;
        private float zR0, rate, advLock;
        private Vector3 tpcPos; private Quaternion tpcRot; private float tpcFov;
        private Vector3 fromPos; private Quaternion fromRot; private float fromFov;
        private int stage; // 0 step, 1 hold, 2 reveal, 3 skip blend, 4 done
        private float t, bars = 1f, shake;
        private static readonly int Loco = Animator.StringToHash("Locomotion");

        public void Begin(CombatGameManager owner)
        {
            gm = owner;
            robot = PlayerRobotController.Instance ? PlayerRobotController.Instance : FindObjectOfType<PlayerRobotController>();
            kaiju = FindObjectOfType<KaijuController>();
            cam = Camera.main;
            tpc = cam ? cam.GetComponent<ThirdPersonCamera>() : null;
            anim = robot ? robot.GetComponentInChildren<Animator>() : null;
            if (!robot || !cam || !anim || !tpc) { Finish(); return; }
            rig = robot.GetComponent<PlayerRobotRig>();
            if (!rig) rig = robot.GetComponentInChildren<PlayerRobotRig>();
            cc = robot.GetComponent<CharacterController>();
            footL = Find(robot.transform, "Foot_L");
            footR = Find(robot.transform, "Foot_R");
            if (!footL || !footR) { Finish(); return; }

            startPos = robot.transform.position;
            var toK = kaiju ? kaiju.transform.position - startPos : robot.transform.forward;
            toK.y = 0f;
            fwd = toK.sqrMagnitude > 1f ? toK.normalized : Vector3.forward;
            right = Vector3.Cross(Vector3.up, fwd);
            if (kaiju) kaiju.transform.rotation = Quaternion.LookRotation(-fwd); // squares up to the titan from the start

            // the robot is posed by this script until the hand-over
            tpc.enabled = false;
            robot.enabled = false;
            if (rig) rig.enabled = false;
            if (cc) cc.enabled = false;
            anim.SetFloat("SignedSpeed", 15f);
            anim.SetFloat("LocoSpeed", 1f);
            anim.SetBool("Grounded", true);
            anim.speed = 0f;
            robot.transform.SetPositionAndRotation(startPos, Quaternion.LookRotation(fwd));

            // one swing of the left foot; the right foot carries the body (root advance = its backward travel)
            zR0 = FootZ(footR, N0);
            advLock = zR0 - FootZ(footR, LockEnd);
            rate = advLock / (LockEnd - N0);
            float advTotal = advLock + rate * (N1 - LockEnd);
            Pose(N1);
            // the camera pose the fight will use (the third-person camera computes it from the final position)
            tpc.SnapToTarget();
            tpcPos = cam.transform.position; tpcRot = cam.transform.rotation; tpcFov = cam.fieldOfView;
            // Revision15: the step plants a little short of startPos; the settle carries the body the rest of the way,
            // so the fight still starts exactly at startPos
            settleAdv = advTotal * settleStride;
            stepEnd = startPos - fwd * settleAdv;
            robot.transform.position = stepEnd;
            Pose(N1);
            land = footL.position; land.y = 0f; // where the step lands

            stepStart = stepEnd - fwd * advTotal;
            robot.transform.position = stepStart;
            Pose(N0);

            // street level on the titan's left, a little ahead of the landing spot: the foot comes in from the side
            // (R15: the lens stays where it was before the settle carry shortened the step - moving it back with the
            // landing spot brought a titan wreck into the top-left of the frame; it now just turns to the foot)
            groundPos = land + fwd * settleAdv - right * 26f + fwd * 7f + Vector3.up * 1.4f;
            // aimed a little ahead of the landing spot: the planted right foot and the lifting left foot start out of
            // frame (behind, to the right), so the left foot enters the shot as it swings forward
            groundLook = land + Vector3.up * 5f + fwd * 8f;
            HideNearProps();
            SetCam(groundPos, groundLook, 50f);
            stage = 0;
            t = 0f;
        }

        private static Transform Find(Transform t, string n)
        {
            if (t.name == n) return t;
            foreach (Transform c in t) { var r = Find(c, n); if (r) return r; }
            return null;
        }

        private void Pose(float n)
        {
            anim.Play(Loco, 0, n);
            anim.Update(0f);
        }

        private float FootZ(Transform foot, float n)
        {
            Pose(n);
            return robot.transform.InverseTransformPoint(foot.position).z;
        }

        private void Update()
        {
            if (stage < 3 && robot && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Return)))
            {
                robot.transform.position = startPos;
                if (!settling) Pose(N1);
                BeginSettle(); // the rig blends the legs / arms into the standing stance during the skip blend
                fromPos = cam.transform.position; fromRot = cam.transform.rotation; fromFov = cam.fieldOfView;
                stage = 3;
                t = 0f;
            }
        }

        private void LateUpdate()
        {
            if (stage >= 4 || !robot) return;
            float dt = Time.deltaTime;
            t += dt;
            shake = Mathf.MoveTowards(shake, 0f, dt * 4f);

            if (stage == 0)
            {
                // the step: slow lift, quicker swing, heavy plant
                float u = Mathf.Clamp01(t / stepTime);
                float ue = u * u * (3f - 2f * u) * 0.35f + u * 0.65f;
                float n = Mathf.Lerp(N0, N1, ue);
                Pose(n);
                float adv = n <= LockEnd ? zR0 - robot.transform.InverseTransformPoint(footR.position).z : advLock + rate * (n - LockEnd);
                robot.transform.position = stepStart + fwd * adv;
                SetCam(groundPos, groundLook, 50f);
                if (u >= 1f) { Plant(); stage = 1; t = 0f; }
            }
            else if (stage == 1)
            {
                Pose(N1);
                SetCam(groundPos, groundLook, 50f);
                if (t >= holdTime) { stage = 2; t = 0f; }
            }
            else if (stage == 2)
            {
                Settle(t);
                float r = Mathf.Clamp01(t / revealTime);
                float e = r * r * (3f - 2f * r);
                // back and up past the leg, the torso and the head; ends on the play camera
                var a = groundPos;
                var b = land - right * 34f - fwd * 10f + Vector3.up * 11f;
                var c = startPos - right * 40f - fwd * 52f + Vector3.up * 44f;
                var d = tpcPos;
                // a -> b -> c -> d, three Catmull-Rom segments (continuous, ends exactly on d)
                float s3 = e * 3f;
                var pos = s3 < 1f ? CatmullRom(a, a, b, c, s3) : s3 < 2f ? CatmullRom(a, b, c, d, s3 - 1f) : CatmullRom(b, c, d, d, Mathf.Min(1f, s3 - 2f));
                var tpcAim = tpcPos + tpcRot * Vector3.forward * 160f;
                Vector3 look;
                if (e < 0.35f) look = Vector3.Lerp(groundLook, startPos + Vector3.up * 14f, e / 0.35f);              // leg
                else if (e < 0.65f) look = Vector3.Lerp(startPos + Vector3.up * 14f, startPos + Vector3.up * 48f, (e - 0.35f) / 0.3f); // body, head
                else look = Vector3.Lerp(startPos + Vector3.up * 48f, tpcAim, Mathf.SmoothStep(0f, 1f, (e - 0.65f) / 0.35f)); // the kaiju ahead
                SetCam(pos, look, Mathf.Lerp(50f, tpcFov, e));
                bars = 1f - Mathf.SmoothStep(0f, 1f, (r - 0.55f) / 0.45f);
                if (r > 0.25f && hidden.Count > 0) { foreach (var hr in hidden) if (hr) hr.enabled = true; hidden.Clear(); }
                if (r >= 1f) { cam.transform.SetPositionAndRotation(tpcPos, tpcRot); cam.fieldOfView = tpcFov; Finish(); }
            }
            else if (stage == 3)
            {
                robot.transform.position = startPos;
                if (Rig) Rig.SetLocomotion(0f, true, false);
                float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / 0.6f));
                cam.transform.SetPositionAndRotation(Vector3.Lerp(fromPos, tpcPos, u), Quaternion.Slerp(fromRot, tpcRot, u));
                cam.fieldOfView = Mathf.Lerp(fromFov, tpcFov, u);
                bars = 1f - u;
                if (u >= 1f) Finish();
            }
        }

        private PlayerRobotRig Rig => rig as PlayerRobotRig;

        /// <summary>
        /// Revision15: from here the titan is driven like in the game (Animator running, PlayerRobotRig + TitanPoseLayer
        /// on), only its root is moved by this script. The walk clip carries on from the planted step and blends to the
        /// idle as the speed drops; the pose layer brings the legs into the fighting stance and the arms to their idle
        /// posture with its own smoothing, so the last frame of the entrance is the gameplay idle itself.
        /// </summary>
        private void BeginSettle()
        {
            if (settling) return;
            settling = true;
            if (anim) anim.speed = 1f;
            if (rig) rig.enabled = true;
        }

        /// <summary>Carry-on and stop: speed falls from the step's pace to zero (smoothstep), ending exactly on startPos.</summary>
        private void Settle(float time)
        {
            BeginSettle();
            float T = Mathf.Max(0.2f, settleTime);
            float u = Mathf.Clamp01(time / T);
            float v0 = 2f * settleAdv / T;                      // area under v0 * (1 - smoothstep) = settleAdv
            float dist = v0 * T * (u - u * u * u + 0.5f * u * u * u * u);
            float v = v0 * (1f - u * u * (3f - 2f * u));
            robot.transform.position = u >= 1f ? startPos : stepEnd + fwd * dist;
            if (Rig) Rig.SetLocomotion(u >= 1f ? 0f : v, true, false);
        }

        /// <summary>The foot meets the street: thud, dust ring, chips, lens jolt (same frame).</summary>
        private void Plant()
        {
            var p = new Vector3(footL.position.x, startPos.y + 0.3f, footL.position.z);
            var dm = Destruction.DebrisManager.Instance;
            if (dm)
            {
                dm.EmitDust(p, 9f, 18);
                dm.EmitChips(p, new Vector3(6f, 1.2f, 6f), 12);
            }
            CombatFX.Play(CombatFX.Sfx.Thump, p, 1f, 0.6f);
            CombatFX.Play(CombatFX.Sfx.Heavy, p, 0.6f, 0.5f);
            ThirdPersonCamera.Shake(0.8f, 0.2f);
            shake = 1.2f;
        }

        private readonly System.Collections.Generic.List<Renderer> hidden = new System.Collections.Generic.List<Renderer>();

        /// <summary>Street furniture right in front of the street-level lens (lamp posts) is hidden for the shot only.</summary>
        private void HideNearProps()
        {
            foreach (var r in FindObjectsOfType<Renderer>())
            {
                if (!r.enabled || r is ParticleSystemRenderer) continue;
                if (r.transform.IsChildOf(robot.transform) || (kaiju && r.transform.IsChildOf(kaiju.transform))) continue;
                var b = r.bounds;
                if (b.size.y > 25f || b.size.x > 25f || b.size.z > 25f) continue; // buildings, roads, wrecks stay
                bool near = b.SqrDistance(groundPos) < 12f * 12f;
                for (float d = 4f; !near && d < 22f; d += 3f)
                    near = b.SqrDistance(Vector3.Lerp(groundPos, land + Vector3.up * 3f, d / Vector3.Distance(groundPos, land))) < 9f;
                if (!near) continue;
                r.enabled = false;
                hidden.Add(r);
            }
        }

        private void Finish()
        {
            foreach (var r in hidden) if (r) r.enabled = true;
            hidden.Clear();
            stage = 4;
            bars = 0f;
            if (robot)
            {
                robot.transform.position = startPos;
                if (cc) cc.enabled = true;
                if (anim) anim.speed = 1f;
                robot.enabled = true;
                if (rig) rig.enabled = true;
            }
            if (tpc) { tpc.enabled = true; tpc.SnapToTarget(); }
            if (gm) gm.BeginBattleFromIntro();
            enabled = false;
        }

        private void SetCam(Vector3 pos, Vector3 look, float fov)
        {
            var rot = Quaternion.LookRotation(look - pos);
            var jolt = new Vector3(Mathf.PerlinNoise(Time.time * 40f, 0.1f) - 0.5f, Mathf.PerlinNoise(0.9f, Time.time * 40f) - 0.5f, 0f) * shake * 0.5f;
            cam.transform.SetPositionAndRotation(pos + rot * jolt, rot);
            cam.fieldOfView = fov;
        }

        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        private void OnGUI()
        {
            if (bars <= 0.001f) return;
            float s = Mathf.Max(0.5f, Screen.height / 1080f);
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float W = Screen.width / s, H = Screen.height / s, h = CinematicBars.Height * bars;
            var o = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, W, h), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, H - h, W, h), Texture2D.whiteTexture);
            GUI.color = o;
            if (stage < 3) CinematicBars.SkipHint(W, H);
            GUI.matrix = m;
        }
    }
}
