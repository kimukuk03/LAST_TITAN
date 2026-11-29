using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// 20 cm Canon Barrels linked to the minigun (Revision12; both arms since Revision16; Revision21: every 0.8 s, 70 per
    /// shell, glowing shell + hot streak + smoke wake, big muzzle flash / shock ring / recoil, heavier impacts - the hit
    /// sweep is unchanged): the asset model rides on top of
    /// each forearm bone, and while the minigun is held ONE heavy shell leaves every <see cref="interval"/> seconds, the
    /// left and right barrels taking turns (left first) - two barrels never double the cannon's rate. First shot after a
    /// full interval of fire; releasing the trigger resets that clock and the turn order. The minigun keeps its own rate.
    /// Revision16 fix: the barrel used to sit at 0.85x on the underside of the forearm (the old MechWeaponLab slot), so
    /// from the third-person camera it stayed inside the arm's silhouette and was never seen; it now sits on the upper
    /// outer face of each forearm at 1.6x.
    /// Shell: the asset's heavy-canon projectile model, real ballistic flight from the cannon tip toward the cross-hair
    /// point, swept every frame (buildings in the way stop it). Kaiju hit = damage + hit marker + a visible flinch; city hit
    /// = a localized hole (Building.Local break radius), never a whole-building blast. Firing logic adapted from the
    /// MechWeaponLab prototype. PlayerRobotController decides when it may fire (no Q / X / F / melee).
    /// </summary>
    [DisallowMultipleComponent]
    public class RobotLinkedCannon : MonoBehaviour
    {
        [Header("Models (Medium Mech Striker pack)")]
        public GameObject barrelModel;   // ScifiMechStandardWeapons/BallisticWeapons/ScifiMech20cmCanonBarrel
        public GameObject shellModel;    // ScifiMechAmmunition/ScifiMechHeavyCanonProjectile
        public GameObject casingModel;   // ScifiMechAmmunition/ScifiMechHeavyCanonShell

        [Header("Mount (forearm, bone-local; the left barrel mirrors X)")]
        public string mountBone = "LowerArm_R";
        public string mountBoneLeft = "LowerArm_L";
        [Tooltip("Right forearm, bone-local: -X = outer side, +Y = toward the hand, +Z = upper face while aiming. Revision21b: " +
                 "(-1.2, 1.6, 1.0) -> (-0.95, 1.35, 0.85) - tucked against the upper outer face of the forearm and set back " +
                 "toward the elbow, so the muzzle stays clear of the minigun's.")]
        public Vector3 mountPosition = new Vector3(-0.72f, 0.86f, 0.5f);
        public Quaternion mountRotation = new Quaternion(-0.000000011238f, -0.7071068f, -0.7071067f, 0.00000022197f);
        [Tooltip("Model scale on the bone (1 = as authored). Revision21b: 1.6 -> 1.15 - at 1.6 the barrel looked bigger than " +
                 "the arm; the shell / flash / trail / impact keep their size (see ShellRefScale).")]
        [Range(0.6f, 2.5f)] public float mountScale = 1.0f;
        [Tooltip("Final polish: barrel length factor along the forearm only (thickness keeps mountScale). Measured on the " +
                 "forearm bone: at 1.15 / 1.0 the barrel ran 0.87 past the forearm's front; at 1.0 / 0.85 it spans 0.81..2.80 " +
                 "of a -0.48..3.11 forearm - muzzle behind the arm's front and the minigun muzzle (3.30), rear clear of the elbow.")]
        [Range(0.5f, 1.2f)] public float mountLength = 0.85f;
        [Tooltip("Revision16: a barrel on each forearm, firing in turn (left first). Off = right arm only.")]
        public bool dualMount = true;

        [Header("Fire")]
        [Tooltip("Seconds of continuous minigun fire per cannon shot, both arms together (the first shot comes after one full " +
                 "interval). Revision21: 1.5 -> 0.8 s, with the per-shell kaiju damage 120 -> 70 so the cannon's damage per " +
                 "second only rises from 80 to ~88.")]
        public float interval = 0.8f;
        public float damage = 70f;
        [Tooltip("City damage at the impact (localized: the panels / pieces around the hit break, not the whole building).")]
        public float buildingDamage = 200f;
        public float blastRadius = 7f;
        [Tooltip("Wall panels within this radius of the impact break at once (the hole).")]
        public float breakRadius = 5f;
        public float shellSpeed = 420f;
        public float shellGravity = 9.8f;
        public float range = 1500f;
        [Tooltip("Camera shake on the shot.")]
        public float shotShake = 0.9f;

        [Header("Shell visuals (Revision21; rendering only - the hit sweep stays 1.2 m)")]
        [Tooltip("The shell model drawn this much bigger than the pack's scale (collision unchanged).")]
        public float shellVisualScale = 1.3f;
        public Color shellGlowColor = new Color(1f, 0.68f, 0.22f);
        [Tooltip("Glowing warhead billboard (m) and its light.")]
        public float shellGlowSize = 13f, shellLightIntensity = 3.5f, shellLightRange = 35f;
        [Tooltip("Hot streak behind the shell: seconds of trail (at 420 m/s 0.2 s = a ~85 m streak) and width (m).")]
        public float hotTrailTime = 0.2f, hotTrailWidth = 3f;
        [Tooltip("Smoke wake: seconds and start / end width (m).")]
        public float smokeTrailTime = 1f, smokeStartWidth = 2.5f, smokeEndWidth = 7f;
        [Tooltip("Muzzle: flash size and the shock ring's final radius (m).")]
        public float muzzleFlashSize = 16f, muzzleRingRadius = 11f;
        [Tooltip("Barrel slide-back on the shot (bone units) and arm recoil strength (1 = Revision16).")]
        public float barrelKick = 0.9f, armRecoil = 1.5f;

        private class Barrel
        {
            public Transform t;
            public Renderer[] rends;
            public Vector3 basePos;
            public int side; // -1 left, +1 right
            public float kick;
        }
        private readonly List<Barrel> barrels = new List<Barrel>();
        /// <summary>The barrel scale the shell visuals were tuned at (Revision16-21); shells no longer shrink with the mount.</summary>
        private const float ShellRefScale = 1.6f;
        /// <summary>The ejected casing keeps its Revision21b size (mount scale 1.15) when the barrel model is made smaller.</summary>
        private const float CasingRefScale = 1.15f;
        private int nextBarrel;
        private Barrel Next => barrels[Mathf.Clamp(nextBarrel, 0, barrels.Count - 1)];
        private Transform mount => barrels.Count > 0 ? Next.t : null; // the barrel due to fire next
        private float heldTime, nextShotAt;
        private PlayerRobotRig rig;
        private float modelScale = 1f;

        private class Shell
        {
            public Transform model;
            public TrailRenderer trail, smoke;
            public Transform glow;
            public Light light;
            public Vector3 pos, vel;
            public float age;
            public bool active, casing;
        }
        private readonly List<Shell> shells = new List<Shell>();
        private static Material trailMat, smokeMat, glowMat;

        private class MuzzleRing
        {
            public LineRenderer lr;
            public Vector3 center, axis;
            public float age;
        }
        private readonly List<MuzzleRing> rings = new List<MuzzleRing>();
        private const float RingTime = 0.16f;

        /// <summary>Shots fired so far (smoke tests / readouts).</summary>
        public int ShotsFired { get; private set; }
        /// <summary>Shots per arm (smoke tests / readouts): [0] left, [1] right.</summary>
        public readonly int[] ShotsBySide = new int[2];
        /// <summary>Side of the last shot: -1 left, +1 right, 0 none yet.</summary>
        public int LastSide { get; private set; }
        public int BarrelCount => barrels.Count;
        public bool Mounted => barrels.Count > 0;

        private void Start()
        {
            rig = GetComponent<PlayerRobotRig>();
            var model = rig && rig.animator ? rig.animator.transform : transform;
            modelScale = model.lossyScale.x;
            if (!barrelModel) return;
            if (dualMount) AddBarrel(Find(model, mountBoneLeft), new Vector3(-mountPosition.x, mountPosition.y, mountPosition.z), -1, "L");
            AddBarrel(Find(model, mountBone), mountPosition, 1, "R");
            nextBarrel = 0; // left first (or the only barrel)
        }

        private void AddBarrel(Transform bone, Vector3 pos, int side, string tag)
        {
            if (!bone) return;
            var go = Instantiate(barrelModel, bone);
            go.name = "LinkedCannon_" + tag + "_" + barrelModel.name;
            go.transform.localPosition = pos;
            go.transform.localRotation = mountRotation;
            // uniform mountScale, then mountLength on the model's own axis that lies along the forearm (bone +Y)
            var sc = Vector3.one * mountScale;
            var ax = go.transform.InverseTransformDirection(bone.up);
            int li = Mathf.Abs(ax.x) > Mathf.Abs(ax.y) ? (Mathf.Abs(ax.x) > Mathf.Abs(ax.z) ? 0 : 2) : (Mathf.Abs(ax.y) > Mathf.Abs(ax.z) ? 1 : 2);
            sc[li] *= mountLength;
            go.transform.localScale = sc;
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Destroy(c);
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = gameObject.layer;
            barrels.Add(new Barrel { t = go.transform, rends = go.GetComponentsInChildren<Renderer>(true), basePos = pos, side = side });
        }

        private static Transform Find(Transform t, string n)
        {
            if (t.name == n) return t;
            foreach (Transform c in t)
            {
                var r = Find(c, n);
                if (r) return r;
            }
            return null;
        }

        /// <summary>
        /// Called by the controller every frame. <paramref name="firing"/> = the minigun is firing and nothing else
        /// (Q / X / F / melee) is going on; <paramref name="aimPoint"/> = the minigun's cross-hair point.
        /// </summary>
        public void Tick(float dt, bool firing, Vector3 aimPoint)
        {
            Firing = firing && mount;
            if (firing && mount)
            {
                if (heldTime <= 0f) { nextShotAt = interval; tellPlayed = false; nextBarrel = 0; } // a new burst: clock + turn order restart
                heldTime += dt;
                // Revision14 tell, inside the same 1.5 s (the shot is never delayed): the muzzle glows up over the last
                // tellTime, a short charge whine, and the arm braces just before the blast
                float toShot = nextShotAt - heldTime;
                if (toShot <= tellTime && !tellPlayed)
                {
                    tellPlayed = true;
                    CombatFX.Play(CombatFX.Sfx.Charge, mount.position, 0.3f, 2.3f); // R21: quieter - it now comes every 0.8 s
                }
                if (toShot <= 0.06f && toShot > 0.06f - dt && rig) rig.RecoilArm(Next.side, 0.25f); // brace (the arm that fires next)
                if (heldTime >= nextShotAt)
                {
                    Fire(aimPoint);
                    nextShotAt += Mathf.Max(0.2f, interval);
                    tellPlayed = false;
                }
            }
            else heldTime = 0f;
            UpdateTell(firing && mount ? Charge01 : 0f);
        }

        // ---- Revision14 cannon status / tell
        [Header("Shot tell (Revision14)")]
        [Tooltip("Seconds before each shot the muzzle starts to glow and the charge whine plays (within the interval).")]
        public float tellTime = 0.18f;
        public Color tellColor = new Color(1f, 0.75f, 0.35f);
        private bool tellPlayed;
        private Transform tellGlow;
        private Light tellLight;
        private static Material tellMat;

        /// <summary>Minigun held and the cannon riding along (HUD).</summary>
        public bool Firing { get; private set; }
        /// <summary>Progress to the next shot while firing (0 just fired .. 1 about to fire).</summary>
        public float Charge01 => Firing ? Mathf.Clamp01(1f - (nextShotAt - heldTime) / Mathf.Max(0.2f, interval)) : 0f;
        /// <summary>The next shot is inside the tell window.</summary>
        public bool AboutToFire => Firing && nextShotAt - heldTime <= tellTime;

        private void UpdateTell(float charge)
        {
            if (!mount) return;
            float k = Mathf.Clamp01((charge - (1f - tellTime / Mathf.Max(0.2f, interval))) / Mathf.Max(0.01f, tellTime / Mathf.Max(0.2f, interval)));
            if (!Firing) k = 0f;
            if (!tellGlow)
            {
                if (k <= 0f) return;
                if (!tellMat)
                {
                    var sh = Shader.Find("Legacy Shaders/Particles/Additive");
                    if (!sh) sh = Shader.Find("Sprites/Default");
                    tellMat = new Material(sh) { name = "CannonTell" };
                    tellMat.mainTexture = DebrisManager.CreateSoftTexture(64);
                    if (tellMat.HasProperty("_TintColor")) tellMat.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
                }
                var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                q.name = "CannonTellGlow";
                Destroy(q.GetComponent<Collider>());
                var r = q.GetComponent<Renderer>();
                r.sharedMaterial = tellMat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                q.layer = gameObject.layer;
                tellGlow = q.transform;
                tellLight = q.AddComponent<Light>();
                tellLight.type = LightType.Point;
                tellLight.color = tellColor;
                tellLight.range = 22f;
                tellLight.shadows = LightShadows.None;
            }
            bool on = k > 0.001f;
            tellGlow.gameObject.SetActive(on);
            if (!on) return;
            var cam = Camera.main;
            var fwd = transform.forward;
            tellGlow.position = Muzzle(fwd) - fwd * 0.5f;
            if (cam) tellGlow.rotation = Quaternion.LookRotation(tellGlow.position - cam.transform.position);
            float flick = 0.85f + 0.15f * Mathf.Sin(Time.time * 70f);
            tellGlow.localScale = Vector3.one * Mathf.Lerp(1.5f, 6.5f, k) * flick;
            tellLight.intensity = 4f * k * flick;
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            foreach (var b in barrels)
            {
                if (!b.t) continue;
                // recoil: the barrel slides back along the arm and returns (after the Animator / pose layer)
                b.kick = Mathf.MoveTowards(b.kick, 0f, dt * 5f);
                b.t.localPosition = b.basePos + Vector3.down * (b.kick * barrelKick); // bone-local -Y = back along the forearm
            }
            UpdateShells(dt);
            UpdateRings(dt);
        }

        private Vector3 Muzzle(Vector3 dir) => Muzzle(Next, dir);

        private static Vector3 Muzzle(Barrel br, Vector3 dir)
        {
            var b = new Bounds(br.t.position, Vector3.zero);
            bool any = false;
            foreach (var r in br.rends)
            {
                if (!r) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            var e = b.extents;
            return b.center + dir * (Mathf.Abs(e.x * dir.x) + Mathf.Abs(e.y * dir.y) + Mathf.Abs(e.z * dir.z) + 0.5f);
        }

        /// <summary>Labs (VFXLab): one shot now at <paramref name="aimPoint"/>, outside the minigun cadence.</summary>
        public void FireNow(Vector3 aimPoint)
        {
            if (mount) Fire(aimPoint);
        }

        private void Fire(Vector3 aimPoint)
        {
            var br = Next;
            nextBarrel = (nextBarrel + 1) % barrels.Count; // the other arm next time
            // each barrel aims from its own muzzle at the cross-hair point (both converge on it)
            var dir = aimPoint - br.t.position;
            if (dir.sqrMagnitude < 1f || Vector3.Dot(dir, transform.forward) < 0f) dir = transform.forward;
            dir.Normalize();
            var from = Muzzle(br, dir);
            dir = (aimPoint - from).sqrMagnitude > 1f && Vector3.Dot(aimPoint - from, transform.forward) > 0f ? (aimPoint - from).normalized : dir;
            var s = Get(false);
            s.pos = from;
            s.vel = dir * shellSpeed;
            Orient(s);
            ShotsFired++;
            LastSide = br.side;
            ShotsBySide[br.side < 0 ? 0 : 1]++;

            // muzzle: hard flash, sparks, smoke puff, heavy report, arm + torso kick, shake
            // Revision21: a much bigger flash (two layered bursts), a sharp shock ring around the barrel axis, a thick
            // smoke / dust puff at the muzzle - nothing like the minigun's small muzzle sparkle
            var hot = new Color(1f, 0.72f, 0.35f);
            CombatFX.Flash(from + dir * 2f, hot, 10f, 60f, 0.08f);
            CombatFX.Sparks(from + dir * 2f, new Color(1f, 0.82f, 0.45f), 34, 75f);
            CowMeat.Kaiju.KaijuAttackFX.Burst(from + dir * 4f, hot, muzzleFlashSize, 0.09f, false);
            CowMeat.Kaiju.KaijuAttackFX.Burst(from + dir * 2f, new Color(1f, 0.95f, 0.8f), muzzleFlashSize * 0.45f, 0.06f, false);
            SpawnRing(from + dir * 3f, dir);
            RobotMissiles.Smoke(from + dir * 3f, 12, 8f, dir * 10f + Vector3.up * 2f);
            RobotMissiles.Smoke(from - dir * 1f, 5, 6f, -dir * 3f + Vector3.up * 4f); // dust kicked back off the arm
            // Revision14: a heavy, low report (clearly not a minigun round) and a short music dip
            CombatFX.Play(CombatFX.Sfx.Boom, from, 1f, 0.95f);
            CombatFX.Play(CombatFX.Sfx.Heavy, from, 0.75f, 0.8f);
            CombatFX.Play(CombatFX.Sfx.Shot, from, 0.7f, 0.5f);
            CombatFX.Play(CombatFX.Sfx.CannonTail, from, 0.75f); // Revision18: the report rolling back from the city
            BgmDirector.Duck(0.72f, 0.05f);
            br.kick = 1f;
            if (rig) rig.RecoilArm(br.side, armRecoil);
            ThirdPersonCamera.Shake(shotShake, 0.12f);
            EjectCasing(br);
        }

        private void EjectCasing(Barrel br)
        {
            if (!casingModel) return;
            var s = Get(true);
            var outward = transform.right * br.side; // thrown off the outer side of that arm
            s.pos = br.t.position + outward * 2.5f + Vector3.up * 1f;
            CombatFX.Play(CombatFX.Sfx.Casing, s.pos, 0.55f); // Revision18: the spent case ringing off the arm
            s.vel = outward * 22f + Vector3.up * 16f - transform.forward * 5f + Random.insideUnitSphere * 3f;
            if (s.model) s.model.rotation = Random.rotation;
        }

        private Shell Get(bool casing)
        {
            foreach (var s in shells)
                if (!s.active && s.casing == casing) { Activate(s); return s; }
            var n = new Shell { casing = casing };
            var prefab = casing ? casingModel : shellModel;
            if (prefab)
            {
                var go = Instantiate(prefab);
                go.name = casing ? "CannonCasing" : "CannonShell";
                // R21b: the shell keeps its Revision21 size whatever the barrel's mount scale (the casing follows the barrel)
                go.transform.localScale = Vector3.one * modelScale * (casing ? CasingRefScale : ShellRefScale * shellVisualScale);
                foreach (var c in go.GetComponentsInChildren<Collider>(true)) Destroy(c);
                n.model = go.transform;
                if (!casing) AddShellVisuals(n, go);
            }
            shells.Add(n);
            Activate(n);
            return n;
        }

        private static void Activate(Shell s)
        {
            s.active = true;
            s.age = 0f;
            if (s.model) s.model.gameObject.SetActive(true);
            if (s.trail) { s.trail.Clear(); s.trail.emitting = true; }
            if (s.smoke) { s.smoke.Clear(); s.smoke.emitting = true; }
        }

        private static void Deactivate(Shell s)
        {
            s.active = false;
            if (s.model) s.model.gameObject.SetActive(false);
        }

        /// <summary>The model's longest axis along the flight (the pack's projectile is modelled along one axis).</summary>
        private static void Orient(Shell s)
        {
            if (!s.model || s.vel.sqrMagnitude < 1e-3f) return;
            var mf = s.model.GetComponentInChildren<MeshFilter>();
            var axis = Vector3.forward;
            if (mf && mf.sharedMesh)
            {
                var e = mf.sharedMesh.bounds.extents;
                axis = e.x >= e.y && e.x >= e.z ? Vector3.right : e.y >= e.z ? Vector3.up : Vector3.forward;
                axis = mf.transform.localRotation * axis;
            }
            s.model.rotation = Quaternion.FromToRotation(axis, s.vel.normalized);
        }

        private void UpdateShells(float dt)
        {
            if (dt <= 0f) return;
            foreach (var s in shells)
            {
                if (!s.active) continue;
                s.age += dt;
                if (s.casing)
                {
                    s.vel += Vector3.down * 40f * dt;
                    s.pos += s.vel * dt;
                    if (s.model) { s.model.position = s.pos; s.model.Rotate(500f * dt, 320f * dt, 0f, Space.Self); }
                    if (s.age > 2.2f) Deactivate(s);
                    continue;
                }
                var step = s.vel * dt + Vector3.down * (0.5f * shellGravity * dt * dt);
                s.vel += Vector3.down * shellGravity * dt;
                float len = step.magnitude;
                if (len > 1e-4f && CastShell(s.pos, step / len, len, out var hit))
                {
                    if (hit.distance <= 0f) hit.point = s.pos; // started inside the collider
                    Impact(hit, s.vel.normalized);
                    Deactivate(s);
                    continue;
                }
                s.pos += step;
                if (s.model) { s.model.position = s.pos; Orient(s); }
                if (s.glow && s.model)
                {
                    var cam = Camera.main;
                    if (cam) s.glow.rotation = Quaternion.LookRotation(s.glow.position - cam.transform.position);
                    float fl = 0.85f + 0.15f * Mathf.Sin(s.age * 90f);
                    s.glow.localScale = Vector3.one * shellGlowSize * fl / Mathf.Max(0.01f, s.model.lossyScale.x);
                    if (s.light) s.light.intensity = shellLightIntensity * fl;
                }
                if (s.age * shellSpeed > range) Deactivate(s);
            }
        }

        /// <summary>Same rule as the minigun rounds (RobotProjectiles.CastRound): solid world / kaiju body, or a kaiju
        /// weak-point trigger in front of it; a slightly fat sweep for the big shell.</summary>
        private static bool CastShell(Vector3 from, Vector3 dir, float len, out RaycastHit hit)
        {
            bool solid = Physics.SphereCast(from, 1.2f, dir, out hit, len, CombatLayers.PlayerAttackMask, QueryTriggerInteraction.Ignore);
            if (Physics.SphereCast(from, 1.2f, dir, out var part, solid ? hit.distance : len, CombatLayers.KaijuMask, QueryTriggerInteraction.Collide)
                && (!solid || part.distance < hit.distance))
            {
                hit = part;
                return true;
            }
            return solid;
        }

        private void Impact(RaycastHit hit, Vector3 dir)
        {
            var p = hit.point;
            var target = hit.collider.GetComponentInParent<IDamageable>();
            bool kaijuHit = false;
            if (target is Health h)
            {
                if (h.IsHostileTo(Team.Player))
                {
                    h.ApplyDamage(damage, p);
                    CombatGameManager.ReportHit(false, false, false);
                    CombatGameManager.ReportCannonHit(false);
                    kaijuHit = true;
                }
            }
            else if (target != null && hit.collider.gameObject.layer == CombatLayers.Kaiju)
            {
                target.ApplyDamage(damage, p);
                var kp = target as CowMeat.Kaiju.KaijuPart;
                CombatGameManager.ReportHit(false, kp && kp.part != CowMeat.Kaiju.KaijuWeakPoints.Part.Body, false);
                CombatGameManager.ReportCannonHit(kp && kp.part != CowMeat.Kaiju.KaijuWeakPoints.Part.Body);
                kaijuHit = true;
            }
            var dm = DebrisManager.Instance;
            var hot = new Color(1f, 0.7f, 0.35f);
            if (kaijuHit)
            {
                // visible flinch only (no stagger / AI change): torso sways away from the shell, skin flash
                var kc = hit.collider.GetComponentInParent<CowMeat.Kaiju.KaijuController>();
                if (kc && kc.rig) { kc.rig.HitFrom(dir, 0.7f); kc.rig.Hit(0.5f); }
                // Revision21: a big impact flare (hot core + wide burst) - far beyond a minigun round
                CombatFX.Hit(p, hot, 3f, CombatFX.Sfx.Heavy);
                CowMeat.Kaiju.KaijuAttackFX.Burst(p, hot, 32f, 0.18f);
                CowMeat.Kaiju.KaijuAttackFX.Burst(p + hit.normal * 2f, new Color(1f, 0.96f, 0.85f), 14f, 0.08f, false);
                CombatFX.Sparks(p + hit.normal, new Color(1f, 0.85f, 0.5f), 44, 75f);
            }
            else
            {
                if (target != null && !(target is Health))
                {
                    // a real hole where it lands: panels within breakRadius break at once, the rest of the blast is local
                    using (Building.Local(blastRadius + 3f, breakRadius, dir))
                        DestructionUtility.Explode(p, blastRadius, buildingDamage, 14f, CombatLayers.WorldMask, null, false, dir * 14f + Vector3.up * 3f);
                    dm.EmitChunks(new Bounds(p, Vector3.one * 12f), -dir * 9f + hit.normal * 9f + Vector3.up * 8f, 16f, 26); // R21: heavier chunks
                    CombatFX.Play(CombatFX.Sfx.Crash, p, 1f, 0.8f);
                }
                CombatFX.Hit(p, hot, 2.4f, CombatFX.Sfx.Boom);
                CowMeat.Kaiju.KaijuAttackFX.Burst(p + hit.normal * 2f, hot, 26f, 0.18f);
                CombatFX.Sparks(p, hot, 24, 55f);
            }
            CombatFX.Flash(p + hit.normal * 2f, hot, 12f, 80f, 0.1f); // R21: bright, but not a wash over the whole street
            dm.EmitDust(p + hit.normal * 3f, 11f, kaijuHit ? 10 : 18);
            dm.EmitChips(p, Vector3.one * 5f, kaijuHit ? 16 : 28);
            dm.EmitCloud(p + hit.normal * 4f, 12f, kaijuHit ? 3 : 5, 9f);
            ThirdPersonCamera.Shake(0.7f, 0.15f);
        }

        /// <summary>
        /// Revision21 shell look (rendering only): a glowing gold warhead billboard + light riding on the model, a hot
        /// additive streak (~60 m at 420 m/s, wider than a tracer) and a grey smoke wake that lingers - so even a shell
        /// that crosses the screen in a few frames leaves an unmistakable line, nothing like the minigun's thin tracers.
        /// </summary>
        private void AddShellVisuals(Shell n, GameObject go)
        {
            EnsureMaterials();
            var tr = go.AddComponent<TrailRenderer>();
            tr.time = hotTrailTime;
            tr.minVertexDistance = 2f;
            tr.widthCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0.15f));
            tr.widthMultiplier = hotTrailWidth;
            tr.sharedMaterial = trailMat;
            tr.startColor = new Color(1f, 0.78f, 0.3f, 1f);
            tr.endColor = new Color(0.95f, 0.35f, 0.06f, 0f);
            tr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            tr.receiveShadows = false;
            n.trail = tr;

            var sm = new GameObject("SmokeWake");
            sm.transform.SetParent(go.transform, false);
            var st = sm.AddComponent<TrailRenderer>();
            st.time = smokeTrailTime;
            st.minVertexDistance = 3f;
            st.widthCurve = new AnimationCurve(new Keyframe(0f, smokeStartWidth), new Keyframe(1f, smokeEndWidth));
            st.widthMultiplier = 1f;
            st.sharedMaterial = smokeMat;
            st.startColor = new Color(0.55f, 0.52f, 0.48f, 0.55f);
            st.endColor = new Color(0.45f, 0.44f, 0.42f, 0f);
            st.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            st.receiveShadows = false;
            n.smoke = st;

            var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            q.name = "ShellGlow";
            Destroy(q.GetComponent<Collider>());
            q.transform.SetParent(go.transform, false);
            var qr = q.GetComponent<Renderer>();
            qr.sharedMaterial = glowMat;
            qr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            qr.receiveShadows = false;
            var mpb = new MaterialPropertyBlock();
            mpb.SetColor("_Color", new Color(shellGlowColor.r, shellGlowColor.g, shellGlowColor.b, 0.95f));
            qr.SetPropertyBlock(mpb);
            n.glow = q.transform;
            var l = q.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = shellGlowColor;
            l.range = shellLightRange;
            l.intensity = shellLightIntensity;
            l.shadows = LightShadows.None;
            n.light = l;
        }

        private static void EnsureMaterials()
        {
            var alpha = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            var grey = new Color(0.5f, 0.5f, 0.5f, 0.5f);
            // R21: alpha-blended, not additive - the city / sky behind is bright and hazy, and an additive glow added to
            // ~75 % grey barely shows; a painted-on orange core reads on light and dark backgrounds alike
            // (Sprites/Default also ignores fog: the shell must not melt into the haze at 150-300 m)
            var sprite = Shader.Find("Sprites/Default");
            if (!trailMat) trailMat = new Material(sprite) { name = "CannonTrailHot" };
            if (!smokeMat)
            {
                smokeMat = new Material(alpha ? alpha : Shader.Find("Sprites/Default")) { name = "CannonTrailSmoke" };
                smokeMat.mainTexture = DebrisManager.CreateSoftTexture(64);
                if (smokeMat.HasProperty("_TintColor")) smokeMat.SetColor("_TintColor", grey);
            }
            if (!glowMat)
            {
                glowMat = new Material(sprite) { name = "CannonShellGlow" };
                glowMat.mainTexture = DebrisManager.CreateSoftTexture(64);
            }
        }

        /// <summary>Revision21: a sharp shock ring around the barrel axis at the muzzle (expands and fades in 0.16 s).</summary>
        private void SpawnRing(Vector3 center, Vector3 axis)
        {
            MuzzleRing ring = null;
            foreach (var r in rings) if (r.lr && !r.lr.gameObject.activeSelf) { ring = r; break; }
            if (ring == null)
            {
                EnsureMaterials();
                var go = new GameObject("CannonMuzzleRing");
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.loop = true;
                lr.positionCount = 28;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.sharedMaterial = trailMat;
                ring = new MuzzleRing { lr = lr };
                rings.Add(ring);
            }
            ring.center = center;
            ring.axis = axis.normalized;
            ring.age = 0f;
            ring.lr.gameObject.SetActive(true);
            UpdateRing(ring);
        }

        private void UpdateRings(float dt)
        {
            foreach (var r in rings)
            {
                if (!r.lr || !r.lr.gameObject.activeSelf) continue;
                r.age += dt;
                if (r.age >= RingTime) { r.lr.gameObject.SetActive(false); continue; }
                UpdateRing(r);
            }
        }

        private void UpdateRing(MuzzleRing r)
        {
            float u = Mathf.Clamp01(r.age / RingTime);
            float radius = Mathf.Lerp(1.5f, muzzleRingRadius, 1f - (1f - u) * (1f - u));
            var a = Vector3.Cross(r.axis, Vector3.up);
            if (a.sqrMagnitude < 1e-3f) a = Vector3.Cross(r.axis, Vector3.right);
            a.Normalize();
            var b = Vector3.Cross(r.axis, a);
            int n = r.lr.positionCount;
            for (int i = 0; i < n; i++)
            {
                float ang = i * Mathf.PI * 2f / n;
                r.lr.SetPosition(i, r.center + (a * Mathf.Cos(ang) + b * Mathf.Sin(ang)) * radius + r.axis * (u * 4f));
            }
            float w = Mathf.Lerp(1.4f, 0.3f, u);
            r.lr.startWidth = r.lr.endWidth = w;
            var c = new Color(1f, 0.85f, 0.55f, 1f - u);
            r.lr.startColor = r.lr.endColor = c;
        }

        private void OnDestroy()
        {
            foreach (var r in rings) if (r.lr) Destroy(r.lr.gameObject);
            foreach (var s in shells) if (s.model) Destroy(s.model.gameObject);
        }
    }
}
