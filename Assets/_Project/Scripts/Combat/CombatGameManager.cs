using System.Collections;
using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Destruction;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CowMeat.Combat
{
    /// <summary>
    /// Battle flow + HUD (IMGUI, no UI assets needed).
    /// Goal: defeat the kaiju while keeping city damage low.
    ///  - Victory: kaiju dead -> short slow-motion, result after the death animation, grade S/A/B/C + score by city damage.
    ///  - Defeat: robot destroyed, or city damage reaches <see cref="cityLossLimit"/>.
    /// Also gives building destruction its dust + sound (section buildings otherwise just disappear).
    /// R restarts the scene after the battle ends (or anytime with F5).
    /// </summary>
    public class CombatGameManager : MonoBehaviour
    {
        public enum Result { Fighting, Victory, Defeat }
        public enum EndCause { None, KaijuDefeated, RobotDestroyed, CityLost }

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

        public Result State { get; private set; } = Result.Fighting;
        public EndCause Cause { get; private set; } = EndCause.None;
        public float BattleCityDamage => Mathf.Max(0f, (city ? city.DamageRatio : 0f) - startCityDamage);

        private float endTime; // unscaled
        private float startCityDamage;
        private float battleTime;
        private int startCollapsed;
        private GUIStyle big, label, small, gradeStyle;
        private Texture2D white;
        private readonly List<Building> subscribedBuildings = new List<Building>();
        private readonly List<DestructibleStructure> subscribedStructures = new List<DestructibleStructure>();

        public void Bind(Health playerHealth, Health kaijuHealth, CityDamageTracker tracker)
        {
            player = playerHealth;
            kaiju = kaijuHealth;
            city = tracker;
        }

        // Subscribed in OnEnable (not Start) so a domain reload during play re-binds the events.
        private void OnEnable()
        {
            if (!player) player = FindTeam(Team.Player);
            if (!kaiju) kaiju = FindTeam(Team.Kaiju);
            if (!city) city = FindObjectOfType<CityDamageTracker>();
            if (player) player.Died += OnPlayerDied;
            if (kaiju) kaiju.Died += OnKaijuDied;
            if (city)
                foreach (var b in city.Buildings)
                {
                    if (!b) continue;
                    b.SectionDestroyed += OnSectionDestroyed;
                    subscribedBuildings.Add(b);
                }
            foreach (var s in FindObjectsOfType<DestructibleStructure>())
            {
                s.Changed += OnStructureChanged;
                subscribedStructures.Add(s);
            }
            if (player && player.IsDead) End(Result.Defeat, EndCause.RobotDestroyed);
            else if (kaiju && kaiju.IsDead) End(Result.Victory, EndCause.KaijuDefeated);
        }

        private void OnDisable()
        {
            if (player) player.Died -= OnPlayerDied;
            if (kaiju) kaiju.Died -= OnKaijuDied;
            foreach (var b in subscribedBuildings) if (b) b.SectionDestroyed -= OnSectionDestroyed;
            foreach (var s in subscribedStructures) if (s) s.Changed -= OnStructureChanged;
            subscribedBuildings.Clear();
            subscribedStructures.Clear();
            if (Time.timeScale < 1f) Time.timeScale = 1f;
        }

        private void Start()
        {
            startCityDamage = city ? city.DamageRatio : 0f;
            startCollapsed = city ? city.CollapsedCount : 0;
        }

        private void OnPlayerDied(Health _) => End(Result.Defeat, EndCause.RobotDestroyed);

        private void OnKaijuDied(Health _)
        {
            if (State != Result.Fighting) return;
            End(Result.Victory, EndCause.KaijuDefeated);
            StartCoroutine(KillSlowMotion());
        }

        private static Health FindTeam(Team t)
        {
            foreach (var h in FindObjectsOfType<Health>()) if (h.Team == t) return h;
            return null;
        }

        private void End(Result r, EndCause cause)
        {
            if (State != Result.Fighting) return;
            State = r;
            Cause = cause;
            endTime = Time.unscaledTime;
        }

        private IEnumerator KillSlowMotion()
        {
            Time.timeScale = killSlowMotion;
            yield return new WaitForSecondsRealtime(killSlowMotionTime);
            Time.timeScale = 1f;
        }

        private float ResultDelay => Cause == EndCause.KaijuDefeated ? victoryResultDelay : resultDelay;
        private bool ResultVisible => State != Result.Fighting && Time.unscaledTime - endTime > ResultDelay;

        private void Update()
        {
            if (State == Result.Fighting)
            {
                battleTime += Time.deltaTime;
                if (city && city.DamageRatio >= cityLossLimit) End(Result.Defeat, EndCause.CityLost);
            }
            if (ResultVisible)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            if (Input.GetKeyDown(KeyCode.F5) || (ResultVisible && Input.GetKeyDown(KeyCode.R)))
            {
                Time.timeScale = 1f;
                SceneManager.LoadScene(SceneManager.GetActiveScene().name); // scene is in Build Settings
            }
        }

        // ------------------------------------------------------------------ score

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
            ShakeByDistance(c, 1.6f);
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

        // ------------------------------------------------------------------ HUD

        private void EnsureStyles()
        {
            if (big != null) return;
            white = Texture2D.whiteTexture;
            big = new GUIStyle(GUI.skin.label) { fontSize = 56, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            gradeStyle = new GUIStyle(GUI.skin.label) { fontSize = 96, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            label = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold };
            small = new GUIStyle(GUI.skin.label) { fontSize = 14 };
            label.normal.textColor = small.normal.textColor = Color.white;
        }

        private void Bar(Rect r, float t, Color c, string text)
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.6f * old.a);
            GUI.DrawTexture(new Rect(r.x - 2, r.y - 2, r.width + 4, r.height + 4), white);
            GUI.color = new Color(c.r, c.g, c.b, c.a * old.a);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width * Mathf.Clamp01(t), r.height), white);
            GUI.color = old;
            GUI.Label(new Rect(r.x + 6, r.y - 1, r.width, r.height + 4), text, label);
        }

        private static Color GradeColor(string g) => g == "S" ? new Color(1f, 0.85f, 0.3f) : g == "A" ? new Color(0.45f, 1f, 0.55f)
                                                   : g == "B" ? new Color(0.45f, 0.8f, 1f) : g == "C" ? new Color(0.85f, 0.85f, 0.85f) : new Color(1f, 0.35f, 0.3f);

        private void OnGUI()
        {
            EnsureStyles();
            float w = Screen.width, h = Screen.height;

            if (kaiju)
                Bar(new Rect(w * 0.2f, 20, w * 0.6f, 24), kaiju.Ratio, new Color(0.85f, 0.2f, 0.15f),
                    $"KAIJU  {Mathf.CeilToInt(kaiju.CurrentHealth)} / {kaiju.MaxHealth:0}");
            if (player)
                Bar(new Rect(20, h - 50, 360, 26), player.Ratio, new Color(0.2f, 0.7f, 1f),
                    $"ROBOT  {Mathf.CeilToInt(player.CurrentHealth)} / {player.MaxHealth:0}");

            // City damage: the bar fills toward the loss limit (full bar = city lost).
            float cityDmg = city ? city.DamageRatio : 0f;
            int collapsed = city ? city.CollapsedCount : 0;
            float danger = cityDmg / cityLossLimit;
            Bar(new Rect(w - 320, h - 50, 300, 26), danger, Color.Lerp(new Color(1f, 0.8f, 0.2f), Color.red, danger),
                $"CITY DAMAGE  {cityDmg * 100f:0.0}% / {cityLossLimit * 100f:0}%");
            GUI.Label(new Rect(w - 320, h - 78, 300, 24),
                      $"Collapsed buildings: {collapsed}   Grade now: {(BattleCityDamage <= gradeS ? "S" : BattleCityDamage <= gradeA ? "A" : BattleCityDamage <= gradeB ? "B" : "C")}", small);

            if (State == Result.Fighting)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.8f);
                GUI.DrawTexture(new Rect(w / 2 - 1, h / 2 - 9, 2, 18), white);
                GUI.DrawTexture(new Rect(w / 2 - 9, h / 2 - 1, 18, 2), white);
                GUI.color = Color.white;
                GUI.Label(new Rect(20, 16, 520, 22), "WASD Move | Mouse Aim | Shift Dash | LMB Melee | RMB Shoot | Esc Cursor", small);
                GUI.Label(new Rect(20, 34, 520, 22), $"Goal: defeat the kaiju, keep city damage below {cityLossLimit * 100f:0}%", small);
                if (danger > 0.8f && Mathf.Repeat(Time.unscaledTime * 2f, 1f) < 0.6f)
                {
                    var warn = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter, fontSize = 26 };
                    warn.normal.textColor = new Color(1f, 0.3f, 0.2f);
                    GUI.Label(new Rect(0, h * 0.16f, w, 34), "WARNING: CITY DAMAGE CRITICAL", warn);
                }
            }

            if (!ResultVisible) return;

            // Result panel fades in.
            float a = Mathf.Clamp01((Time.unscaledTime - endTime - ResultDelay) / 0.8f);
            GUI.color = new Color(0f, 0f, 0f, 0.7f * a);
            GUI.DrawTexture(new Rect(0, 0, w, h), white);
            GUI.color = new Color(1f, 1f, 1f, a);

            string title = Cause == EndCause.KaijuDefeated ? "KAIJU DEFEATED" : Cause == EndCause.CityLost ? "CITY LOST" : "ROBOT DESTROYED";
            big.normal.textColor = State == Result.Victory ? new Color(0.4f, 1f, 0.5f) : new Color(1f, 0.35f, 0.3f);
            GUI.Label(new Rect(0, h * 0.14f, w, 80), title, big);
            if (Cause == EndCause.CityLost)
                GUI.Label(new Rect(0, h * 0.14f + 64, w, 30), $"City damage reached {cityLossLimit * 100f:0}%",
                          new GUIStyle(label) { alignment = TextAnchor.MiddleCenter });

            string grade = Grade;
            gradeStyle.normal.textColor = GradeColor(grade);
            GUI.Label(new Rect(0, h * 0.14f + 95, w, 110), grade, gradeStyle);

            var sb = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter, fontSize = 22 };
            float y = h * 0.14f + 215;
            if (State == Result.Victory) { GUI.Label(new Rect(0, y, w, 30), $"SCORE  {Score:N0}", sb); y += 40; }
            GUI.Label(new Rect(0, y, w, 30), $"Battle time  {battleTime:0.0}s", sb); y += 35;
            GUI.Label(new Rect(0, y, w, 30), $"Buildings destroyed  {Mathf.Max(0, collapsed - startCollapsed)}", sb); y += 35;
            GUI.Label(new Rect(0, y, w, 30), $"City damage  {BattleCityDamage * 100f:0.0}%", sb); y += 35;
            if (player) { GUI.Label(new Rect(0, y, w, 30), $"Robot HP left  {Mathf.CeilToInt(player.CurrentHealth)}", sb); y += 35; }
            GUI.Label(new Rect(0, y + 20, w, 30), "Press R to restart", sb);
            GUI.color = Color.white;
        }
    }
}
