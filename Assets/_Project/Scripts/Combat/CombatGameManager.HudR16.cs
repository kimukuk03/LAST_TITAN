using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Battle HUD layout, Revision20 (1920x1080 canvas; the OnGUI matrix scales it, so 1600x900 keeps the proportions;
    /// right-hand panels are anchored to the right edge, so wider screens only move them outward):
    ///   kaiju part status  24, 318   300x460  (yellow / orange, HudR6; R20: moved down 108 px)
    ///   Q gauntlet         24, 925   470x130  (R21: horizontal mech arm, fist right, thick channel fills left -> right)
    ///   BOOST              700, 980  520x54   (centred; 36 energy blocks, orange 25 %, red 10 %, EMPTY)
    ///   missile rack       1655, 318 240x390  (R20: no box - a heavy ']' bracket, 12 missiles 210x23, count below)
    ///   titan HP           1655, 725 240x330  (right edges of rack and HP on one axis, x 1895; bottom = Q bottom)
    /// Kaiju HP (top centre) and city damage (top right) keep their Revision06 size and place. Panels share one frame
    /// style (HudFrame): dark navy glass a little more transparent than before, 1 px hairline, two chamfered corners and
    /// 2 px bright corner brackets. Functions and combat logic are unchanged - this is layout and drawing only.
    /// </summary>
    public partial class CombatGameManager
    {
        // ---- layout (canvas units, 1920 x 1080 design; the right column follows the right edge)
        private const float HudM = 24f;
        // Revision20: one HUD set - the left / right columns share their top (y 318: kaiju status, missile rack) and
        // their bottom (y 1055: Q gauntlet, titan HP), 24-25 px from the screen edges.
        private Rect KaijuPartsRect => new Rect(HudM, 318f, 300f, 460f);
        private Rect QHudRect => new Rect(HudM, 925f + (H - 1080f), 470f, 130f);
        private Rect BoostHudRect => new Rect((W - 520f) * 0.5f, 980f + (H - 1080f), 520f, 54f);
        private Rect MissileRackRect => new Rect(W - 25f - 240f, 318f, 240f, 390f);
        private Rect TitanHpRect => new Rect(W - 25f - 240f, 725f, 240f, 330f);
        /// <summary>Above the BOOST bar, centred: the robot status line (grabbed / knocked back / charge / missile aim).</summary>
        private Rect StatusLineRect => new Rect((W - 900f) * 0.5f, BoostHudRect.y - 34f, 900f, 26f);
        /// <summary>Context hints: right of the Q HUD, above the BOOST row (never over the side panels).</summary>
        private float HintX => QHudRect.xMax + 18f;
        private float HintBottom => BoostHudRect.y - 42f;

        private static readonly Color HudNavy = new Color(0.01f, 0.035f, 0.06f, 1f);

        private float boostPrev = -1f, boostRegenGlow, boostEmptyAt = -9f;
        private bool boostWasEmpty;
        private float qReadySince = -9f;
        private bool qWasReady;

        // ------------------------------------------------------------------ shared frame

        /// <summary>
        /// Revision17 panel frame: translucent navy glass (bands that leave the two chamfered corners open), 1 px hairline
        /// in the accent colour, chamfered top-right / bottom-left corners, 2 px bright brackets on the other two.
        /// </summary>
        private void HudFrame(Rect r, Color accent, float glass = 0.42f, float chamfer = 10f)
        {
            float c = chamfer;
            var bg = new Color(HudNavy.r, HudNavy.g, HudNavy.b, glass);
            Fill(new Rect(r.x, r.y + c, r.width, r.height - 2f * c), bg);       // middle band
            Fill(new Rect(r.x, r.y, r.width - c, c), bg);                         // top band (top-right open)
            Fill(new Rect(r.x + c, r.yMax - c, r.width - c, c), bg);              // bottom band (bottom-left open)
            var line = new Color(accent.r, accent.g, accent.b, 0.32f * accent.a);
            Fill(new Rect(r.x, r.y, r.width - c, 1), line);                       // top
            Fill(new Rect(r.xMax - 1, r.y + c, 1, r.height - c), line);          // right
            Fill(new Rect(r.x + c, r.yMax - 1, r.width - c, 1), line);           // bottom
            Fill(new Rect(r.x, r.y, 1, r.height - c), line);                     // left
            Diagonal(new Vector2(r.xMax - c, r.y), new Vector2(r.xMax, r.y + c), line);
            Diagonal(new Vector2(r.x, r.yMax - c), new Vector2(r.x + c, r.yMax), line);
            var br = new Color(accent.r, accent.g, accent.b, 0.95f * accent.a);
            const float L = 16f, T = 2f;
            Fill(new Rect(r.x - 1, r.y - 1, L, T), br); Fill(new Rect(r.x - 1, r.y - 1, T, L), br);                       // top-left
            Fill(new Rect(r.xMax - L + 1, r.yMax - T + 1, L, T), br); Fill(new Rect(r.xMax - T + 1, r.yMax - L + 1, T, L), br); // bottom-right
        }

        /// <summary>A 1 px line between two canvas points (rotated rect; the pivot is in screen pixels).</summary>
        private void Diagonal(Vector2 a, Vector2 b, Color c)
        {
            var d = b - a;
            float len = d.magnitude;
            if (len < 0.5f) return;
            var m = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, a * m.m00);
            Fill(new Rect(a.x, a.y - 0.5f, len, 1f), c);
            GUI.matrix = m;
        }

        // ------------------------------------------------------------------ KAIJU HP (top centre, Revision21b)

        private const float KaijuBarHeaderY = 6f; // R21b verify: header clear of the plate (was 12: text touched the rim)
        private float KaijuBarW => Mathf.Min(880f, W - 2f * (28f + 360f + 30f));
        /// <summary>The gauge itself (14 px high, 40 cells).</summary>
        private Rect KaijuBarRect => new Rect(Mathf.Round((W - KaijuBarW) * 0.5f), 42f, KaijuBarW, 14f);
        /// <summary>The dark plate around the gauge (the phase-2 frame of R14 goes around this).</summary>
        private Rect KaijuBarPlate { get { var b = KaijuBarRect; return new Rect(b.x - 6f, b.y - 5f, b.width + 12f, b.height + 10f); } }

        /// <summary>
        /// Revision21b kaiju HP: a slim metal / digital HUD bar instead of a plain red strip. Header row: an accent block +
        /// KAIJU on the left, HP numbers (white) and the percentage (accent) on the right. Below it a dark plate with a
        /// hairline rim, bright corner brackets and clamps at both ends; inside, 40 cells (top highlight / darker base),
        /// a warm ghost on recently lost HP, a bright leading edge and 25 / 50 / 75 % ticks. Phase 2 heats the cells
        /// (orange-red pulse); R14 adds its red frame and RAMPAGE tag around the same plate. Display only.
        /// </summary>
        private void DrawKaijuBar(float now)
        {
            var bar = KaijuBarRect;
            var pl = KaijuBarPlate;
            bool rage = kaijuCtrl && kaijuCtrl.IsEnraged;
            float v = Mathf.Clamp01(kaijuShown), ghost = Mathf.Clamp01(kaijuGhost);
            float ratio = Mathf.Clamp01(kaiju.Ratio);
            Color hot = rage ? Color.Lerp(new Color(1f, 0.2f, 0.07f), new Color(1f, 0.46f, 0.16f), 0.5f + 0.5f * Mathf.Sin(now * 6f))
                             : new Color(0.93f, 0.2f, 0.14f);
            var accent = new Color(1f, 0.44f, 0.32f);

            // header
            float hy = KaijuBarHeaderY;
            Fill(new Rect(pl.x, hy + 5, 4, 15), accent);
            Text(new Rect(pl.x + 11, hy, 90, 24), "KAIJU", new GUIStyle(label) { fontSize = 20, alignment = TextAnchor.MiddleLeft }, new Color(1f, 0.66f, 0.56f));
            int pct = ratio <= 0f ? 0 : Mathf.Clamp(Mathf.CeilToInt(ratio * 100f), 1, 100);
            Text(new Rect(pl.xMax - 64, hy, 64, 24), pct + "%", new GUIStyle(label) { fontSize = 20, alignment = TextAnchor.MiddleRight }, accent);
            Text(new Rect(pl.xMax - 300, hy + 1, 226, 24), $"{Mathf.CeilToInt(kaiju.CurrentHealth)}  /  {kaiju.MaxHealth:0}",
                 new GUIStyle(label) { fontSize = 17, alignment = TextAnchor.MiddleRight }, Color.white);

            // plate: dark glass, hairline rim, end clamps, corner brackets
            Fill(pl, new Color(HudNavy.r, HudNavy.g, HudNavy.b, 0.78f));
            var rim = new Color(accent.r, accent.g, accent.b, 0.5f);
            Fill(new Rect(pl.x, pl.y, pl.width, 1), rim); Fill(new Rect(pl.x, pl.yMax - 1, pl.width, 1), rim);
            Fill(new Rect(pl.x, pl.y, 1, pl.height), rim); Fill(new Rect(pl.xMax - 1, pl.y, 1, pl.height), rim);
            var brc = new Color(accent.r, accent.g, accent.b, 0.95f);
            Fill(new Rect(pl.x - 1, pl.y - 1, 18, 2), brc); Fill(new Rect(pl.x - 1, pl.y - 1, 2, pl.height + 2), brc);
            Fill(new Rect(pl.xMax - 17, pl.yMax - 1, 18, 2), brc); Fill(new Rect(pl.xMax - 1, pl.y - 1, 2, pl.height + 2), brc);
            var clamp = new Color(0.62f, 0.66f, 0.7f, 0.9f); // metal clamps outside the ends
            Fill(new Rect(pl.x - 6, pl.y + 4, 3, pl.height - 8), clamp);
            Fill(new Rect(pl.xMax + 3, pl.y + 4, 3, pl.height - 8), clamp);

            // cells
            const int N = 40;
            float cw = bar.width / N;
            Fill(bar, new Color(0.05f, 0.01f, 0.01f, 0.9f));
            var top = Color.Lerp(hot, Color.white, 0.38f);
            var low = new Color(hot.r * 0.62f, hot.g * 0.62f, hot.b * 0.62f, 1f);
            var ghostCol = new Color(1f, 0.86f, 0.62f, 0.8f);
            for (int i = 0; i < N; i++)
            {
                var c = new Rect(bar.x + i * cw + 1f, bar.y + 1f, cw - 2f, bar.height - 2f);
                float k = Mathf.Clamp01(v * N - i), g = Mathf.Clamp01(ghost * N - i);
                if (k <= 0f && g <= 0f) { Fill(c, new Color(hot.r, hot.g, hot.b, 0.1f)); continue; }
                if (g > k) Fill(new Rect(c.x + c.width * k, c.y, c.width * (g - k), c.height), ghostCol);
                if (k > 0f)
                {
                    var f = new Rect(c.x, c.y, c.width * k, c.height);
                    Fill(f, hot);
                    Fill(new Rect(f.x, f.y, f.width, 2), top);
                    Fill(new Rect(f.x, f.yMax - 3, f.width, 3), low);
                }
            }
            if (v > 0.001f && v < 0.999f)
                Fill(new Rect(bar.x + bar.width * v - 1f, bar.y - 2f, 2f, bar.height + 4f), new Color(1f, 0.93f, 0.88f, 0.95f)); // leading edge
            for (int q = 1; q < 4; q++)
                Fill(new Rect(bar.x + bar.width * q / 4f - 1f, bar.yMax + 1f, 2f, q == 2 ? 4f : 3f), new Color(1f, 1f, 1f, 0.5f));
        }

        // ------------------------------------------------------------------ BOOST ENERGY (bottom centre, slim)

        private void DrawBoostHud(float now, CowMeat.Player.PlayerRobotController robot)
        {
            var r = BoostHudRect;
            float max = Mathf.Max(1f, robot.maxBoost);
            float v = Mathf.Clamp(robot.Boost, 0f, max);
            float frac = v / max;
            bool locked = robot.BoostLocked;
            bool empty = v <= 0.5f || locked;
            if (Event.current.type == EventType.Repaint)
            {
                // regenerating = the gauge went up since the last frame (the robot's own regen rules decide when)
                bool regen = boostPrev >= 0f && v > boostPrev + 0.01f;
                boostRegenGlow = Mathf.MoveTowards(boostRegenGlow, regen ? 1f : 0f, Time.unscaledDeltaTime * (regen ? 6f : 2.5f));
                boostPrev = v;
                if (empty && !boostWasEmpty) boostEmptyAt = now;
                boostWasEmpty = empty;
            }

            // quiet in normal use; colour and emphasis only when it gets low
            bool warn = frac <= 0.25f;
            Color col = frac <= 0.10f ? new Color(1f, 0.22f, 0.16f)
                      : warn ? new Color(1f, 0.58f, 0.18f)
                      : Mint;
            if (warn && !empty) col = Color.Lerp(col, Color.white, 0.2f * (0.5f + 0.5f * Mathf.Sin(now * (frac <= 0.1f ? 14f : 8f))));
            HudFrame(r, warn ? col : new Color(Mint.r, Mint.g, Mint.b, 0.85f), warn ? 0.5f : 0.38f, 8f);

            var ls = new GUIStyle(tiny) { fontSize = 13, fontStyle = FontStyle.Bold };
            Text(new Rect(r.x + 12, r.y + 4, 160, 18), "BOOST ENERGY", ls, new Color(col.r, col.g, col.b, 0.85f));
            var ns = new GUIStyle(label) { fontSize = 16, alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold };
            Text(new Rect(r.xMax - 142, r.y + 3, 130, 20), $"{Mathf.CeilToInt(v)} / {max:0}", ns, warn ? col : Color.white);
            if (empty && (Mathf.Repeat(now - boostEmptyAt, 0.5f) < 0.3f || now - boostEmptyAt > 1.2f))
            {
                // short blink on emptying, then steady while it stays empty / overheated
                var es = new GUIStyle(label) { fontSize = 14, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                Text(new Rect(r.x, r.y + 3, r.width, 20), locked && v > 0.5f ? "BOOST OVERHEAT" : "BOOST EMPTY", es, new Color(1f, 0.3f, 0.22f));
            }

            // energy track: 36 blocks, drains from the right, refills from the left
            const int Segs = 36;
            var bar = new Rect(r.x + 12, r.y + 27, r.width - 24, 14);
            Fill(bar, new Color(0f, 0f, 0f, 0.45f));
            float segW = bar.width / Segs;
            float filled = frac * Segs;
            for (int i = 0; i < Segs; i++)
            {
                float k = Mathf.Clamp01(filled - i); // partial block at the edge
                var sr = new Rect(bar.x + i * segW + 1f, bar.y + 2, segW - 2f, bar.height - 4);
                if (k <= 0f) { Fill(sr, new Color(col.r, col.g, col.b, 0.07f)); continue; }
                Fill(new Rect(sr.x, sr.y, sr.width * k, sr.height), new Color(col.r, col.g, col.b, 0.5f + 0.45f * k));
                Fill(new Rect(sr.x, sr.y, sr.width * k, 1), new Color(1f, 1f, 1f, 0.3f * k)); // top highlight
            }
            // regen: a soft sweep over the filled part + the bright moving leading edge
            if (boostRegenGlow > 0.01f && frac > 0.001f)
            {
                float sx = bar.x + bar.width * frac * Mathf.Repeat(now * 0.9f, 1f);
                Fill(new Rect(sx - 18f, bar.y + 1, 36f, bar.height - 2), new Color(1f, 1f, 1f, 0.14f * boostRegenGlow));
                Fill(new Rect(bar.x + bar.width * frac - 2f, bar.y - 3, 2f, bar.height + 6), new Color(0.8f, 1f, 0.95f, 0.9f * boostRegenGlow));
            }
            // quarter ticks above, 25 % / 10 % marks below
            for (int q = 1; q < 4; q++) Fill(new Rect(bar.x + bar.width * q / 4f - 0.5f, bar.y - 3, 1, 3), new Color(col.r, col.g, col.b, 0.55f));
            Fill(new Rect(bar.x + bar.width * 0.25f - 0.5f, bar.yMax, 1, 4), new Color(1f, 0.58f, 0.18f, 0.75f));
            Fill(new Rect(bar.x + bar.width * 0.10f - 0.5f, bar.yMax, 1, 4), new Color(1f, 0.22f, 0.16f, 0.75f));
            // overheat: restart threshold marker (the gauge must refill to here before boosting again)
            if (locked) Fill(new Rect(bar.x + bar.width * robot.BoostRestart01 - 1f, bar.y - 4, 2, bar.height + 8), new Color(1f, 1f, 1f, 0.85f));
        }

        // ------------------------------------------------------------------ Q BOOST STRIKE (bottom left, mech arm)

        private static Texture2D qArmBody, qArmChannel;
        private const int ArmTexW = 512, ArmTexH = 128;
        /// <summary>Energy channel in the (unmirrored) arm drawing, px: knuckles .. elbow core, and its half height.</summary>
        private const float ArmChLeft = 50f, ArmChRight = 405f, ArmChHalf = 12f;
        /// <summary>Revision21: the texture is mirrored - in the drawn image the channel runs from the elbow core (left) to the fist (right).</summary>
        private const float ArmChStart = ArmTexW - ArmChRight, ArmChEnd = ArmTexW - ArmChLeft;

        /// <summary>
        /// Revision21 Q HUD: the mechanical arm lies along the bottom-left with the fist pointing RIGHT (towards the screen
        /// centre, R20 mirrored) and the elbow joint at the bracket. Readiness is a thick energy channel inside the forearm
        /// that fills from the elbow core to the fist (left -> right), with a bright charging front; the % (READY when Q can
        /// be used) and the state (RECHARGING / IGNITION / BOOSTING / LOW BOOST) sit right next to the fist as one readout.
        /// Solid dark armour with firm outlines instead of a faint hologram. Values come from the robot as before
        /// (QCharge01, QIgnition01, QReady / QLowBoost) - the Q logic is untouched.
        /// </summary>
        private void DrawQHud(float now, CowMeat.Player.PlayerRobotController robot)
        {
            var r = QHudRect;
            bool ignite = robot.IsQIgniting;
            bool boosting = robot.IsBoostPunching && !ignite;
            bool busy = robot.BoostPunchActive;                 // ignition / thrust / strike / recovery
            bool cooling = !busy && robot.BoostPunchCooldownLeft > 0f;
            bool ready = robot.QReady && !InputBlocked;
            bool lowBoost = !busy && !cooling && robot.QLowBoost;
            float fill = Mathf.Clamp01(ignite ? robot.QIgnition01 : robot.QCharge01);
            if (Event.current.type == EventType.Repaint)
            {
                if (ready && !qWasReady) qReadySince = now;
                qWasReady = ready;
            }
            float readyPulse = ready ? 0.5f + 0.5f * Mathf.Sin(now * 4f) : 0f;
            float freshReady = ready ? Mathf.Clamp01(1f - (now - qReadySince) / 0.6f) : 0f;
            var orange = new Color(1f, 0.58f, 0.18f);
            Color accent = lowBoost ? orange : Mint;

            // backing: dark at the bracket, fading out to the right (no closed box)
            for (int i = 0; i < 12; i++)
                Fill(new Rect(r.x + r.width * i / 12f, r.y, r.width / 12f + 0.5f, r.height), new Color(HudNavy.r, HudNavy.g, HudNavy.b, 0.42f * (1f - Mathf.Pow(i / 12f, 1.8f))));
            Bracket(r, false, new Color(accent.r, accent.g, accent.b, ready ? 0.85f + 0.15f * readyPulse : 0.75f), 46f, r.width * 0.6f);

            // caption: [Q] BOOST STRIKE
            var kb = new Rect(r.x + 14, r.y + 7, 22, 22);
            Fill(kb, new Color(accent.r, accent.g, accent.b, ready ? 0.95f : 0.6f));
            Fill(new Rect(kb.x + 2, kb.y + 2, kb.width - 4, kb.height - 4), new Color(HudNavy.r, HudNavy.g, HudNavy.b, 0.96f));
            Text(kb, "Q", new GUIStyle(label) { fontSize = 15, alignment = TextAnchor.MiddleCenter }, Color.white);
            Text(new Rect(kb.xMax + 9, r.y + 7, 220, 22), "BOOST STRIKE", new GUIStyle(label) { fontSize = 16, alignment = TextAnchor.MiddleLeft }, Color.Lerp(Mint, Color.white, 0.2f));

            // the arm
            int armW = DevPx(320f), armH = DevPx(80f);
            if (!qArmBody || qArmBody.width != armW || qArmBody.height != armH) MakeArmTextures(armW, armH); // R21b: 1:1 pixels
            var ar = PixelRect(r.x + 12, r.y + 36, armW, armH);
            if (ready)
            {
                if (!titleGlow) titleGlow = MakeRadial(96);
                var o0 = GUI.color;
                GUI.color = new Color(Mint.r, Mint.g, Mint.b, 0.07f + 0.05f * readyPulse + 0.22f * freshReady); // R21b: softer bloom behind the arm
                GUI.DrawTexture(new Rect(ar.x - 20, ar.y - 16, ar.width + 40, ar.height + 32), titleGlow);
                GUI.color = o0;
            }
            var o = GUI.color;
            GUI.color = lowBoost ? new Color(1f, 0.82f, 0.66f, 1f) : Color.white;
            GUI.DrawTexture(ar, qArmBody);
            // energy: elbow core (left) -> fist (right)
            float u1 = fill >= 0.999f ? 1f : (ArmChStart + fill * (ArmChEnd - ArmChStart)) / ArmTexW;
            Color ec = ignite ? Color.Lerp(Mint, Color.white, 0.55f + 0.45f * Mathf.Sin(now * 22f))
                     : lowBoost ? orange
                     : ready ? Color.Lerp(Mint, Color.white, 0.15f + 0.25f * readyPulse + 0.55f * freshReady)
                     : new Color(0.3f, 0.95f, 0.8f, 1f);
            GUI.color = ec;
            if (fill > 0.001f)
            {
                float u0 = fill >= 0.999f ? 0f : (ArmChStart - 20f) / ArmTexW; // the elbow core lights as soon as it charges
                GUI.DrawTextureWithTexCoords(new Rect(ar.x + ar.width * u0, ar.y, ar.width * (u1 - u0), ar.height), qArmChannel, new Rect(u0, 0f, u1 - u0, 1f));
            }
            GUI.color = o;
            float cyc = ar.y + ar.height * 0.5f, chH = ar.height * (ArmChHalf * 2f) / ArmTexH;
            if (!ready && fill > 0.005f && fill < 0.999f)
            {
                float ex = ar.x + ar.width * u1;
                Fill(new Rect(ex - 2f, cyc - chH * 0.5f - 3f, 3f, chH + 6f), new Color(0.92f, 1f, 0.97f, 1f)); // the charging front
            }
            if (ready)
            {
                // a highlight runs down the arm into the fist every 1.6 s
                float t = Mathf.Repeat(now / 1.6f, 1f);
                if (t < 0.45f)
                {
                    float sx = ar.x + ar.width * Mathf.Lerp(ArmChStart, ArmChEnd, t / 0.45f) / ArmTexW;
                    Fill(new Rect(sx - 12f, cyc - chH * 0.25f, 24f, chH * 0.5f), new Color(1f, 1f, 1f, 0.6f * (1f - t / 0.45f)));
                }
            }
            // scale under the arm: 0 % at the elbow, 100 % at the fist
            for (int i = 0; i <= 4; i++)
            {
                float tx = ar.x + ar.width * Mathf.Lerp(ArmChStart, ArmChEnd, i / 4f) / ArmTexW;
                bool reached = fill >= i / 4f - 0.001f;
                Fill(new Rect(tx - 1f, ar.yMax + 2f, 2f, i % 2 == 0 ? 7f : 4f), new Color(accent.r, accent.g, accent.b, reached ? 0.85f : 0.3f));
            }

            // readout next to the fist: big % (READY when Q can go) + the state under it
            var rd = new Rect(ar.xMax + 8f, r.y + 34f, r.xMax - 8f - (ar.xMax + 8f), 84f);
            string state; Color sc;
            if (ignite) { state = "IGNITION"; sc = Color.Lerp(Mint, Color.white, 0.5f + 0.5f * Mathf.Sin(now * 20f)); }
            else if (boosting) { state = "BOOSTING"; sc = new Color(0.8f, 1f, 0.96f); }
            else if (busy) { state = "STRIKE"; sc = Color.white; }
            else if (cooling) { state = $"RECHARGING {robot.BoostPunchCooldownLeft:0.0}s"; sc = new Color(0.86f, 0.95f, 0.95f); }
            else if (lowBoost) { state = "LOW BOOST"; sc = new Color(orange.r, orange.g, orange.b, Mathf.Repeat(now * 2f, 1f) < 0.7f ? 1f : 0.6f); }
            else if (ready) { state = "BOOST STRIKE ARMED"; sc = new Color(Mint.r, Mint.g, Mint.b, 0.9f); }
            else { state = "STANDBY"; sc = new Color(1f, 1f, 1f, 0.6f); }
            var big = new GUIStyle(label) { fontSize = ready ? 30 : 34, alignment = TextAnchor.MiddleLeft };
            Text(new Rect(rd.x, rd.y, rd.width, 44f), ready ? "READY" : Mathf.FloorToInt(fill * 100f + 0.0001f) + "%", big,
                 ready ? Color.Lerp(Mint, Color.white, 0.35f + 0.3f * readyPulse + 0.35f * freshReady) : lowBoost ? orange : Color.white);
            Text(new Rect(rd.x, rd.y + 46f, rd.width + 20f, 20f), state, new GUIStyle(label) { fontSize = 14, alignment = TextAnchor.MiddleLeft }, sc);
        }

        /// <summary>
        /// Revision20 open bracket frame: a 3 px vertical bar on one side with a short top arm and a long bottom arm
        /// (right side = ']' for the missile rack, left side = '[' for the Q arm), small end caps on the free ends.
        /// </summary>
        private void Bracket(Rect r, bool rightSide, Color c, float topArm, float bottomArm, float thick = 3f)
        {
            float x = rightSide ? r.xMax - thick : r.x;
            Fill(new Rect(x, r.y, thick, r.height), c);
            float tx = rightSide ? r.xMax - topArm : r.x, bx = rightSide ? r.xMax - bottomArm : r.x;
            Fill(new Rect(tx, r.y, topArm, thick), c);
            Fill(new Rect(bx, r.yMax - thick, bottomArm, thick), c);
            var cap = new Color(c.r, c.g, c.b, c.a * 0.8f);
            float tEnd = rightSide ? tx : tx + topArm - thick, bEnd = rightSide ? bx : bx + bottomArm - thick;
            Fill(new Rect(tEnd, r.y + thick, thick, 5f), cap);
            Fill(new Rect(bEnd, r.yMax - thick - 5f, thick, 5f), cap);
            // inner hairline a few px in, for depth
            var hl = new Color(c.r, c.g, c.b, c.a * 0.25f);
            Fill(new Rect(rightSide ? x - 5f : x + thick + 4f, r.y + 10f, 1f, r.height - 20f), hl);
        }

        /// <summary>
        /// Revision20 Q arm (made once, 512x128, drawn at 4:1): the titan's forearm lying horizontally, fist to the LEFT -
        /// curled finger fronts with grooves, four armoured knuckle blocks, back-of-hand plate with the thumb along its
        /// lower edge, piston-ringed wrist, two chamfered forearm plates (wider towards the elbow) with seams and vent
        /// slits, a hydraulic rod under the forearm, the elbow joint with its bolt ring and a stub of the upper arm that
        /// fades out to the right. Along the centre runs the recessed energy channel with junction nodes (hand core,
        /// plate joints, elbow core). qArmBody = the arm (mint hologram, dark recessed channel); qArmChannel = the same
        /// channel as a white mask that the HUD tints and clips to show the charge.
        /// </summary>
        private static void MakeArmTextures(int Wd, int Ht)
        {
            // Revision21b: rasterised at the on-screen size (the 512x128 design grid is sampled per screen pixel) instead
            // of a 512x128 texture shrunk to 320x80 by the GPU - outlines and the channel edge stay hard
            if (qArmBody) Object.Destroy(qArmBody);
            if (qArmChannel) Object.Destroy(qArmChannel);
            float ku = ArmTexW / (float)Wd, kvy = ArmTexH / (float)Ht;
            var body = new Color32[Wd * Ht];
            var chan = new Color32[Wd * Ht];
            var mint = new Color(0.35f, 1f, 0.82f);
            var hot = new Color(0.85f, 1f, 0.97f);
            var groove = new Color(0.01f, 0.05f, 0.05f);
            var solid = new Color(0.035f, 0.16f, 0.15f); // R21: a solid dark body, not a faint hologram
            float[] kv = { -33f, -11f, 11f, 33f };
            float[] nodes = { 99f, 256f, 405f };
            for (int j = 0; j < Ht; j++)
                for (int i = 0; i < Wd; i++)
                {
                    // texture rows start at the bottom: v > 0 is DOWN on screen (thumb on top, hydraulic rod underneath)
                    float u = (i + 0.5f) * ku, v = ArmTexH * 0.5f - (j + 0.5f) * kvy;
                    // the fist is the biggest mass: four stacked curled fingers (rounded fronts), a knuckle block per finger
                    float curl = 1e9f, knuck = 1e9f, kDetail = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        float fg = GBox(u, v, 29f, kv[k], 21f, 10f, 8.5f);
                        curl = Mathf.Min(curl, fg);
                        float kb = GChamf(u, v, 61f, kv[k], 10f, 10.5f, 4f);
                        knuck = Mathf.Min(knuck, kb);
                        kDetail = Mathf.Max(kDetail, Mathf.Max(GLine(kb, 2.2f), GLine(fg, 2f)));
                    }
                    float hand = GChamf(u, v, 99f, 0f, 30f, 50f, 15f);
                    float thumb = GChamf(u, v, 70f, -52f, 27f, 9.5f, 7f);
                    float wrist = GBox(u, v, 143f, 0f, 14f, 27f, 6f);
                    float p1 = GChamf(u, v, 206f, 0f, 49f, 35f, 13f);
                    float p2 = GChamf(u, v, 312f, 0f, 55f, 41f, 15f);
                    float rod = GBox(u, v, 335f, 48f, 55f, 4f, 3.5f);
                    float elbow = GCirc(u, v, 405f, 0f, 34f), bolt = GCirc(u, v, 405f, 0f, 16f);
                    float upper = GChamf(u, v, 478f, 0f, 46f, 30f, 10f);
                    float shape = Mathf.Min(Mathf.Min(Mathf.Min(curl, knuck), Mathf.Min(hand, thumb)),
                                  Mathf.Min(Mathf.Min(Mathf.Min(wrist, p1), Mathf.Min(p2, rod)), Mathf.Min(elbow, upper)));
                    // energy channel: slot from the knuckles to the elbow core, with round junction nodes
                    // R21: twice as thick (24 px of 128) so the charge reads at a glance
                    float ch = GBox(u, v, (ArmChLeft + ArmChRight) * 0.5f, 0f, (ArmChRight - ArmChLeft) * 0.5f, ArmChHalf, ArmChHalf);
                    for (int n = 0; n < nodes.Length; n++) ch = Mathf.Min(ch, GCirc(u, v, nodes[n], 0f, n == 2 ? 18f : 15f));

                    bool inside = shape < 0f;
                    float detail = 0f;
                    if (shape < -0.6f)
                    {
                        detail = Mathf.Max(detail, kDetail);
                        detail = Mathf.Max(detail, GLine(hand, 2.2f)); detail = Mathf.Max(detail, GLine(thumb, 2.2f));
                        detail = Mathf.Max(detail, GLine(curl, 2.2f)); detail = Mathf.Max(detail, GLine(wrist, 2.2f));
                        detail = Mathf.Max(detail, GLine(p1, 2.2f)); detail = Mathf.Max(detail, GLine(p2, 2.2f));
                        detail = Mathf.Max(detail, GLine(elbow, 2.2f)); detail = Mathf.Max(detail, GLine(upper, 2.2f));
                    }
                    detail = Mathf.Max(detail, GLine(bolt, 2.4f));
                    if (curl < -2f) detail = Mathf.Max(detail, Mathf.Clamp01(1.8f - Mathf.Abs(u - 27f)) * 0.8f); // finger joints
                    if (wrist < -1f) for (int g = 0; g < 3; g++) detail = Mathf.Max(detail, Mathf.Clamp01(2f - Mathf.Abs(u - (132f + 8f * g)))); // piston rings
                    if (p1 < -2f || p2 < -2f) for (int s = -1; s <= 1; s += 2) detail = Mathf.Max(detail, Mathf.Clamp01(1.8f - Mathf.Abs(v - 23f * s)) * 0.7f); // plate seams
                    if (p2 < -3f && v < -28f) for (int g = 0; g < 4; g++) detail = Mathf.Max(detail, Mathf.Clamp01(2f - Mathf.Abs(u - (288f + 12f * g) + 0.4f * (v + 28f)))); // vent slits
                    if (rod < -0.5f) detail = Mathf.Max(detail, Mathf.Clamp01(1.6f - Mathf.Abs(u - 300f)));

                    // R21: solid dark armour with bright, firm outlines (less glow / transparency = a sharper silhouette)
                    float edge = GLine(shape, 3.6f);
                    float glow = shape > 0f ? Mathf.Pow(Mathf.Clamp01(1f - shape / 7f), 2f) : 0f;
                    float lines = Mathf.Clamp01(detail * 0.9f + edge);
                    var lineCol = Color.Lerp(mint, hot, Mathf.Clamp01(edge * 0.35f));
                    var plate = (knuck < 0f || elbow < 0f) ? solid * 1.35f : solid;
                    var c = inside ? Color.Lerp(plate, lineCol, lines) : lineCol;
                    float a = inside ? Mathf.Max(0.8f, lines) : Mathf.Max(edge, glow * 0.1f); // R21b: less halo outside the outline
                    // the recessed channel: dark slot with a thin bright rim
                    if (ch < 1.5f && inside)
                    {
                        float inner = Mathf.Clamp01(-ch + 0.5f);
                        c = Color.Lerp(c, groove, inner);
                        a = Mathf.Lerp(a, 0.85f, inner);
                        float rim = GLine(ch, 1.4f);
                        c = Color.Lerp(c, mint, rim * 0.8f); a = Mathf.Max(a, rim * 0.9f);
                    }
                    // the upper-arm stub fades out to the right (the arm continues off the HUD)
                    float fade = Mathf.Clamp01((ArmTexW - u) / 46f);
                    if (u > 440f) a *= fade;
                    c.a = Mathf.Clamp01(a);
                    // R21: mirrored - the fist points RIGHT (towards the screen centre), the elbow sits at the left
                    int mi = j * Wd + (Wd - 1 - i);
                    body[mi] = c;

                    // channel mask: solid with a hard (1 px anti-aliased) edge and a slightly brighter core line
                    float m = Mathf.Clamp01(0.5f - ch / ku);
                    float core = Mathf.Clamp01(1f - Mathf.Abs(v) / ArmChHalf);
                    chan[mi] = new Color(1f, 1f, 1f, m * (0.86f + 0.14f * core));
                }
            qArmBody = new Texture2D(Wd, Ht, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave, name = "HudQArm" };
            qArmBody.SetPixels32(body);
            qArmBody.Apply(false, true);
            qArmChannel = new Texture2D(Wd, Ht, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave, name = "HudQArmChannel" };
            qArmChannel.SetPixels32(chan);
            qArmChannel.Apply(false, true);
        }

        /// <summary>Status line above the BOOST bar (grabbed / knocked back / charge punch / missile aim).</summary>
        private void DrawStatusLine(CowMeat.Player.PlayerRobotController robot)
        {
            string status = robot.IsGrabbed ? "GRABBED!" : robot.IsKnockedBack ? "KNOCKED BACK" : robot.IsCharging ? $"CHARGE  {Mathf.RoundToInt(robot.ChargeLevel01 * 100f)}%"
                          : robot.IsMissileAiming ? (robot.rapidMissiles ? RapidAimStatus(robot) : MissileAimStatus(robot)) : null;
            if (status == null) return;
            var st = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter, fontSize = 18 };
            Text(StatusLineRect, status, st, robot.IsGrabbed || robot.IsKnockedBack ? Red : Cyan);
        }

        private static float GLine(float d, float w) => Mathf.Clamp01(w - Mathf.Abs(d));
        private static float GCirc(float u, float v, float cu, float cv, float r) => Mathf.Sqrt((u - cu) * (u - cu) + (v - cv) * (v - cv)) - r;

        private static float GBox(float u, float v, float cu, float cv, float hu, float hv, float r)
        {
            float qu = Mathf.Abs(u - cu) - hu + r, qv = Mathf.Abs(v - cv) - hv + r;
            float ou = Mathf.Max(qu, 0f), ov = Mathf.Max(qv, 0f);
            return Mathf.Sqrt(ou * ou + ov * ov) + Mathf.Min(Mathf.Max(qu, qv), 0f) - r;
        }

        /// <summary>Box with chamfered corners (armour-plate outline).</summary>
        private static float GChamf(float u, float v, float cu, float cv, float hu, float hv, float c)
        {
            float b = GBox(u, v, cu, cv, hu, hv, 0f);
            float d = (Mathf.Abs(u - cu) + Mathf.Abs(v - cv) - (hu + hv - c)) / 1.41421356f;
            return Mathf.Max(b, d);
        }
    }
}
