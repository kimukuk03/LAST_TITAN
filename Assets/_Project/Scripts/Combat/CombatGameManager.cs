using System.Collections;
using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Destruction;
using CowMeat.Kaiju;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CowMeat.Combat
{
    /// <summary>
    /// Game flow + HUD (IMGUI, no UI assets needed).
    ///  - Flow: title screen (START GAME / controls / QUIT) -> 3 s countdown -> battle -> result. Esc pauses
    ///    (Resume / Restart / Title). Time is frozen (timeScale 0) on the title, the countdown and the pause menu.
    ///  - Goal: defeat the kaiju while keeping city damage low.
    ///    Victory: kaiju dead -> short slow-motion, result after the death animation, grade S/A/B/C + score by city damage.
    ///    Defeat: robot destroyed, or city damage reaches <see cref="cityLossLimit"/>.
    ///  - HUD is laid out on a 1920x1080 virtual canvas scaled to the screen height (1600x900 etc. keep the layout).
    ///  - Feedback / sound cues that only need state polling live here (attack warnings, kaiju roars, footsteps,
    ///    boost ignition, parry ring, weak-point alerts, collapse rumble), so the combat code stays unchanged.
    /// R restarts after the battle ends (F5 anytime).
    /// </summary>
    public partial class CombatGameManager : MonoBehaviour
    {
        public enum Result { Fighting, Victory, Defeat }
        public enum EndCause { None, KaijuDefeated, RobotDestroyed, CityLost }
        private enum Phase { Title, Countdown, Playing, Paused, Intro }

        [SerializeField] private Health player;
        [SerializeField] private Health kaiju;
        [SerializeField] private CityDamageTracker city;
        [Tooltip("Seconds (real time) after the robot's death before the result panel appears.")]
        [SerializeField] private float resultDelay = 1.5f;

        [Header("Goal")]
        [Tooltip("City damage ratio that loses the battle.")]
        [SerializeField, Range(0.1f, 1f)] private float cityLossLimit = 0.7f;
        [Tooltip("Result delay after a victory (real time): lets the kaiju death animation (~3.4 s) play.")]
        [SerializeField] private float victoryResultDelay = 3.6f;
        [Tooltip("Battle city damage at or below these ratios gives S / A / B; anything above is C.")]
        [SerializeField] private float gradeS = 0.05f, gradeA = 0.15f, gradeB = 0.30f;
        [SerializeField] private float killSlowMotion = 0.35f, killSlowMotionTime = 1.2f;

        [Header("Flow")]
        [Tooltip("Show the title screen when the scene starts (Restart skips it and goes straight to the countdown).")]
        [SerializeField] private bool showTitle = true;
        [SerializeField] private float countdownSeconds = 3f;

        public Result State { get; private set; } = Result.Fighting;
        private static CombatGameManager current;
        private static bool skipTitleOnce; // set by Restart (survives the scene reload)
        private static bool introOnce;     // set by the prologue: play the last-titan entrance (BattleIntro) first
        /// <summary>Victory / defeat reached: robot skills stop and no new ones start.</summary>
        public static bool BattleOver => current && current.State != Result.Fighting;
        /// <summary>The battle scene's manager (null in labs / the prologue). Read-only access for the BGM director.</summary>
        public static CombatGameManager Current => current;
        /// <summary>The title screen is up (no music yet).</summary>
        public static bool OnTitle => current && current.phase == Phase.Title;
        /// <summary>No player input: title, countdown, pause, or battle over.</summary>
        public static bool InputBlocked => current && (current.phase != Phase.Playing || current.State != Result.Fighting);
        /// <summary>A menu / result screen is up: the camera keeps the cursor free.</summary>
        public static bool CursorFree => current && (current.phase != Phase.Playing || current.ResultVisible);
        public EndCause Cause { get; private set; } = EndCause.None;
        public float BattleCityDamage => statsFrozen ? frozenCityDamage : Mathf.Max(0f, (city ? city.DamageRatio : 0f) - startCityDamage);
        private int CollapsedThisBattle => statsFrozen ? frozenCollapsed : (city ? Mathf.Max(0, city.CollapsedCount - startCollapsed) : 0);

        [Header("Defeat cinematic (Revision07)")]
        [Tooltip("Defeat plays DefeatCinematic first (robot HP 0: fall + kaiju stomp + log; city lost: alarm + log), then the DEFEAT result.")]
        [SerializeField] private bool defeatCinematic = false;
        [Tooltip("Revision10: the kaiju's death plays VictoryCinematic (collapse, last-titan shot, log), then the VICTORY result.")]
        [SerializeField] private bool victoryCinematic = false;
        private bool statsFrozen, resultHold;
        private float frozenCityDamage;
        private int frozenCollapsed;
        public float BattleTime => battleTime;

        private Phase phase = Phase.Playing;
        private float phaseStart; // unscaled
        private float endTime; // unscaled
        private float startCityDamage;
        private float battleTime;
        private int startCollapsed;
        private readonly List<Building> subscribedBuildings = new List<Building>();
        private readonly List<DestructibleStructure> subscribedStructures = new List<DestructibleStructure>();

        // HUD state (smoothed / reactive values)
        private float boostShown = 1f, robotShown = 1f, robotGhost = 1f, kaijuShown = 1f, kaijuGhost = 1f;
        private float robotGhostHold, kaijuGhostHold;
        private float robotHitTime = -99f, robotHitStrength, bigHitTime = -99f;
        private float warnTime = -99f;
        private string warnText = "";
        private int cityAlarmLevel;
        private float nextCityAlarm;

        // Sound / feedback polling
        private KaijuController kaijuCtrl;
        private KaijuState lastKaijuState = KaijuState.Idle;
        private float lastNoticeSeen;
        private bool lastDashing, lastHovering, lastAirborne;
        private float stepTimer;
        private int lastCountdownBeep = -1;

        // ------------------------------------------------------------------ setup

        public void Bind(Health playerHealth, Health kaijuHealth, CityDamageTracker tracker)
        {
            player = playerHealth;
            kaiju = kaijuHealth;
            city = tracker;
        }

        // Subscribed in OnEnable (not Start) so a domain reload during play re-binds the events.
        private void OnEnable()
        {
            current = this;
            // Revision07: the director must exist before the robot can die (it takes over the collapse).
            if (defeatCinematic && !GetComponent<DefeatCinematic>()) gameObject.AddComponent<DefeatCinematic>();
            if (victoryCinematic && !GetComponent<VictoryCinematic>()) gameObject.AddComponent<VictoryCinematic>();
            if (!player) player = FindTeam(Team.Player);
            if (!kaiju) kaiju = FindTeam(Team.Kaiju);
            if (!city) city = FindObjectOfType<CityDamageTracker>();
            if (player) { player.Died += OnPlayerDied; player.Damaged += OnPlayerDamaged; }
            if (kaiju) { kaiju.Died += OnKaijuDied; kaiju.Damaged += OnKaijuDamaged; kaijuCtrl = kaiju.GetComponent<KaijuController>(); }
            if (city)
                foreach (var b in city.Buildings)
                {
                    if (!b) continue;
                    b.SectionDestroyed += OnSectionDestroyed;
                    b.Collapsed += OnBuildingCollapsed;
                    subscribedBuildings.Add(b);
                }
            foreach (var s in FindObjectsOfType<DestructibleStructure>())
            {
                s.Changed += OnStructureChanged;
                subscribedStructures.Add(s);
            }
            if (player && player.IsDead) End(Result.Defeat, EndCause.RobotDestroyed);
            else if (kaiju && kaiju.IsDead) End(Result.Victory, EndCause.KaijuDefeated);
            InitR14(); // Revision14 hints / phase-2 HUD
        }

        private void OnDisable()
        {
            if (player) { player.Died -= OnPlayerDied; player.Damaged -= OnPlayerDamaged; }
            if (kaiju) { kaiju.Died -= OnKaijuDied; kaiju.Damaged -= OnKaijuDamaged; }
            foreach (var b in subscribedBuildings)
                if (b) { b.SectionDestroyed -= OnSectionDestroyed; b.Collapsed -= OnBuildingCollapsed; }
            foreach (var s in subscribedStructures) if (s) s.Changed -= OnStructureChanged;
            subscribedBuildings.Clear();
            subscribedStructures.Clear();
            OnDestroyR14();
            if (Time.timeScale < 1f) Time.timeScale = 1f;
            AudioListener.pause = false;
        }

        private void Start()
        {
            startCityDamage = city ? city.DamageRatio : 0f;
            startCollapsed = city ? city.CollapsedCount : 0;
            lastNoticeSeen = KaijuWeakPoints.LastNoticeTime;
            InitHudR6(); // Revision06: silhouettes from the models' scene pose (before the title / entrance pose them)
            if (State != Result.Fighting) return;
            // No countdown any more: title -> (prologue) -> entrance -> fight; Restart -> fight at once.
            if (showTitle && !skipTitleOnce) SetPhase(Phase.Title);
            else if (introOnce) SetPhase(Phase.Intro);
            else SetPhase(Phase.Playing);
            skipTitleOnce = false;
            introOnce = false;
        }

        /// <summary>Displayed game title (title / pause / result screens). The Unity project / build names are unchanged.</summary>
        public const string GameTitle = "LAST TITAN";

        /// <summary>Missile aim line: locked count, salvo size and how the salvo splits over the locked parts.</summary>
        private static string MissileAimStatus(CowMeat.Player.PlayerRobotController robot)
        {
            var parts = robot.LockedParts;
            int total = Mathf.Max(1, robot.missileCount);
            if (parts.Count == 0) return $"MISSILE AIM  -  HOVER MARKERS TO LOCK  |  {total} MISSILES -> BODY (default)";
            var split = CowMeat.Player.PlayerRobotController.Distribute(total, parts.Count);
            var sb = new System.Text.StringBuilder($"LOCKED {parts.Count}  |  {total} MISSILES:");
            for (int i = 0; i < parts.Count; i++) sb.Append(i == 0 ? "  " : "  /  ").Append(CowMeat.Kaiju.KaijuWeakPointMarkers.Name(parts[i])).Append(' ').Append(split[i]);
            return sb.ToString();
        }

        private TitleShowcase showcase;
        private bool titleControls;

        private void SetPhase(Phase p)
        {
            // Title key art (kaiju vs robot beam clash) runs only while the title is up; leaving it restores the scene.
            if (p == Phase.Title)
            {
                if (!showcase) showcase = GetComponent<TitleShowcase>() ? GetComponent<TitleShowcase>() : gameObject.AddComponent<TitleShowcase>();
                showcase.Begin();
            }
            else if (showcase && showcase.Active) showcase.End();

            phase = p;
            phaseStart = Time.unscaledTime;
            lastCountdownBeep = -1;
            bool frozen = p != Phase.Playing;
            // The title and the entrance keep time running (kaiju AI paused, robot input blocked: InputBlocked).
            Time.timeScale = frozen && p != Phase.Title && p != Phase.Intro ? 0f : 1f;
            if (p == Phase.Intro)
            {
                if (singleStepIntro)
                {
                    var intro5 = GetComponent<BattleIntroR5>() ? GetComponent<BattleIntroR5>() : gameObject.AddComponent<BattleIntroR5>();
                    intro5.Begin(this);
                }
                else
                {
                    var intro = GetComponent<BattleIntro>() ? GetComponent<BattleIntro>() : gameObject.AddComponent<BattleIntro>();
                    intro.Begin(this);
                }
            }
            AudioListener.pause = p == Phase.Paused;
            bool menu = frozen && p != Phase.Intro;
            Cursor.lockState = menu ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = menu;
        }

        private void OnPlayerDied(Health _) => End(Result.Defeat, EndCause.RobotDestroyed);

        private void OnKaijuDied(Health _)
        {
            if (State != Result.Fighting) return;
            var vc = victoryCinematic ? GetComponent<VictoryCinematic>() : null;
            if (vc)
            {
                // Revision10: result fixed now, shown after the cinematic (no slow motion: the cinematic has its own timing)
                frozenCityDamage = BattleCityDamage;
                frozenCollapsed = CollapsedThisBattle;
                statsFrozen = true;
                End(Result.Victory, EndCause.KaijuDefeated);
                resultHold = true;
                vc.Begin(kaijuCtrl, () =>
                {
                    resultHold = false;
                    endTime = Time.unscaledTime - ResultDelay;
                });
                return;
            }
            End(Result.Victory, EndCause.KaijuDefeated);
            StartCoroutine(KillSlowMotion());
            if (kaiju) StartCoroutine(DeathSounds(kaiju.transform.position));
        }

        private static Health FindTeam(Team t)
        {
            foreach (var h in FindObjectsOfType<Health>()) if (h.Team == t) return h;
            return null;
        }

        private void End(Result r, EndCause cause)
        {
            if (State != Result.Fighting) return;
            if (r == Result.Defeat)
            {
                // the result is fixed here: nothing that still happens during the defeat sequence changes it
                frozenCityDamage = BattleCityDamage;
                frozenCollapsed = CollapsedThisBattle;
                statsFrozen = true;
            }
            State = r;
            Cause = cause;
            endTime = Time.unscaledTime;
            if (WeatherDirector.Instance) WeatherDirector.Instance.OnBattleEnd(r == Result.Victory); // Revision09: clear sky / rain
            if (phase == Phase.Paused) SetPhase(Phase.Playing);
            if (r == Result.Defeat && defeatCinematic)
            {
                var dc = GetComponent<DefeatCinematic>();
                if (!dc) dc = gameObject.AddComponent<DefeatCinematic>();
                resultHold = true;
                dc.Begin(cause == EndCause.RobotDestroyed, () =>
                {
                    resultHold = false;
                    endTime = Time.unscaledTime - ResultDelay; // result panel fades in now
                });
            }
        }

        private IEnumerator KillSlowMotion()
        {
            Time.timeScale = killSlowMotion;
            yield return new WaitForSecondsRealtime(killSlowMotionTime);
            Time.timeScale = 1f;
        }

        private float ResultDelay => Cause == EndCause.KaijuDefeated ? victoryResultDelay : resultDelay;
        private bool ResultVisible => State != Result.Fighting && !resultHold && Time.unscaledTime - endTime > ResultDelay;

        // ------------------------------------------------------------------ flow

        [Tooltip("Title START plays this prologue scene first (then this battle starts without the title). Empty = straight to the countdown.")]
        public string prologueScenePath = "";
        [Tooltip("Revision05+: the entrance after the prologue is BattleIntroR5 (one step, no title). Off = the Revision04 entrance.")]
        public bool singleStepIntro = false;
        /// <summary>Battle scene whose title START opened the prologue (null when the prologue was opened directly).</summary>
        public static string ReturnBattlePath { get; private set; }

        public void StartGame()
        {
            CombatFX.PlayUI(CombatFX.Sfx.UI, 0.8f, 1f);
            if (!string.IsNullOrEmpty(prologueScenePath) && phase == Phase.Title && !QaFlag("-qaAutoStart"))
            {
                // Title -> prologue -> battle (the prologue calls EnterBattle when it ends or is skipped).
                // The prologue returns to the battle scene that started it (one prologue serves R5 and R6).
                ReturnBattlePath = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
                if (showcase && showcase.Active) showcase.End();
                LoadScenePath(prologueScenePath);
                return;
            }
            SetPhase(Phase.Playing);
        }

        /// <summary>Prologue finished / skipped: load the battle scene, play the last-titan entrance, then fight (no countdown).</summary>
        public static void EnterBattle(string scenePath)
        {
            skipTitleOnce = true;
            introOnce = true;
            LoadScenePath(scenePath);
        }

        /// <summary>The entrance camera has settled on the play camera: control and the kaiju AI start together.</summary>
        public void BeginBattleFromIntro()
        {
            if (phase == Phase.Intro) SetPhase(Phase.Playing);
        }

        // ------------------------------------------------------------------ hit confirmation (gun / missiles)
        private float gunHitTime = -9f, gunWeakTime = -9f, misHitTime = -9f, misWeakTime = -9f, misBreakTime = -9f;
        private int misHits;

        /// <summary>
        /// A robot weapon actually damaged the kaiju (called where the damage is applied - misses and city hits never
        /// report). weak = a weak point (not the plain body); broke = this hit disabled the part.
        /// </summary>
        public static void ReportHit(bool missile, bool weak, bool broke)
        {
            var g = current;
            if (!g) return;
            float now = Time.unscaledTime;
            if (!missile)
            {
                g.gunHitTime = now;
                if (weak) g.gunWeakTime = now;
                return;
            }
            if (now - g.misHitTime > 0.9f) g.misHits = 0; // a new salvo
            g.misHits++;
            g.misHitTime = now;
            if (weak) g.misWeakTime = now;
            if (broke) g.misBreakTime = now;
        }

        /// <summary>
        /// Centre hit markers (distinct from the cyan reticle and the kaiju's weak-point crosses): gun = four short
        /// diagonal ticks (white, orange on weak points), held 0.1 s and refreshed by every hit (no strobing at 24/s);
        /// missiles = a larger diamond + one coalesced "HIT x n" line (yellow, orange WEAK, red PART BROKEN).
        /// </summary>
        private void DrawHitMarkers(float cx, float cy, float now)
        {
            float g = now - gunHitTime;
            if (g < 0.16f)
            {
                bool weak = now - gunWeakTime < 0.16f;
                float a = g < 0.1f ? 1f : 1f - (g - 0.1f) / 0.06f;
                var c = weak ? new Color(1f, 0.55f, 0.15f, a) : new Color(1f, 1f, 1f, a * 0.95f);
                float r0 = weak ? 11f : 10f, r1 = weak ? 21f : 18f;
                DiagTick(cx, cy, r0, r1, 1, 1, c); DiagTick(cx, cy, r0, r1, -1, 1, c);
                DiagTick(cx, cy, r0, r1, 1, -1, c); DiagTick(cx, cy, r0, r1, -1, -1, c);
            }
            float m = now - misHitTime;
            if (m < 0.9f)
            {
                bool broke = now - misBreakTime < 0.9f, weak = now - misWeakTime < 0.9f;
                float a = Mathf.Clamp01(1f - (m - 0.5f) / 0.4f);
                float pop = 1f + 0.25f * Mathf.Clamp01(1f - m / 0.12f);
                var c = broke ? new Color(1f, 0.25f, 0.2f, a) : weak ? new Color(1f, 0.6f, 0.15f, a) : new Color(1f, 0.9f, 0.35f, a);
                float r = 34f * pop;
                // diamond (four short edges at the corners of a rotated square)
                DiagTick(cx, cy - r, 0f, 9f, 1, 1, c); DiagTick(cx, cy - r, 0f, 9f, -1, 1, c);
                DiagTick(cx, cy + r, 0f, 9f, 1, -1, c); DiagTick(cx, cy + r, 0f, 9f, -1, -1, c);
                DiagTick(cx - r, cy, 0f, 9f, 1, 1, c); DiagTick(cx - r, cy, 0f, 9f, 1, -1, c);
                DiagTick(cx + r, cy, 0f, 9f, -1, 1, c); DiagTick(cx + r, cy, 0f, 9f, -1, -1, c);
                string label = broke ? "PART BROKEN" : weak ? "WEAK HIT" : "HIT";
                var st = new GUIStyle(small) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                Text(new Rect(cx - 150, cy + 46, 300, 22), misHits > 1 ? $"{label}  x{misHits}" : label, st, c);
            }
        }

        /// <summary>Short diagonal dash from r0 to r1 out of (cx, cy) toward (sx, sy) (-1/1 each).</summary>
        private void DiagTick(float cx, float cy, float r0, float r1, int sx, int sy, Color c)
        {
            for (float d = r0; d <= r1; d += 1.5f)
                Fill(new Rect(cx + sx * d * 0.7071f - 1.25f, cy + sy * d * 0.7071f - 1.25f, 2.5f, 2.5f), c);
        }

        /// <summary>Loads a scene by asset path: from Build Settings when listed, else (editor play mode) by path.</summary>
        private static void LoadScenePath(string path)
        {
            Time.timeScale = 1f;
            AudioListener.pause = false;
            int index = SceneUtility.GetBuildIndexByScenePath(path);
            if (index >= 0) { SceneManager.LoadScene(index); return; }
#if UNITY_EDITOR
            UnityEditor.SceneManagement.EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
#else
            SceneManager.LoadScene(System.IO.Path.GetFileNameWithoutExtension(path));
#endif
        }

        public void Pause()
        {
            if (phase != Phase.Playing || State != Result.Fighting) return;
            CombatFX.PlayUI(CombatFX.Sfx.UI, 0.7f, 0.8f);
            SetPhase(Phase.Paused);
        }

        public void Resume()
        {
            if (phase != Phase.Paused) return;
            CombatFX.PlayUI(CombatFX.Sfx.UI, 0.7f, 1.2f);
            SetPhase(Phase.Playing);
        }

        public static void Restart()
        {
            skipTitleOnce = true;
            ReloadScene();
        }

        public static void BackToTitle()
        {
            skipTitleOnce = false;
            ReloadScene();
        }

        public static void QuitGame()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        private static void ReloadScene()
        {
            Time.timeScale = 1f;
            AudioListener.pause = false;
            var sc = SceneManager.GetActiveScene();
            if (sc.buildIndex >= 0) { SceneManager.LoadScene(sc.buildIndex); return; }
#if UNITY_EDITOR
            // Scene not in Build Settings (editor play): load it by path.
            UnityEditor.SceneManagement.EditorSceneManager.LoadSceneInPlayMode(sc.path, new LoadSceneParameters(LoadSceneMode.Single));
#else
            SceneManager.LoadScene(sc.name);
#endif
        }

        // ------------------------------------------------------------------ build QA (command line only, off by default)
        // -qaAutoStart: START GAME 1.5 s after the title appears.  -qaFpsLog: average FPS / worst frame to the player log
        // every 5 s.  -qaShotDir <dir>: title + battle screenshots.  -qaQuitAfter <s>: quit after that many seconds.
        private static string[] qaArgs;
        private float qaFrames, qaTime, qaWorst, qaNextLog = 5f;
        private bool qaTitleShot, qaBattleShot;

        private static bool QaFlag(string name)
        {
            if (qaArgs == null) qaArgs = System.Environment.GetCommandLineArgs();
            foreach (var a in qaArgs) if (a == name) return true;
            return false;
        }

        private static string QaValue(string name)
        {
            if (qaArgs == null) qaArgs = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < qaArgs.Length - 1; i++) if (qaArgs[i] == name) return qaArgs[i + 1];
            return null;
        }

        private void UpdateQa(float now, float udt)
        {
            if (Application.isEditor) return;
            string shotDir = QaValue("-qaShotDir");
            if (phase == Phase.Title)
            {
                if (shotDir != null && !qaTitleShot && now - phaseStart > 1f) { qaTitleShot = true; ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(shotDir, "qa_title.png")); }
                if (QaFlag("-qaAutoStart") && now - phaseStart > 1.5f) StartGame();
            }
            if (phase == Phase.Playing && shotDir != null && !qaBattleShot && battleTime > 5f)
            {
                qaBattleShot = true;
                ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(shotDir, "qa_battle.png"));
            }
            if (QaFlag("-qaFpsLog") && udt > 0f)
            {
                qaFrames++; qaTime += udt; qaWorst = Mathf.Max(qaWorst, udt);
                if (now >= qaNextLog)
                {
                    Debug.Log($"[QA] t={now:0.0}s phase={phase} state={State} fps={qaFrames / Mathf.Max(0.001f, qaTime):0.0} worst={qaWorst * 1000f:0.0}ms res={Screen.width}x{Screen.height} kaiju={(kaiju ? kaiju.CurrentHealth : -1f):0} robot={(player ? player.CurrentHealth : -1f):0} city={(city ? city.DamageRatio : 0f):0.000}");
                    qaFrames = qaTime = qaWorst = 0f;
                    qaNextLog = now + 5f;
                }
            }
            if (float.TryParse(QaValue("-qaQuitAfter") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var quit) && now > quit)
                Application.Quit();
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            float udt = Time.unscaledDeltaTime;
            UpdateQa(now, udt);
            UpdateR14();

            if (phase == Phase.Countdown)
            {
                float left = countdownSeconds - (now - phaseStart);
                int beep = Mathf.CeilToInt(left);
                if (beep != lastCountdownBeep && beep > 0)
                {
                    lastCountdownBeep = beep;
                    CombatFX.PlayUI(CombatFX.Sfx.UI, 1f, 0.9f);
                }
                if (left <= 0f)
                {
                    SetPhase(Phase.Playing);
                    CombatFX.PlayUI(CombatFX.Sfx.Alarm, 0.7f, 1.3f);
                }
            }
            else if (phase == Phase.Title)
            {
                if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.Space)) StartGame();
            }
            else if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (phase == Phase.Paused) Resume();
                else Pause();
            }

            UpdateHudValues(udt);

            if (phase == Phase.Playing && State == Result.Fighting)
            {
                battleTime += Time.deltaTime;
                if (city && city.DamageRatio >= cityLossLimit) End(Result.Defeat, EndCause.CityLost);
                PollKaiju();
                PollRobot();
                PollCityWarning(now);
            }
            if (ResultVisible)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            if (Input.GetKeyDown(KeyCode.F5) || (ResultVisible && Input.GetKeyDown(KeyCode.R))) Restart();
        }

        // ------------------------------------------------------------------ score (unchanged rules)

        public string Grade
        {
            get
            {
                if (State != Result.Victory) return "F";
                float d = BattleCityDamage;
                return d <= gradeS ? "S" : d <= gradeA ? "A" : d <= gradeB ? "B" : "C";
            }
        }

        /// <summary>Victory: 5000 + up to 10000 for an intact city (0 at the loss limit) + robot HP + speed bonus.</summary>
        public int Score
        {
            get
            {
                if (State != Result.Victory) return 0;
                float cityPart = 10000f * Mathf.Clamp01(1f - BattleCityDamage / cityLossLimit);
                float hp = player ? player.CurrentHealth : 0f;
                float speed = Mathf.Max(0f, 1500f - battleTime * 5f);
                return Mathf.RoundToInt(5000f + cityPart + hp + speed);
            }
        }

        private string LiveGrade => BattleCityDamage <= gradeS ? "S" : BattleCityDamage <= gradeA ? "A" : BattleCityDamage <= gradeB ? "B" : "C";

        // ------------------------------------------------------------------ feedback polling

        private static bool IsTelegraph(KaijuState s) => s == KaijuState.ClawWindup || s == KaijuState.ClawLeftWindup || s == KaijuState.TailWindup || s == KaijuState.BeamCharge || s == KaijuState.BeamLock
            || s == KaijuState.RamWindup || s == KaijuState.SlamWindup || s == KaijuState.ThrowPickup || s == KaijuState.RoarWindup
            || s == KaijuState.GrabWindup;

        private static string TelegraphName(KaijuState s)
        {
            switch (s)
            {
                case KaijuState.ClawWindup: return "CLAW STRIKE";
                case KaijuState.ClawLeftWindup: return "CLAW STRIKE";
                case KaijuState.TailWindup: return "TAIL SWEEP";
                case KaijuState.BeamCharge: return "BEAM CHARGING  -  KEEP MOVING";
                case KaijuState.BeamLock: return "BEAM LOCKED  -  DASH NOW!";
                case KaijuState.RamWindup: return "BODY SLAM";
                case KaijuState.SlamWindup: return "GROUND SLAM";
                case KaijuState.ThrowPickup: return "DEBRIS THROW  -  DASH [SHIFT]";
                case KaijuState.RoarWindup: return "ROAR";
                case KaijuState.GrabWindup: return "GRAB  -  DASH [SHIFT]";
            }
            return "";
        }

        [Tooltip("Revision19: the UI alarm beep on every kaiju attack telegraph (claw / tail / slam / body slam / debris / " +
                 "beam / grab / roar). Off: the HUD warning text and the kaiju's own attack sounds announce it.")]
        public bool telegraphBeep = false;
        /// <summary>Telegraphs shown so far (labs: proves the warning text still fires without the beep).</summary>
        public static int TelegraphCount { get; private set; }

        /// <summary>Kaiju state edges: HUD text on telegraphs (no beep since Revision19), whoosh on swings, roars, pained stagger.</summary>
        private void PollKaiju()
        {
            if (!kaijuCtrl) return;
            var s = kaijuCtrl.State;
            if (s == lastKaijuState) { if (IsTelegraph(s)) warnTime = Time.unscaledTime; }
            else
            {
                var at = kaijuCtrl.transform.position + Vector3.up * 35f;
                if (IsTelegraph(s))
                {
                    warnText = TelegraphName(s);
                    warnTime = Time.unscaledTime;
                    // Revision19: no artificial warning beep on attack telegraphs any more (the HUD text stays; the
                    // kaiju's own snarl / swing / charge sounds announce the attack). telegraphBeep = true restores it.
                    if (telegraphBeep) CombatFX.PlayUI(CombatFX.Sfx.Alarm, 0.45f, s == KaijuState.BeamCharge || s == KaijuState.GrabWindup ? 1.15f : 1f);
                    TelegraphCount++;
                    if (s == KaijuState.ClawWindup || s == KaijuState.SlamWindup || s == KaijuState.GrabWindup)
                        CombatFX.Play(CombatFX.Sfx.Roar, at, 0.45f, 1.35f); // short snarl
                }
                switch (s)
                {
                    case KaijuState.Claw: CombatFX.Play(CombatFX.Sfx.Swing, at, 1f, 0.75f); break;
                    case KaijuState.ClawLeft: CombatFX.Play(CombatFX.Sfx.Swing, at, 1f, 0.8f); break;
                    case KaijuState.TailSwing: CombatFX.Play(CombatFX.Sfx.Swing, at, 1f, 0.55f); break;
                    case KaijuState.Ram: CombatFX.Play(CombatFX.Sfx.Thruster, at, 0.6f, 0.45f); break;
                    case KaijuState.Roar: CombatFX.Play(CombatFX.Sfx.Roar, at, 1f, 0.85f); break;
                    case KaijuState.Throw:
                    case KaijuState.GrabThrow: CombatFX.Play(CombatFX.Sfx.Swing, at, 1f, 0.6f); break;
                    case KaijuState.Stagger: CombatFX.Play(CombatFX.Sfx.Roar, at, 0.7f, 1.45f); break;
                }
                lastKaijuState = s;
            }

            // Weak point disabled / head stagger: chime + pained roar (the text itself is drawn by the HUD).
            if (KaijuWeakPoints.LastNoticeTime > lastNoticeSeen)
            {
                lastNoticeSeen = KaijuWeakPoints.LastNoticeTime;
                CombatFX.PlayUI(CombatFX.Sfx.Parry, 0.7f, 0.6f);
                CombatFX.Play(CombatFX.Sfx.Roar, kaijuCtrl.transform.position + Vector3.up * 40f, 0.9f, 1.25f);
            }
        }

        /// <summary>Robot: footsteps, landing thud, booster ignition, parry ring.</summary>
        private void PollRobot()
        {
            var robot = CowMeat.Player.PlayerRobotController.Instance;
            if (!robot || robot.IsDead) return;
            var feet = robot.transform.position + Vector3.up * 2f;
            float dt = Time.deltaTime;

            bool grounded = robot.IsGrounded && !robot.IsAirborne;
            if (grounded && !robot.IsDashing && !robot.IsKnockedBack && !robot.IsGrabbed && robot.Speed > 6f)
            {
                stepTimer -= dt * Mathf.Clamp(robot.Speed / 22f, 0.6f, 1.8f);
                if (stepTimer <= 0f)
                {
                    stepTimer = 0.55f;
                    CombatFX.Play(CombatFX.Sfx.Step, feet, 0.5f, Random.Range(0.9f, 1.05f));
                }
            }
            else stepTimer = Mathf.Min(stepTimer, 0.15f);

            bool airborne = robot.IsAirborne;
            if (lastAirborne && !airborne && !robot.IsGrabbed) CombatFX.Play(CombatFX.Sfx.Thump, feet, 0.85f, 0.95f);
            lastAirborne = airborne;

            if (robot.IsDashing && !lastDashing) CombatFX.Play(CombatFX.Sfx.Thruster, feet + Vector3.up * 28f, 0.8f, 1f);
            if (robot.IsHovering && !lastHovering) CombatFX.Play(CombatFX.Sfx.Thruster, feet + Vector3.up * 28f, 0.6f, 0.8f);
            lastDashing = robot.IsDashing;
            lastHovering = robot.IsHovering;
        }

        /// <summary>City damage escalation: amber at 60 % of the limit, red + periodic alarm from 80 %.</summary>
        private void PollCityWarning(float now)
        {
            float danger = city ? city.DamageRatio / cityLossLimit : 0f;
            int level = danger >= 0.8f ? 2 : danger >= 0.6f ? 1 : 0;
            if (level > cityAlarmLevel || (level == 2 && now >= nextCityAlarm))
            {
                CombatFX.PlayUI(CombatFX.Sfx.Alarm, level == 2 ? 0.6f : 0.4f, level == 2 ? 0.8f : 0.9f);
                nextCityAlarm = now + 4f;
            }
            cityAlarmLevel = level;
        }

        private void OnPlayerDamaged(float amount, Vector3 point)
        {
            RecordHitDir(amount, point);
            if (amount < 25f) return;
            robotHitTime = Time.unscaledTime;
            robotHitStrength = Mathf.Clamp01(amount / 150f);
        }

        private void OnKaijuDamaged(float amount, Vector3 point)
        {
            if (amount >= 500f) bigHitTime = Time.unscaledTime; // ultimate-class hit: short white flash
            // Revision18: a pained groan on real blows (cannon 120, Q 220, charge punch...) - not on minigun rounds or
            // missiles; CombatFX rate-limits it to one per 0.5 s, recorded bank only
            if (amount >= 90f && kaiju && !kaiju.IsDead) CombatFX.Play(CombatFX.Sfx.KaijuHurt, kaiju.transform.position + Vector3.up * 45f, 0.85f);
        }

        private IEnumerator DeathSounds(Vector3 at)
        {
            CombatFX.Play(CombatFX.Sfx.Roar, at + Vector3.up * 40f, 1f, 0.65f);
            yield return new WaitForSecondsRealtime(2.6f);
            CombatFX.Play(CombatFX.Sfx.Boom, at, 1f, 0.55f);
            CombatFX.Play(CombatFX.Sfx.Thump, at, 1f, 0.7f);
        }

        // ------------------------------------------------------------------ destruction feedback

        /// <summary>A section building loses a part: dust cloud + falling chunks where it was, crash sound, light shake.</summary>
        private void OnSectionDestroyed(Building b, BuildingSection s)
        {
            if (!b || !s) return;
            var lb = s.GetLocalBounds();
            var c = b.transform.TransformPoint(lb.center);
            var ext = Vector3.Scale(lb.extents, b.transform.lossyScale);
            var dm = DebrisManager.Instance;
            dm.EmitCollapseCloud(new Vector3(c.x, c.y - ext.y, c.z), ext);
            dm.EmitChunks(new Bounds(c, ext * 2f), Vector3.down * 6f, 10f, Mathf.Clamp(Mathf.RoundToInt(ext.y / 4f), 6, 24));
            CombatFX.Play(CombatFX.Sfx.Crash, c, 1f, Random.Range(0.85f, 1.05f));
            CombatFX.Play(CombatFX.Sfx.Crumble, c, 0.7f, Random.Range(0.8f, 1f));
            ShakeByDistance(c, 1.6f);
            StartCoroutine(RubbleLands(new Vector3(c.x, b.transform.position.y, c.z), 0.45f + Mathf.Sqrt(Mathf.Max(0f, c.y - b.transform.position.y)) * 0.08f));
        }

        /// <summary>Whole building down: deep explosion boom + ground rumble, bigger dust, moderate shake.</summary>
        private void OnBuildingCollapsed(Building b)
        {
            if (!b) return;
            var basePos = b.transform.position;
            CombatFX.Play(CombatFX.Sfx.Boom, basePos + Vector3.up * 20f, 1f, 0.6f);
            DebrisManager.Instance.EmitCollapseCloud(basePos, new Vector3(22f, Mathf.Max(10f, b.Height * 0.25f), 22f));
            ShakeByDistance(basePos, 2.2f);
            StartCoroutine(RubbleLands(basePos, 0.8f));
        }

        /// <summary>Big debris reaching the street a moment later: heavy thump.</summary>
        private IEnumerator RubbleLands(Vector3 p, float delay)
        {
            yield return new WaitForSeconds(delay);
            CombatFX.Play(CombatFX.Sfx.Thump, p, 1f, Random.Range(0.75f, 0.95f));
        }

        /// <summary>Piece-based building lost pieces this frame (hole, crush, collapse step): crumbling sound.</summary>
        private void OnStructureChanged(DestructibleStructure s)
        {
            if (!s) return;
            var p = s.transform.position + Vector3.up * 30f;
            CombatFX.Play(CombatFX.Sfx.Crumble, p, 0.8f, Random.Range(0.85f, 1.1f));
            ShakeByDistance(p, 0.6f);
        }

        private static void ShakeByDistance(Vector3 p, float amplitude)
        {
            var cam = Camera.main;
            float d = cam ? Vector3.Distance(cam.transform.position, p) : 0f;
            float k = Mathf.Clamp01(1f - d / 450f);
            if (k > 0.05f) CowMeat.Player.ThirdPersonCamera.Shake(amplitude * k, 0.35f);
        }

        // ------------------------------------------------------------------ HUD values

        private void UpdateHudValues(float udt)
        {
            var robot = CowMeat.Player.PlayerRobotController.Instance;
            float k = 1f - Mathf.Exp(-14f * udt);
            if (robot)
            {
                boostShown = Mathf.Lerp(boostShown, robot.Boost01, k);
            }
            if (player) Track(player.Ratio, ref robotShown, ref robotGhost, ref robotGhostHold, udt);
            if (kaiju) Track(kaiju.Ratio, ref kaijuShown, ref kaijuGhost, ref kaijuGhostHold, udt);
        }

        /// <summary>Bar drains quickly; a pale "ghost" segment waits 0.4 s, then follows (shows how much was lost).</summary>
        private static void Track(float target, ref float shown, ref float ghost, ref float hold, float udt)
        {
            shown = Mathf.Lerp(shown, target, 1f - Mathf.Exp(-18f * udt));
            if (target >= ghost) { ghost = target; hold = 0f; return; }
            hold += udt;
            if (hold > 0.4f) ghost = Mathf.MoveTowards(ghost, target, udt * 0.6f);
        }

        // ------------------------------------------------------------------ HUD drawing (virtual 1080p canvas)

        private const float RefH = 1080f;
        private float W, H; // virtual canvas
        private GUIStyle tiny, small, label, mid, big, huge, gradeStyle, button, keyStyle;
        private Texture2D white, rampH, rampV, btnNormal, btnHover, btnActive;

        private static readonly Color Cyan = new Color(0.35f, 0.85f, 1f);
        private static readonly Color Amber = new Color(1f, 0.66f, 0.2f);
        private static readonly Color Red = new Color(1f, 0.28f, 0.2f);
        private static readonly Color PanelBg = new Color(0.02f, 0.05f, 0.08f, 0.62f);

        private static Texture2D MakeTex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.DontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private static Texture2D MakeRamp(bool horizontal)
        {
            const int N = 64;
            var t = new Texture2D(horizontal ? N : 1, horizontal ? 1 : N) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            for (int i = 0; i < N; i++)
            {
                float a = Mathf.Pow(1f - i / (N - 1f), 2f);
                if (horizontal) t.SetPixel(i, 0, new Color(1f, 1f, 1f, a));
                else t.SetPixel(0, N - 1 - i, new Color(1f, 1f, 1f, a)); // y=0 is the bottom of the texture
            }
            t.Apply();
            return t;
        }

        private void EnsureStyles()
        {
            if (label != null) return;
            white = Texture2D.whiteTexture;
            rampH = MakeRamp(true);
            rampV = MakeRamp(false);
            btnNormal = MakeTex(new Color(0.05f, 0.16f, 0.22f, 0.92f));
            btnHover = MakeTex(new Color(0.1f, 0.35f, 0.46f, 0.95f));
            btnActive = MakeTex(new Color(0.25f, 0.6f, 0.75f, 1f));
            GUIStyle S(int size, FontStyle fs = FontStyle.Bold, TextAnchor a = TextAnchor.MiddleLeft)
            {
                var st = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = fs, alignment = a, clipping = TextClipping.Overflow, wordWrap = false };
                st.font = HudText.Font; // Revision21b: hinted OS screen font (null = built-in)
                st.normal.textColor = Color.white;
                return st;
            }
            tiny = S(13, FontStyle.Normal);
            small = S(16, FontStyle.Normal);
            label = S(19);
            mid = S(30, FontStyle.Bold, TextAnchor.MiddleCenter);
            big = S(64, FontStyle.Bold, TextAnchor.MiddleCenter);
            huge = S(150, FontStyle.Bold, TextAnchor.MiddleCenter);
            gradeStyle = S(120, FontStyle.Bold, TextAnchor.MiddleCenter);
            keyStyle = S(26, FontStyle.Bold, TextAnchor.UpperLeft);
            button = new GUIStyle(GUI.skin.button) { fontSize = 26, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, font = HudText.Font };
            button.normal.background = btnNormal;
            button.hover.background = btnHover;
            button.active.background = btnActive;
            button.focused.background = btnNormal;
            button.normal.textColor = button.hover.textColor = button.active.textColor = button.focused.textColor = Color.white;
            button.border = new RectOffset(0, 0, 0, 0);
        }

        // ------------------------------------------------------------------ Revision21: crisp GUI
        // The HUD is laid out on a 1920x1080 canvas and scaled with GUI.matrix. Scaled that way, a font is rasterised at
        // its canvas size and then shrunk (soft glyphs; the 2 px drop shadow became a second, offset copy of every word)
        // and 1 px lines land on half pixels (smeared). Now: text is drawn in screen space at the real pixel size with a
        // 1 px shadow, rectangles are snapped to whole screen pixels, buttons go through CrispButton.

        /// <summary>The GUI matrix is a plain scale (+ offset) - no rotation (rotated drawing keeps the old path).</summary>
        private static bool PlainScale(Matrix4x4 m) => Mathf.Abs(m.m01) < 1e-5f && Mathf.Abs(m.m10) < 1e-5f;

        /// <summary>Canvas rect -> screen rect with its edges on whole pixels.</summary>
        private static Rect DeviceRect(Rect r, Matrix4x4 m)
        {
            float x0 = Mathf.Round(m.m00 * r.xMin + m.m03), x1 = Mathf.Round(m.m00 * r.xMax + m.m03);
            float y0 = Mathf.Round(m.m11 * r.yMin + m.m13), y1 = Mathf.Round(m.m11 * r.yMax + m.m13);
            return Rect.MinMaxRect(x0, y0, x1, y1);
        }

        private void Fill(Rect r, Color c)
        {
            var o = GUI.color;
            GUI.color = c;
            var m = GUI.matrix;
            if (PlainScale(m) && r.width > 0f && r.height > 0f && m.m00 > 0f && m.m11 > 0f)
            {
                // snap to whole screen pixels; a hairline stays at least 1 px, a sliver under 0.35 px is not drawn
                float x0 = m.m00 * r.xMin + m.m03, x1 = m.m00 * r.xMax + m.m03, y0 = m.m11 * r.yMin + m.m13, y1 = m.m11 * r.yMax + m.m13;
                if (x1 - x0 < 0.35f || y1 - y0 < 0.35f) { GUI.color = o; return; }
                float rx0 = Mathf.Round(x0), rx1 = Mathf.Round(x1), ry0 = Mathf.Round(y0), ry1 = Mathf.Round(y1);
                if (rx1 <= rx0) rx1 = rx0 + 1f;
                if (ry1 <= ry0) ry1 = ry0 + 1f;
                GUI.DrawTexture(new Rect((rx0 - m.m03) / m.m00, (ry0 - m.m13) / m.m11, (rx1 - rx0) / m.m00, (ry1 - ry0) / m.m11), white);
            }
            else GUI.DrawTexture(r, white);
            GUI.color = o;
        }

        private void Text(Rect r, string s, GUIStyle st, Color c)
        {
            var m = GUI.matrix;
            if (!PlainScale(m))
            {
                // rotated drawing: the old path (IMGUI handles the matrix)
                var o0 = st.normal.textColor;
                st.normal.textColor = new Color(0f, 0f, 0f, 0.5f * c.a);
                GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), s, st);
                st.normal.textColor = c;
                GUI.Label(r, s, st);
                st.normal.textColor = o0;
                return;
            }
            // Revision21b: screen space, real pixel size (with a readability floor), glyph origin on a whole pixel
            int fs0 = st.fontSize;
            var dr = new Rect(m.m00 * r.x + m.m03, m.m11 * r.y + m.m13, m.m00 * r.width, m.m11 * r.height);
            int px = HudText.PixelSize(fs0, m.m00);
            st.fontSize = px;
            GUI.matrix = Matrix4x4.identity;
            HudText.Draw(dr, s, st, c, HudText.ShadowAlpha(px), px >= 34 ? 2 : 1);
            GUI.matrix = m;
            st.fontSize = fs0;
        }

        /// <summary>Text with a dark outline (readable on any colour), drawn at screen resolution.</summary>
        private void OutlinedText(Rect r, string s, GUIStyle st, Color fg, Color outline, float px = 2f)
        {
            var m = GUI.matrix;
            int fs0 = st.fontSize;
            if (!PlainScale(m)) { Text(r, s, st, fg); return; }
            var dr = new Rect(m.m00 * r.x + m.m03, m.m11 * r.y + m.m13, m.m00 * r.width, m.m11 * r.height);
            st.fontSize = HudText.PixelSize(fs0, m.m00);
            GUI.matrix = Matrix4x4.identity;
            HudText.DrawOutlined(dr, s, st, fg, outline, Mathf.Max(1, Mathf.RoundToInt(px * m.m00)));
            GUI.matrix = m;
            st.fontSize = fs0;
        }

        /// <summary>A canvas rect moved / sized so its edges fall on whole screen pixels (for HUD textures).</summary>
        private static Rect SnapRect(Rect r)
        {
            var m = GUI.matrix;
            if (!PlainScale(m) || m.m00 <= 0f || m.m11 <= 0f) return r;
            var d = DeviceRect(r, m);
            return new Rect((d.x - m.m03) / m.m00, (d.y - m.m13) / m.m11, Mathf.Max(1f, d.width) / m.m00, Mathf.Max(1f, d.height) / m.m11);
        }

        /// <summary>
        /// Revision21b: canvas rect whose screen origin is on a whole pixel and whose screen size is exactly w x h pixels -
        /// a HUD texture made at that size is then drawn 1:1 (no resampling blur).
        /// </summary>
        private static Rect PixelRect(float x, float y, int w, int h)
        {
            var m = GUI.matrix;
            if (!PlainScale(m) || m.m00 <= 0f || m.m11 <= 0f) return new Rect(x, y, w, h);
            float dx = Mathf.Round(m.m00 * x + m.m03), dy = Mathf.Round(m.m11 * y + m.m13);
            return new Rect((dx - m.m03) / m.m00, (dy - m.m13) / m.m11, w / m.m00, h / m.m11);
        }

        /// <summary>Screen pixels for a canvas length at the current GUI scale.</summary>
        private static int DevPx(float canvas) => Mathf.Max(1, Mathf.RoundToInt(canvas * Mathf.Abs(GUI.matrix.m00)));

        /// <summary>GUI.Button drawn at screen resolution (crisp label, pixel-aligned plate).</summary>
        private bool CrispButton(Rect r, string text, GUIStyle st)
        {
            var m = GUI.matrix;
            if (!PlainScale(m)) return GUI.Button(r, text, st);
            int fs0 = st.fontSize;
            st.fontSize = HudText.PixelSize(fs0, m.m00);
            GUI.matrix = Matrix4x4.identity;
            bool hit = GUI.Button(DeviceRect(r, m), text, st);
            GUI.matrix = m;
            st.fontSize = fs0;
            return hit;
        }

        /// <summary>SF panel: dark glass, hairline frame, bright corner brackets.</summary>
        private void Panel(Rect r, Color accent, float alpha = 1f)
        {
            Fill(r, new Color(PanelBg.r, PanelBg.g, PanelBg.b, PanelBg.a * alpha));
            var line = new Color(accent.r, accent.g, accent.b, 0.25f * alpha);
            Fill(new Rect(r.x, r.y, r.width, 1), line);
            Fill(new Rect(r.x, r.yMax - 1, r.width, 1), line);
            Fill(new Rect(r.x, r.y, 1, r.height), line);
            Fill(new Rect(r.xMax - 1, r.y, 1, r.height), line);
            var br = new Color(accent.r, accent.g, accent.b, 0.9f * alpha);
            const float L = 16f, T = 2f;
            Fill(new Rect(r.x, r.y, L, T), br); Fill(new Rect(r.x, r.y, T, L), br);
            Fill(new Rect(r.xMax - L, r.y, L, T), br); Fill(new Rect(r.xMax - T, r.y, T, L), br);
            Fill(new Rect(r.x, r.yMax - T, L, T), br); Fill(new Rect(r.x, r.yMax - L, T, L), br);
            Fill(new Rect(r.xMax - L, r.yMax - T, L, T), br); Fill(new Rect(r.xMax - T, r.yMax - L, T, L), br);
        }

        /// <summary>Segmented gauge with a ghost (recent loss) segment and left / right captions inside.</summary>
        private void Gauge(Rect r, float value, float ghost, Color c, string left, string right, GUIStyle st = null)
        {
            st = st ?? small;
            value = Mathf.Clamp01(value);
            ghost = Mathf.Clamp01(ghost);
            Fill(new Rect(r.x - 2, r.y - 2, r.width + 4, r.height + 4), new Color(0f, 0f, 0f, 0.65f));
            Fill(r, new Color(c.r * 0.15f, c.g * 0.15f, c.b * 0.15f, 0.85f));
            if (ghost > value) Fill(new Rect(r.x + r.width * value, r.y, r.width * (ghost - value), r.height), new Color(1f, 0.92f, 0.75f, 0.8f));
            Fill(new Rect(r.x, r.y, r.width * value, r.height), c);
            Fill(new Rect(r.x, r.y, r.width * value, Mathf.Max(1f, r.height * 0.3f)), new Color(1f, 1f, 1f, 0.18f));
            for (int i = 1; i < 10; i++) Fill(new Rect(r.x + r.width * i * 0.1f - 1, r.y, 1, r.height), new Color(0f, 0f, 0f, 0.35f));
            // final polish: captions with a 1 px dark outline - plain white over the yellow / amber fill hid the first digit
            var outline = new Color(0f, 0f, 0f, 0.8f);
            if (!string.IsNullOrEmpty(left)) OutlinedText(new Rect(r.x + 8, r.y, r.width - 16, r.height), left, st, Color.white, outline, 1f);
            if (!string.IsNullOrEmpty(right))
            {
                var a = st.alignment;
                st.alignment = TextAnchor.MiddleRight;
                OutlinedText(new Rect(r.x + 8, r.y, r.width - 16, r.height), right, st, Color.white, outline, 1f);
                st.alignment = a;
            }
        }

        /// <summary>Skill slot: key cap, name, cooldown shutter + seconds, dim when unusable, glow when active / ready.</summary>
        private void Slot(Rect r, string key, string name, float cd01, float cdLeft, bool usable, bool active, Color c, string extra = null, bool pulse = false)
        {
            bool ready = usable && cd01 <= 0f;
            float a = ready || active ? 1f : 0.45f;
            Fill(r, new Color(0.02f, 0.05f, 0.08f, 0.8f));
            if (active) Fill(r, new Color(c.r, c.g, c.b, 0.35f + 0.15f * Mathf.Sin(Time.unscaledTime * 14f)));
            else if (pulse) Fill(r, new Color(c.r, c.g, c.b, 0.2f + 0.2f * Mathf.Sin(Time.unscaledTime * 8f)));
            if (cd01 > 0f) Fill(new Rect(r.x, r.y, r.width, r.height * cd01), new Color(0f, 0f, 0f, 0.55f));
            var edge = new Color(c.r, c.g, c.b, ready || active ? 0.95f : 0.3f);
            Fill(new Rect(r.x, r.yMax - 3, r.width, 3), edge);
            Fill(new Rect(r.x, r.y, r.width, 1), new Color(edge.r, edge.g, edge.b, edge.a * 0.5f));
            Text(new Rect(r.x + 8, r.y + 4, r.width, 30), key, keyStyle, new Color(c.r, c.g, c.b, a));
            Text(new Rect(r.x + 8, r.yMax - 26, r.width - 10, 20), name, tiny, new Color(1f, 1f, 1f, 0.9f * a + 0.1f));
            string right = cdLeft > 0f ? cdLeft.ToString("0.0") : extra;
            if (!string.IsNullOrEmpty(right))
            {
                var st = new GUIStyle(small) { alignment = TextAnchor.UpperRight, fontStyle = FontStyle.Bold };
                Text(new Rect(r.x, r.y + 8, r.width - 8, 22), right, st, cdLeft > 0f ? Color.white : new Color(c.r, c.g, c.b, 1f));
            }
        }

        private void Vignette(Color c, float strength, float size = 180f)
        {
            if (strength <= 0.01f) return;
            var o = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, Mathf.Clamp01(strength));
            GUI.DrawTexture(new Rect(0, 0, size, H), rampH);
            GUI.DrawTextureWithTexCoords(new Rect(W - size, 0, size, H), rampH, new Rect(1, 0, -1, 1));
            GUI.DrawTexture(new Rect(0, 0, W, size * 0.7f), rampV);
            GUI.DrawTextureWithTexCoords(new Rect(0, H - size * 0.7f, W, size * 0.7f), rampV, new Rect(0, 1, 1, -1));
            GUI.color = o;
        }

        private static Color GradeColor(string g) => g == "S" ? new Color(1f, 0.85f, 0.3f) : g == "A" ? new Color(0.45f, 1f, 0.55f)
                                                   : g == "B" ? new Color(0.45f, 0.8f, 1f) : g == "C" ? new Color(0.85f, 0.85f, 0.85f) : new Color(1f, 0.35f, 0.3f);

        private static string Clock(float t) => $"{Mathf.FloorToInt(t / 60f):00}:{t % 60f:00.0}";

        private void OnGUI()
        {
            EnsureStyles();
            float s = Mathf.Min(Screen.height / RefH, Screen.width / 1600f);
            s = Mathf.Max(0.4f, s);
            W = Screen.width / s;
            H = Screen.height / s;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));

            if (phase == Phase.Title) DrawTitle();
            else if (phase == Phase.Intro) { } // the entrance shows no HUD (BattleIntro draws its own title)
            else
            {
                if (!DefeatCinematic.Played && !VictoryCinematic.Played) DrawHud(); // the end sequences / their dark screen replace the HUD
                if (phase == Phase.Countdown) DrawCountdown();
                else if (phase == Phase.Paused) DrawPause();
                else if (ResultVisible) DrawResult();
            }
            GUI.matrix = oldMatrix;
        }

        private void DrawHud()
        {
            float now = Time.unscaledTime;
            var robot = CowMeat.Player.PlayerRobotController.Instance;
            const float M = 28f;

            // ---- screen-edge feedback (under everything)
            float hitAge = now - robotHitTime;
            float lowHp = player && player.Ratio < 0.3f && !player.IsDead ? (0.25f + 0.15f * Mathf.Sin(now * 5f)) * (1f - player.Ratio / 0.3f) : 0f;
            float hitFlash = hitAge < 0.45f ? (1f - hitAge / 0.45f) * (0.35f + 0.4f * robotHitStrength) : 0f;
            float cityDanger = city ? city.DamageRatio / cityLossLimit : 0f;
            float cityVig = cityDanger > 0.8f && State == Result.Fighting ? 0.18f + 0.12f * Mathf.Sin(now * 4f) : 0f;
            Vignette(Red, Mathf.Max(hitFlash, Mathf.Max(lowHp, cityVig)));
            float bigAge = now - bigHitTime;
            if (bigAge < 0.18f) Fill(new Rect(0, 0, W, H), new Color(1f, 0.95f, 0.85f, 0.45f * (1f - bigAge / 0.18f))); // ultimate impact flash

            // ---- top-left: mission clock + objective (removed in the Revision06 HUD)
            if (!hudRevision6)
            {
                var tl = new Rect(M, 22, 330, 78);
                Panel(tl, Cyan);
                Text(new Rect(tl.x + 14, tl.y + 6, 200, 18), "MISSION TIME", tiny, new Color(Cyan.r, Cyan.g, Cyan.b, 0.9f));
                Text(new Rect(tl.x + 14, tl.y + 22, 300, 34), Clock(battleTime), new GUIStyle(label) { fontSize = 30 }, Color.white);
                Text(new Rect(tl.x + 14, tl.y + 54, 310, 18), $"OBJECTIVE  DEFEAT KAIJU  /  CITY < {cityLossLimit * 100f:0}%", tiny, new Color(1f, 1f, 1f, 0.75f));
            }

            // ---- top-right: city damage, collapsed buildings, live grade
            var tr = new Rect(W - M - 360, 22, 360, 78);
            Color cityCol = cityDanger >= 0.8f ? Color.Lerp(Red, new Color(1f, 0.6f, 0.5f), 0.5f + 0.5f * Mathf.Sin(now * 8f))
                          : cityDanger >= 0.6f ? Amber : new Color(1f, 0.85f, 0.35f);
            Panel(tr, cityDanger >= 0.6f ? cityCol : Cyan);
            Text(new Rect(tr.x + 14, tr.y + 5, 200, 18), "CITY DAMAGE", new GUIStyle(tiny) { fontStyle = FontStyle.Bold }, new Color(Cyan.r, Cyan.g, Cyan.b, 0.95f));
            float cityDmg = city ? city.DamageRatio : 0f;
            int collapsed = city ? Mathf.Max(0, city.CollapsedCount - startCollapsed) : 0;
            Gauge(new Rect(tr.x + 14, tr.y + 26, tr.width - 28, 20), cityDanger, cityDanger, cityCol, $"{cityDmg * 100f:0.0}%", $"LIMIT {cityLossLimit * 100f:0}%");
            Text(new Rect(tr.x + 14, tr.y + 52, 200, 20), $"COLLAPSED  {collapsed}", small, Color.white);
            var gs = new GUIStyle(small) { alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold };
            Text(new Rect(tr.x + 14, tr.y + 52, tr.width - 28, 20), $"GRADE  {LiveGrade}", gs, GradeColor(LiveGrade));

            // ---- top-centre: kaiju HP (Revision21b: segmented HUD bar, HudR16.DrawKaijuBar)
            if (kaiju) DrawKaijuBar(now);

            // ---- centre notices (separate rows: never overlap)
            if (State == Result.Fighting && phase == Phase.Playing)
            {
                float wa = now - warnTime;
                if (wa >= 0f && wa < 0.9f && !string.IsNullOrEmpty(warnText))
                {
                    float blink = Mathf.Repeat(now * 3f, 1f) < 0.7f ? 1f : 0.55f;
                    var wr = new Rect(W * 0.5f - 300f, 92, 600, 38);
                    Fill(wr, new Color(0.35f, 0.02f, 0.02f, 0.55f * blink));
                    Fill(new Rect(wr.x, wr.y, wr.width, 2), new Color(Red.r, Red.g, Red.b, blink));
                    Fill(new Rect(wr.x, wr.yMax - 2, wr.width, 2), new Color(Red.r, Red.g, Red.b, blink));
                    var ws = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter, fontSize = 22 };
                    Text(wr, "!  " + warnText + "  !", ws, new Color(1f, 0.85f, 0.8f, Mathf.Clamp01((0.9f - wa) / 0.3f)));
                }
                float noticeAge = now - KaijuWeakPoints.LastNoticeTime;
                if (noticeAge >= 0f && noticeAge < 2f)
                {
                    float na = Mathf.Clamp01((2f - noticeAge) / 0.6f);
                    float pop = 1f + 0.25f * Mathf.Clamp01(1f - noticeAge / 0.2f);
                    var ns = new GUIStyle(mid) { fontSize = Mathf.RoundToInt(32 * pop) };
                    var nr = new Rect(0, 140, W, 44);
                    Fill(new Rect(W * 0.5f - 260f, nr.y + 4, 520, 36), new Color(0.15f, 0.08f, 0.3f, 0.45f * na));
                    Text(nr, KaijuWeakPoints.LastNotice, ns, new Color(0.8f, 0.7f, 1f, na));
                }
                if (cityDanger >= 0.6f)
                {
                    bool crit = cityDanger >= 0.8f;
                    if (!crit || Mathf.Repeat(now * 2f, 1f) < 0.65f)
                    {
                        var cs = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter, fontSize = crit ? 24 : 18 };
                        Text(new Rect(0, 192, W, 30), crit ? "WARNING  :  CITY DAMAGE CRITICAL" : "CAUTION  :  CITY DAMAGE HIGH", cs, crit ? Red : Amber);
                    }
                }
            }

            // ---- crosshair
            if (State == Result.Fighting && phase == Phase.Playing)
            {
                float cx = W * 0.5f, cy = H * 0.5f;
                var ch = new Color(1f, 1f, 1f, 0.85f);
                Fill(new Rect(cx - 1, cy - 1, 2, 2), ch);
                Fill(new Rect(cx - 16, cy - 1, 9, 2), ch); Fill(new Rect(cx + 7, cy - 1, 9, 2), ch);
                Fill(new Rect(cx - 1, cy - 16, 2, 9), ch); Fill(new Rect(cx - 1, cy + 7, 2, 9), ch);
                var cb = new Color(Cyan.r, Cyan.g, Cyan.b, 0.5f);
                Fill(new Rect(cx - 26, cy - 26, 8, 2), cb); Fill(new Rect(cx - 26, cy - 26, 2, 8), cb);
                Fill(new Rect(cx + 18, cy - 26, 8, 2), cb); Fill(new Rect(cx + 24, cy - 26, 2, 8), cb);
                Fill(new Rect(cx - 26, cy + 24, 8, 2), cb); Fill(new Rect(cx - 26, cy + 18, 2, 8), cb);
                Fill(new Rect(cx + 18, cy + 24, 8, 2), cb); Fill(new Rect(cx + 24, cy + 18, 2, 8), cb);
                DrawHitMarkers(cx, cy, now);
            }

            // ---- Revision16: Q BOOST STRIKE (bottom left), BOOST ENERGY (bottom centre), status line above it
            // (the old HP / BOOST / ULTIMATE / Q F X panel was removed with the X ultimate)
            if (player && robot)
            {
                DrawQHud(now, robot);
                DrawBoostHud(now, robot);
                DrawStatusLine(robot);
            }

            if (hudRevision6) DrawHudR6(now, robot, hitAge);
            DrawR14(now, robot); // Revision14: hints, phase-2 bar, cannon status / hit marker

            // ---- bottom-right hint (bottom centre with the Revision06 titan panel in that corner)
            if (phase == Phase.Playing && State == Result.Fighting)
            {
                if (hudRevision6)
                    Text(new Rect(0, H - 30, W, 20), "ESC  PAUSE / CONTROLS", new GUIStyle(tiny) { alignment = TextAnchor.MiddleCenter }, new Color(1f, 1f, 1f, 0.5f));
                else
                {
                    var hr = new GUIStyle(tiny) { alignment = TextAnchor.MiddleRight };
                    Text(new Rect(W - M - 400, H - 34, 400, 20), "ESC  PAUSE / CONTROLS", hr, new Color(1f, 1f, 1f, 0.6f));
                }
            }
        }

        // ------------------------------------------------------------------ Revision21 controls card (title + pause)

        /// <summary>Size of the controls card (canvas units); the title and the pause screen place the same card.</summary>
        private static readonly Vector2 ControlsSize = new Vector2(920f, 448f);

        /// <summary>
        /// Revision21 controls card, one design for the title and the pause menu: bigger and grouped instead of one long
        /// list - MOVEMENT and COMBAT side by side (key cap + what it does, 18 px text, 46 px rows), SYSTEM and OBJECTIVE
        /// in a strip underneath.
        /// </summary>
        private void DrawControls(Rect r)
        {
            Panel(r, Cyan);
            Fill(r, new Color(0.01f, 0.025f, 0.045f, 0.62f)); // more solid than the HUD glass: it is read, not glanced at
            Text(new Rect(r.x + 30, r.y + 18, 400, 36), "CONTROLS", new GUIStyle(label) { fontSize = 28 }, Color.white);
            Fill(new Rect(r.x + 30, r.y + 60, r.width - 60, 1), new Color(Cyan.r, Cyan.g, Cyan.b, 0.4f));

            float gap = 44f, colW = (r.width - 60f - gap) * 0.5f;
            float x1 = r.x + 30f, x2 = x1 + colW + gap, y0 = r.y + 78f;
            ControlsGroup(x1, y0, colW, "MOVEMENT", Cyan, new[]
            {
                "WASD", "Move",
                "Shift", "Boost dash",
                "Space", "Jump  /  hold: hover",
                "Mouse", "Aim camera",
            });
            ControlsGroup(x2, y0, colW, "COMBAT", Amber, new[]
            {
                "LMB", "Punch  /  hold: Charge Punch",
                "RMB  hold", "Minigun + 20 cm cannons",
                "Q  hold", "Boost Strike",
                "F  hold", "Missile lock  /  fire",
            });

            // SYSTEM / OBJECTIVE strip
            float sy = y0 + 44f + 4f * 46f + 14f;
            Fill(new Rect(r.x + 30, sy, r.width - 60, 1), new Color(1f, 1f, 1f, 0.14f));
            var hs = new GUIStyle(label) { fontSize = 17 };
            var row = new GUIStyle(small) { fontSize = 18, alignment = TextAnchor.MiddleLeft };
            Text(new Rect(x1, sy + 14, colW, 22), "SYSTEM", hs, new Color(0.8f, 0.86f, 0.9f));
            KeyCap(new Rect(x1, sy + 46, 118, 34), "Esc");
            Text(new Rect(x1 + 134, sy + 46, colW - 134, 34), "Pause  /  this panel", row, Color.white);
            Text(new Rect(x2, sy + 14, colW, 22), "OBJECTIVE", hs, new Color(1f, 0.8f, 0.45f));
            Text(new Rect(x2, sy + 42, colW, 22), "Defeat the kaiju", row, Color.white);
            Text(new Rect(x2, sy + 66, colW, 22), $"Keep city damage below {cityLossLimit * 100f:0}%", row, Color.white);
        }

        private void ControlsGroup(float x, float y, float w, string title, Color accent, string[] rows)
        {
            Text(new Rect(x, y, w, 24), title, new GUIStyle(label) { fontSize = 18 }, accent);
            Fill(new Rect(x, y + 28, 46, 3), accent);
            var st = new GUIStyle(small) { fontSize = 18, alignment = TextAnchor.MiddleLeft };
            float ry = y + 44f;
            for (int i = 0; i + 1 < rows.Length; i += 2)
            {
                KeyCap(new Rect(x, ry, 118, 34), rows[i]);
                Text(new Rect(x + 134, ry, w - 134, 34), rows[i + 1], st, Color.white);
                ry += 46f;
            }
        }

        /// <summary>A key cap: solid dark plate, hairline rim, a darker lip at the bottom, amber key label.</summary>
        private void KeyCap(Rect r, string key)
        {
            Fill(r, new Color(0.07f, 0.12f, 0.17f, 0.96f));
            var rim = new Color(Cyan.r, Cyan.g, Cyan.b, 0.45f);
            Fill(new Rect(r.x, r.y, r.width, 1), rim);
            Fill(new Rect(r.x, r.y, 1, r.height), rim);
            Fill(new Rect(r.xMax - 1, r.y, 1, r.height), rim);
            Fill(new Rect(r.x, r.yMax - 3, r.width, 3), new Color(0f, 0f, 0f, 0.5f));
            Text(new Rect(r.x, r.y - 1, r.width, r.height), key, new GUIStyle(label) { fontSize = 17, alignment = TextAnchor.MiddleCenter }, new Color(1f, 0.86f, 0.55f));
        }

        // ------------------------------------------------------------------ Revision21 title

        /// <summary>
        /// Revision21 title over the new key art (TitleShowcase: over the titan's shoulder, the kaiju looming ahead). The
        /// menu is a left-hand column on calm dark (a soft shade from the left edge; the art on the right stays clear):
        /// LAST TITAN, a thin amber rule, then the START plate - the brightest, biggest thing on the screen (amber glass,
        /// breathing frame, corner brackets) - and CONTROLS / QUIT as quieter outline buttons of the same width.
        /// CONTROLS opens the shared controls card on the right. Enter / Space still start.
        /// </summary>
        private void DrawTitle()
        {
            float now = Time.unscaledTime;
            if (!titleGlow) titleGlow = MakeRadial(96);

            // shade from the left edge (menu side) + quiet top / bottom edges
            for (int i = 0; i < 32; i++)
            {
                float a = 0.8f * Mathf.Pow(1f - i / 32f, 1.7f);
                Fill(new Rect(i * 34f, 0, 34.5f, H), new Color(0.008f, 0.014f, 0.026f, a));
            }
            for (int i = 0; i < 16; i++)
            {
                float a = 0.55f * (1f - i / 16f) * (1f - i / 16f);
                Fill(new Rect(0, i * 9f, W, 9f), new Color(0.008f, 0.014f, 0.026f, a));
                Fill(new Rect(0, H - (i + 1) * 9f, W, 9f), new Color(0.008f, 0.014f, 0.026f, a));
            }

            float lx = 150f, ly = H * 0.25f;
            var gold = new Color(1f, 0.75f, 0.3f);
            Text(new Rect(lx - 6, ly, 1000, 140), GameTitle, new GUIStyle(huge) { fontSize = 124, alignment = TextAnchor.MiddleLeft }, gold);
            var o = GUI.color;
            GUI.color = new Color(gold.r, gold.g, gold.b, 0.8f);
            GUI.DrawTexture(new Rect(lx, ly + 142, 560, 3), rampH);
            GUI.color = o;

            // START: the focal point
            float pulse = 0.5f + 0.5f * Mathf.Sin(now * 3.2f);
            var plate = new Rect(lx, ly + 206, 440, 96);
            Glow(new Rect(plate.x - 70, plate.y - 46, plate.width + 140, plate.height + 92), new Color(1f, 0.6f, 0.2f, 0.14f + 0.1f * pulse));
            bool hoverStart = plate.Contains(Event.current.mousePosition);
            Fill(plate, hoverStart ? new Color(0.16f, 0.09f, 0.02f, 0.92f) : new Color(0.03f, 0.04f, 0.055f, 0.88f));
            Fill(new Rect(plate.x, plate.y, 6, plate.height), new Color(1f, 0.72f, 0.28f, 0.95f)); // amber spine on the left
            var frame = new Color(1f, 0.7f, 0.28f, 0.5f + 0.35f * pulse);
            Fill(new Rect(plate.x, plate.y, plate.width, 2), frame);
            Fill(new Rect(plate.x, plate.yMax - 2, plate.width, 2), frame);
            Fill(new Rect(plate.xMax - 2, plate.y, 2, plate.height), frame);
            Brackets(plate, new Color(1f, 0.82f, 0.42f, 0.95f), 22f, 4f);
            var startStyle = new GUIStyle(GUI.skin.label) { fontSize = 54, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            Text(plate, "START", startStyle, hoverStart ? Color.white : Color.Lerp(new Color(1f, 0.8f, 0.38f), Color.white, pulse * 0.45f));
            if (CrispButton(plate, "", GUIStyle.none)) StartGame();

            // CONTROLS / QUIT: same width, quieter
            float by = plate.yMax + 22f;
            if (TitleButton(new Rect(lx, by, plate.width, 54), titleControls ? "CONTROLS  -  CLOSE" : "CONTROLS")) titleControls = !titleControls;
            if (TitleButton(new Rect(lx, by + 66, plate.width, 54), "QUIT")) QuitGame();
            if (titleControls)
                DrawControls(new Rect(W - ControlsSize.x - 70f, Mathf.Max(60f, (H - ControlsSize.y) * 0.5f + 40f), ControlsSize.x, ControlsSize.y));
        }

        private static Texture2D titleGlow;

        /// <summary>Soft radial pool (white centre fading to transparent), tinted by the caller.</summary>
        private static Texture2D MakeRadial(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a * a * (3f - 2f * a)));
                }
            t.Apply();
            return t;
        }

        private void Glow(Rect r, Color c)
        {
            var o = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, titleGlow);
            GUI.color = o;
        }

        /// <summary>Four L-shaped corner brackets on a rect.</summary>
        private void Brackets(Rect r, Color c, float len, float th)
        {
            Fill(new Rect(r.x - th, r.y - th, len, th), c); Fill(new Rect(r.x - th, r.y - th, th, len), c);
            Fill(new Rect(r.xMax + th - len, r.y - th, len, th), c); Fill(new Rect(r.xMax, r.y - th, th, len), c);
            Fill(new Rect(r.x - th, r.yMax, len, th), c); Fill(new Rect(r.x - th, r.yMax + th - len, th, len), c);
            Fill(new Rect(r.xMax + th - len, r.yMax, len, th), c); Fill(new Rect(r.xMax, r.yMax + th - len, th, len), c);
        }

        /// <summary>Title-screen secondary button: dark glass, hairline frame, brighter on hover (crisp label).</summary>
        private bool TitleButton(Rect r, string text)
        {
            bool hover = r.Contains(Event.current.mousePosition);
            Fill(r, hover ? new Color(0.08f, 0.2f, 0.26f, 0.88f) : new Color(0.02f, 0.045f, 0.07f, 0.78f));
            var edge = hover ? new Color(Cyan.r, Cyan.g, Cyan.b, 0.9f) : new Color(Cyan.r, Cyan.g, Cyan.b, 0.4f);
            Fill(new Rect(r.x, r.y, r.width, 1), edge);
            Fill(new Rect(r.x, r.yMax - 1, r.width, 1), edge);
            Fill(new Rect(r.x, r.y, 1, r.height), edge);
            Fill(new Rect(r.xMax - 1, r.y, 1, r.height), edge);
            Text(r, text, new GUIStyle(label) { fontSize = 22, alignment = TextAnchor.MiddleCenter }, hover ? Color.white : new Color(0.86f, 0.93f, 0.97f, 0.92f));
            return CrispButton(r, "", GUIStyle.none);
        }

        private void DrawCountdown()
        {
            float left = countdownSeconds - (Time.unscaledTime - phaseStart);
            int n = Mathf.Max(1, Mathf.CeilToInt(left));
            float frac = left - Mathf.Floor(left);
            Fill(new Rect(0, 0, W, H), new Color(0f, 0f, 0f, 0.25f));
            var st = new GUIStyle(huge) { fontSize = Mathf.RoundToInt(150 + 60 * frac) };
            Text(new Rect(0, H * 0.5f - 110, W, 200), n.ToString(), st, new Color(1f, 0.8f, 0.35f, 0.4f + 0.6f * frac));
            Text(new Rect(0, H * 0.5f + 90, W, 40), "GET READY", new GUIStyle(mid) { fontSize = 28 }, Cyan);
        }

        /// <summary>Revision21 pause: the menu column and the shared controls card side by side, centred as one block.</summary>
        private void DrawPause()
        {
            Fill(new Rect(0, 0, W, H), new Color(0.01f, 0.03f, 0.05f, 0.7f));
            Text(new Rect(0, 100, W, 36), GameTitle, new GUIStyle(mid) { fontSize = 30 }, new Color(1f, 0.75f, 0.3f, 0.9f));
            Text(new Rect(0, 140, W, 90), "PAUSED", big, Color.white);
            const float MenuW = 340f, Gap = 30f;
            float x0 = (W - (MenuW + Gap + ControlsSize.x)) * 0.5f, y0 = 290f;
            var menu = new Rect(x0, y0, MenuW, ControlsSize.y);
            Panel(menu, Cyan);
            if (CrispButton(new Rect(menu.x + 30, menu.y + 40, menu.width - 60, 64), "RESUME", button)) Resume();
            if (CrispButton(new Rect(menu.x + 30, menu.y + 124, menu.width - 60, 64), "RESTART", button)) Restart();
            if (CrispButton(new Rect(menu.x + 30, menu.y + 208, menu.width - 60, 64), "QUIT TO TITLE", button)) BackToTitle();
            DrawHintToggle(new Rect(menu.x + 30, menu.yMax - 100, menu.width - 60, 60)); // Revision14
            DrawControls(new Rect(menu.xMax + Gap, y0, ControlsSize.x, ControlsSize.y));
        }

        private void DrawResult()
        {
            float a = Mathf.Clamp01((Time.unscaledTime - endTime - ResultDelay) / 0.8f);
            Fill(new Rect(0, 0, W, H), new Color(0f, 0f, 0f, 0.7f * a));
            bool win = State == Result.Victory;
            var col = win ? new Color(0.45f, 1f, 0.55f) : Red;
            var r = new Rect(W * 0.5f - 380, 110, 760, 760);
            Panel(r, col, a);
            Text(new Rect(r.x, r.y - 44, r.width, 36), GameTitle, new GUIStyle(mid) { fontSize = 30 }, new Color(1f, 0.75f, 0.3f, a));
            Text(new Rect(r.x, r.y + 20, r.width, 80), win ? "VICTORY" : "DEFEAT", big, new Color(col.r, col.g, col.b, a));
            string cause = Cause == EndCause.KaijuDefeated ? "KAIJU DEFEATED" : Cause == EndCause.CityLost ? $"CITY LOST  -  damage reached {cityLossLimit * 100f:0}%" : "ROBOT DESTROYED";
            Text(new Rect(r.x, r.y + 96, r.width, 30), cause, new GUIStyle(mid) { fontSize = 22 }, new Color(1f, 1f, 1f, 0.85f * a));

            string grade = Grade;
            var gc = GradeColor(grade);
            Text(new Rect(r.x, r.y + 140, r.width, 22), "RANK", new GUIStyle(small) { alignment = TextAnchor.MiddleCenter }, new Color(1f, 1f, 1f, 0.7f * a));
            Text(new Rect(r.x, r.y + 160, r.width, 140), grade, gradeStyle, new Color(gc.r, gc.g, gc.b, a));

            float y = r.y + 320;
            void Row(string k, string v)
            {
                Fill(new Rect(r.x + 90, y + 30, r.width - 180, 1), new Color(1f, 1f, 1f, 0.12f * a));
                Text(new Rect(r.x + 100, y, 300, 30), k, label, new Color(Cyan.r, Cyan.g, Cyan.b, a));
                Text(new Rect(r.x + 100, y, r.width - 200, 30), v, new GUIStyle(label) { alignment = TextAnchor.MiddleRight }, new Color(1f, 1f, 1f, a));
                y += 44;
            }
            Row("SCORE", win ? Score.ToString("N0") : "-");
            Row("BATTLE TIME", Clock(battleTime));
            Row("CITY DAMAGE", $"{BattleCityDamage * 100f:0.0}%");
            Row("BUILDINGS COLLAPSED", CollapsedThisBattle.ToString());
            Row("ROBOT HP LEFT", player ? $"{Mathf.CeilToInt(player.CurrentHealth)} / {player.MaxHealth:0}" : "-");

            if (a > 0.5f)
            {
                if (CrispButton(new Rect(r.x + 90, r.yMax - 100, 270, 64), "RESTART", button)) Restart();
                if (CrispButton(new Rect(r.xMax - 360, r.yMax - 100, 270, 64), "TITLE", button)) BackToTitle();
            }
        }
    }
}
