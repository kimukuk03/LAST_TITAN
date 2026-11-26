using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// Small cross-hair markers on the kaiju's weak points (head, arms, legs, body), drawn screen-space so they always
    /// face the camera (billboard) and stay the same small size. Each marker sits on the centre of its part's real hit
    /// capsules (bone-parented), so it follows every animation. Hidden while a building is between the camera and the
    /// part, and outside the fight (title / pause / result). Disabled parts turn into a red X; head / body on stagger
    /// cooldown are dimmed. The robot's missile aim (F held) highlights the hovered marker and shows LOCKED.
    /// </summary>
    public class KaijuWeakPointMarkers : MonoBehaviour
    {
        public float size = 13f;
        public float pickRadius = 46f;

        public static KaijuWeakPointMarkers Instance { get; private set; }

        private struct Marker
        {
            public KaijuWeakPoints.Part part;
            public Vector3 world;
            public Vector2 screen; // GUI coordinates (y down)
            public bool visible;
        }

        private static readonly KaijuWeakPoints.Part[] Parts =
        {
            KaijuWeakPoints.Part.Head, KaijuWeakPoints.Part.Body, KaijuWeakPoints.Part.ArmL, KaijuWeakPoints.Part.ArmR,
            KaijuWeakPoints.Part.LegL, KaijuWeakPoints.Part.LegR,
        };

        private readonly Marker[] markers = new Marker[6];
        private KaijuWeakPoints weak;
        private Health health;
        private int occlusionCursor;
        private Texture2D white;

        /// <summary>Set by the robot's missile aim each frame (null = no highlight).</summary>
        public static KaijuWeakPoints.Part? Hover;
        /// <summary>Parts locked by the missile aim (several at once), null = none.</summary>
        public static System.Collections.Generic.IReadOnlyList<KaijuWeakPoints.Part> LockedSet;
        public static bool AimMode;
        /// <summary>Cinematics (prologue) hide the markers.</summary>
        public static bool Hidden;
        public static int SalvoSize = 12;
        /// <summary>Revision06 look: mint hollow diamonds (set by the battle HUD per scene).</summary>
        public static bool DiamondStyle;
        /// <summary>Lock-on progress of the hovered marker (0..1, rapid missiles).</summary>
        public static float LockProgress;

        private void Awake()
        {
            Instance = this;
            weak = GetComponent<KaijuWeakPoints>();
            health = GetComponent<Health>();
            for (int i = 0; i < markers.Length; i++) markers[i].part = Parts[i];
            white = Texture2D.whiteTexture;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>World centre of a part's hit capsules (null if the part has none).</summary>
        public Vector3? PartCenter(KaijuWeakPoints.Part p)
        {
            if (!weak) return null;
            var cols = weak.PartColliders(p);
            if (cols.Count == 0) return null;
            var sum = Vector3.zero;
            int n = 0;
            foreach (var c in cols) if (c) { sum += c.bounds.center; n++; }
            return n > 0 ? sum / n : (Vector3?)null;
        }

        /// <summary>Visible marker nearest to a screen position (Input.mousePosition, y up), within the pick radius.</summary>
        public KaijuWeakPoints.Part? Pick(Vector2 mouse)
        {
            float best = pickRadius * GuiScale;
            KaijuWeakPoints.Part? hit = null;
            var guiPos = new Vector2(mouse.x, Screen.height - mouse.y);
            foreach (var m in markers)
            {
                if (!m.visible) continue;
                float d = Vector2.Distance(m.screen, guiPos);
                if (d < best) { best = d; hit = m.part; }
            }
            return hit;
        }

        private static float GuiScale => Mathf.Max(0.6f, Screen.height / 1080f);

        private void LateUpdate()
        {
            var cam = Camera.main;
            bool show = cam && weak && health && !health.IsDead && !CombatGameManager.InputBlocked && !Hidden;
            for (int i = 0; i < markers.Length; i++)
            {
                ref var m = ref markers[i];
                var c = show ? PartCenter(m.part) : null;
                if (c == null) { m.visible = false; continue; }
                m.world = c.Value;
                var sp = cam.WorldToScreenPoint(m.world);
                if (sp.z <= 0f) { m.visible = false; continue; }
                m.screen = new Vector2(sp.x, Screen.height - sp.y);
                if (i == occlusionCursor % markers.Length || !m.visible)
                {
                    // Buildings / ground between the camera and the part hide the marker (2 checks per frame).
                    m.visible = !Physics.Linecast(cam.transform.position, m.world, CombatLayers.WorldMask, QueryTriggerInteraction.Ignore);
                }
            }
            occlusionCursor += 2;
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            float s = size * GuiScale;
            foreach (var m in markers)
            {
                if (!m.visible) continue;
                bool disabled = weak.IsDisabled(m.part);
                bool cooldown = weak.OnCooldown(m.part);
                bool hover = AimMode && Hover == m.part;
                int lockIndex = -1;
                if (LockedSet != null) for (int li = 0; li < LockedSet.Count; li++) if (LockedSet[li] == m.part) lockIndex = li;
                bool locked = lockIndex >= 0;
                if (DiamondStyle) { Diamond(m, s, disabled, cooldown, hover, locked); continue; }
                Color col = disabled ? new Color(1f, 0.25f, 0.2f, 0.85f)
                          : locked ? new Color(0.35f, 1f, 0.45f, 1f)
                          : hover ? new Color(1f, 0.8f, 0.25f, 1f)
                          : cooldown ? new Color(0.7f, 0.8f, 0.9f, 0.35f)
                          : m.part == KaijuWeakPoints.Part.Head ? new Color(1f, 0.9f, 0.4f, 0.85f) : new Color(0.55f, 0.95f, 1f, 0.8f);
                float k = hover || locked ? 1.45f : AimMode ? 1.15f : 1f;
                var p = m.screen;
                if (disabled)
                {
                    // Red X: the part is out of action.
                    var mtx = GUI.matrix;
                    GUIUtility.RotateAroundPivot(45f, p);
                    Cross(p, s * 0.9f, col, 2f);
                    GUI.matrix = mtx;
                }
                else Cross(p, s * k, col, hover || locked ? 3f : 2f);
                if (locked)
                {
                    Box(new Rect(p.x - s * 1.6f, p.y - s * 1.6f, s * 3.2f, s * 3.2f), col, 2f);
                    // LOCKED + this part's share of the salvo (12 split evenly over the locked parts)
                    int share = CowMeat.Player.PlayerRobotController.Distribute(SalvoSize, LockedSet.Count)[lockIndex];
                    Label(new Rect(p.x + s * 1.8f, p.y - 10f, 200f, 20f), "LOCKED  x" + share, col);
                }
                else if (hover)
                {
                    Box(new Rect(p.x - s * 1.5f, p.y - s * 1.5f, s * 3f, s * 3f), col, 1.5f);
                    Label(new Rect(p.x + s * 1.8f, p.y - 10f, 140f, 20f), Name(m.part), col);
                }
            }
        }

        private static readonly Color Mint = new Color(0.35f, 1f, 0.82f);

        /// <summary>
        /// Revision06 marker: hollow mint diamond with a soft glow. Hover: brighter + larger, the edges light up one by
        /// one with the lock progress. Locked: bright with an outer diamond and LOCKED + part name. Disabled: dark red X.
        /// Head / body resting after a stagger: dim.
        /// </summary>
        private void Diamond(Marker m, float s, bool disabled, bool cooldown, bool hover, bool locked)
        {
            var p = m.screen;
            var mtx = GUI.matrix;
            if (disabled)
            {
                GUIUtility.RotateAroundPivot(45f, p);
                Cross(p, s * 0.85f, new Color(0.75f, 0.1f, 0.08f, 0.9f), 2.5f);
                GUI.matrix = mtx;
                return;
            }
            float a = cooldown ? 0.4f : AimMode ? 1f : 0.85f;
            var col = hover || locked ? Color.Lerp(Mint, Color.white, 0.35f) : Mint;
            float half = s * (locked ? 1.35f : hover ? 1.3f : 1f); // centre -> corner
            float side = half * 1.41421f;
            GUIUtility.RotateAroundPivot(45f, p);
            var r = new Rect(p.x - side * 0.5f, p.y - side * 0.5f, side, side);
            // glow, dark contrast line, outline
            Box(new Rect(r.x - 3, r.y - 3, r.width + 6, r.height + 6), new Color(Mint.r, Mint.g, Mint.b, 0.16f * a), 5f);
            Box(new Rect(r.x - 1, r.y - 1, r.width + 2, r.height + 2), new Color(0f, 0f, 0f, 0.35f * a), 1f);
            Box(r, new Color(col.r, col.g, col.b, a), hover || locked ? 2.5f : 2f);
            if (hover && !locked && LockProgress > 0f)
            {
                // edges light up in turn: top, right, bottom, left
                float prog = Mathf.Clamp01(LockProgress) * 4f, t = 4f;
                var c = new Color(1f, 1f, 1f, 1f);
                Edge(r, 0, Mathf.Clamp01(prog), c, t);
                Edge(r, 1, Mathf.Clamp01(prog - 1f), c, t);
                Edge(r, 2, Mathf.Clamp01(prog - 2f), c, t);
                Edge(r, 3, Mathf.Clamp01(prog - 3f), c, t);
            }
            if (locked)
            {
                float o = side * 0.55f + 4f + 2f * Mathf.Sin(Time.unscaledTime * 10f);
                Box(new Rect(p.x - o, p.y - o, o * 2f, o * 2f), new Color(1f, 1f, 1f, 0.9f), 1.5f);
            }
            GUI.matrix = mtx;
            if (locked) Label(new Rect(p.x + half + 10f, p.y - 10f, 240f, 20f), "LOCKED  " + Name(m.part), new Color(0.75f, 1f, 0.9f));
            else if (hover) Label(new Rect(p.x + half + 10f, p.y - 10f, 200f, 20f), Name(m.part), new Color(col.r, col.g, col.b, 0.95f));
        }

        private void Edge(Rect r, int i, float f, Color c, float w)
        {
            if (f <= 0f) return;
            var o = GUI.color;
            GUI.color = c;
            switch (i)
            {
                case 0: GUI.DrawTexture(new Rect(r.x, r.y - w * 0.5f, r.width * f, w), white); break;
                case 1: GUI.DrawTexture(new Rect(r.xMax - w * 0.5f, r.y, w, r.height * f), white); break;
                case 2: GUI.DrawTexture(new Rect(r.xMax - r.width * f, r.yMax - w * 0.5f, r.width * f, w), white); break;
                default: GUI.DrawTexture(new Rect(r.x - w * 0.5f, r.yMax - r.height * f, w, r.height * f), white); break;
            }
            GUI.color = o;
        }

        private void Cross(Vector2 c, float s, Color col, float w)
        {
            var o = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, col.a * 0.5f); // dark outline for contrast on bright skies
            GUI.DrawTexture(new Rect(c.x - s - 1, c.y - w * 0.5f - 1, s * 2f + 2, w + 2), white);
            GUI.DrawTexture(new Rect(c.x - w * 0.5f - 1, c.y - s - 1, w + 2, s * 2f + 2), white);
            GUI.color = col;
            // Gap in the middle: a cross-hair, not a plus.
            float g = s * 0.3f;
            GUI.DrawTexture(new Rect(c.x - s, c.y - w * 0.5f, s - g, w), white);
            GUI.DrawTexture(new Rect(c.x + g, c.y - w * 0.5f, s - g, w), white);
            GUI.DrawTexture(new Rect(c.x - w * 0.5f, c.y - s, w, s - g), white);
            GUI.DrawTexture(new Rect(c.x - w * 0.5f, c.y + g, w, s - g), white);
            GUI.DrawTexture(new Rect(c.x - 1f, c.y - 1f, 2f, 2f), white);
            GUI.color = o;
        }

        private void Box(Rect r, Color col, float w)
        {
            var o = GUI.color;
            GUI.color = col;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, w), white);
            GUI.DrawTexture(new Rect(r.x, r.yMax - w, r.width, w), white);
            GUI.DrawTexture(new Rect(r.x, r.y, w, r.height), white);
            GUI.DrawTexture(new Rect(r.xMax - w, r.y, w, r.height), white);
            GUI.color = o;
        }

        private static GUIStyle labelStyle;

        private static void Label(Rect r, string text, Color col)
        {
            if (labelStyle == null) labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold };
            labelStyle.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
            GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), text, labelStyle);
            labelStyle.normal.textColor = col;
            GUI.Label(r, text, labelStyle);
        }

        public static string Name(KaijuWeakPoints.Part p)
        {
            switch (p)
            {
                case KaijuWeakPoints.Part.Head: return "HEAD";
                case KaijuWeakPoints.Part.ArmL: return "LEFT ARM";
                case KaijuWeakPoints.Part.ArmR: return "RIGHT ARM";
                case KaijuWeakPoints.Part.LegL: return "LEFT LEG";
                case KaijuWeakPoints.Part.LegR: return "RIGHT LEG";
                default: return "BODY";
            }
        }
    }
}
