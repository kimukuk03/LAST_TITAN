using System.Collections;
using CowMeat.Destruction;
using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision05 prologue (LastTitan_Prologue_R5). Scenes A + B are ONE camera move; the only cut is the scene change to
    /// the battle scene, where BattleIntroR5 plays the blue titan's single step (scene C). No captions, no title.
    ///
    /// A  The kaiju's plain claw (attack1). That clip lunges the pelvis ~54 m forward; here the pelvis is pinned (small
    ///    dead zone) so it is one arm swing from where the kaiju stands. Measured with the pin: the right hand sweeps
    ///    across the front at 25-33 m height and ends on the kaiju's right. The red titan stands so that its nearest
    ///    shoulder is at the end of that sweep: the hand meets the armour while it is slowing down (no deep pass).
    ///    Contact = the frame the hand bone is closest to that shoulder: clang, sparks, hit-stop, and the reaction starts
    ///    on the same frame - torso twists ~22 deg with the blow, a leg is shoved back, then the robot's own death clip
    ///    folds knees and pelvis; the stance pivots on its feet so the body lands on its side, away from the kaiju's
    ///    path. Landing: dust + small chunks, then it lies still.
    /// B  The kaiju walks on (its own heading, walk clip, footfall dust). The camera starts at street level, travels
    ///    the same way and climbs to a high angle that ends on the kaiju with the wrecks of the earlier titans strewn
    ///    along the avenue behind it.
    /// Space / Esc / Enter skip (short fade). The natural end is a hard cut.
    /// </summary>
    [DefaultExecutionOrder(500)]
    public class PrologueDirectorR5 : MonoBehaviour
    {
        public string battleScenePath = "Assets/_Project/Scenes/Main/CombatCity.unity";
        [Tooltip("Kaiju start (Revision15: x 20 -> 10, nearer the avenue centre so its walk never cuts the east-side blocks).")]
        public Vector3 kaijuPos = new Vector3(10f, 0f, 215f);
        [Tooltip("End of the pinned claw sweep (kaiju local space, measured): where the red titan's shoulder is placed.")]
        public Vector3 sweepEndLocal = new Vector3(25f, 31f, 17f);
        public float walkSpeed = 4.5f;
        public float duration = 14.5f;
        [Tooltip("Revision15: how much the red titan's fall follows the avenue (the kaiju's heading) instead of the blow (0..1). " +
                 "High = it goes down along the street, clear of the west-side blocks and of the kaiju's path.")]
        [Range(0f, 1f)] public float fallAlongAvenue = 0.95f;
        [Tooltip("Revision15: instant body tip away from the blow on the impact frame (deg), handed over to the death clip.")]
        public float impactLean = 9f;

        /// <summary>The camera keys were authored for the kaiju at x = 20; they follow its start so the framing is kept.</summary>
        private float CamDX => kaijuPos.x - 20f;

        private Camera cam;
        private KaijuController kaiju;
        private KaijuRig krig;
        private Animator kAnim;
        private Transform kModel, kPelvis, handL, handR, kFootL, kFootR;
        private GameObject titan;
        private Animator titanAnim;
        private Transform tUpper, tLower, tLegL, tLegR, tFootL, tFootR, tShoulder;
        private float t, hitTime = -1f, landTime = -1f, walkStart = -1f, hitStopUntil = -1f;
        private Vector3 blowDir = Vector3.left, contactPoint, pivot, titanBack;
        private Quaternion titanRot0;
        private Vector3 titanPos0;
        private float twistSign = 1f, fallYaw, prevHandDist = float.MaxValue;
        private Transform strikeHand;
        private float kSpeed;
        private float fade = 0f, fadeTarget = 0f, shakeAmp;
        private bool leaving;
        private bool clawLive; // claw state on, no hit yet: contact is tested in LateUpdate (after the Animator posed the hand)
        private float prevFootL, prevFootR, velFootL, velFootR, lastKStep;

        /// <summary>
        /// Final polish: the prologue scene has no WeatherDirector, so it ran on the raw default skybox (clear blue sky,
        /// sun 1.25, light-blue ambient, thin fog) while the battle it cuts into is overcast. The battle's own director is
        /// added here (same overcast look, cloud dome, fog, ambient, sun) - before the first frame, prologue only.
        /// </summary>
        private void Awake()
        {
            // checked on this object only: entered from the title, the battle scene's director may still be alive here
            if (!GetComponent<WeatherDirector>()) gameObject.AddComponent<WeatherDirector>();
        }

        private void Start()
        {
            cam = Camera.main;
            kaiju = FindObjectOfType<KaijuController>();
            var robot = FindObjectOfType<PlayerRobotController>();
            if (kaiju)
            {
                kaiju.enabled = false;
                var kcc = kaiju.GetComponent<CharacterController>();
                if (kcc) kcc.enabled = false;
                var lunge = kaiju.GetComponent<KaijuLungeSync>();
                if (lunge) lunge.enabled = false; // the pin below keeps the body in place instead
                krig = kaiju.GetComponent<KaijuRig>();
                kAnim = kaiju.GetComponentInChildren<Animator>();
                kModel = kAnim ? kAnim.transform : null;
                kPelvis = Find(kaiju.transform, "Bip01 Pelvis");
                handL = Find(kaiju.transform, "Bip01 L Hand");
                handR = Find(kaiju.transform, "Bip01 R Hand");
                kFootL = Find(kaiju.transform, "Bip01 L Foot");
                kFootR = Find(kaiju.transform, "Bip01 R Foot");
            }
            if (robot) robot.enabled = false;
            var tpc = cam ? cam.GetComponent<ThirdPersonCamera>() : null;
            if (tpc) tpc.enabled = false;
            KaijuWeakPointMarkers.Hidden = true;
            Cursor.visible = false;
            Time.timeScale = 1f;
            SpawnActors(robot);
            if (kFootL) prevFootL = kFootL.position.y;
            if (kFootR) prevFootR = kFootR.position.y;
            CameraMove(0f);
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

            // red titan, facing the kaiju, its nearest shoulder at the end of the claw sweep
            var kT = kaiju ? kaiju.transform : transform;
            var contact = kT.TransformPoint(sweepEndLocal);
            var guess = kT.TransformPoint(new Vector3(sweepEndLocal.x + 8f, 0f, sweepEndLocal.z + 4f));
            guess.y = 0f;
            var face = kaijuPos - guess; face.y = 0f;
            titan = Instantiate(model.gameObject, guess, Quaternion.LookRotation(face.normalized));
            titan.name = "Prologue_RedTitan";
            var w = titan.AddComponent<TitanWreck>();
            w.pose = TitanWreck.Pose.Standing; w.tint = new Color(0.78f, 0.22f, 0.18f); w.scorch = 0.3f; w.smoke = true; w.sparks = true;
            w.ApplyPose();
            titanAnim = titan.GetComponentInChildren<Animator>();
            if (titanAnim) { titanAnim.applyRootMotion = false; titanAnim.SetBool("Grounded", true); titanAnim.Update(0f); }
            tUpper = Find(titan.transform, "UpperTorso");
            tLower = Find(titan.transform, "LowerTorso");
            tLegL = Find(titan.transform, "UpperLeg_L");
            tLegR = Find(titan.transform, "UpperLeg_R");
            tFootL = Find(titan.transform, "Foot_L");
            tFootR = Find(titan.transform, "Foot_R");
            var sL = Find(titan.transform, "Shoulder_L");
            var sR = Find(titan.transform, "Shoulder_R");
            if (sL && sR) tShoulder = Vector3.Distance(sL.position, contact) < Vector3.Distance(sR.position, contact) ? sL : sR;
            else tShoulder = tUpper;
            if (tShoulder)
            {
                // move the titan so that shoulder sits just beyond the sweep end (the hand stops at the armour)
                var d = contact - tShoulder.position; d.y = 0f;
                var outward = kT.right; // the sweep travels toward the kaiju's right
                titan.transform.position += d + outward * 2.5f;
            }
            titanPos0 = titan.transform.position;
            titanRot0 = titan.transform.rotation;
            titanBack = -titan.transform.forward;

            // the titans that fell before, strewn along the avenue the kaiju came down (prologue decoration only)
            // (west half of the avenue: the kaiju walks down the centre-east, so the final high shot sees them beside it)
            Wreck(model, new Vector3(-30f, 0f, 312f), 10f, TitanWreck.Pose.Fallen, new Color(0.35f, 0.55f, 0.3f), false, true); // R15: was (-25, 145): the red titan's fall line
            Wreck(model, new Vector3(-27f, 0f, 220f), -30f, TitanWreck.Pose.Fallen, new Color(0.85f, 0.55f, 0.2f), true, false);
            Wreck(model, new Vector3(-14f, 0f, 238f), 75f, // R15: x -6 -> -14 (kaiju start moved 10 m west)
                TitanWreck.Pose.ArmOnly, new Color(0.35f, 0.55f, 0.3f), false, false);
            Wreck(model, new Vector3(-27f, 0f, 258f), 160f, TitanWreck.Pose.Leaning, new Color(0.55f, 0.55f, 0.6f), true, false);
            Wreck(model, new Vector3(-8f, 0f, 285f), 25f, TitanWreck.Pose.Fallen, new Color(0.55f, 0.55f, 0.6f), false, false);
        }

        private static void Wreck(Transform model, Vector3 pos, float yaw, TitanWreck.Pose pose, Color tint, bool hideL, bool hideR)
        {
            var go = Instantiate(model.gameObject, pos, Quaternion.Euler(0f, yaw, 0f));
            go.name = "Prologue_Wreck_" + pose;
            var w = go.AddComponent<TitanWreck>();
            w.pose = pose; w.tint = tint; w.hideLeftArm = hideL; w.hideRightArm = hideR; w.scorch = 0.45f;
            w.ApplyPose();
        }

        // ------------------------------------------------------------------ sequence

        private IEnumerator Run()
        {
            yield return null;
            bool windup = false, claw = false, idle = false;
            float clawAt = 1.0f;
            float windupLen = kaiju ? kaiju.clawWindup : 0.85f;
            t = 0f;
            while (t < duration)
            {
                t += Time.deltaTime;

                if (!windup && t > clawAt) { windup = true; SetKaijuState(KaijuState.ClawWindup); }
                if (windup && !claw && t > clawAt + windupLen) { claw = true; SetKaijuState(KaijuState.Claw); }
                clawLive = claw && hitTime < 0f; // the contact test itself runs in LateUpdate, on this frame's hand pose
                if (hitTime > 0f && landTime < 0f) CheckLanding();
                // The death clip is entered from Any State while Dead is set: once it lies in DeathPose, clear Dead so
                // the fall is not restarted from a standing pose (that made the fallen titan "get up" in R4).
                if (titanAnim && titanAnim.GetBool("Dead") && titanAnim.GetCurrentAnimatorStateInfo(0).IsName("DeathPose")) titanAnim.SetBool("Dead", false);
                if (hitStopUntil > 0f && Time.time > hitStopUntil) { hitStopUntil = -1f; if (kAnim) kAnim.speed = 1f; }

                // the claw clip ends: back to stance, then on toward the city
                if (claw && !idle && hitTime > 0f && t - hitTime > 0.9f) { idle = true; SetKaijuState(KaijuState.Idle); }
                if (idle && walkStart < 0f && t - hitTime > 1.5f) { walkStart = t; SetKaijuState(KaijuState.Chase); }
                if (walkStart > 0f && kaiju)
                {
                    kSpeed = Mathf.MoveTowards(kSpeed, walkSpeed, walkSpeed * Time.deltaTime / 1.2f);
                    kaiju.transform.position += kaiju.transform.forward * kSpeed * Time.deltaTime;
                    KaijuFootfalls();
                }

                CameraMove(t);
                yield return null;
            }
            Leave(false);
        }

        /// <summary>
        /// Impact = the frame the striking hand is nearest the titan's shoulder (no early / late reaction).
        /// Revision15: called from LateUpdate (the coroutine saw the previous frame's hand pose), and the closest
        /// approach is predicted from the hand's velocity, so the blow registers on the contact frame instead of one or
        /// two frames after it. The safety now fires at the end of the swing (was 0.7 s after it: the late reaction).
        /// </summary>
        private void CheckClawContact()
        {
            if (!titan || !tShoulder || !handR) return;
            var hp = handR.position;
            var sp = tShoulder.position;
            float d = Vector3.Distance(hp, sp);
            float dt = Mathf.Max(1e-4f, Time.deltaTime);
            bool first = prevHandDist > 1e6f;
            var step = first ? Vector3.zero : hp - lastHandPos;
            float dNext = Vector3.Distance(hp + step, sp);
            bool atClosest = !first && d < prevHandDist && dNext >= d && d < 18f; // next frame it would be further away
            bool passed = !first && d > prevHandDist + 0.05f && prevHandDist < 18f;
            if (d < 9f || atClosest || passed) { Impact(handR); return; }
            prevHandDist = d;
            if (kaiju && t > 1.0f + kaiju.clawWindup + Mathf.Max(0.2f, kaiju.clawActive)) Impact(handR); // safety: swing over
        }

        private Vector3 lastHandPos;
        private void Impact(Transform hand)
        {
            hitTime = t;
            var hp = hand.position;
            var v = hp - lastHandPos; v.y = 0f;
            var outward = kaiju ? kaiju.transform.right : Vector3.left;
            blowDir = v.sqrMagnitude > 0.01f && Vector3.Dot(v, outward) > 0f ? Vector3.Lerp(v.normalized, outward, 0.4f).normalized : outward;
            contactPoint = Vector3.Lerp(hp, tShoulder.position, 0.6f);
            // torque about the vertical through the chest: which way the torso turns
            var r = contactPoint - (tUpper ? tUpper.position : titan.transform.position); r.y = 0f;
            twistSign = Vector3.Cross(r, blowDir).y >= 0f ? 1f : -1f;
            // the death clip falls backwards: pivot the stance so the body lands on its side, along the blow
            // Revision15: mostly along the avenue (the kaiju's heading), a little with the blow: it no longer falls into
            // the west-side blocks and lies clear of the kaiju's walk
            var avenue = kaiju ? kaiju.transform.forward : Vector3.back; avenue.y = 0f;
            var lie = Vector3.Lerp((blowDir * 0.6f + titanBack * 0.4f).normalized, (avenue.normalized * 0.8f + blowDir * 0.2f).normalized, fallAlongAvenue).normalized;
            fallYaw = Vector3.SignedAngle(titanBack, lie, Vector3.up);
            pivot = tFootL && tFootR ? (tFootL.position + tFootR.position) * 0.5f : titan.transform.position;
            pivot.y = 0f;

            CombatFX.Play(CombatFX.Sfx.Heavy, contactPoint, 1f, 1.15f);
            CombatFX.Hit(contactPoint, new Color(1f, 0.5f, 0.2f), 2.6f, CombatFX.Sfx.Heavy);
            CombatFX.Sparks(contactPoint, new Color(1f, 0.8f, 0.4f), 70, 55f);
            CombatFX.Flash(contactPoint, new Color(1f, 0.8f, 0.5f), 12f, 70f, 0.1f);
            var dm = DebrisManager.Instance;
            if (dm) dm.EmitChips(contactPoint, blowDir * 18f + Vector3.up * 6f, 10);
            KaijuShockwave.ShakeAt(contactPoint, 1.4f, 0.25f);
            shakeAmp = 1.8f;
            if (kAnim) { kAnim.speed = 0.08f; hitStopUntil = Time.time + 0.07f; } // hit-stop on the claw
            if (titanAnim)
            {
                // (no HitFront trigger: it could fire again from the floor; the impact kick is procedural)
                titanAnim.SetBool("Grounded", true);
                titanAnim.SetBool("Dead", true); // the fall begins with the blow
            }
        }

        private void CheckLanding()
        {
            float k = t - hitTime;
            float chest = tUpper ? tUpper.position.y : 99f;
            if ((chest < 11f && k > 0.8f) || k > 3.0f)
            {
                landTime = t;
                var p = tUpper ? Vector3.Lerp(tUpper.position, tLower ? tLower.position : tUpper.position, 0.5f) : titan.transform.position;
                p.y = 0.5f;
                var dm = DebrisManager.Instance;
                if (dm)
                {
                    dm.EmitCollapseCloud(p, new Vector3(22f, 6f, 22f));
                    dm.EmitChunks(new Bounds(p + Vector3.up * 1.5f, new Vector3(16f, 3f, 16f)), Vector3.up * 6f, 7f, 10);
                    dm.EmitChips(p, new Vector3(10f, 5f, 10f), 14);
                }
                CombatFX.Play(CombatFX.Sfx.Thump, p, 1f, 0.65f);
                CombatFX.Play(CombatFX.Sfx.Crash, p, 0.8f, 0.8f);
                KaijuShockwave.ShakeAt(p, 2f, 0.35f);
                shakeAmp = 2.2f;
            }
        }

        private void KaijuFootfalls()
        {
            Footfall(kFootL, ref prevFootL, ref velFootL);
            Footfall(kFootR, ref prevFootR, ref velFootR);
        }

        private void Footfall(Transform foot, ref float prev, ref float vel)
        {
            if (!foot) return;
            float y = foot.position.y;
            float v = (y - prev) / Mathf.Max(1e-4f, Time.deltaTime);
            bool landed = vel < -3f && v > -1f && y < 6f;
            prev = y; vel = v;
            if (!landed || Time.time - lastKStep < 0.3f) return;
            lastKStep = Time.time;
            var p = new Vector3(foot.position.x, 0.3f, foot.position.z);
            var dm = DebrisManager.Instance;
            if (dm) { dm.EmitDust(p, 7f, 8); dm.EmitChips(p, new Vector3(5f, 0.6f, 5f), 5); }
            CombatFX.Play(CombatFX.Sfx.Thump, p, 0.7f, Random.Range(0.55f, 0.65f));
            shakeAmp = Mathf.Max(shakeAmp, 0.6f);
        }

        // ------------------------------------------------------------------ bodies (after the Animator)

        private void LateUpdate()
        {
            PinKaiju();
            if (clawLive && hitTime < 0f) CheckClawContact();
            if (titan && hitTime >= 0f) TitanReaction(t - hitTime);
            if (handR) lastHandPos = handR.position;
        }

        /// <summary>Cancel the claw clip's body lunge beyond a small dead zone (walk / idle sway stays).</summary>
        private void PinKaiju()
        {
            if (!kaiju || !kModel || !kPelvis || kModel == kaiju.transform) return;
            var loc = kaiju.transform.InverseTransformPoint(kPelvis.position);
            var mp = kModel.localPosition;
            var off = new Vector2(loc.x - mp.x, loc.z - mp.z - 1.5f); // pelvis rest (root space) = (0, 1.5)
            var keep = Vector2.ClampMagnitude(off, 4f);
            var cancel = off - keep;
            kModel.localPosition = new Vector3(-cancel.x, mp.y, -cancel.y);
        }

        /// <summary>
        /// Layered on the death clip: the blow twists the torso and shoves a leg back on the impact frame; the stance pivots
        /// on the feet while the clip folds knees and pelvis, so the titan goes down sideways along the blow. No slide.
        /// </summary>
        private void TitanReaction(float k)
        {
            // Revision15: visible on the impact frame itself (no ramp-in): ~60 % of the twist two frames later
            float snap = 1f - Mathf.Exp(-(k + 0.016f) * 28f);
            float jolt = Mathf.Exp(-k * 7f);                            // the kick peaks on the blow
            var up = Vector3.up;
            var right = titan.transform.right;

            // stance pivot (feet stay where they are): 0 at the blow -> full by the time it hits the street
            float yawU = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((k - 0.04f) / 1.2f));
            var rot = Quaternion.AngleAxis(fallYaw * yawU, up);
            // instant knock: the body tips away from the blow about its feet on the impact frame, then hands the fall
            // over to the death clip (which blends in over 0.1 s and starts slowly)
            float lean = impactLean * snap * Mathf.Clamp01((1.1f - k) / 0.6f);
            var full = Quaternion.AngleAxis(lean, Vector3.Cross(up, blowDir).normalized) * rot;
            titan.transform.SetPositionAndRotation(pivot + full * (titanPos0 - pivot), full * titanRot0);

            float twist = twistSign * (22f * snap + 6f * jolt);
            if (tUpper) tUpper.rotation = Quaternion.AngleAxis(twist, up) * Quaternion.AngleAxis(9f * jolt, Vector3.Cross(up, blowDir)) * tUpper.rotation;
            if (tLower) tLower.rotation = Quaternion.AngleAxis(twist * 0.35f, up) * tLower.rotation;
            // one leg shoved back (the one on the blow side), easing out as the clip takes the legs
            var leg = Vector3.Dot(blowDir, right) >= 0f ? tLegR : tLegL;
            float shove = Mathf.Clamp01(k / 0.25f) * Mathf.Clamp01((1.4f - k) / 0.6f);
            if (leg) leg.rotation = Quaternion.AngleAxis(-16f * shove, right) * leg.rotation;
        }

        // ------------------------------------------------------------------ the one-take camera (A + B)

        // street level ~120 m in front of the duel (the kaiju is 67 m tall and leans its head forward), then backing
        // away down the avenue ahead of the walking kaiju while climbing to a high angle over the west half
        private static readonly float[] Keys = { 0f, 3f, 5.5f, 8.5f, 11.5f, 14.5f };
        private static readonly Vector3[] Pos =
        {
            new Vector3(22f, 2.8f, 95f), new Vector3(21f, 3.4f, 91f), new Vector3(16f, 6f, 81f),
            new Vector3(6f, 18f, 76f), new Vector3(0f, 38f, 68f), new Vector3(-4f, 55f, 60f), // high: the 67 m kaiju + the avenue
        };

        private Vector3 LookKey(int i)
        {
            var kp = kaiju ? kaiju.transform.position : kaijuPos;
            var chest = tUpper ? tUpper.position : titanPos0 + Vector3.up * 30f;
            switch (i)
            {
                case 0: return Vector3.Lerp(kaijuPos, titanPos0, 0.45f) + Vector3.up * 30f;          // the duel
                case 1: return Vector3.Lerp(kaijuPos, titanPos0, 0.6f) + Vector3.up * 24f;           // the blow
                case 2: return Vector3.Lerp(chest, kp + Vector3.up * 26f, 0.5f) + Vector3.down * 6f;  // titan down, kaiju on
                case 3: return kp + Vector3.up * 26f + Vector3.forward * 10f;                         // the kaiju passes it
                case 4: return new Vector3(CamDX, 8f, 178f);                                         // kaiju + its trail
                default: return new Vector3(3f + CamDX, 12f, 192f);                                  // high: wrecks behind it
            }
        }

        private void CameraMove(float time)
        {
            if (!cam) return;
            int i = 0;
            while (i < Keys.Length - 2 && time > Keys[i + 1]) i++;
            float u = Mathf.Clamp01((time - Keys[i]) / (Keys[i + 1] - Keys[i]));
            // global ease: the move starts and ends softly, constant speed between (Catmull-Rom keeps it C1)
            var p0 = Pos[Mathf.Max(0, i - 1)]; var p1 = Pos[i]; var p2 = Pos[i + 1]; var p3 = Pos[Mathf.Min(Pos.Length - 1, i + 2)];
            float ue = i == 0 ? u * u * (3f - 2f * u) * 0.5f + u * 0.5f : i == Keys.Length - 2 ? 1f - (1f - u) * (1f - u) * 0.5f - (1f - u) * 0.5f : u;
            var pos = CatmullRom(p0, p1, p2, p3, ue) + Vector3.right * CamDX; // keys authored for kaiju x = 20
            var l0 = LookKey(Mathf.Max(0, i - 1)); var l1 = LookKey(i); var l2 = LookKey(i + 1); var l3 = LookKey(Mathf.Min(Keys.Length - 1, i + 2));
            var look = CatmullRom(l0, l1, l2, l3, Mathf.SmoothStep(0f, 1f, u));

            shakeAmp = Mathf.MoveTowards(shakeAmp, 0f, Time.deltaTime * 3f);
            var sh = new Vector3(Mathf.PerlinNoise(Time.time * 30f, 0.2f) - 0.5f, Mathf.PerlinNoise(0.6f, Time.time * 30f) - 0.5f, 0f) * shakeAmp * 0.6f;
            var rotC = Quaternion.LookRotation(look - pos);
            cam.transform.SetPositionAndRotation(pos + rotC * sh, rotC);
            cam.fieldOfView = Mathf.Lerp(54f, 63f, Mathf.SmoothStep(0f, 1f, time / duration));
        }

        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        // ------------------------------------------------------------------ exit / UI (no captions, no title)

        private void Update()
        {
            fade = Mathf.MoveTowards(fade, fadeTarget, Time.deltaTime / 0.3f);
            if (!leaving && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Return))) Leave(true);
        }

        private void Leave(bool skipped)
        {
            if (leaving) return;
            leaving = true;
            StopAllCoroutines();
            if (!skipped) { CombatGameManager.EnterBattle(Target); return; } // the one cut: straight to the blue titan
            fadeTarget = 1f;
            StartCoroutine(LoadAfter(0.3f));
        }

        private IEnumerator LoadAfter(float s)
        {
            yield return new WaitForSeconds(s);
            CombatGameManager.EnterBattle(Target);
        }

        /// <summary>The battle scene that started this prologue (title START), else the configured one.</summary>
        private string Target => string.IsNullOrEmpty(CombatGameManager.ReturnBattlePath) ? battleScenePath : CombatGameManager.ReturnBattlePath;

        private void OnGUI()
        {
            float s = Mathf.Max(0.5f, Screen.height / 1080f);
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float W = Screen.width / s, H = Screen.height / s;
            var o = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, W, CinematicBars.Height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, H - CinematicBars.Height, W, CinematicBars.Height), Texture2D.whiteTexture);
            CinematicBars.SkipHint(W, H);
            if (fade > 0.001f)
            {
                GUI.color = new Color(0f, 0f, 0f, fade);
                GUI.DrawTexture(new Rect(0, 0, W, H), Texture2D.whiteTexture);
            }
            GUI.color = o;
            GUI.matrix = m;
        }
    }

    /// <summary>Letterbox shared by the prologue and the battle entrance (same bars across the cut).</summary>
    public static class CinematicBars
    {
        public const float Height = 90f;
        private static GUIStyle hint;

        public static void SkipHint(float W, float H)
        {
            if (hint == null) hint = new GUIStyle(GUI.skin.label) { fontSize = 16, alignment = TextAnchor.MiddleRight };
            hint.normal.textColor = new Color(1f, 1f, 1f, 0.4f);
            var c = GUI.color;
            GUI.color = Color.white;
            GUI.Label(new Rect(0, H - 58, W - 40, 26), "SPACE  skip", hint);
            GUI.color = c;
        }
    }
}
