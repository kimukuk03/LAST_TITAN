using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CowMeat.Player
{
    /// <summary>
    /// MechWeaponLab scene only (Revision11): the blue titan carries every weapon model the Medium Mech Striker pack ships
    /// (ScifiMechStandardWeapons: MG barrel, medium standard laser, 20 cm canon barrel, SRM rack x2, LRM rack x5, LRM rack
    /// x5 half), parented to the skeleton bones so they follow every animation. Mount points are the asset author's own
    /// loadout from MediumMechStrikerMasterPrefab (bone-local positions / rotations copied 1:1); the 20 cm canon and the
    /// LRM x5 half are not in that loadout and use the mirrored free slots (right forearm / right shoulder back).
    ///
    /// Firing is a PROTOTYPE written for this lab (the asset pack has models only - no weapon logic / FX): MG = tracer
    /// stream, laser = straight energy beam, canon = heavy single shell (asset projectile + ejected casing), SRM = fast
    /// short-range missiles, LRM = lofted homing missiles (asset missile models). Lab damage numbers live here and never
    /// touch PlayerRobotController (normal attacks, cooldowns, X ultimate unchanged). The robot stays playable.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class MechWeaponLab : MonoBehaviour
    {
        public enum Kind { MachineGun, Laser, Cannon, SRM, LRM, LRMHalf }

        [Header("Weapon models (Assets/MediumMechStriker/Prefabs/ScifiMechStandardWeapons)")]
        public GameObject mgBarrel;
        public GameObject mediumLaser;
        public GameObject cannonBarrel;
        public GameObject srmRackX2;
        public GameObject lrmRackX5;
        public GameObject lrmRackX5Half;

        [Header("Ammunition models (Assets/MediumMechStriker/Prefabs/ScifiMechAmmunition)")]
        public GameObject heavyCannonProjectile;
        public GameObject heavyCannonShell;
        public GameObject srmMissile;
        public GameObject lrmMissile;

        [Header("Layout")]
        public Vector3 robotStart = new Vector3(0f, 0f, -60f);
        public float nearTargetDistance = 70f, farTargetDistance = 380f;
        [Tooltip("The kaiju stands still as a target this far ahead (its AI is switched off in this lab).")]
        public float kaijuTargetDistance = 240f;

        [Header("Prototype weapon numbers (lab only)")]
        public float mgRange = 350f, laserRange = 500f, cannonRange = 700f, srmRange = 320f, lrmRange = 900f;
        public float mgDamage = 5f, laserDps = 140f, cannonDamage = 900f, srmDamage = 120f, lrmDamage = 160f;

        // ------------------------------------------------------------------ runtime
        private class Mount
        {
            public Kind kind;
            public int side;          // -1 left, +1 right (arm recoil / alternation)
            public bool arm;          // forearm-mounted (arm recoil) vs torso
            public Transform t;
            public Vector3 basePos;
            public float kick;
            public Renderer[] rends;
        }

        private class Shot
        {
            public Kind kind;
            public Transform model;
            public LineRenderer line;
            public Vector3 pos, vel;
            public float age, life, turn, damage, radius;
            public Transform target;
            public Vector3 targetPoint;
            public bool done;
            public TrailRenderer trail;
        }

        private readonly List<Mount> mounts = new List<Mount>();
        private readonly List<Shot> shots = new List<Shot>();
        private readonly List<MechWeaponLabTarget> targets = new List<MechWeaponLabTarget>();
        private readonly Dictionary<Kind, float> lastFired = new Dictionary<Kind, float>();
        private PlayerRobotController robot;
        private PlayerRobotRig rig;
        private Transform model;
        private float modelScale = 1f;
        private CowMeat.Kaiju.KaijuController kaiju;
        private Health kaijuHealth;
        private ThirdPersonCamera tpc;
        private Building buildingTarget;

        private Kind selected = Kind.MachineGun;
        private bool fullLoadout = true, uiMode = true, orbitCam;
        private int aimMode; // 0 near, 1 far, 2 building, 3 kaiju, 4 crosshair
        private static readonly string[] AimNames = { "NEAR TARGET", "FAR TARGET", "BUILDING", "KAIJU", "CROSSHAIR" };
        private float orbitYaw = 210f, orbitPitch = 14f, orbitDist = 150f;
        private float aimHold;
        private Vector3 aimPoint;
        private float mgBurst, laserTime;
        private int mgIndex;
        private string status = "";
        private Rect panelScreen;
        private GUIStyle box, btn, label, small;
        private Material lineMat, glMat;

        private static readonly Kind[] AllKinds = { Kind.MachineGun, Kind.Laser, Kind.Cannon, Kind.SRM, Kind.LRM, Kind.LRMHalf };

        private static string Name(Kind k)
        {
            switch (k)
            {
                case Kind.MachineGun: return "MG Barrel (machine gun)";
                case Kind.Laser: return "Medium Standard Laser";
                case Kind.Cannon: return "20cm Canon Barrel";
                case Kind.SRM: return "SRM Rack X2";
                case Kind.LRM: return "LRM Rack X5";
                default: return "LRM Rack X5 Half";
            }
        }

        private float Range(Kind k) => k == Kind.MachineGun ? mgRange : k == Kind.Laser ? laserRange : k == Kind.Cannon ? cannonRange : k == Kind.SRM ? srmRange : lrmRange;

        // ------------------------------------------------------------------ setup

        private void Start()
        {
            robot = FindObjectOfType<PlayerRobotController>();
            rig = robot ? robot.GetComponent<PlayerRobotRig>() : null;
            model = rig && rig.animator ? rig.animator.transform : null;
            modelScale = model ? model.lossyScale.x : 1f;
            kaiju = FindObjectOfType<CowMeat.Kaiju.KaijuController>();
            kaijuHealth = kaiju ? kaiju.GetComponent<Health>() : null;
            tpc = Camera.main ? Camera.main.GetComponent<ThirdPersonCamera>() : null;
            ThirdPersonCamera.ExternalCursorFree = () => uiMode;
            lineMat = new Material(Shader.Find("Sprites/Default")) { name = "WeaponLabLine" };

            PlaceRobot();
            if (kaiju)
            {
                // stationary target: no AI, no movement (its body / weak-point colliders still take damage)
                kaiju.autoAttack = false;
                kaiju.LabCancel();
                var kcc = kaiju.GetComponent<CharacterController>();
                if (kcc) kcc.enabled = false;
                var kp = GroundAt(robotStart + Vector3.forward * kaijuTargetDistance + Vector3.right * 70f);
                kaiju.transform.SetPositionAndRotation(kp, Quaternion.LookRotation(robotStart - kp));
                if (kcc) kcc.enabled = true;
                kaiju.enabled = false;
            }
            BuildMounts();
            BuildTargets();
            ApplyLoadoutVisibility();
            status = $"{mounts.Count} weapon models mounted";
        }

        private void OnDestroy()
        {
            ThirdPersonCamera.ExternalCursorFree = null;
        }

        private void PlaceRobot()
        {
            if (!robot) return;
            var cc = robot.GetComponent<CharacterController>();
            if (cc) cc.enabled = false;
            robot.transform.SetPositionAndRotation(GroundAt(robotStart), Quaternion.identity);
            if (cc) cc.enabled = true;
            if (tpc) tpc.SnapToTarget();
        }

        private static Vector3 GroundAt(Vector3 p)
        {
            if (Physics.Raycast(new Vector3(p.x, 500f, p.z), Vector3.down, out var hit, 1000f, 1 << CombatLayers.Ground, QueryTriggerInteraction.Ignore))
                return hit.point;
            return new Vector3(p.x, 0f, p.z);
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
        /// The asset author's loadout (MediumMechStrikerMasterPrefab, bone-local) + the two models it leaves out on the
        /// mirrored free slots. Nothing overlaps: chest MGs, left-arm lasers, right-arm canon, right-shoulder SRMs
        /// (front row) with the LRM x5 half behind them, left-shoulder LRM x5 pair.
        /// </summary>
        private void BuildMounts()
        {
            if (!model) { status = "robot model not found"; return; }
            var torso = Find(model, "UpperTorso");
            var armL = Find(model, "LowerArm_L");
            var armR = Find(model, "LowerArm_R");
            var qTorso = new Quaternion(0f, 0f, 0f, -1f);
            var qArm = new Quaternion(-0.000000011238f, -0.7071068f, -0.7071067f, 0.00000022197f);
            var qRightRack = new Quaternion(0f, 0f, -0.7071067f, -0.70710677f);
            var qLeftRack = new Quaternion(0f, 0f, 0.7071068f, -0.7071067f);
            // machine guns: chest, both sides (author loadout)
            Add(Kind.MachineGun, mgBarrel, torso, new Vector3(-1.5830007f, 3.1286063f, 1.6315026f), qTorso, -1, false);
            Add(Kind.MachineGun, mgBarrel, torso, new Vector3(1.5829997f, 3.1286073f, 1.6315007f), qTorso, 1, false);
            // lasers: left forearm, two side by side (author loadout)
            Add(Kind.Laser, mediumLaser, armL, new Vector3(1.006709f, 2.5314798f, -0.32615614f), qArm, -1, true);
            Add(Kind.Laser, mediumLaser, armL, new Vector3(1.0067086f, 2.5314817f, 0.07284403f), qArm, -1, true);
            // 20 cm canon: not in the author loadout -> the mirrored slot on the right forearm
            Add(Kind.Cannon, cannonBarrel, armR, new Vector3(-1.0067f, 2.5314f, -0.1267f), qArm, 1, true);
            // SRM racks: right shoulder front row, three (author loadout)
            Add(Kind.SRM, srmRackX2, torso, new Vector3(1.3499992f, 4.849996f, 0.9940042f), qRightRack, 1, false);
            Add(Kind.SRM, srmRackX2, torso, new Vector3(1.7719991f, 4.849999f, 0.99400324f), qRightRack, 1, false);
            Add(Kind.SRM, srmRackX2, torso, new Vector3(2.2069995f, 4.8499985f, 0.99400324f), qRightRack, 1, false);
            // LRM x5: left shoulder, front + back (author loadout)
            Add(Kind.LRM, lrmRackX5, torso, new Vector3(-1.7900009f, 4.8275084f, 0.3880033f), qLeftRack, -1, false);
            Add(Kind.LRM, lrmRackX5, torso, new Vector3(-1.7860011f, 5.595506f, -0.752997f), qLeftRack, -1, false);
            // LRM x5 half: not in the author loadout -> the free right-shoulder back slot (mirror of the rear LRM)
            Add(Kind.LRMHalf, lrmRackX5Half, torso, new Vector3(1.7860011f, 5.595506f, -0.752997f), qRightRack, 1, false);
        }

        private void Add(Kind kind, GameObject prefab, Transform bone, Vector3 pos, Quaternion rot, int side, bool arm)
        {
            if (!prefab || !bone) return;
            var go = Instantiate(prefab, bone);
            go.name = "Lab_" + prefab.name;
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = Vector3.one;
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Destroy(c); // visual only: never blocks the robot
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = robot.gameObject.layer;
            mounts.Add(new Mount { kind = kind, side = side, arm = arm, t = go.transform, basePos = pos, rends = go.GetComponentsInChildren<Renderer>(true) });
        }

        private void ApplyLoadoutVisibility()
        {
            foreach (var m in mounts) m.t.gameObject.SetActive(fullLoadout || m.kind == selected);
        }

        private int Count(Kind k)
        {
            int n = 0;
            foreach (var m in mounts) if (m.kind == k) n++;
            return n;
        }

        // ------------------------------------------------------------------ targets

        private void BuildTargets()
        {
            foreach (var t in targets) if (t) Destroy(t.gameObject);
            targets.Clear();
            var basePos = robot ? robot.transform.position : robotStart;
            const int Solid = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            // far target: in front of the first building along the line (never inside one)
            float far = farTargetDistance;
            if (Physics.SphereCast(basePos + Vector3.up * 20f, 6f, Vector3.forward, out var hit, farTargetDistance, Solid, QueryTriggerInteraction.Ignore))
                far = Mathf.Max(nearTargetDistance + 60f, hit.distance - 20f);
            targets.Add(MakeTarget("NEAR", GroundAt(basePos + Vector3.forward * nearTargetDistance + Vector3.right * -18f), 14f, new Color(0.95f, 0.75f, 0.2f)));
            targets.Add(MakeTarget("FAR", GroundAt(basePos + Vector3.forward * far + Vector3.right * 12f), 24f, new Color(0.3f, 0.85f, 1f)));
            // destructible building: the nearest section / piece building ahead-left
            buildingTarget = null;
            float best = float.MaxValue;
            foreach (var b in FindObjectsOfType<Building>())
            {
                var to = b.transform.position - basePos;
                to.y = 0f;
                if (Vector3.Dot(to.normalized, Vector3.forward) < 0.3f) continue;
                if (to.magnitude < best) { best = to.magnitude; buildingTarget = b; }
            }
        }

        private MechWeaponLabTarget MakeTarget(string name, Vector3 ground, float size, Color c)
        {
            var root = new GameObject("WeaponLabTarget_" + name);
            root.transform.position = ground;
            root.transform.rotation = Quaternion.LookRotation(Vector3.back);
            var post = GameObject.CreatePrimitive(PrimitiveType.Cube);
            post.transform.SetParent(root.transform, false);
            post.transform.localScale = new Vector3(size * 0.15f, size * 1.6f, size * 0.15f);
            post.transform.localPosition = Vector3.up * size * 0.8f;
            var board = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            board.transform.SetParent(root.transform, false);
            board.transform.localScale = new Vector3(size, size * 0.06f, size);
            board.transform.localPosition = Vector3.up * size * 1.7f;
            board.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            var mat = new Material(Shader.Find("Standard")) { color = c };
            board.GetComponent<Renderer>().sharedMaterial = mat;
            post.GetComponent<Renderer>().sharedMaterial = new Material(Shader.Find("Standard")) { color = new Color(0.3f, 0.3f, 0.32f) };
            var t = root.AddComponent<MechWeaponLabTarget>();
            t.label = name;
            t.board = board.GetComponent<Renderer>();
            t.baseColor = c;
            return t;
        }

        private Vector3 AimPoint()
        {
            switch (aimMode)
            {
                case 0: return targets.Count > 0 && targets[0] ? targets[0].board.bounds.center : robot.transform.position + Vector3.forward * 80f + Vector3.up * 25f;
                case 1: return targets.Count > 1 && targets[1] ? targets[1].board.bounds.center : robot.transform.position + Vector3.forward * 300f + Vector3.up * 25f;
                case 2:
                    if (buildingTarget)
                    {
                        var c = buildingTarget.transform.position;
                        var from = robot.transform.position + Vector3.up * 40f;
                        var to = new Vector3(c.x, from.y, c.z) - from;
                        if (Physics.Raycast(from, to.normalized, out var bh, to.magnitude + 60f, CombatLayers.WorldMask & ~(1 << CombatLayers.Ground), QueryTriggerInteraction.Ignore))
                            return bh.point;
                        return c + Vector3.up * 30f;
                    }
                    break;
                case 3:
                    if (kaiju) return kaiju.transform.position + Vector3.up * 32f;
                    break;
            }
            var cam = Camera.main;
            if (!cam) return robot.transform.position + robot.transform.forward * 300f;
            if (Physics.Raycast(cam.transform.position, cam.transform.forward, out var h, 1500f, CombatLayers.PlayerAttackMask, QueryTriggerInteraction.Ignore)) return h.point;
            return cam.transform.position + cam.transform.forward * 900f;
        }

        // ------------------------------------------------------------------ update

        private void Update()
        {
            if (!robot) return;
            if (Input.GetKeyDown(KeyCode.Tab)) uiMode = !uiMode;
            if (uiMode && Input.GetMouseButtonDown(0))
            {
                var mp = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                if (!panelScreen.Contains(mp) && !orbitCam) uiMode = false;
            }
            for (int i = 0; i < AllKinds.Length; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) Select(AllKinds[i]);
            if (Input.GetKeyDown(KeyCode.T)) Fire(selected);
            if (Input.GetKeyDown(KeyCode.G)) FireAll();
            if (Input.GetKeyDown(KeyCode.C)) ToggleCam();

            float dt = Time.deltaTime;
            if (aimHold > 0f)
            {
                aimHold -= dt;
                aimPoint = AimPoint();
                // the robot turns its body to the target and the torso aim layer points the guns
                var to = aimPoint - robot.transform.position;
                to.y = 0f;
                if (to.sqrMagnitude > 1f && !robot.IsKnockedBack && !robot.IsGrabbed)
                    robot.transform.rotation = Quaternion.RotateTowards(robot.transform.rotation, Quaternion.LookRotation(to), 360f * dt);
                if (rig) rig.SetAim(aimPoint);
                if (aimHold <= 0f && rig) rig.ClearAim();
            }
            UpdateMg(dt);
            UpdateLaser(dt);
            UpdateShots(dt);
            UpdateRecoil(dt);
            foreach (var t in targets)
            {
                if (!t) continue;
                t.flash = Mathf.MoveTowards(t.flash, 0f, dt * 5f);
                if (t.board) t.board.sharedMaterial.color = Color.Lerp(t.hp > 0f ? t.baseColor : new Color(0.25f, 0.25f, 0.25f), Color.white, t.flash);
            }
            if (kaijuHealth && kaijuHealth.CurrentHealth < kaijuHealth.MaxHealth * 0.15f) kaijuHealth.Configure(Team.Kaiju, kaijuHealth.MaxHealth);
        }

        private void LateUpdate()
        {
            if (orbitCam) OrbitCamera();
        }

        private void ToggleCam()
        {
            orbitCam = !orbitCam;
            if (tpc) tpc.enabled = !orbitCam;
            if (!orbitCam && tpc) tpc.SnapToTarget();
        }

        private void OrbitCamera()
        {
            var cam = Camera.main;
            if (!cam || !robot) return;
            if (Input.GetMouseButton(1))
            {
                orbitYaw += Input.GetAxis("Mouse X") * 4f;
                orbitPitch = Mathf.Clamp(orbitPitch - Input.GetAxis("Mouse Y") * 3f, -5f, 80f);
            }
            orbitDist = Mathf.Clamp(orbitDist * (1f - Input.mouseScrollDelta.y * 0.1f), 40f, 600f);
            var focus = robot.transform.position + Vector3.up * 34f;
            var cp = focus + Quaternion.Euler(orbitPitch, robot.transform.eulerAngles.y + orbitYaw, 0f) * Vector3.back * orbitDist;
            cam.transform.SetPositionAndRotation(cp, Quaternion.LookRotation(focus - cp));
        }

        private void Select(Kind k)
        {
            selected = k;
            if (!fullLoadout) ApplyLoadoutVisibility();
            status = "selected " + Name(k);
        }

        // ------------------------------------------------------------------ firing

        private void FireAll()
        {
            foreach (var k in AllKinds) if (fullLoadout || k == selected) Fire(k);
            status = fullLoadout ? "ALL WEAPONS FIRED" : "single mode: only " + Name(selected);
        }

        private void Fire(Kind k)
        {
            if (!robot || robot.IsDead) return;
            if (!fullLoadout && k != selected) return;
            if (Count(k) == 0) { status = Name(k) + ": not mounted (model missing)"; return; }
            aimHold = 1.2f;
            aimPoint = AimPoint();
            lastFired[k] = Time.time;
            switch (k)
            {
                case Kind.MachineGun: mgBurst = 1.0f; break;
                case Kind.Laser: laserTime = 0.6f; CombatFX.Play(CombatFX.Sfx.Charge, robot.transform.position + Vector3.up * 30f, 0.6f, 2f); break;
                case Kind.Cannon: FireCannon(); break;
                case Kind.SRM: FireMissiles(Kind.SRM, 2); break;
                default: FireMissiles(k, 5); break;
            }
            status = "fired " + Name(k);
        }

        private IEnumerable<Mount> MountsOf(Kind k)
        {
            foreach (var m in mounts) if (m.kind == k && m.t.gameObject.activeInHierarchy) yield return m;
        }

        /// <summary>Front tip of a weapon model along the aim (from its rendered bounds - works for any model axis).</summary>
        private static Vector3 Muzzle(Mount m, Vector3 dir)
        {
            var b = new Bounds(m.t.position, Vector3.zero);
            bool any = false;
            foreach (var r in m.rends)
            {
                if (!r) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            var e = b.extents;
            return b.center + dir * (Mathf.Abs(e.x * dir.x) + Mathf.Abs(e.y * dir.y) + Mathf.Abs(e.z * dir.z) + 0.5f);
        }

        private void Kick(Mount m, float amount)
        {
            m.kick = Mathf.Max(m.kick, amount);
            if (!rig) return;
            if (m.arm) rig.RecoilArm(m.side, Mathf.Clamp01(amount));
            else rig.Recoil();
        }

        private void UpdateRecoil(float dt)
        {
            foreach (var m in mounts)
            {
                if (!m.t) continue;
                m.kick = Mathf.MoveTowards(m.kick, 0f, dt * 6f);
                // recoil slides the model back along the robot's backward axis, in the bone's frame
                var back = m.t.parent ? m.t.parent.InverseTransformDirection(-robot.transform.forward) : Vector3.back;
                m.t.localPosition = m.basePos + back.normalized * (m.kick * 0.35f);
            }
        }

        private const int HitMask = CombatLayers.PlayerAttackMask | (1 << CombatLayers.Default);

        private void UpdateMg(float dt)
        {
            if (mgBurst <= 0f) return;
            mgBurst -= dt;
            float interval = 1f / 22f;
            lastMgShot += dt;
            while (lastMgShot >= interval)
            {
                lastMgShot -= interval;
                var list = new List<Mount>(MountsOf(Kind.MachineGun));
                if (list.Count == 0) { mgBurst = 0f; return; }
                var m = list[mgIndex++ % list.Count];
                var dir = (aimPoint - m.t.position).normalized;
                dir = (dir + Random.insideUnitSphere * 0.012f).normalized;
                var from = Muzzle(m, dir);
                var end = from + dir * mgRange;
                if (Physics.Raycast(from, dir, out var hit, mgRange, HitMask, QueryTriggerInteraction.Ignore))
                {
                    end = hit.point;
                    Damage(hit.collider, hit.point, mgDamage, 0f);
                    CombatFX.Sparks(hit.point, new Color(1f, 0.85f, 0.4f), 4, 22f);
                    if (Random.value < 0.3f) DebrisManager.Instance.EmitDust(hit.point, 2f, 1);
                }
                Tracer(from, end, new Color(1f, 0.85f, 0.35f), 0.7f, 0.05f);
                CombatFX.Flash(from, new Color(1f, 0.8f, 0.4f), 3f, 18f, 0.03f);
                if (mgIndex % 3 == 0) CombatFX.Play(CombatFX.Sfx.Shot, from, 0.35f, Random.Range(1.6f, 1.9f));
                Kick(m, 0.4f);
            }
            if (mgBurst <= 0f) lastMgShot = 0f;
        }
        private float lastMgShot;

        private readonly List<LineRenderer> laserLines = new List<LineRenderer>();
        private float nextLaserTick;

        private void UpdateLaser(float dt)
        {
            int i = 0;
            if (laserTime > 0f)
            {
                laserTime -= dt;
                bool tick = Time.time >= nextLaserTick;
                if (tick) nextLaserTick = Time.time + 0.05f;
                foreach (var m in MountsOf(Kind.Laser))
                {
                    var dir = (aimPoint - m.t.position).normalized;
                    var from = Muzzle(m, dir);
                    var end = from + dir * laserRange;
                    if (Physics.Raycast(from, dir, out var hit, laserRange, HitMask, QueryTriggerInteraction.Ignore))
                    {
                        end = hit.point;
                        if (tick)
                        {
                            using (Building.Local(4f)) Damage(hit.collider, hit.point, laserDps * 0.05f, 0f);
                            CombatFX.Sparks(hit.point, new Color(1f, 0.4f, 0.3f), 6, 30f);
                            DebrisManager.Instance.EmitDust(hit.point, 2.5f, 1);
                        }
                    }
                    while (laserLines.Count <= i * 2 + 1) laserLines.Add(MakeLine("LabLaser", 2));
                    var core = laserLines[i * 2];
                    var glow = laserLines[i * 2 + 1];
                    float w = 0.9f + 0.15f * Mathf.Sin(Time.time * 60f);
                    SetLine(core, from, end, 0.9f * w, Color.white, Color.white);
                    SetLine(glow, from, end, 3.2f * w, new Color(1f, 0.25f, 0.2f, 0.75f), new Color(1f, 0.35f, 0.25f, 0.5f));
                    if (tick) CombatFX.Flash(from, new Color(1f, 0.35f, 0.3f), 4f, 25f, 0.05f);
                    Kick(m, 0.2f);
                    i++;
                }
            }
            for (int k = i * 2; k < laserLines.Count; k++) laserLines[k].enabled = false;
        }

        private void FireCannon()
        {
            foreach (var m in MountsOf(Kind.Cannon))
            {
                var dir = (aimPoint - m.t.position).normalized;
                var from = Muzzle(m, dir);
                var s = NewShot(Kind.Cannon, heavyCannonProjectile, from, dir * 420f);
                s.life = cannonRange / 420f + 0.3f;
                s.damage = cannonDamage;
                s.radius = 1.5f;
                CombatFX.Flash(from, new Color(1f, 0.75f, 0.4f), 14f, 80f, 0.08f);
                CombatFX.Sparks(from, new Color(1f, 0.8f, 0.4f), 24, 60f);
                RobotMissiles.Smoke(from, 8, 6f, dir * 10f);
                CombatFX.Play(CombatFX.Sfx.Boom, from, 1f, 1.25f);
                ThirdPersonCamera.Shake(1.4f, 0.2f);
                Kick(m, 1.5f);
                EjectCasing(m);
            }
        }

        private void EjectCasing(Mount m)
        {
            if (!heavyCannonShell) return;
            var go = Instantiate(heavyCannonShell, m.t.position + robot.transform.right * 3f, m.t.rotation);
            go.transform.localScale = Vector3.one * modelScale;
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Destroy(c);
            var s = new Shot { kind = Kind.Cannon, model = go.transform, pos = go.transform.position, vel = robot.transform.right * 25f + Vector3.up * 18f - robot.transform.forward * 6f, life = 2.5f, damage = -1f };
            shots.Add(s);
        }

        private void FireMissiles(Kind k, int perRack)
        {
            int idx = 0;
            Transform tgt = aimMode == 3 && kaiju ? kaiju.transform : null;
            foreach (var m in MountsOf(k))
            {
                for (int j = 0; j < perRack; j++, idx++)
                {
                    var fwd = robot.transform.forward;
                    var dir = k == Kind.SRM ? ((aimPoint - m.t.position).normalized * 0.85f + Vector3.up * 0.15f + Random.insideUnitSphere * 0.08f).normalized
                                            : (Vector3.up * 0.9f + fwd * 0.35f + robot.transform.right * m.side * 0.25f + Random.insideUnitSphere * 0.15f).normalized;
                    var from = Muzzle(m, k == Kind.SRM ? (aimPoint - m.t.position).normalized : Vector3.up) + Random.insideUnitSphere * 0.8f;
                    var s = NewShot(k, k == Kind.SRM ? srmMissile : lrmMissile, from, dir * (k == Kind.SRM ? 160f : 95f));
                    s.life = k == Kind.SRM ? srmRange / 200f + 0.4f : 7f;
                    s.turn = k == Kind.SRM ? 140f : 85f;
                    s.damage = k == Kind.SRM ? srmDamage : lrmDamage;
                    s.radius = 1.2f;
                    s.target = tgt;
                    s.targetPoint = aimPoint + Random.insideUnitSphere * (k == Kind.SRM ? 4f : 9f);
                    s.age = -idx * (k == Kind.SRM ? 0.06f : 0.09f); // ripple fire
                    if (s.model) s.model.gameObject.SetActive(false);
                }
                Kick(m, 0.6f);
            }
            CombatFX.Play(CombatFX.Sfx.Missile, robot.transform.position + Vector3.up * 45f, 0.9f, k == Kind.SRM ? 1.2f : 0.85f);
        }

        private Shot NewShot(Kind k, GameObject prefab, Vector3 from, Vector3 vel)
        {
            var s = new Shot { kind = k, pos = from, vel = vel };
            if (prefab)
            {
                var go = Instantiate(prefab, from, Quaternion.identity);
                go.name = "Lab_" + prefab.name;
                go.transform.localScale = Vector3.one * modelScale;
                foreach (var c in go.GetComponentsInChildren<Collider>(true)) Destroy(c);
                s.model = go.transform;
                Orient(s);
                var tr = go.AddComponent<TrailRenderer>();
                tr.time = k == Kind.Cannon ? 0.15f : 0.6f;
                tr.startWidth = k == Kind.Cannon ? 1.6f : 1.3f;
                tr.endWidth = 0f;
                tr.sharedMaterial = lineMat;
                tr.startColor = k == Kind.Cannon ? new Color(1f, 0.85f, 0.5f, 0.9f) : new Color(1f, 0.95f, 0.9f, 0.85f);
                tr.endColor = new Color(0.7f, 0.7f, 0.7f, 0f);
                s.trail = tr;
            }
            shots.Add(s);
            return s;
        }

        /// <summary>Points the model's longest local axis along the velocity (the pack's models are modelled along one axis).</summary>
        private static void Orient(Shot s)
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

        private void UpdateShots(float dt)
        {
            for (int i = shots.Count - 1; i >= 0; i--)
            {
                var s = shots[i];
                s.age += dt;
                if (s.age < 0f) continue; // waiting in the ripple
                if (s.model && !s.model.gameObject.activeSelf)
                {
                    s.model.gameObject.SetActive(true);
                    s.model.position = s.pos;
                    RobotMissiles.Smoke(s.pos, 3, 4f, -s.vel.normalized * 4f);
                    CombatFX.Flash(s.pos, new Color(1f, 0.6f, 0.3f), 4f, 24f, 0.04f);
                }
                if (s.damage < 0f)
                {
                    // ejected casing: simple ballistic tumble
                    s.vel += Vector3.down * 40f * dt;
                    s.pos += s.vel * dt;
                    if (s.model) { s.model.position = s.pos; s.model.Rotate(400f * dt, 300f * dt, 0f, Space.Self); }
                    if (s.age > s.life || s.pos.y < GroundAt(s.pos).y) Kill(i);
                    continue;
                }
                if (s.kind == Kind.SRM || s.kind == Kind.LRM || s.kind == Kind.LRMHalf)
                {
                    var tp = s.target ? s.target.position + Vector3.up * 32f : s.targetPoint;
                    float gate = s.kind == Kind.SRM ? 0.12f : 0.6f; // LRMs climb first, then dive
                    if (s.age > gate)
                    {
                        var want = (tp - s.pos).normalized;
                        s.vel = Vector3.RotateTowards(s.vel, want * s.vel.magnitude, s.turn * Mathf.Deg2Rad * dt, 0f);
                    }
                    float top = s.kind == Kind.SRM ? 240f : 190f;
                    s.vel = s.vel.normalized * Mathf.MoveTowards(s.vel.magnitude, top, 160f * dt);
                    if (Time.frameCount % 2 == 0) RobotMissiles.Smoke(s.pos - s.vel.normalized * 2f, 1, 2.5f, Vector3.up);
                }
                else s.vel += Vector3.down * 9.8f * dt; // canon shell: slight drop
                var step = s.vel * dt;
                float len = step.magnitude;
                if (len > 1e-4f && Physics.SphereCast(s.pos, s.radius, step / len, out var hit, len, HitMask, QueryTriggerInteraction.Ignore))
                {
                    Explode(s, hit.collider, hit.point, hit.normal);
                    Kill(i);
                    continue;
                }
                s.pos += step;
                if (s.model) { s.model.position = s.pos; Orient(s); }
                if (s.age > s.life) Kill(i);
            }
        }

        private void Explode(Shot s, Collider c, Vector3 p, Vector3 n)
        {
            bool cannon = s.kind == Kind.Cannon;
            float r = cannon ? 12f : s.kind == Kind.SRM ? 7f : 9f;
            Damage(c, p, s.damage, r);
            var col = cannon ? new Color(1f, 0.7f, 0.35f) : new Color(1f, 0.55f, 0.25f);
            CombatFX.Hit(p, col, cannon ? 3f : 1.6f, CombatFX.Sfx.Boom);
            CombatFX.Flash(p, col, cannon ? 16f : 8f, cannon ? 110f : 60f, 0.1f);
            CombatFX.Sparks(p, col, cannon ? 40 : 16, cannon ? 70f : 45f);
            var dm = DebrisManager.Instance;
            dm.EmitCloud(p + n * 2f, cannon ? 12f : 6f, cannon ? 6 : 3, 8f);
            dm.EmitChips(p, Vector3.one * (cannon ? 5f : 3f), cannon ? 16 : 8);
            if (cannon) { ThirdPersonCamera.Shake(1.2f, 0.25f); CowMeat.Kaiju.KaijuAttackFX.Burst(p, col, 30f, 0.18f); }
        }

        /// <summary>Lab damage: targets / kaiju / city (buildings through DestructionUtility, so the city tally still counts).</summary>
        private void Damage(Collider c, Vector3 p, float amount, float radius)
        {
            if (!c) return;
            var t = c.GetComponentInParent<MechWeaponLabTarget>();
            if (t) { t.ApplyDamage(amount, p); return; }
            if (c.gameObject.layer == CombatLayers.Kaiju)
            {
                var d = c.GetComponentInParent<IDamageable>();
                if (d != null) d.ApplyDamage(amount, p);
                if (kaiju && kaiju.rig) kaiju.rig.Hit(Mathf.Clamp01(amount / 300f));
                return;
            }
            if (radius > 0f)
            {
                using (Building.Local(radius + 3f)) DestructionUtility.Explode(p, radius, amount, 12f, CombatLayers.WorldMask);
            }
            else
            {
                var d = c.GetComponentInParent<IDamageable>();
                if (d != null && !(d is Health)) d.ApplyDamage(amount, p);
            }
        }

        private void Kill(int i)
        {
            var s = shots[i];
            if (s.model)
            {
                foreach (var r in s.model.GetComponentsInChildren<MeshRenderer>()) r.enabled = false;
                if (s.trail) s.trail.emitting = false;
                Destroy(s.model.gameObject, s.trail ? s.trail.time + 0.05f : 0f);
            }
            shots.RemoveAt(i);
        }

        private void ResetShots()
        {
            for (int i = shots.Count - 1; i >= 0; i--)
            {
                var s = shots[i];
                if (s.model) Destroy(s.model.gameObject);
            }
            shots.Clear();
            mgBurst = laserTime = 0f;
            foreach (var l in laserLines) if (l) l.enabled = false;
            status = "shots cleared";
        }

        private void ResetTargets()
        {
            foreach (var t in targets) if (t) { t.hp = t.maxHp; t.taken = 0f; }
            int n = 0;
            foreach (var b in FindObjectsOfType<Building>())
                if (b.Sections.Length > 0) { b.ResetHealth(); n++; }
            if (kaijuHealth) kaijuHealth.Configure(Team.Kaiju, kaijuHealth.MaxHealth);
            status = $"targets reset, {n} section buildings restored";
        }

        // ------------------------------------------------------------------ visuals helpers

        private LineRenderer MakeLine(string name, int count)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = count;
            lr.sharedMaterial = lineMat;
            lr.numCapVertices = 3;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            return lr;
        }

        private static void SetLine(LineRenderer lr, Vector3 a, Vector3 b, float w, Color c0, Color c1)
        {
            lr.enabled = true;
            lr.SetPosition(0, a);
            lr.SetPosition(1, b);
            lr.startWidth = lr.endWidth = w;
            lr.startColor = c0;
            lr.endColor = c1;
        }

        private void Tracer(Vector3 a, Vector3 b, Color c, float width, float life)
        {
            var lr = MakeLine("Tracer", 2);
            SetLine(lr, a, b, width, c, new Color(c.r, c.g, c.b, 0.2f));
            Destroy(lr.gameObject, life);
        }

        // range ring of the selected weapon (debug GL, lab only)
        private void OnRenderObject()
        {
            if (!robot || Camera.current != Camera.main) return;
            if (!glMat)
            {
                glMat = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
                glMat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            }
            glMat.SetPass(0);
            GL.PushMatrix();
            GL.Begin(GL.LINES);
            var c = robot.transform.position + Vector3.up * 1.5f;
            float r = Range(selected);
            GL.Color(new Color(0.3f, 1f, 0.85f, 0.8f));
            const int Seg = 72;
            for (int i = 0; i < Seg; i++)
            {
                float a0 = i * Mathf.PI * 2f / Seg, a1 = (i + 1) * Mathf.PI * 2f / Seg;
                GL.Vertex(c + new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0)) * r);
                GL.Vertex(c + new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1)) * r);
            }
            if (aimHold > 0f)
            {
                GL.Color(new Color(1f, 0.3f, 0.2f, 0.9f));
                GL.Vertex(robot.transform.position + Vector3.up * 40f);
                GL.Vertex(aimPoint);
            }
            GL.End();
            GL.PopMatrix();
        }

        // ------------------------------------------------------------------ UI

        private void OnGUI()
        {
            if (box == null)
            {
                box = new GUIStyle(GUI.skin.box) { fontSize = 16, alignment = TextAnchor.UpperLeft };
                btn = new GUIStyle(GUI.skin.button) { fontSize = 15, fontStyle = FontStyle.Bold };
                label = new GUIStyle(GUI.skin.label) { fontSize = 14 };
                small = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            }
            float sc = Mathf.Max(0.7f, Screen.height / 1080f);
            var mtx = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(sc, sc, 1f));
            var r = new Rect(16, 16, 360, 900);
            panelScreen = new Rect(r.x * sc, r.y * sc, r.width * sc, r.height * sc);
            GUI.Box(r, "MECH WEAPON LAB  (Medium Mech Striker)", box);
            float y = r.y + 32;
            for (int i = 0; i < AllKinds.Length; i++)
            {
                var k = AllKinds[i];
                int n = Count(k);
                var old = GUI.color;
                GUI.color = k == selected ? new Color(0.5f, 1f, 0.85f) : Color.white;
                if (GUI.Button(new Rect(r.x + 10, y, 250, 30), $"{i + 1}  {Name(k)}  x{n}", btn)) Select(k);
                GUI.color = old;
                if (GUI.Button(new Rect(r.x + 266, y, 84, 30), "FIRE", btn)) { Select(k); Fire(k); }
                y += 33;
                GUI.Label(new Rect(r.x + 18, y - 4, 330, 18), $"range {Range(k):0} m   {Describe(k)}" + (n == 0 ? "   NOT MOUNTED" : ""), small);
                y += 16;
            }
            y += 6;
            if (GUI.Button(new Rect(r.x + 10, y, 165, 34), "FIRE SELECTED [T]", btn)) Fire(selected);
            if (GUI.Button(new Rect(r.x + 185, y, 165, 34), "FIRE ALL [G]", btn)) FireAll();
            y += 40;
            if (GUI.Button(new Rect(r.x + 10, y, 340, 30), "Loadout: " + (fullLoadout ? "FULL (all weapons)" : "SINGLE (" + Name(selected) + ")"), btn))
            {
                fullLoadout = !fullLoadout;
                ApplyLoadoutVisibility();
            }
            y += 34;
            if (GUI.Button(new Rect(r.x + 10, y, 340, 30), "Aim at: " + AimNames[aimMode] + "  (click: next)", btn)) aimMode = (aimMode + 1) % AimNames.Length;
            y += 34;
            if (GUI.Button(new Rect(r.x + 10, y, 165, 30), "Camera: " + (orbitCam ? "ORBIT" : "FOLLOW") + " [C]", btn)) ToggleCam();
            if (GUI.Button(new Rect(r.x + 185, y, 165, 30), uiMode ? "Play [Tab]" : "UI [Tab]", btn)) uiMode = !uiMode;
            y += 34;
            if (GUI.Button(new Rect(r.x + 10, y, 165, 30), "Reset shots", btn)) ResetShots();
            if (GUI.Button(new Rect(r.x + 185, y, 165, 30), "Reset targets", btn)) ResetTargets();
            y += 34;
            if (GUI.Button(new Rect(r.x + 10, y, 165, 30), "Reset robot", btn)) PlaceRobot();
            if (GUI.Button(new Rect(r.x + 185, y, 165, 30), "Reload lab", btn)) SceneManager.LoadScene(SceneManager.GetActiveScene().name);
            y += 40;
            GUI.Label(new Rect(r.x + 12, y, 340, 20), "Equipped (bone):", label);
            y += 20;
            foreach (var k in AllKinds)
            {
                string bones = "";
                foreach (var m in mounts) if (m.kind == k && m.t && m.t.parent) { bones = m.t.parent.name; break; }
                bool shown = false;
                foreach (var m in mounts) if (m.kind == k && m.t && m.t.gameObject.activeSelf) { shown = true; break; }
                GUI.Label(new Rect(r.x + 18, y, 340, 18), $"{(shown ? "[ON] " : "[--] ")}{Name(k)}  x{Count(k)}  on {(bones == "" ? "-" : bones)}", small);
                y += 17;
            }
            y += 6;
            string tinfo = "";
            foreach (var t in targets) if (t) tinfo += $"{t.label}: {t.taken:0} dmg   ";
            if (kaijuHealth) tinfo += $"\nKAIJU HP {kaijuHealth.CurrentHealth:0}";
            GUI.Label(new Rect(r.x + 12, y, 340, 60), tinfo, small);
            y += 44;
            GUI.Label(new Rect(r.x + 12, y, 340, 80), status + "\nPrototype firing FX (asset has models only). Orbit: right-drag / wheel. Tab: UI <-> play. Robot controls unchanged.", small);
            GUI.matrix = mtx;
        }

        private static string Describe(Kind k)
        {
            switch (k)
            {
                case Kind.MachineGun: return "tracer stream";
                case Kind.Laser: return "straight beam";
                case Kind.Cannon: return "heavy shell + casing";
                case Kind.SRM: return "fast missiles";
                default: return "lofted homing missiles";
            }
        }
    }
}
