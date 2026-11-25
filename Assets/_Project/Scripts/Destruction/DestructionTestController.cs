using System.Collections;
using System.Collections.Generic;
using CowMeat.City;
using Unity.Profiling;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor.SceneManagement;
#endif
using UnityEngine.SceneManagement;

namespace CowMeat.Destruction
{
    /// <summary>
    /// Test harness (no robot/kaiju needed). Put on the camera.
    /// RMB+mouse look, WASD/QE move, Shift fast | LMB explosion | F camera beam | H horizontal beam through tower
    /// [ ] beam height | C blast base supports | R reset | P benchmark
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class DestructionTestController : MonoBehaviour
    {
        [Header("References")]
        public DestructibleStructure tower;
        public CityDamageTracker tracker;

        [Header("Explosion (LMB)")]
        public float explosionRadius = 7f;
        public float explosionDamage = 320f;
        public float explosionForce = 12f;

        [Header("Beam (F / H)")]
        public float beamRadius = 4f;
        public float beamDamage = 600f;
        public float beamPenetration = 4f;
        public float beamLength = 600f;
        public float horizontalBeamHeight = 45f;
        public float horizontalBeamStartZ = -160f;

        [Header("Camera")]
        public float moveSpeed = 40f;
        public float lookSpeed = 3f;

        private Camera cam;
        private LineRenderer line;
        private float lineUntil;
        private float yaw, pitch;
        private string lastBeamCheck = "-";
        private string lastAction = "-";
        private bool benchmarking;
        private readonly List<string> benchLines = new List<string>();

        private float fpsAccum, fpsTime, fpsValue, worstMs, worstWindow;
        private ProfilerRecorder physicsRecorder;

        private void Awake()
        {
            cam = GetComponent<Camera>();
            Application.runInBackground = true;
            var e = transform.eulerAngles;
            yaw = e.y;
            pitch = e.x > 180f ? e.x - 360f : e.x;
            line = gameObject.GetComponent<LineRenderer>();
            if (!line) line = gameObject.AddComponent<LineRenderer>();
            line.enabled = false;
            line.positionCount = 2;
            line.widthMultiplier = 2.5f;
            line.material = new Material(Shader.Find("Sprites/Default"));
            line.startColor = line.endColor = new Color(0.4f, 0.8f, 1f, 0.9f);
        }

        private void OnEnable()
        {
            physicsRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Physics, "Physics.Simulate");
            if (!physicsRecorder.Valid)
            {
                physicsRecorder.Dispose();
                physicsRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Physics, "Physics.Processing");
            }
        }

        private void OnDisable() => physicsRecorder.Dispose();

        private void Update()
        {
            TrackFps();
            if (line.enabled && Time.time > lineUntil) line.enabled = false;
            if (benchmarking) return;

            FlyCamera();

            if (Input.GetMouseButtonDown(0) && Physics.Raycast(cam.ScreenPointToRay(Input.mousePosition), out var hit, 2000f, ~0, QueryTriggerInteraction.Ignore))
                Explode(hit.point);
            if (Input.GetKeyDown(KeyCode.F))
            {
                var ray = cam.ScreenPointToRay(Input.mousePosition);
                FireBeam(ray.origin, ray.direction);
            }
            if (Input.GetKeyDown(KeyCode.H)) FireHorizontalBeam();
            if (Input.GetKeyDown(KeyCode.LeftBracket)) horizontalBeamHeight = Mathf.Max(5f, horizontalBeamHeight - 5f);
            if (Input.GetKeyDown(KeyCode.RightBracket)) horizontalBeamHeight = Mathf.Min(95f, horizontalBeamHeight + 5f);
            if (Input.GetKeyDown(KeyCode.C)) BlastBaseSupports();
            if (Input.GetKeyDown(KeyCode.P)) StartBenchmark();
            if (Input.GetKeyDown(KeyCode.R)) ResetScene();
            if (Input.GetKeyDown(KeyCode.Alpha1)) RunScenario(1);
            if (Input.GetKeyDown(KeyCode.Alpha2)) RunScenario(2);
            if (Input.GetKeyDown(KeyCode.Alpha3)) RunScenario(3);
            if (Input.GetKeyDown(KeyCode.Alpha4)) StartCoverTest();
        }

        // ------------------------------------------------------------------ beam cover test (placeholder kaiju / robot)

        [Header("Kaiju beam cover test (4)")]
        [Tooltip("Kaiju test beam: penetration 1 = one shot breaks through one wall layer, so a tower needs repeated hits.")]
        public float kaijuBeamPenetration = 1f;
        public float kaijuBeamHeight = 45f;

        public void StartCoverTest()
        {
            if (!benchmarking) StartCoroutine(CoverTest());
        }

        /// <summary>
        /// A ~50 m robot dummy stands behind the tower; a kaiju beam is fired from the front.
        /// A) intact tower covers it, repeated shots dig a hole until the beam reaches it (one hit despite two colliders);
        /// B) a section-based building (BLD_SIDE) also covers a second dummy;
        /// C) the tower collapses -> the robot is exposed. Every shot checks tower HP loss == city tracker loss.
        /// Run on a fresh scene (R).
        /// </summary>
        private IEnumerator CoverTest()
        {
            benchmarking = true;
            benchLines.Clear();
            var c = tower ? tower.transform.position : Vector3.zero;
            var robot = SpawnRobotDummy("ROBOT_Dummy", new Vector3(c.x, 0f, c.z + 33f));
            yield return new WaitForFixedUpdate(); // new static colliders enter the physics scene

            // A) cover + hole
            bool coverOk = true, throughOk = false;
            for (int shot = 1; shot <= 6 && !throughOk; shot++)
            {
                bool hit = CoverShot($"A shot {shot}", new Vector3(c.x, kaijuBeamHeight, horizontalBeamStartZ), robot, tower ? tower.Building : null);
                if (hit && shot == 1) coverOk = false; // the intact tower did not cover
                throughOk = hit;
                yield return null; // structural resolution
                yield return new WaitForSeconds(0.3f);
            }
            Log($"[Cover] A result: intact tower covered {(coverOk ? "OK" : "FAIL")}, beam through hole {(throughOk ? "OK" : "FAIL")}");

            // B) section-based building as cover
            Building side = tracker ? tracker.FindById("BLD_SIDE") : null;
            if (side)
            {
                var sp = side.transform.position;
                var robot2 = SpawnRobotDummy("ROBOT_Dummy_Side", new Vector3(sp.x, 0f, sp.z + 30f));
                yield return new WaitForFixedUpdate();
                bool covered = true, through = false;
                for (int shot = 1; shot <= 4 && !through; shot++)
                {
                    through = CoverShot($"B side bldg shot {shot}", new Vector3(sp.x, 20f, horizontalBeamStartZ), robot2, side);
                    if (through && shot == 1) covered = false;
                    yield return new WaitForSeconds(0.3f);
                }
                Log($"[Cover] B result: section building covered {(covered ? "OK" : "FAIL")}, through after breach {(through ? "OK" : "FAIL")} " +
                    $"(side HP {side.HealthRatio * 100f:0}% {side.State})");
            }

            // C) cover lost by collapse (another panel column, still intact)
            robot.transform.position += new Vector3(10f, 0f, 0f);
            yield return new WaitForFixedUpdate();
            var originC = new Vector3(c.x + 10f, kaijuBeamHeight, horizontalBeamStartZ);
            bool before = CoverShot("C before collapse", originC, robot, tower ? tower.Building : null);
            BlastBaseSupports();
            float t0 = Time.time;
            var dm = DebrisManager.Instance;
            while (Time.time - t0 < 15f && (Time.time - t0 < 3f || dm.ActiveBlocks > 0)) yield return null;
            float debrisDmg = robot.TotalDamage;
            bool after = CoverShot($"C after collapse ({Time.time - t0:0.0}s)", originC, robot, tower ? tower.Building : null);
            Log($"[Cover] C result: covered before {(!before ? "OK" : "FAIL")}, exposed after collapse {(after ? "OK" : "FAIL")} " +
                $"(robot also took {debrisDmg:0} debris damage in total)");
            if (tower)
            {
                string dmg = tower.ValidateDamage(out bool ok);
                Log($"[Cover] tower damage {(ok ? "OK (no double count)" : "MISMATCH")}: {dmg} | city damage {(tracker ? tracker.DamageRatio * 100f : 0f):0.0}%");
            }
            benchmarking = false;
        }

        /// <summary>Fires one kaiju beam; logs robot damage / hit count and checks building loss against the tracker. Returns true if the robot was hit.</summary>
        private bool CoverShot(string label, Vector3 origin, BeamTargetDummy robot, Building cover)
        {
            float robotDmg = robot.TotalDamage, coverHp = cover ? cover.CurrentHealth : 0f;
            float cityHp = tracker ? tracker.TotalCurrentHealth : 0f;
            var hpBefore = new Dictionary<Building, float>();
            if (tracker) foreach (var b in tracker.Buildings) if (b) hpBefore[b] = b.CurrentHealth;
            int robotHits = robot.HitCount;
            int robotColliders = 0;
            foreach (var h in Physics.SphereCastAll(origin, beamRadius, Vector3.forward, beamLength, ~0, QueryTriggerInteraction.Ignore))
                if (h.collider.transform.IsChildOf(robot.transform)) robotColliders++;

            var r = DestructionUtility.FireBeam(origin, Vector3.forward, beamLength, beamRadius, beamDamage, kaijuBeamPenetration);
            ShowLine(origin, r.end);

            float got = robot.TotalDamage - robotDmg;
            int hits = robot.HitCount - robotHits;
            float coverLoss = cover ? coverHp - cover.CurrentHealth : 0f;
            float cityLoss = tracker ? cityHp - tracker.TotalCurrentHealth : 0f;
            // Buildings behind the robot may be hit too: the tracker must equal the sum of every building's own loss.
            float otherLoss = 0f;
            foreach (var kv in hpBefore) if (kv.Key && kv.Key != cover) otherLoss += kv.Value - kv.Key.CurrentHealth;
            bool trackerOk = Mathf.Abs(coverLoss + otherLoss - cityLoss) < 0.5f;
            Log($"[Cover] {label}: pieces {r.piecesDestroyed}, stopped {r.stopped} at z {r.end.z:0} | robot dmg {got:0} hits {hits} " +
                $"(robot colliders on path {robotColliders}{(hits > 1 ? " DUPLICATE" : "")}) | cover HP -{coverLoss:0}, other bldgs -{otherLoss:0}, " +
                $"city tracker -{cityLoss:0} {(trackerOk ? "OK" : "MISMATCH")}");
            return got > 0f;
        }

        private static BeamTargetDummy SpawnRobotDummy(string name, Vector3 basePos)
        {
            var go = new GameObject(name);
            go.transform.position = basePos;
            var mat = new Material(Shader.Find("Standard")) { color = new Color(0.25f, 0.4f, 0.85f) };
            PrimitiveBuilder.Box("Body", go.transform, new Vector3(0f, 22f, 0f), new Vector3(16f, 44f, 8f), mat, true);
            PrimitiveBuilder.Box("Chest", go.transform, new Vector3(0f, 47f, 0f), new Vector3(20f, 6f, 9f), mat, true);
            return go.AddComponent<BeamTargetDummy>();
        }

        // ------------------------------------------------------------------ collapse scenarios (settling checks)

        /// <summary>
        /// 1 = base blast (upper part drops), 2 = one side of a middle level blown out (asymmetric),
        /// 3 = the +X side of the two lowest levels blown out (tower leans toward the side building).
        /// Logs a settle report after reportDelay seconds.
        /// </summary>
        public void RunScenario(int id, float reportDelay = 20f)
        {
            var c = tower ? tower.transform.position : Vector3.zero;
            int n = 0;
            switch (id)
            {
                case 1:
                    BlastBaseSupports();
                    break;
                case 2:
                    foreach (float z in new[] { -15f, -5f, 5f, 15f }) n += DestructionUtility.Explode(c + new Vector3(-15f, 45f, z), 9f, 900f, 8f);
                    foreach (float z in new[] { -15f, 15f }) n += DestructionUtility.Explode(c + new Vector3(-5f, 45f, z), 9f, 900f, 8f);
                    break;
                case 3:
                    foreach (float y in new[] { 5f, 15f })
                    {
                        foreach (float z in new[] { -15f, -5f, 5f, 15f }) n += DestructionUtility.Explode(c + new Vector3(15f, y, z), 9f, 900f, 8f);
                        foreach (float z in new[] { -15f, 15f }) n += DestructionUtility.Explode(c + new Vector3(5f, y, z), 9f, 900f, 8f);
                    }
                    break;
            }
            if (id != 1) lastAction = $"Scenario {id}: {n} pieces destroyed";
            StartCoroutine(ReportAfter(id, reportDelay));
        }

        private IEnumerator ReportAfter(int id, float delay)
        {
            float t0 = Time.time;
            while (Time.time - t0 < delay) yield return null;
            Debug.Log($"[Scenario {id}] t={Time.time - t0:0.0}s {SettleReport()}");
        }

        /// <summary>Snapshot of how the wreck settled (hung blocks = static chunks resting high above the ground).</summary>
        public string SettleReport()
        {
            var dm = DebrisManager.Instance;
            float groundY = tower ? tower.transform.position.y : 0f;
            int frozenBlocks = 0, hungBlocks = 0, rubble = 0, highRubble = 0;
            float maxRubble = 0f;
            var hung = new System.Text.StringBuilder();
            foreach (var p in tower ? tower.Pieces : (IReadOnlyList<DestructiblePiece>)new DestructiblePiece[0])
            {
                if (!p || p.IsIntact || !p.gameObject.activeInHierarchy || p.GetComponentInParent<Rigidbody>()) continue;
                rubble++;
                float h = p.Collider.bounds.min.y - groundY;
                maxRubble = Mathf.Max(maxRubble, h);
                if (h > 12f) highRubble++;
            }
            foreach (Transform t in GameObject.Find("DebrisRoot") ? GameObject.Find("DebrisRoot").transform : transform)
            {
                if (!t.name.StartsWith("CollapseBlock") || t.GetComponent<Rigidbody>() || !t.gameObject.activeInHierarchy) continue;
                frozenBlocks++;
                var b = new Bounds(t.position, Vector3.zero);
                foreach (var col in t.GetComponentsInChildren<Collider>()) b.Encapsulate(col.bounds);
                if (b.min.y - groundY > 3f) { hungBlocks++; hung.Append($" [{t.name} minY {b.min.y - groundY:0.0} tilt {Vector3.Angle(t.up, Vector3.up):0}]"); }
            }
            int intactUpper = 0;
            if (tower) foreach (var p in tower.Pieces) if (p && p.IsIntact && p.Level >= 1) intactUpper++;
            return $"intact {(tower ? tower.CountState(PieceState.Intact) : 0)} (upper levels {intactUpper}) | moving blocks {dm.ActiveBlocks} bodies {dm.ActiveBodies} | " +
                   $"frozen blocks {frozenBlocks} (hung >3m: {hungBlocks}){hung} | static rubble {rubble}, max height {maxRubble:0.0} m, >12 m: {highRubble} | fractures {dm.FractureCount} (settle {dm.SettleFractureCount}) | creep failures {(tower ? tower.CreepFailures : 0)} | rubble re-dropped {dm.RubbleRevived}";
        }

        // ------------------------------------------------------------------ attacks

        public void Explode(Vector3 point)
        {
            int n = DestructionUtility.Explode(point, explosionRadius, explosionDamage, explosionForce);
            DebrisManager.Instance.EmitDust(point, 2f, 8);
            lastAction = $"Explosion at {point:F0}: {n} pieces destroyed";
        }

        public void FireBeam(Vector3 origin, Vector3 dir)
        {
            var r = DestructionUtility.FireBeam(origin, dir, beamLength, beamRadius, beamDamage, beamPenetration);
            ShowLine(origin, r.end);
            lastAction = $"Beam: {r.piecesDestroyed} pieces pulverized, {r.targetsHit} other targets hit{(r.stopped ? " (absorbed)" : "")}";
            StartCoroutine(VerifyPathNextFrame(origin, dir));
        }

        public void FireHorizontalBeam()
        {
            var c = tower ? tower.transform.position : Vector3.zero;
            FireBeam(new Vector3(c.x, horizontalBeamHeight, horizontalBeamStartZ), Vector3.forward);
        }

        /// <summary>Destroys most of the ground-level load-bearing pieces -> upper floors should collapse.</summary>
        public void BlastBaseSupports()
        {
            var c = tower ? tower.transform.position : Vector3.zero;
            int n = 0;
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
            {
                if (x == 0 && z == 0) continue;
                n += DestructionUtility.Explode(c + new Vector3(x * 15f, 5f, z * 15f), 9f, 900f, 8f);
            }
            lastAction = $"Base blast: {n} pieces destroyed";
        }

        private IEnumerator VerifyPathNextFrame(Vector3 origin, Vector3 dir)
        {
            yield return null; // let structural resolution run (LateUpdate)
            var blocker = DestructionUtility.FirstIntactPieceOnPath(origin, dir, beamLength, beamRadius * 0.5f);
            bool clear = !blocker || blocker.Structure != tower;
            lastBeamCheck = clear
                ? "CLEAR - no intact tower collider on the beam path (hole goes through)"
                : $"BLOCKED by {blocker.name}";
        }

        private void ShowLine(Vector3 a, Vector3 b)
        {
            line.SetPosition(0, a);
            line.SetPosition(1, b);
            line.enabled = true;
            lineUntil = Time.time + 0.35f;
        }

        public void ResetScene()
        {
            var scene = SceneManager.GetActiveScene();
#if UNITY_EDITOR
            EditorSceneManager.LoadSceneInPlayMode(scene.path, new LoadSceneParameters(LoadSceneMode.Single));
#else
            SceneManager.LoadScene(scene.buildIndex);
#endif
        }

        // ------------------------------------------------------------------ benchmark

        public void StartBenchmark()
        {
            if (!benchmarking) StartCoroutine(Benchmark());
        }

        private IEnumerator Benchmark()
        {
            benchmarking = true;
            benchLines.Clear();
            int total = tower ? tower.Pieces.Count : 0;
            Log($"[Bench] pieces={total}, maxActiveBodies={DebrisManager.Instance.maxActiveBodies}, physicsRecorder={(physicsRecorder.Valid ? "on" : "n/a")}");

            var dm = DebrisManager.Instance;
            if (tower) Log($"[Check] collider/visual mismatches before: {tower.CountColliderMismatches()}");
            yield return Measure("idle", 2f);
            FireHorizontalBeam();
            int fragAfterBeam = dm.ActiveFragments, chunksAfterBeam = dm.ChunkParticles;
            yield return null;
            yield return null;
            Log($"[Check] beam: path {lastBeamCheck} | {lastAction} | ejecta fragments={fragAfterBeam} chunk particles={chunksAfterBeam} " +
                $"flying pieces={dm.ActiveBodies} dust={dm.DustParticles} clouds={dm.CloudParticles}");
            yield return Measure("beam", 2f);
            Explode((tower ? tower.transform.position : Vector3.zero) + new Vector3(-8f, 25f, -15f));
            yield return Measure("explosion", 3f);

            int fracturesBefore = dm.FractureCount;
            BlastBaseSupports();
            yield return null;
            yield return null;
            int biggestBlock = 0, blockCount = 0;
            foreach (var b in FindObjectsOfType<CollapseBlock>())
                if (b.enabled) { blockCount++; biggestBlock = Mathf.Max(biggestBlock, b.PieceCount); } // disabled = frozen rubble
            Log($"[Check] collapse start: {blockCount} falling block(s), largest {biggestBlock} pieces, " +
                $"intact left {(tower ? tower.CountState(PieceState.Intact) : 0)} | clouds={dm.CloudParticles}");
            yield return Measure("collapse", 12f);
            Log($"[Check] fractures during collapse={dm.FractureCount - fracturesBefore}, peak blocks={dm.PeakActiveBlocks}, " +
                $"shredded(visual) pieces={dm.ShreddedCount}, rubble={dm.RubbleCount}");

            if (tower)
            {
                Log($"[Bench] final: intact={tower.CountState(PieceState.Intact)} detached={tower.CountState(PieceState.Detached)} " +
                    $"pulverized={tower.CountState(PieceState.Pulverized)} | tower HP={(tower.Building ? tower.Building.HealthRatio * 100f : 0f):0}% " +
                    $"| city damage={(tracker ? tracker.DamageRatio * 100f : 0f):0.0}% | impacts={dm.ImpactCount}");
                string dmg = tower.ValidateDamage(out bool ok);
                Log($"[Check] damage {(ok ? "OK (no double count)" : "MISMATCH")}: {dmg}");
                Log($"[Check] collider/visual mismatches after: {tower.CountColliderMismatches()}");
            }
            benchmarking = false;
        }

        private IEnumerator Measure(string label, float seconds)
        {
            var dm = DebrisManager.Instance;
            dm.ResetStats();
            var frames = new List<float>();
            float physSum = 0f, physMax = 0f;
            int physSamples = 0, peakBlocks = 0;
            float t0 = Time.realtimeSinceStartup;
            yield return null;
            while (Time.realtimeSinceStartup - t0 < seconds)
            {
                frames.Add(Time.unscaledDeltaTime * 1000f);
                if (physicsRecorder.Valid)
                {
                    float ms = physicsRecorder.LastValue / 1e6f;
                    physSum += ms; physMax = Mathf.Max(physMax, ms); physSamples++;
                }
                peakBlocks = Mathf.Max(peakBlocks, dm.ActiveBlocks);
                yield return null;
            }
            frames.Sort();
            float avg = 0f;
            foreach (var f in frames) avg += f;
            avg /= Mathf.Max(1, frames.Count);
            float p95 = frames.Count > 0 ? frames[Mathf.Min(frames.Count - 1, (int)(frames.Count * 0.95f))] : 0f;
            float max = frames.Count > 0 ? frames[frames.Count - 1] : 0f;
            string phys = physSamples > 0 ? $" | physics avg {physSum / physSamples:0.00} ms, max {physMax:0.00} ms" : "";
            Log($"[Bench] {label,-9} frames={frames.Count} avg={avg:0.0} ms ({1000f / Mathf.Max(0.01f, avg):0} fps) p95={p95:0.0} max={max:0.0}{phys} " +
                $"| peak bodies={dm.PeakActiveBodies} blocks={peakBlocks} rubble={dm.RubbleCount} dust={dm.DustParticles} " +
                $"clouds={dm.CloudParticles} chunks={dm.ChunkParticles} fragments={dm.ActiveFragments}");
        }

        private void Log(string s)
        {
            benchLines.Add(s);
            Debug.Log(s);
        }

        // ------------------------------------------------------------------ camera & HUD

        private void FlyCamera()
        {
            if (Input.GetMouseButton(1))
            {
                yaw += Input.GetAxis("Mouse X") * lookSpeed;
                pitch = Mathf.Clamp(pitch - Input.GetAxis("Mouse Y") * lookSpeed, -89f, 89f);
                transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            }
            var move = new Vector3(
                (Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0),
                (Input.GetKey(KeyCode.E) ? 1 : 0) - (Input.GetKey(KeyCode.Q) ? 1 : 0),
                (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0));
            float speed = moveSpeed * (Input.GetKey(KeyCode.LeftShift) ? 3f : 1f);
            transform.position += transform.TransformDirection(move) * speed * Time.unscaledDeltaTime;
        }

        private void TrackFps()
        {
            float dt = Time.unscaledDeltaTime;
            fpsAccum += 1f; fpsTime += dt;
            worstWindow = Mathf.Max(worstWindow, dt * 1000f);
            if (fpsTime >= 0.5f)
            {
                fpsValue = fpsAccum / fpsTime;
                worstMs = worstWindow;
                fpsAccum = 0f; fpsTime = 0f; worstWindow = 0f;
            }
        }

        private void OnGUI()
        {
            var dm = DebrisManager.Instance;
            GUILayout.BeginArea(new Rect(10, 10, 680, 560), GUI.skin.box);
            GUILayout.Label("<b>Destruction Test</b>  RMB look | WASD/QE move (Shift fast) | LMB explosion | F beam from camera\n" +
                            $"H horizontal beam (height {horizontalBeamHeight:0} m, [ ] to change) | C blast base supports | P benchmark | R reset\n" +
                            "1 base collapse | 2 asymmetric mid-level | 3 lean toward side building (settle report after 20 s)\n" +
                            "4 kaiju beam cover test (robot dummy behind tower / side building, then collapse)",
                            new GUIStyle(GUI.skin.label) { richText = true });
            GUILayout.Label($"FPS {fpsValue:0} | worst frame {worstMs:0.0} ms" +
                            (physicsRecorder.Valid ? $" | physics {physicsRecorder.LastValue / 1e6f:0.00} ms" : ""));
            if (tower)
                GUILayout.Label($"Pieces intact {tower.CountState(PieceState.Intact)} / detached {tower.CountState(PieceState.Detached)} / " +
                                $"pulverized {tower.CountState(PieceState.Pulverized)}  (total {tower.Pieces.Count})");
            GUILayout.Label($"Dynamic bodies {dm.ActiveBodies} (peak {dm.PeakActiveBodies}, max {dm.maxActiveBodies}) | falling blocks {dm.ActiveBlocks} | " +
                            $"rubble {dm.RubbleCount} | impacts {dm.ImpactCount}");
            GUILayout.Label($"Dust {dm.DustParticles} | clouds {dm.CloudParticles} | chunks {dm.ChunkParticles} | fragments {dm.ActiveFragments} | " +
                            $"fractures {dm.FractureCount} | shredded {dm.ShreddedCount}");
            if (tower && tower.Building) GUILayout.Label($"Tower HP {tower.Building.HealthRatio * 100f:0}% ({tower.Building.State})");
            if (tracker) GUILayout.Label($"City damage {tracker.DamageRatio * 100f:0.0}% | collapsed buildings {tracker.CollapsedCount}");
            GUILayout.Label($"Last action: {lastAction}");
            GUILayout.Label($"Beam path check: {lastBeamCheck}");
            if (benchmarking) GUILayout.Label("BENCHMARK RUNNING...");
            foreach (var l in benchLines) GUILayout.Label(l);
            GUILayout.EndArea();
        }
    }
}
