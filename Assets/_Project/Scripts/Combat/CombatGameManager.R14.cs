using System.Collections.Generic;
using CowMeat.Kaiju;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision14 HUD additions on top of the existing battle HUD (nothing else is redrawn):
    ///  - Context hints, bottom-left above the robot panel (never over the kaiju / reticle), one at a time, each shown
    ///    once per play session (Restart does not repeat them), skipped if the player already used that feature,
    ///    never during the title / entrance / cinematics / results. OFF in the pause menu (saved).
    ///  - Phase 2: a red frame around the kaiju HP bar + a small RAMPAGE tag; on entry the bar jolts and a large
    ///    "PHASE 2 - RAMPAGE" banner shows for ~2.5 s.
    ///  - Cannon: a small status after the robot panel title (CANNON CHARGING / READY) and a bigger cannon hit marker.
    ///  - Music dips on big building collapses (counted by the city tracker).
    /// </summary>
    public partial class CombatGameManager
    {
        [Header("Revision14 HUD")]
        [Tooltip("Context control hints in the battle (the player can also turn them off in the pause menu).")]
        public bool hintsEnabled = true;
        [Tooltip("Seconds a hint stays up (the basic controls hint).")]
        public float hintTime = 5f;

        private const string HintsPref = "LastTitan.HintsOff";
        /// <summary>Hints already shown (or made pointless because the player used the feature) in this play session.</summary>
        private static readonly HashSet<string> HintsDone = new HashSet<string>();
        /// <summary>Hints actually displayed this session (follow-ups only come after their lead-in was seen).</summary>
        private static readonly HashSet<string> HintsShown = new HashSet<string>();
        private string hintId, hintTitle;
        private string[] hintLines;
        private float hintStart = -99f, hintUntil = -99f;
        private float playingSince = -1f;
        private bool hintsOff;

        private float rampageTime = -99f;
        private float cannonHitTime = -9f, cannonWeakTime = -9f;
        private int lastCollapsedCount = -1;
        private bool sawBeamCharge;

        /// <summary>Hints may show (setting on, fighting, no cinematic / menu).</summary>
        private bool HintsAllowed => !hintsOff && hintsEnabled && phase == Phase.Playing && State == Result.Fighting
                                     && !DefeatCinematic.Running && !VictoryCinematic.Running;

        private void InitR14()
        {
            hintsOff = PlayerPrefs.GetInt(HintsPref, 0) == 1;
            KaijuController.EnrageStarted -= OnKaijuEnraged;
            KaijuController.EnrageStarted += OnKaijuEnraged;
        }

        private void OnDestroyR14() => KaijuController.EnrageStarted -= OnKaijuEnraged;

        /// <summary>A cannon shell hit the kaiju (bigger marker than a minigun round).</summary>
        public static void ReportCannonHit(bool weak)
        {
            var g = current;
            if (!g) return;
            g.cannonHitTime = Time.unscaledTime;
            if (weak) g.cannonWeakTime = Time.unscaledTime;
        }

        private void OnKaijuEnraged(KaijuController k)
        {
            rampageTime = Time.unscaledTime;
            // the kaiju takes the stage for a moment: the view leans toward it, the music dips under the roar
            CowMeat.Player.ThirdPersonCamera.Attention(k.transform, 2.4f);
            BgmDirector.Duck(0.5f, 1.4f);
            CombatFX.PlayUI(CombatFX.Sfx.Alarm, 0.7f, 0.8f);
        }

        // ------------------------------------------------------------------ per frame (Update)

        private void UpdateR14()
        {
            var robot = CowMeat.Player.PlayerRobotController.Instance;
            bool fighting = phase == Phase.Playing && State == Result.Fighting;
            if (fighting && playingSince < 0f) playingSince = Time.unscaledTime;
            if (!fighting) { if (Time.unscaledTime > hintUntil) hintId = null; }

            // big collapses: the music dips under the crash (once per new collapsed building)
            if (city)
            {
                int c = city.CollapsedCount;
                if (lastCollapsedCount >= 0 && c > lastCollapsedCount) BgmDirector.Duck(0.6f, 0.15f);
                lastCollapsedCount = c;
            }

            if (!robot || !fighting) return;

            // features the player already used never get a hint
            if (robot.IsBoostPunching || robot.IsQIgniting) MarkUsed("q_hold");
            if (robot.IsMissileAiming) MarkUsed("f_aim");

            // follow-up hints: the moment the player does the step (replaces whatever hint is up), once each
            if (HintsShown.Contains("q_hold") && Want("q_keep") && (robot.IsQIgniting || robot.IsUppercutHolding))
                Show("q_keep", "BOOSTER BREAK-THROUGH", 3.2f, "KEEP HOLDING Q  -  BREAK THROUGH", "REACH THE KAIJU: THE FIST STRIKES ON CONTACT");
            if (hintId == "q_keep" && !robot.BoostPunchActive) EndHint();
            if (robot.IsMissileAiming && robot.RapidTarget != null && Want("f_locked"))
                Show("f_locked", "MISSILES", 2f, "LOCKED  -  MISSILES LAUNCHING");
            if ((hintId == "f_aim" || hintId == "f_locked") && !robot.IsMissileAiming) EndHint();

            if (Time.unscaledTime < hintUntil) return; // one hint at a time
            hintId = null;
            if (!HintsAllowed) return;
            float t = Time.unscaledTime - playingSince;

            // 1) basic controls at the start of the first battle
            if (Want("basic"))
            {
                Show("basic", "CONTROLS", hintTime, "WASD  -  MOVE", "SHIFT  -  BOOST", "SPACE  -  JUMP / HOVER", "RMB  -  MINIGUN + CANNON");
                return;
            }
            // 2) Q the first time it can be used (after the basics, when nothing is going on)
            bool canQ = !robot.IsKnockedBack && !robot.IsGrabbed && !robot.IsDead && robot.BoostPunchCooldownLeft <= 0f
                        && !robot.BoostLocked && robot.Boost >= robot.boostPunchCost && !robot.BoostPunchActive;
            if (t > hintTime + 3f && canQ && Want("q_hold"))
            {
                Show("q_hold", "BOOST STRIKE", 6f, "HOLD Q  -  IGNITE BOOST");
                return;
            }
            // 3) missiles, once Q has been introduced
            if (t > hintTime + 12f && robot.MissileAmmo > 0 && Want("f_hint"))
            {
                Show("f_hint", "MISSILES", 5f, "HOLD F  -  AIM AT DIAMOND MARKERS");
                MarkUsed("f_hint");
            }
        }

        private void LateHintsFromMissileAim(CowMeat.Player.PlayerRobotController robot)
        {
            // first time in aim mode: explain the markers (shown even if the F hint came before)
            if (robot.IsMissileAiming && hintId != "f_aim" && hintId != "f_locked" && Want("f_aim_inside") && HintsAllowed)
            {
                Show("f_aim", "MISSILES", 4f, "AIM AT DIAMOND MARKERS");
                MarkUsed("f_aim_inside");
            }
        }

        private bool Want(string id) => !HintsDone.Contains(id);
        private void MarkUsed(string id) => HintsDone.Add(id);

        private void Show(string id, string title, float seconds, params string[] lines)
        {
            if (!HintsAllowed) return;
            hintId = id;
            hintTitle = title;
            hintLines = lines;
            hintStart = Time.unscaledTime;
            hintUntil = Time.unscaledTime + seconds;
            HintsDone.Add(id);
            HintsShown.Add(id);
        }

        private void EndHint() => hintUntil = Mathf.Min(hintUntil, Time.unscaledTime + 0.4f);

        /// <summary>Beam telegraph / cover hints (called from PollKaiju's state edges and per frame).</summary>
        private void BeamHints()
        {
            if (!kaijuCtrl || !HintsAllowed) return;
            if (kaijuCtrl.State == KaijuState.BeamFire && kaijuCtrl.BeamOnCover && Want("cover"))
            {
                // the beam is chewing through the building the robot hides behind
                warnText = "COVER BREAKING  -  BOOST AWAY";
                warnTime = Time.unscaledTime;
                MarkUsed("cover");
            }
        }

        // ------------------------------------------------------------------ drawing (end of DrawHud)

        private void DrawR14(float now, CowMeat.Player.PlayerRobotController robot)
        {
            // ---- kaiju bar: phase 2 frame + RAMPAGE tag, entry jolt + banner (R21b: around the new bar plate)
            var kr = KaijuBarPlate;
            var k = kaijuCtrl;
            if (kaiju && k && k.IsEnraged)
            {
                float age = now - rampageTime;
                float entry = Mathf.Clamp01(1f - age / 2.5f);
                float pulse = entry > 0f ? 0.6f + 0.4f * Mathf.Sin(now * 14f) : 0.75f + 0.25f * Mathf.Sin(now * 3f);
                float jolt = age < 0.5f ? Mathf.Sin(age * 70f) * 6f * (1f - age / 0.5f) : 0f;
                var fr = new Rect(kr.x - 3 + jolt, kr.y - 3, kr.width + 6, kr.height + 6);
                var red = new Color(1f, 0.15f, 0.08f, pulse);
                float th = entry > 0f ? 3f : 2f;
                Fill(new Rect(fr.x, fr.y, fr.width, th), red); Fill(new Rect(fr.x, fr.yMax - th, fr.width, th), red);
                Fill(new Rect(fr.x, fr.y, th, fr.height), red); Fill(new Rect(fr.xMax - th, fr.y, th, fr.height), red);
                // RAMPAGE: a solid red tag right after the KAIJU caption
                var tg = new Rect(kr.x + 96, KaijuBarHeaderY + 1, 92, 20);
                Fill(tg, new Color(0.55f, 0.03f, 0.02f, 0.85f));
                Fill(new Rect(tg.x, tg.y, 3, tg.height), new Color(1f, 0.3f, 0.2f, pulse));
                var ts = new GUIStyle(tiny) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 14 };
                Text(new Rect(tg.x + 3, tg.y, tg.width - 3, tg.height), "RAMPAGE", ts, new Color(1f, 0.85f, 0.8f, 0.8f + 0.2f * Mathf.Sin(now * 4f)));
                if (age < 2.5f && phase == Phase.Playing && State == Result.Fighting)
                {
                    float a = Mathf.Clamp01(age / 0.15f) * Mathf.Clamp01((2.5f - age) / 0.5f);
                    float pop = 1f + 0.35f * Mathf.Clamp01(1f - age / 0.25f);
                    var bs = new GUIStyle(mid) { fontSize = Mathf.RoundToInt(40 * pop), fontStyle = FontStyle.Bold };
                    var br = new Rect(0, 74, W, 56);
                    Fill(new Rect(W * 0.5f - 330f, br.y + 4, 660, 48), new Color(0.3f, 0.02f, 0.02f, 0.55f * a));
                    Fill(new Rect(W * 0.5f - 330f, br.y + 4, 660, 2), new Color(1f, 0.2f, 0.1f, a));
                    Fill(new Rect(W * 0.5f - 330f, br.y + 50, 660, 2), new Color(1f, 0.2f, 0.1f, a));
                    Text(br, "PHASE 2  -  RAMPAGE", bs, new Color(1f, 0.35f, 0.25f, a));
                }
            }

            bool fighting = phase == Phase.Playing && State == Result.Fighting;
            if (!fighting || !robot) return;

            // ---- cannon hit marker (bigger than the minigun ticks, ring + four long ticks)
            float cg = now - cannonHitTime;
            if (cg < 0.35f)
            {
                float cx = W * 0.5f, cy = H * 0.5f;
                bool weak = now - cannonWeakTime < 0.35f;
                float a = cg < 0.2f ? 1f : 1f - (cg - 0.2f) / 0.15f;
                float pop = 1f + 0.5f * Mathf.Clamp01(1f - cg / 0.1f);
                var c = weak ? new Color(1f, 0.5f, 0.1f, a) : new Color(1f, 0.85f, 0.45f, a);
                DiagTick(cx, cy, 14f * pop, 34f * pop, 1, 1, c); DiagTick(cx, cy, 14f * pop, 34f * pop, -1, 1, c);
                DiagTick(cx, cy, 14f * pop, 34f * pop, 1, -1, c); DiagTick(cx, cy, 14f * pop, 34f * pop, -1, -1, c);
                var st = new GUIStyle(tiny) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                Text(new Rect(cx - 100, cy + 38, 200, 18), weak ? "CANNON  WEAK HIT" : "CANNON HIT", st, c);
            }

            // ---- cannon status: small, right side of the titan panel header (Revision17)
            var cannon = robot.GetComponent<CowMeat.Player.RobotLinkedCannon>();
            var bl = titanHeaderRect;
            if (cannon && cannon.Mounted && bl.width > 1f)
            {
                string cs; Color cc;
                string side = cannon.BarrelCount > 1 ? (cannon.LastSide < 0 ? "  R" : "  L") : ""; // the arm due next
                if (!cannon.Firing) { cs = "CANNON x2"; cc = new Color(1f, 1f, 1f, 0.45f); }
                else if (cannon.AboutToFire) { cs = "CANNON  READY" + side; cc = new Color(1f, 0.8f, 0.35f, 0.75f + 0.25f * Mathf.Sin(now * 30f)); }
                else
                {
                    int bars = Mathf.Clamp(Mathf.FloorToInt(cannon.Charge01 * 5f), 0, 5);
                    cs = "CANNON  " + new string('|', bars) + new string('.', 5 - bars) + side;
                    cc = new Color(1f, 0.85f, 0.5f, 0.85f);
                }
                Text(bl, cs, new GUIStyle(tiny) { fontSize = 12, alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold }, cc);
            }

            // ---- context hint: right of the Q HUD, above the BOOST row (Revision16 layout)
            LateHintsFromMissileAim(robot);
            BeamHints();
            if (hintId != null && now < hintUntil && hintLines != null && !hintsOff)
            {
                float a = Mathf.Clamp01((now - hintStart) / 0.25f) * Mathf.Clamp01((hintUntil - now) / 0.5f);
                float lineH = 22f;
                float h = 30f + hintLines.Length * lineH + 8f;
                var hr = new Rect(HintX, HintBottom - h, 380, h);
                Fill(hr, new Color(0.02f, 0.06f, 0.09f, 0.62f * a));
                Fill(new Rect(hr.x, hr.y, 3, hr.height), new Color(Cyan.r, Cyan.g, Cyan.b, 0.9f * a));
                Text(new Rect(hr.x + 14, hr.y + 6, hr.width - 20, 18), hintTitle, tiny, new Color(Cyan.r, Cyan.g, Cyan.b, 0.9f * a));
                var ls = new GUIStyle(small) { fontStyle = FontStyle.Bold };
                for (int i = 0; i < hintLines.Length; i++)
                    Text(new Rect(hr.x + 14, hr.y + 28 + i * lineH, hr.width - 20, lineH), hintLines[i], ls, new Color(1f, 1f, 1f, 0.92f * a));
            }
        }

        /// <summary>Pause-menu toggle (saved between sessions).</summary>
        private void DrawHintToggle(Rect r)
        {
            if (CrispButton(r, hintsOff ? "HINTS:  OFF" : "HINTS:  ON", button))
            {
                hintsOff = !hintsOff;
                PlayerPrefs.SetInt(HintsPref, hintsOff ? 1 : 0);
                PlayerPrefs.Save();
                if (hintsOff) hintUntil = -99f;
            }
        }
    }
}
