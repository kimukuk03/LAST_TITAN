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
                    kaijuSil = HudSilhouette.Capture(kaiju.gameObject, t.forward, 256, 6, segs, FindDeep(t, "Bip01 Spine1"));
                }
                if (player)
                    robotSil = HudSilhouette.Capture(player.gameObject, player.transform.forward, 256, 1, new List<HudSilhouette.Segment>(), FindDeep(player.transform, "UpperTorso"));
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
            const float M = 28f;
            var panel = new Rect(M, H * 0.25f, 252, 404);
            Panel(panel, KYellow);
            Text(new Rect(panel.x + 12, panel.y + 6, 230, 18), "KAIJU  //  PART STATUS", tiny, new Color(KYellow.r, KYellow.g, KYellow.b, 0.95f));
            var r = Fit(new Rect(panel.x + 14, panel.y + 30, panel.width - 28, 236), kaijuSil.Aspect);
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
                var st = new GUIStyle(tiny) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = fresh ? 15 : 11 };
                Fill(new Rect(g.x - 38, g.y - 9, 76, 18), new Color(0.25f, 0f, 0f, 0.75f));
                Text(new Rect(g.x - 38, g.y - 9, 76, 18), "DISABLED", st, new Color(1f, 0.45f, 0.4f));
            }
            // rows: the same numbers the weak-point system uses
            float y = r.yMax + 10f;
            if (y < panel.y + 270f) y = panel.y + 270f;
            foreach (var p in RowOrder)
            {
                bool limb = IsLimb(p);
                bool dis = kWeak.IsDisabled(p);
                float cd = limb ? 0f : kWeak.Cooldown01(p);
                float v = limb ? kWeak.Durability01(p) : cd > 0f ? cd : 1f - kWeak.Durability01(p);
                string state = limb ? (dis ? "DISABLED" : $"{Mathf.CeilToInt(v * 100f)}%")
                                    : cd > 0.85f ? "STAGGER" : cd > 0f ? "RECOVER" : $"STUN {Mathf.FloorToInt(v * 100f)}%";
                Color col = limb ? (dis ? KRed : Ramp(1f - v)) : cd > 0f ? new Color(0.75f, 0.65f, 1f) : Ramp(v);
                Text(new Rect(panel.x + 12, y, 90, 16), KaijuWeakPointMarkers.Name(p), tiny, new Color(1f, 1f, 1f, 0.85f));
                var bar = new Rect(panel.x + 98, y + 5, 70, 6);
                Fill(bar, new Color(0f, 0f, 0f, 0.45f));
                Fill(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(v), bar.height), new Color(col.r, col.g, col.b, 0.9f));
                Text(new Rect(panel.x + 174, y, 70, 16), state, new GUIStyle(tiny) { fontSize = 11, alignment = TextAnchor.MiddleRight }, col);
                y += 20f;
            }
        }

        /// <summary>Titan silhouette: mint, red rising from the bottom with the displayed HP, % on the torso.</summary>
        private Rect DrawTitanPanel(float now, float hitAge)
        {
            const float M = 28f;
            var panel = new Rect(W - M - 210, H - 26 - 286, 210, 286);
            if (!player) return panel;
            bool hit = hitAge < 0.35f;
            float ratio = player.IsDead ? 0f : player.Ratio;
            float shownRatio = player.IsDead ? 0f : Mathf.Max(ratio, Mathf.Min(robotShown, ratio + 0.02f)); // short ease, never above actual by much
            float d = DisplayHp01(shownRatio);
            int pct = DisplayHpPercent(ratio);
            bool low = pct <= 30, critical = pct <= 1;
            Panel(panel, hit ? Color.Lerp(Mint, Red, 1f - hitAge / 0.35f) : Mint);
            Text(new Rect(panel.x + 12, panel.y + 6, 190, 18), "TITAN  //  MECH STRIKER", tiny, new Color(Mint.r, Mint.g, Mint.b, 0.95f));
            if (robotSil == null) return panel;
            var r = Fit(new Rect(panel.x + 12, panel.y + 30, panel.width - 24, panel.height - 42), robotSil.Aspect);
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
                    Fill(new Rect(sp.x, sp.y, 2.5f, 7f), new Color(1f, 0.75f, 0.3f, 0.9f));
                    Fill(new Rect(sp.x - 2f, sp.y + 2f, 6.5f, 2.5f), new Color(1f, 0.95f, 0.7f, 0.9f));
                }
                if (critical && Mathf.Repeat(now * 2f, 1f) < 0.7f)
                    Text(new Rect(panel.x, panel.y + 4, panel.width - 12, 20), "CRITICAL", new GUIStyle(small) { alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold }, Red);
            }
            // HP % on the torso: white with a dark outline (readable on mint and red)
            if (pctStyle == null) pctStyle = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            pctStyle.fontSize = low ? 34 : 28;
            var c = robotSil.ToGui(r, robotSil.TorsoUV);
            var tr = new Rect(c.x - 60, c.y - 20, 120, 40);
            string s = pct + "%";
            Color fg = low ? Color.Lerp(Color.white, new Color(1f, 0.8f, 0.75f), 0.5f + 0.5f * Mathf.Sin(now * 8f)) : Color.white;
            var keep = pctStyle.normal.textColor;
            pctStyle.normal.textColor = new Color(0f, 0f, 0f, 0.85f);
            for (int dx = -2; dx <= 2; dx += 2)
                for (int dy = -2; dy <= 2; dy += 2)
                    if (dx != 0 || dy != 0) GUI.Label(new Rect(tr.x + dx, tr.y + dy, tr.width, tr.height), s, pctStyle);
            pctStyle.normal.textColor = fg;
            GUI.Label(tr, s, pctStyle);
            pctStyle.normal.textColor = keep;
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
        /// Vertical 12-missile rack above the titan panel. Loaded missiles sit from the top down; firing uses the lowest:
        /// it flashes, shoots out to the left with a short streak and is gone. A reloaded missile slides in from the right
        /// at the bottom, into the rack, and rises to its place. Full: the mirrored-L frame and FULLY LOADED.
        /// </summary>
        private void DrawMissileRack(float now, CowMeat.Player.PlayerRobotController robot, Rect panel)
        {
            int max = Mathf.Max(1, robot.missileMaxAmmo);
            int ammo = Mathf.Clamp(robot.MissileAmmo, 0, max);
            if (!missileIcon) missileIcon = MakeMissileIcon();
            if (Event.current.type == EventType.Repaint) AdvanceRack(now, ammo, max);

            const float rowH = 13f;
            float bottom = panel.y - 34f;               // FULLY LOADED sits in the gap down to the panel
            var rack = new Rect(panel.x + 92f, bottom - rowH * max, 76f, rowH * max);
            Fill(new Rect(rack.x - 4, rack.y - 4, rack.width + 6, rack.height + 6), new Color(0.02f, 0.06f, 0.07f, 0.5f));
            for (int i = 0; i < max; i++)
                Fill(new Rect(rack.x, rack.y + i * rowH + rowH - 1, rack.width - 6, 1), new Color(Mint.r, Mint.g, Mint.b, 0.12f));

            bool full = rackLoaded >= max && reloadAnimStart < 0f;
            float fullK = full ? Mathf.Exp(-(now - rackFullSince) * 4f) : 0f; // 1 -> 0 after filling up
            var iconCol = Color.Lerp(new Color(Mint.r, Mint.g, Mint.b, 0.92f), Color.white, fullK * 0.8f);
            for (int i = 0; i < rackLoaded; i++) Icon(rack.x + 6f, rack.y + i * rowH + 2f, iconCol);

            // fired: flash, then out to the left with a streak
            for (int k = 0; k < flyStart.Count; k++)
            {
                float age = now - flyStart[k];
                float y = rack.y + flySlot[k] * rowH + 2f;
                if (age < 0.035f) { Icon(rack.x + 6f, y, Color.white); continue; }
                float u = (age - 0.035f) / (FlyTime - 0.035f);
                float x = rack.x + 6f - 240f * u * u - 40f * u;
                float a = 1f - u;
                Fill(new Rect(x + 50f, y + 3.5f, rack.x + 6f - x, 2f), new Color(1f, 1f, 1f, 0.55f * a));     // streak back to the slot
                for (int g = 3; g >= 1; g--) Icon(x + g * 16f, y, new Color(Mint.r, Mint.g, Mint.b, 0.18f * a * (4 - g)));
                Icon(x, y, new Color(1f, 1f, 0.9f, a));
            }
            // reloading: in from the right at the bottom row, into the rack, up to its slot
            if (reloadAnimStart >= 0f)
            {
                float age = now - reloadAnimStart;
                float yBottom = rack.y + (max - 1) * rowH + 2f, ySlot = rack.y + reloadSlot * rowH + 2f;
                float x, y;
                if (age < EnterTime)
                {
                    float u = age / EnterTime;
                    u = 1f - (1f - u) * (1f - u);
                    x = Mathf.Lerp(rack.x + 150f, rack.x + 6f, u);
                    y = yBottom;
                }
                else
                {
                    float u = Mathf.Clamp01((age - EnterTime) / RiseTime(reloadSlot, max));
                    u = u * u * (3f - 2f * u);
                    x = rack.x + 6f;
                    y = Mathf.Lerp(yBottom, ySlot, u);
                }
                Icon(x, y, new Color(0.75f, 1f, 0.92f, 1f));
            }

            // ammo count + reload progress
            if (rackNumStyle == null) rackNumStyle = new GUIStyle(label) { fontSize = 30, alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold };
            Color numCol = ammo == 0 ? Red : Mint;
            Text(new Rect(panel.x + 6, bottom - 44, 78, 34), ammo.ToString("00"), rackNumStyle, numCol);
            Text(new Rect(panel.x + 6, bottom - 12, 78, 14), "MISSILES", new GUIStyle(tiny) { fontSize = 10, alignment = TextAnchor.MiddleRight }, new Color(Mint.r, Mint.g, Mint.b, 0.8f));
            if (ammo < max)
            {
                var pr = new Rect(panel.x + 30, bottom - 52, 54, 3);
                Fill(pr, new Color(0f, 0f, 0f, 0.5f));
                Fill(new Rect(pr.x, pr.y, pr.width * robot.MissileReload01, pr.height), new Color(Mint.r, Mint.g, Mint.b, 0.85f));
            }

            // full: mirrored-L frame (vertical on the right, horizontal along the bottom, corner bottom-right) + text
            var fy = new Rect(0, bottom + 8, 0, 18);
            if (full)
            {
                var fc = Color.Lerp(new Color(Mint.r, Mint.g, Mint.b, 0.9f), Color.white, fullK);
                float xr = rack.xMax + 4f, yb = bottom + 4f;
                Fill(new Rect(xr, rack.y - 6f, 2.5f, yb - rack.y + 8.5f), fc);            // |
                Fill(new Rect(rack.x - 12f, yb, xr - rack.x + 14.5f, 2.5f), fc);          // _  -> corner at bottom-right
                Text(new Rect(rack.x - 60f, fy.y, rack.width + 70f, 18), "FULLY LOADED",
                     new GUIStyle(tiny) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 13 }, fc);
            }
            else
            {
                string t = ammo == 0 ? "EMPTY  -  RELOADING" : "RELOADING";
                Text(new Rect(rack.x - 60f, fy.y, rack.width + 70f, 18), t, new GUIStyle(tiny) { alignment = TextAnchor.MiddleCenter, fontSize = 11 },
                     ammo == 0 ? Red : new Color(Mint.r, Mint.g, Mint.b, 0.55f));
            }
        }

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
            GUI.DrawTexture(new Rect(x, y, 56f, 9f), missileIcon);
            GUI.color = o;
        }

        /// <summary>Small missile pointing left (nose, body, tail fins), white, made once.</summary>
        private static Texture2D MakeMissileIcon()
        {
            const int Wd = 64, Ht = 16;
            var px = new Color32[Wd * Ht];
            for (int y = 0; y < Ht; y++)
                for (int x = 0; x < Wd; x++)
                {
                    float cy = Mathf.Abs(y - 7.5f);
                    bool body = x >= 12 && x <= 52 && cy <= 3f;
                    bool nose = x < 12 && cy <= 3f * (x / 12f);
                    bool fin = x >= 46 && x <= 62 && cy <= 3f + (x - 46) * 0.3f && cy >= 2f;
                    bool band = x >= 18 && x <= 20 && cy <= 3f;
                    byte a = body || nose || fin ? (byte)255 : (byte)0;
                    if (band) a = 120;
                    px[y * Wd + x] = new Color32(255, 255, 255, a);
                }
            var t = new Texture2D(Wd, Ht, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        // ---------------- hit direction ----------------

        /// <summary>Red warnings on an ellipse around the centre pointing where the hits came from (most recent strongest).</summary>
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
                var p = center + new Vector2(Mathf.Sin(ang * Mathf.Deg2Rad) * W * 0.36f, -Mathf.Cos(ang * Mathf.Deg2Rad) * H * 0.38f);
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
