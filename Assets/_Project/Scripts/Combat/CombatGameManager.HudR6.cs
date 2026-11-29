using System.Collections.Generic;
using CowMeat.Kaiju;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision06 battle HUD (on when hudRevision6 is set in the scene):
    ///   left middle   kaiju part status: the Lizard's real front silhouette (rendered once), yellow, per-part colour
    ///                 yellow -> orange -> red with damage, hit flash, dark red + DISABLED for arms / legs; head / body
    ///                 show their stagger gauge and the rest after a stagger (never "destroyed").
    ///   bottom right  titan silhouette (real model), mint, filling red from the bottom with the displayed HP, % on the
    ///                 torso; above it the vertical 12-missile rack (fire / reload animations, mirrored-L frame and
    ///                 FULLY LOADED when full).
    ///   screen edge   hit-direction warnings.
    /// The displayed HP is a presentation curve only (actual HP / death unchanged): 10 % actual and below reads 1 %.
    /// </summary>
    public partial class CombatGameManager
    {
        [Header("Revision06 HUD")]
        [Tooltip("Revision06 HUD: silhouettes, missile rack, hit-direction warnings, diamond weak-point markers, no mission clock.")]
        public bool hudRevision6 = false;

        private HudSilhouette kaijuSil, robotSil;
        private KaijuWeakPoints kWeak;
        private readonly bool[] partWasDisabled = new bool[6];
        private readonly float[] partDisabledAt = { -99f, -99f, -99f, -99f, -99f, -99f };
        private Texture2D missileIcon;
        private GUIStyle pctStyle, rackNumStyle;

        // missile rack animation state (advanced once per frame on Repaint)
        private int rackLoaded = -1, reloadSlot;
        private float reloadAnimStart = -1f, rackFullSince = -99f;
        private bool rackWasFull = true;
        private readonly List<float> flyStart = new List<float>();
        private readonly List<int> flySlot = new List<int>();

        private struct HitDir { public Vector3 dir; public float time; public bool big; }
        private readonly List<HitDir> hitDirs = new List<HitDir>();

        private static readonly Color Mint = new Color(0.35f, 1f, 0.82f);
        private static readonly Color KYellow = new Color(1f, 0.86f, 0.22f);
        private static readonly Color KOrange = new Color(1f, 0.52f, 0.12f);
        private static readonly Color KRed = new Color(0.95f, 0.16f, 0.1f);
        private static readonly Color KDead = new Color(0.5f, 0.04f, 0.03f);

        /// <summary>
        /// Displayed HP (0..1) for an actual HP ratio: 0 -> 0; (0, 10 %] -> 1 %; 10 %..100 % -> 1 %..100 %
        /// (55 % actual reads about 50 %). Presentation only - combat, damage and death use the real HP.
        /// </summary>
        public static float DisplayHp01(float ratio) => ratio <= 0f ? 0f : ratio <= 0.1f ? 0.01f : Mathf.Lerp(0.01f, 1f, (ratio - 0.1f) / 0.9f);
        public static int DisplayHpPercent(float ratio) => ratio <= 0f ? 0 : Mathf.Clamp(Mathf.RoundToInt(DisplayHp01(ratio) * 100f), 1, 100);

        // ------------------------------------------------------------------ setup

        private void InitHudR6()
        {
            KaijuWeakPointMarkers.DiamondStyle = hudRevision6;
            if (!hudRevision6) return;
            try
            {
                if (kaiju)
                {
                    kWeak = kaiju.GetComponent<KaijuWeakPoints>();
                    var t = kaiju.transform;
                    var segs = new List<HudSilhouette.Segment>();
                    void Chain(int region, params string[] names)
                    {
                        Transform prev = null;
                        foreach (var n in names)
                        {
                            var b = FindDeep(t, n);
                            if (!b) continue;
                            if (prev) segs.Add(new HudSilhouette.Segment(region, prev, b));
                            prev = b;
                        }
                        if (prev && segs.Count == 0) segs.Add(new HudSilhouette.Segment(region, prev, prev));
                    }
                    var head = FindDeep(t, "Bip01 Head");
                    var krig = kaiju.GetComponent<KaijuRig>();
                    if (head) segs.Add(new HudSilhouette.Segment((int)KaijuWeakPoints.Part.Head, head, krig && krig.mouth ? krig.mouth : head));
                    Chain((int)KaijuWeakPoints.Part.Body, "Bip01 Pelvis", "Bip01 Spine", "Bip01 Spine1", "Bip01 Spine2", "Bip01 Neck");
                    var tail = new List<Transform>();
                    foreach (var tr in t.GetComponentsInChildren<Transform>()) if (tr.name.Contains("Tail")) tail.Add(tr);
                    for (int i = 1; i < tail.Count; i++) if (tail[i].parent == tail[i - 1]) segs.Add(new HudSilhouette.Segment((int)KaijuWeakPoints.Part.Body, tail[i - 1], tail[i]));
                    Chain((int)KaijuWeakPoints.Part.ArmL, "Bip01 L UpperArm", "Bip01 L Forearm", "Bip01 L Hand", "Bip01 L Finger0", "Bip01 L Finger01");
                    Chain((int)KaijuWeakPoints.Part.ArmR, "Bip01 R UpperArm", "Bip01 R Forearm", "Bip01 R Hand", "Bip01 R Finger0", "Bip01 R Finger01");
                    Chain((int)KaijuWeakPoints.Part.LegL, "Bip01 L Thigh", "Bip01 L Calf", "Bip01 L HorseLink", "Bip01 L Foot", "Bip01 L Toe0");
                    Chain((int)KaijuWeakPoints.Part.LegR, "Bip01 R Thigh", "Bip01 R Calf", "Bip01 R HorseLink", "Bip01 R Foot", "Bip01 R Toe0");
                    kaijuSil = HudSilhouette.Capture(kaiju.gameObject, t.forward, 512, 6, segs, FindDeep(t, "Bip01 Spine1"));
                }
                if (player)
                    robotSil = HudSilhouette.Capture(player.gameObject, player.transform.forward, 512, 1, new List<HudSilhouette.Segment>(), FindDeep(player.transform, "UpperTorso"));
            }
            catch (System.Exception e) { Debug.LogWarning("HUD silhouettes: " + e.Message); }
        }

        private static Transform FindDeep(Transform t, string n)
        {
            if (t.name == n) return t;
            foreach (Transform c in t) { var r = FindDeep(c, n); if (r) return r; }
            return null;
        }

        /// <summary>Remember where a hit on the robot came from (its impact point relative to the robot).</summary>
        private void RecordHitDir(float amount, Vector3 point)
        {
            if (!hudRevision6 || !player || amount < 4f) return;
            var d = point - player.transform.position;
            d.y = 0f;
            if (d.sqrMagnitude < 9f && kaiju) { d = kaiju.transform.position - player.transform.position; d.y = 0f; }
            if (d.sqrMagnitude < 1e-3f) return;
            hitDirs.Add(new HitDir { dir = d.normalized, time = Time.unscaledTime, big = amount >= 120f });
            if (hitDirs.Count > 6) hitDirs.RemoveAt(0);
        }

        // ------------------------------------------------------------------ drawing

        private void DrawHudR6(float now, CowMeat.Player.PlayerRobotController robot, float hitAge)
        {
            if (State == Result.Fighting && phase == Phase.Playing) DrawHitDirections(now);
            DrawKaijuParts(now);
            var panel = DrawTitanPanel(now, hitAge);
            if (robot && robot.rapidMissiles) DrawMissileRack(now, robot, panel);
        }

        private static Color Ramp(float d) => d < 0.5f ? Color.Lerp(KYellow, KOrange, d * 2f) : Color.Lerp(KOrange, KRed, (d - 0.5f) * 2f);
        private static bool IsLimb(KaijuWeakPoints.Part p) => p != KaijuWeakPoints.Part.Head && p != KaijuWeakPoints.Part.Body;

        private static Rect Fit(Rect box, float aspect)
        {
            float w = Mathf.Min(box.width, box.height * aspect), h = w / Mathf.Max(0.01f, aspect);
            return new Rect(box.x + (box.width - w) * 0.5f, box.y + (box.height - h) * 0.5f, w, h);
        }

        private static readonly KaijuWeakPoints.Part[] RowOrder =
        {
            KaijuWeakPoints.Part.Head, KaijuWeakPoints.Part.Body, KaijuWeakPoints.Part.ArmL, KaijuWeakPoints.Part.ArmR,
            KaijuWeakPoints.Part.LegL, KaijuWeakPoints.Part.LegR,
        };

        /// <summary>Kaiju silhouette with per-part state (left middle).</summary>
        private void DrawKaijuParts(float now)
        {
            if (kaijuSil == null || !kWeak || !kaiju) return;
            // Revision17: 378x600 -> 300x460; Revision20: at (24, 318), top aligned with the missile rack
            var panel = KaijuPartsRect;
            HudFrame(panel, KYellow, 0.38f, 10f);
            Text(new Rect(panel.x + 10, panel.y + 5, 280, 18), "KAIJU  //  PART STATUS", new GUIStyle(tiny) { fontSize = 15, fontStyle = FontStyle.Bold }, new Color(KYellow.r, KYellow.g, KYellow.b, 0.95f));
            var r = Fit(new Rect(panel.x + 10, panel.y + 26, panel.width - 20, 290), kaijuSil.Aspect);
            float tNow = Time.time;
            bool repaint = Event.current.type == EventType.Repaint;
            for (int i = 0; i < 6; i++)
            {
                var p = (KaijuWeakPoints.Part)i;
                bool dis = kWeak.IsDisabled(p);
                if (repaint && dis && !partWasDisabled[i]) partDisabledAt[i] = now;
                if (repaint) partWasDisabled[i] = dis;
                float flash = Mathf.Clamp01(1f - (tNow - kWeak.LastHitTime(p)) / 0.2f);
                Color c; float a = 0.5f;
                if (IsLimb(p))
                {
                    if (dis)
                    {
                        float blink = now - partDisabledAt[i] < 0.8f && Mathf.Repeat(now * 8f, 1f) < 0.5f ? 1f : 0f;
                        c = Color.Lerp(KDead, KRed, blink); a = 0.85f;
                    }
                    else c = Ramp(1f - kWeak.Durability01(p));
                }
                else
                {
                    float cd = kWeak.Cooldown01(p);
                    if (cd > 0.85f) { c = Color.Lerp(new Color(0.75f, 0.55f, 1f), Color.white, 0.5f + 0.5f * Mathf.Sin(now * 14f)); a = 0.75f; } // staggered
                    else if (cd > 0f) { c = new Color(0.55f, 0.5f, 0.32f); a = 0.4f; }                                                          // resting
                    else c = Ramp(1f - kWeak.Durability01(p));
                }
                c = Color.Lerp(c, Color.white, flash * 0.85f);
                kaijuSil.Draw(r, kaijuSil.regions[i], new Color(c.r, c.g, c.b, Mathf.Min(1f, a + flash * 0.4f)));
            }
            kaijuSil.Draw(r, kaijuSil.outline, new Color(1f, 0.92f, 0.35f, 0.95f));
            // DISABLED tags on the silhouette (bigger for 2 s right after it happens)
            for (int i = 0; i < 6; i++)
            {
                var p = (KaijuWeakPoints.Part)i;
                if (!IsLimb(p) || !kWeak.IsDisabled(p)) continue;
                var g = kaijuSil.ToGui(r, kaijuSil.anchors[i]);
                bool fresh = now - partDisabledAt[i] < 2f;
                var st = new GUIStyle(tiny) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = fresh ? 16 : 12 };
                Fill(new Rect(g.x - 42, g.y - 10, 84, 20), new Color(0.25f, 0f, 0f, 0.75f));
                Text(new Rect(g.x - 42, g.y - 10, 84, 20), "DISABLED", st, new Color(1f, 0.45f, 0.4f));
            }
            // rows: the same numbers the weak-point system uses
            float y = panel.y + 26f + 290f + 6f;
            var nameSt = new GUIStyle(tiny) { fontSize = 14 };
            var stateSt = new GUIStyle(tiny) { fontSize = 14, alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold };
            foreach (var p in RowOrder)
            {
                bool limb = IsLimb(p);
                bool dis = kWeak.IsDisabled(p);
                float cd = limb ? 0f : kWeak.Cooldown01(p);
                float v = limb ? kWeak.Durability01(p) : cd > 0f ? cd : 1f - kWeak.Durability01(p);
                string state = limb ? (dis ? "DISABLED" : $"{Mathf.CeilToInt(v * 100f)}%")
                                    : cd > 0.85f ? "STAGGER" : cd > 0f ? "RECOVER" : $"STUN {Mathf.FloorToInt(v * 100f)}%";
                Color col = limb ? (dis ? KRed : Ramp(1f - v)) : cd > 0f ? new Color(0.75f, 0.65f, 1f) : Ramp(v);
                Text(new Rect(panel.x + 10, y, 96, 20), KaijuWeakPointMarkers.Name(p), nameSt, new Color(1f, 1f, 1f, 0.88f));
                var bar = new Rect(panel.x + 106, y + 7, 78, 7);
                Fill(bar, new Color(0f, 0f, 0f, 0.45f));
                Fill(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(v), bar.height), new Color(col.r, col.g, col.b, 0.9f));
                Text(new Rect(panel.x + 190, y, 100, 20), state, stateSt, col);
                y += 21f;
            }
        }

        /// <summary>Titan silhouette: mint, red rising from the bottom with the displayed HP, % on the torso.</summary>
        private Rect DrawTitanPanel(float now, float hitAge)
        {
            // Revision17: 315x429 -> 240x330; Revision20: at (1655, 725), bottom aligned with the Q arm (y 1055)
            var panel = TitanHpRect;
            if (!player) return panel;
            bool hit = hitAge < 0.35f;
            float ratio = player.IsDead ? 0f : player.Ratio;
            float shownRatio = player.IsDead ? 0f : Mathf.Max(ratio, Mathf.Min(robotShown, ratio + 0.02f)); // short ease, never above actual by much
            float d = DisplayHp01(shownRatio);
            int pct = DisplayHpPercent(ratio);
            bool low = pct <= 30, critical = pct <= 1;
            HudFrame(panel, hit ? Color.Lerp(Mint, Red, 1f - hitAge / 0.35f) : Mint, 0.38f, 10f);
            Text(new Rect(panel.x + 9, panel.y + 4, 140, 18), "TITAN  //  HP", new GUIStyle(tiny) { fontSize = 14, fontStyle = FontStyle.Bold }, new Color(Mint.r, Mint.g, Mint.b, 0.95f));
            titanHeaderRect = new Rect(panel.x + 90, panel.y + 5, panel.width - 99, 16); // R14 cannon status (right-aligned)
            if (robotSil == null) return panel;
            var r = Fit(new Rect(panel.x + 8, panel.y + 24, panel.width - 16, panel.height - 32), robotSil.Aspect); // aspect kept
            float redTop = 1f - d; // fraction of the height (from the bottom) that is red
            robotSil.Draw(r, robotSil.full, new Color(Mint.r, Mint.g, Mint.b, 0.42f), redTop, 1f);
            robotSil.Draw(r, robotSil.full, new Color(0.95f, 0.12f, 0.1f, 0.62f), 0f, redTop);
            if (redTop > 0.005f && redTop < 0.995f)
                robotSil.Draw(r, robotSil.full, new Color(1f, 0.75f, 0.7f, 0.9f), redTop - 0.006f, redTop + 0.006f); // the level line
            Color edge = Mint;
            if (low)
            {
                float speed = critical ? 7f : 3f;
                edge = Color.Lerp(Mint, Red, 0.5f + 0.5f * Mathf.Sin(now * speed));
            }
            if (hit) edge = Color.Lerp(edge, Red, 1f - hitAge / 0.35f);
            robotSil.Draw(r, robotSil.outline, new Color(edge.r, edge.g, edge.b, 0.95f));
            if (low)
            {
                // small sparks around the frame (deterministic per 1/12 s, nothing allocated)
                int seed = Mathf.FloorToInt(now * 12f);
                for (int i = 0; i < (critical ? 6 : 3); i++)
                {
                    float h1 = Hash(seed * 31 + i * 7), h2 = Hash(seed * 17 + i * 13);
                    var sp = new Vector2(r.x + r.width * h1, r.y + r.height * (0.15f + 0.8f * h2));
                    Fill(new Rect(sp.x, sp.y, 2.5f, 8f), new Color(1f, 0.75f, 0.3f, 0.9f));
                    Fill(new Rect(sp.x - 2.5f, sp.y + 2.5f, 7.5f, 2.5f), new Color(1f, 0.95f, 0.7f, 0.9f));
                }
                if (critical && Mathf.Repeat(now * 2f, 1f) < 0.7f)
                    Text(new Rect(panel.x, panel.yMax - 26, panel.width, 20), "CRITICAL", new GUIStyle(small) { fontSize = 16, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold }, Red);
            }
            // HP % on the torso: white with a dark outline (readable on mint and red)
            if (pctStyle == null) pctStyle = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            pctStyle.fontSize = low ? 40 : 37;
            var c = robotSil.ToGui(r, robotSil.TorsoUV);
            var tr = new Rect(c.x - 70, c.y - 24, 140, 48);
            string s = pct + "%";
            Color fg = low ? Color.Lerp(Color.white, new Color(1f, 0.8f, 0.75f), 0.5f + 0.5f * Mathf.Sin(now * 8f)) : Color.white;
            OutlinedText(tr, s, pctStyle, fg, new Color(0f, 0f, 0f, 0.85f), 2f); // Revision21: drawn at screen resolution
            return panel;
        }

        private static float Hash(int n)
        {
            n = (n << 13) ^ n;
            return ((n * (n * n * 15731 + 789221) + 1376312589) & 0x7fffffff) / 2147483647f;
        }

        // ---------------- missile rack ----------------

        private const float FlyTime = 0.17f, EnterTime = 0.2f;
        private float RiseTime(int slot, int max) => Mathf.Clamp(0.035f * (max - 1 - slot), 0.05f, 0.35f);

        /// <summary>
        /// Revision20 missile rack (240x390 at 1655, 318): no box any more - the 12 missiles (210x23, nose to the left,
        /// 26 px pitch) hang on a heavy ']' bracket on the right (3 px rail, short top arm, long bottom arm, a clamp tick
        /// per row), each with a soft shadow so it reads over a bright sky. "MISSILE RACK" is a small caption above; the
        /// count (12 / 12) and FULLY LOADED / RELOADING (+ reload progress) sit in one compact row under the bracket.
        /// Loaded missiles sit from the top down; firing uses the lowest: it flashes, shoots out to the left with a short
        /// streak and is gone. A reloaded missile slides in from the right at the bottom row and rises to its place.
        /// </summary>
        private void DrawMissileRack(float now, CowMeat.Player.PlayerRobotController robot, Rect titanPanel)
        {
            int max = Mathf.Max(1, robot.missileMaxAmmo);
            int ammo = Mathf.Clamp(robot.MissileAmmo, 0, max);
            int iconW = DevPx(RackIconW), iconH = DevPx(RackIconH);
            if (!missileIcon || missileIcon.width != iconW || missileIcon.height != iconH)
            {
                if (missileIcon) Destroy(missileIcon);
                missileIcon = MakeMissileIcon(iconW, iconH); // R21b: made at its on-screen size, drawn 1:1
            }
            if (Event.current.type == EventType.Repaint) AdvanceRack(now, ammo, max);

            var area = MissileRackRect;
            float rowH = Mathf.Min(RackRowH, (area.height - 78f) / max);
            var rack = new Rect(area.xMax - 12f - RackIconW, area.y + 28f, RackIconW, rowH * max);
            float k = Mathf.Min(RackIconW / 56f, 2.7f); // animation distances were authored for the 56 px icon
            bool full = rackLoaded >= max && reloadAnimStart < 0f;
            float fullK = full ? Mathf.Exp(-(now - rackFullSince) * 4f) : 0f; // 1 -> 0 after filling up

            // the bracket: rail on the right, short top arm, long bottom arm under the missiles
            var fc = full ? Color.Lerp(new Color(Mint.r, Mint.g, Mint.b, 0.92f), Color.white, fullK)
                          : ammo == 0 ? new Color(Red.r, Red.g, Red.b, 0.75f) : new Color(Mint.r, Mint.g, Mint.b, 0.72f);
            var br = new Rect(area.x + 4f, rack.y - 9f, area.xMax - area.x - 4f, rack.height + 17f);
            Bracket(br, true, fc, 54f, br.width, 4f);
            for (int i = 0; i < max; i++) // a clamp per row where the missile hangs on the rail
                Fill(new Rect(br.xMax - 10f, rack.y + i * rowH + rowH * 0.5f - 1f, 7f, 2f), new Color(fc.r, fc.g, fc.b, 0.55f));
            Text(new Rect(area.x + 6f, area.y, 170f, 18f), "MISSILE  RACK", new GUIStyle(tiny) { fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft }, new Color(Mint.r, Mint.g, Mint.b, 0.95f));

            float ix = rack.x, iy = (rowH - RackIconH) * 0.5f;
            var iconCol = Color.Lerp(new Color(Mint.r, Mint.g, Mint.b, 0.95f), Color.white, fullK * 0.8f);
            var shadow = new Color(0f, 0.02f, 0.04f, 0.45f);
            float onePx = 1f / Mathf.Max(0.01f, GUI.matrix.m00); // R21b: a 1 screen-px shadow (1.5 canvas px rounded to 1 or 2 and read as a ghost)
            for (int i = 0; i < rackLoaded; i++) { Icon(ix + onePx, rack.y + i * rowH + iy + onePx, shadow); Icon(ix, rack.y + i * rowH + iy, iconCol); }
            for (int i = rackLoaded; i < max; i++) Icon(ix, rack.y + i * rowH + iy, new Color(Mint.r, Mint.g, Mint.b, 0.09f)); // empty slots: faint outline

            // fired: flash, then out to the left with a streak
            for (int f = 0; f < flyStart.Count; f++)
            {
                float age = now - flyStart[f];
                float y = rack.y + flySlot[f] * rowH + iy;
                if (age < 0.035f) { Icon(ix, y, Color.white); continue; }
                float u = (age - 0.035f) / (FlyTime - 0.035f);
                float x = ix - 240f * k * u * u - 40f * k * u;
                float a = 1f - u;
                Fill(new Rect(x + RackIconW * 0.9f, y + RackIconH * 0.42f, ix - x, 2f), new Color(1f, 1f, 1f, 0.55f * a));   // streak back to the slot
                for (int g = 3; g >= 1; g--) Icon(x + g * 16f * k, y, new Color(Mint.r, Mint.g, Mint.b, 0.18f * a * (4 - g)));
                Icon(x, y, new Color(1f, 1f, 0.9f, a));
            }
            // reloading: in from the right at the bottom row, into the rack, up to its slot
            if (reloadAnimStart >= 0f)
            {
                float age = now - reloadAnimStart;
                float yBottom = rack.y + (max - 1) * rowH + iy, ySlot = rack.y + reloadSlot * rowH + iy;
                float x, y;
                if (age < EnterTime)
                {
                    float u = age / EnterTime;
                    u = 1f - (1f - u) * (1f - u);
                    x = Mathf.Lerp(rack.x + 150f * k, ix, u);
                    y = yBottom;
                }
                else
                {
                    float u = Mathf.Clamp01((age - EnterTime) / RiseTime(reloadSlot, max));
                    u = u * u * (3f - 2f * u);
                    x = ix;
                    y = Mathf.Lerp(yBottom, ySlot, u);
                }
                Icon(x, y, new Color(0.75f, 1f, 0.92f, 1f));
            }

            // readout row under the bracket: count on the left, state (+ reload progress) on the right
            float ry = br.yMax + 6f;
            if (rackNumStyle == null) rackNumStyle = new GUIStyle(label) { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Bold };
            rackNumStyle.fontSize = 24;
            rackNumStyle.alignment = TextAnchor.MiddleLeft;
            Text(new Rect(area.x + 6f, ry, 40f, 28f), ammo.ToString("00"), rackNumStyle, ammo == 0 ? Red : Color.white);
            Text(new Rect(area.x + 42f, ry + 6f, 50f, 20f), $"/ {max}", new GUIStyle(tiny) { fontSize = 16, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft }, new Color(Mint.r, Mint.g, Mint.b, 0.85f));
            var fs = new GUIStyle(tiny) { alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold, fontSize = 13 };
            var sr = new Rect(area.xMax - 150f, ry + 4f, 146f, 18f);
            if (full) Text(sr, "FULLY LOADED", fs, fc);
            else
            {
                Text(sr, ammo == 0 ? "EMPTY  -  RELOADING" : "RELOADING", fs, ammo == 0 ? Red : new Color(Mint.r, Mint.g, Mint.b, 0.6f + 0.25f * Mathf.Sin(now * 5f)));
                var pr = new Rect(area.xMax - 96f, sr.yMax + 4f, 92f, 3f);
                Fill(pr, new Color(0f, 0f, 0f, 0.5f));
                Fill(new Rect(pr.x, pr.y, pr.width * robot.MissileReload01, pr.height), new Color(Mint.r, Mint.g, Mint.b, 0.85f));
            }
        }

        private const float RackIconW = 210f, RackIconH = 23f, RackRowH = 26f;
        /// <summary>Where R14 draws the cannon status (right side of the titan panel's header); zero before the first draw.</summary>
        private Rect titanHeaderRect;


        /// <summary>Rack bookkeeping: shots spawn fly-outs from the bottom-most loaded slot, reloads animate one at a time.</summary>
        private void AdvanceRack(float now, int ammo, int max)
        {
            if (rackLoaded < 0) { rackLoaded = ammo; rackWasFull = ammo >= max; }
            for (int k = flyStart.Count - 1; k >= 0; k--)
                if (now - flyStart[k] > FlyTime) { flyStart.RemoveAt(k); flySlot.RemoveAt(k); }
            int pending = reloadAnimStart >= 0f ? 1 : 0;
            while (rackLoaded + pending > ammo)
            {
                if (pending == 1) { reloadAnimStart = -1f; pending = 0; continue; } // fired before the reload settled
                rackLoaded--;
                flySlot.Add(rackLoaded);
                flyStart.Add(now);
            }
            if (reloadAnimStart >= 0f && now - reloadAnimStart >= EnterTime + RiseTime(reloadSlot, max))
            {
                rackLoaded++;
                reloadAnimStart = -1f;
            }
            if (reloadAnimStart < 0f && rackLoaded < ammo)
            {
                reloadSlot = rackLoaded;
                reloadAnimStart = now;
            }
            bool full = rackLoaded >= max && reloadAnimStart < 0f;
            if (full && !rackWasFull) rackFullSince = now;
            rackWasFull = full;
        }

        private void Icon(float x, float y, Color c)
        {
            var o = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(PixelRect(x, y, missileIcon.width, missileIcon.height), missileIcon); // R21b: 1:1 pixels
            GUI.color = o;
        }

        /// <summary>
        /// Missile pointing left, white (designed on a 240x30 grid). Revision21b: rasterised directly at the size it is
        /// drawn (Wd x Ht screen pixels) with a 1 px anti-aliased edge - it used to be a 240x30 texture shrunk by the GPU,
        /// which softened the outline and the fins. Long ogive warhead, seeker ring, thick body with two band seams, swept
        /// tail fins reaching the full height, nozzle.
        /// </summary>
        private static Texture2D MakeMissileIcon(int Wd, int Ht)
        {
            const float R = 9f, Cy = 15f;
            float sx = 240f / Wd, sy = 30f / Ht;                  // source units per screen pixel
            var px = new Color32[Wd * Ht];
            float Cov(float d) => Mathf.Clamp01(d / sy + 0.5f);   // signed distance (source units) -> 1 px AA coverage
            for (int y = 0; y < Ht; y++)
                for (int x = 0; x < Wd; x++)
                {
                    float fx = (x + 0.5f) * sx, cy = Mathf.Abs((y + 0.5f) * sy - Cy);
                    float a = 0f;
                    // warhead (ogive 0..44), body (44..196), nozzle (196..212)
                    if (fx < 44f) { float rr = R * Mathf.Pow(Mathf.Clamp01(fx / 44f), 0.55f); a = Cov(rr - cy); }
                    else if (fx < 196f) a = Cov(R - cy);
                    else if (fx < 212f) a = Cov(R * 0.72f - cy) * 0.85f;
                    // swept tail fins (158..226): from the body out to the full height, swept back
                    if (fx >= 158f && fx <= 226f)
                    {
                        float span = R + (fx - 158f) * 0.11f;
                        if (cy >= R - 1.5f) a = Mathf.Max(a, Cov(span - cy) * (fx > 216f ? Mathf.Clamp01((226f - fx) / 10f) : 1f));
                    }
                    // small canards behind the warhead
                    if (fx >= 56f && fx <= 74f && cy >= R - 1f) a = Mathf.Max(a, Cov(R + 2.5f - (fx - 56f) * 0.12f - cy));
                    // details: seeker ring, two band seams (dark), each at least one screen pixel wide
                    float ring = Mathf.Max(3f, sx);
                    if (fx >= 44f && fx <= 44f + ring && cy <= R) a *= 0.4f;
                    if ((fx >= 96f && fx <= 96f + Mathf.Max(2f, sx) || fx >= 150f && fx <= 150f + Mathf.Max(2f, sx)) && cy <= R) a *= 0.55f;
                    px[y * Wd + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(a) * 255f));
                }
            var t = new Texture2D(Wd, Ht, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave, name = "HudMissile" };
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }
        // ---------------- hit direction ----------------

        /// <summary>Red warnings on an ellipse around the centre pointing where the hits came from (most recent strongest).
        /// Revision16: the ellipse is narrower (0.36W -> 0.265W) so the side arcs stay between the enlarged side panels.</summary>
        private void DrawHitDirections(float now)
        {
            var cam = Camera.main;
            if (!cam || hitDirs.Count == 0) return;
            var f = cam.transform.forward; f.y = 0f;
            var rt = cam.transform.right; rt.y = 0f;
            if (f.sqrMagnitude < 1e-4f) return;
            f.Normalize(); rt.Normalize();
            var center = new Vector2(W * 0.5f, H * 0.5f);
            int shown = 0;
            var mtx = GUI.matrix;
            for (int i = hitDirs.Count - 1; i >= 0 && shown < 4; i--)
            {
                var h = hitDirs[i];
                float dur = h.big ? 0.7f : 0.4f;
                float age = now - h.time;
                if (age > dur || age < 0f) continue;
                float a = (1f - age / dur) * (shown == 0 ? 1f : 0.5f);
                shown++;
                float ang = Mathf.Atan2(Vector3.Dot(h.dir, rt), Vector3.Dot(h.dir, f)) * Mathf.Rad2Deg; // 0 = ahead (top)
                var p = center + new Vector2(Mathf.Sin(ang * Mathf.Deg2Rad) * W * 0.265f, -Mathf.Cos(ang * Mathf.Deg2Rad) * H * 0.36f);
                // the pivot is given in screen pixels (the HUD matrix is scaled to the 1080p canvas)
                GUIUtility.RotateAroundPivot(ang, p * mtx.m00);
                // in this frame "up" points away from the centre: a curved bar + a triangle tip
                var c = new Color(1f, 0.18f, 0.12f, a * (h.big ? 1f : 0.85f));
                float len = h.big ? 76f : 56f, th = h.big ? 7f : 5f;
                for (int s = -8; s <= 8; s++)
                {
                    float x = s / 8f * len;
                    Fill(new Rect(p.x + x - len / 14f, p.y + x * x / (len * 3.2f), len / 7f, th), c); // overlapping: a solid curve
                }
                Fill(new Rect(p.x - 12f, p.y - 7f, 24f, 5f), c);
                Fill(new Rect(p.x - 7.5f, p.y - 12f, 15f, 5f), c);
                Fill(new Rect(p.x - 3f, p.y - 17f, 6f, 5f), c);
                if (h.big)
                    for (int s = -3; s <= 3; s++)
                    {
                        float x = s / 3f * len * 0.75f;
                        Fill(new Rect(p.x + x - len / 10f, p.y + 10f + x * x / (len * 3.2f), len / 5f + 1f, 2f), new Color(c.r, c.g, c.b, c.a * 0.6f));
                    }
                GUI.matrix = mtx;
            }
        }

        /// <summary>Aim line for the rapid missiles (Revision06).</summary>
        private static string RapidAimStatus(CowMeat.Player.PlayerRobotController robot)
        {
            int ammo = robot.MissileAmmo;
            if (robot.RapidTarget == null) return ammo > 0 ? "MISSILE AIM  -  HOLD THE CURSOR ON A MARKER TO LOCK" : "MISSILE AIM  -  NO MISSILES  (RELOADING)";
            string part = KaijuWeakPointMarkers.Name(robot.RapidTarget.Value);
            if (robot.MissilesFiredThisHold >= robot.missilesPerHold || ammo == 0)
                return $"LOCKED  {part}   |   SALVO DONE  -  RELEASE F";
            return $"LOCKED  {part}   |   FIRING  {robot.MissilesFiredThisHold}/{Mathf.Min(robot.missilesPerHold, robot.missileMaxAmmo)}";
        }
    }
}
