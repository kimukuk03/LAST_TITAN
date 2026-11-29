using System.Collections;
using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Lab
{
    /// <summary>
    /// Revision18 VFXLab sound test (right-hand panel). Everything plays through the game's own pipeline (CombatFX voices
    /// with their priorities / rate limits / 3D curves, BgmDirector crossfades), 60 m in front of the camera, so what is
    /// heard here is what the battle plays.
    ///   A/B: SFX recorded bank <-> Revision13 synthesized set; BGM metal tracks <-> synthesized backup (restarts the track)
    ///   SFX / BGM volume, preview pitch
    ///   one-button sequences per event (cannon = tell, blast, tail, casing, impact; boost = ignition, engine, cut-off ...)
    ///   battle <-> enraged music switch
    /// The lab's own EFFECTS buttons still fire the real attacks (with their in-game sounds).
    /// </summary>
    public class SoundTestPanel : MonoBehaviour
    {
        private GUIStyle box, btn, lbl, small;
        private float previewPitch = 1f;
        private string last = "-";
        private AudioSource loopSrc;

        private Vector3 At => Camera.main ? Camera.main.transform.position + Camera.main.transform.forward * 60f : Vector3.zero;

        private void Play(CombatFX.Sfx s, float vol = 1f, float pitch = 1f) => CombatFX.Play(s, At, vol, pitch * previewPitch);

        private IEnumerator Seq(params object[] steps)
        {
            // steps: Sfx, volume, pitch, delay-after (unscaled)
            for (int i = 0; i + 3 < steps.Length; i += 4)
            {
                Play((CombatFX.Sfx)steps[i], (float)steps[i + 1], (float)steps[i + 2]);
                float d = (float)steps[i + 3];
                if (d > 0f) yield return new WaitForSecondsRealtime(d);
            }
        }

        /// <summary>A looping key (boost engine / beam) held for <paramref name="hold"/> s, optional pitch.</summary>
        private IEnumerator Loop(CombatFX.Sfx s, float hold, float vol, float pitch)
        {
            if (!loopSrc)
            {
                var go = new GameObject("SoundTestLoop");
                go.transform.SetParent(transform, false);
                loopSrc = go.AddComponent<AudioSource>();
                loopSrc.playOnAwake = false;
            }
            loopSrc.transform.position = At;
            var a = CombatFX.StartLoop(s, loopSrc.transform, vol);
            if (a) a.pitch *= pitch * previewPitch;
            yield return new WaitForSecondsRealtime(hold);
            for (float t = 0f; t < 0.25f && a; t += Time.unscaledDeltaTime) { a.volume *= 0.85f; yield return null; }
            if (a) a.Stop();
        }

        private IEnumerator MinigunBurst()
        {
            var robot = CowMeat.Player.PlayerRobotController.Instance;
            if (!robot) yield break;
            robot.simFire = true;                       // the real minigun + cannon pair (24 rounds/s, cannon every 1.5 s)
            yield return new WaitForSecondsRealtime(1.6f);
            robot.simFire = false;
        }

        private IEnumerator Run(string id)
        {
            last = id;
            switch (id)
            {
                case "Minigun": yield return MinigunBurst(); break;
                case "Bullet hits":
                    for (int i = 0; i < 8; i++) { Play(CombatFX.Sfx.BulletHit, 0.5f); yield return new WaitForSecondsRealtime(0.07f); }
                    break;
                case "Cannon":
                    yield return Seq(CombatFX.Sfx.Charge, 0.45f, 2.3f, 0.18f,
                                     CombatFX.Sfx.Boom, 1f, 0.95f, 0f, CombatFX.Sfx.Heavy, 0.75f, 0.8f, 0f, CombatFX.Sfx.Shot, 0.7f, 0.5f, 0f,
                                     CombatFX.Sfx.CannonTail, 0.75f, 1f, 0.05f, CombatFX.Sfx.Casing, 0.55f, 1f, 0.45f,
                                     CombatFX.Sfx.Heavy, 1f, 1f, 0f, CombatFX.Sfx.Crash, 1f, 0.8f, 0f);
                    break;
                case "BOOST":
                    Play(CombatFX.Sfx.Thruster, 0.8f);
                    yield return Loop(CombatFX.Sfx.BoostLoop, 1.4f, 0.55f, 1f);
                    Play(CombatFX.Sfx.BoostStop, 0.55f);
                    break;
                case "Q ignition":
                    yield return Seq(CombatFX.Sfx.Charge, 0.9f, 1.25f, 0.5f,
                                     CombatFX.Sfx.Boom, 0.8f, 1.35f, 0f, CombatFX.Sfx.Shot, 1f, 0.5f, 0f, CombatFX.Sfx.Thruster, 1f, 1f, 0f);
                    yield return Loop(CombatFX.Sfx.BoostLoop, 0.9f, 0.75f, 1.18f);
                    Play(CombatFX.Sfx.Crash, 1f, 0.9f);   // ploughing through a wall
                    break;
                case "Q strike": yield return Seq(CombatFX.Sfx.Swing, 1f, 0.75f, 0.16f, CombatFX.Sfx.Heavy, 1f, 1f, 0f, CombatFX.Sfx.Punch, 0.8f, 1f, 0f, CombatFX.Sfx.KaijuHurt, 0.85f, 1f, 0f); break;
                case "Kaiju roar": Play(CombatFX.Sfx.Roar, 1f, 1f); break;
                case "Enrage roar": yield return Seq(CombatFX.Sfx.Roar, 1f, 0.8f, 0.1f, CombatFX.Sfx.Boom, 0.8f, 0.6f, 0f); break;
                case "Kaiju hurt": Play(CombatFX.Sfx.KaijuHurt, 0.9f); break;
                case "Claw": yield return Seq(CombatFX.Sfx.Swing, 1f, 0.9f, 0.18f, CombatFX.Sfx.Heavy, 0.9f, 1.1f, 0f); break;
                case "Tail": yield return Seq(CombatFX.Sfx.Swing, 1f, 0.6f, 0.25f, CombatFX.Sfx.Thump, 0.9f, 0.8f, 0f, CombatFX.Sfx.Crumble, 0.7f, 1f, 0f); break;
                case "Body slam": yield return Seq(CombatFX.Sfx.Thruster, 0.6f, 0.45f, 0.5f, CombatFX.Sfx.Thump, 1f, 0.7f, 0f, CombatFX.Sfx.Crash, 1f, 0.7f, 0f); break;
                case "Grab & throw": yield return Seq(CombatFX.Sfx.Heavy, 1f, 0.9f, 0.45f, CombatFX.Sfx.Swing, 1f, 0.55f, 0.6f, CombatFX.Sfx.Thump, 1f, 0.8f, 0f); break;
                case "Beam":
                    Play(CombatFX.Sfx.Charge, 1f, 1f);
                    yield return new WaitForSecondsRealtime(1.1f);
                    yield return Loop(CombatFX.Sfx.BeamLoop, 2.2f, 0.9f, 1f);
                    Play(CombatFX.Sfx.Crash, 1f, 0.85f);
                    break;
                case "Debris throw": yield return Seq(CombatFX.Sfx.Crumble, 0.8f, 0.8f, 0.5f, CombatFX.Sfx.Swing, 1f, 0.5f, 0.7f, CombatFX.Sfx.Crumble, 1f, 0.9f, 0f, CombatFX.Sfx.Crash, 0.7f, 1f, 0f); break;
                case "Building collapse":
                    Play(CombatFX.Sfx.Crash, 1f, 0.9f);
                    yield return new WaitForSecondsRealtime(0.35f);
                    Play(CombatFX.Sfx.Crumble, 0.8f, 0.9f);
                    for (int i = 0; i < 6; i++) { yield return new WaitForSecondsRealtime(0.12f); Play(CombatFX.Sfx.RubbleSmall, 0.6f); }
                    break;
                case "Missiles":
                    for (int i = 0; i < 6; i++) { Play(CombatFX.Sfx.Missile, 0.7f); yield return new WaitForSecondsRealtime(0.06f); }
                    yield return new WaitForSecondsRealtime(0.6f);
                    for (int i = 0; i < 3; i++) { Play(CombatFX.Sfx.Boom, 0.6f, 1.2f); yield return new WaitForSecondsRealtime(0.13f); }
                    break;
                case "Footsteps": for (int i = 0; i < 4; i++) { Play(CombatFX.Sfx.Step, 0.8f); yield return new WaitForSecondsRealtime(0.45f); } break;
            }
        }

        private static readonly string[] Items =
        {
            "Minigun", "Bullet hits", "Cannon", "BOOST", "Q ignition", "Q strike", "Kaiju roar", "Enrage roar", "Kaiju hurt",
            "Claw", "Tail", "Body slam", "Grab & throw", "Beam", "Debris throw", "Building collapse", "Missiles", "Footsteps",
        };

        private void OnGUI()
        {
            if (box == null)
            {
                box = new GUIStyle(GUI.skin.box) { fontSize = 15, alignment = TextAnchor.UpperLeft };
                btn = new GUIStyle(GUI.skin.button) { fontSize = 13, fontStyle = FontStyle.Bold };
                lbl = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold };
                small = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true };
            }
            float s = Mathf.Max(0.7f, Screen.height / 1080f);
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float W = Screen.width / s;
            var r = new Rect(W - 12 - 300, 12, 300, 806);
            GUI.Box(r, "SOUND TEST", box);
            float x = r.x + 10, y = r.y + 28, w = r.width - 20;
            var bgm = BgmDirector.Instance;

            // A/B
            if (GUI.Button(new Rect(x, y, w * 0.5f - 2, 26), CombatFX.UseRecorded ? "SFX: RECORDED" : "SFX: SYNTH (old)", btn))
                CombatFX.UseRecorded = !CombatFX.UseRecorded;
            if (GUI.Button(new Rect(x + w * 0.5f + 2, y, w * 0.5f - 2, 26), BgmDirector.UseSynthBackup ? "BGM: SYNTH (old)" : "BGM: METAL", btn))
            {
                BgmDirector.UseSynthBackup = !BgmDirector.UseSynthBackup;
                if (bgm) bgm.Replay();
            }
            y += 32;

            // volumes / pitch
            float sfx = bgm ? bgm.sfxVolume : CombatFX.Instance.masterVolume;
            GUI.Label(new Rect(x, y, 90, 20), $"SFX  {sfx:0.00}", lbl);
            float ns = GUI.HorizontalSlider(new Rect(x + 92, y + 5, w - 92, 16), sfx, 0f, 1f);
            if (!Mathf.Approximately(ns, sfx)) { if (bgm) bgm.sfxVolume = ns; else CombatFX.Instance.masterVolume = ns; }
            y += 22;
            if (bgm)
            {
                GUI.Label(new Rect(x, y, 90, 20), $"BGM  {bgm.bgmVolume:0.00}", lbl);
                bgm.bgmVolume = GUI.HorizontalSlider(new Rect(x + 92, y + 5, w - 92, 16), bgm.bgmVolume, 0f, 1f);
                y += 22;
            }
            GUI.Label(new Rect(x, y, 90, 20), $"PITCH {previewPitch:0.00}", lbl);
            previewPitch = GUI.HorizontalSlider(new Rect(x + 92, y + 5, w - 92, 16), previewPitch, 0.5f, 1.5f);
            y += 26;

            // previews
            GUI.Label(new Rect(x, y, w, 20), "PLAY (game pipeline, 60 m ahead)", lbl); y += 20;
            for (int i = 0; i < Items.Length; i++)
                if (GUI.Button(new Rect(x + (i % 2) * (w * 0.5f + 2), y + (i / 2) * 26, w * 0.5f - 2, 24), Items[i], btn))
                    StartCoroutine(Run(Items[i]));
            y += ((Items.Length + 1) / 2) * 26 + 6;

            // music
            GUI.Label(new Rect(x, y, w, 20), $"MUSIC  {(bgm ? bgm.Current.ToString() : "-")}{(BgmDirector.UseSynthBackup ? "  (synth)" : "  (metal)")}", lbl); y += 20;
            string[] tracks = { "off", "prologue", "battle", "enraged", "victory", "defeat" };
            for (int i = 0; i < tracks.Length; i++)
                if (GUI.Button(new Rect(x + (i % 3) * (w / 3f), y + (i / 3) * 26, w / 3f - 3, 24), tracks[i], btn))
                    BgmDirector.Forced = (BgmDirector.Track)i;
            y += 54;
            if (GUI.Button(new Rect(x, y, w, 24), "Battle <-> Enraged", btn))
                BgmDirector.Forced = bgm && bgm.Current == BgmDirector.Track.Enraged ? BgmDirector.Track.Battle : BgmDirector.Track.Enraged;
            y += 28;

            // Revision19: battle BGM candidates (each starts the Battle track with that piece; "default" = the game's choice)
            GUI.Label(new Rect(x, y, w, 20), "BATTLE BGM CANDIDATES", lbl); y += 18;
            GUI.Label(new Rect(x, y, w, 18), "phase 1: " + (bgm ? bgm.BattleName : "-"), small); y += 16;
            GUI.Label(new Rect(x, y, w, 18), "phase 2 (enraged): " + (bgm ? bgm.EnragedName : "-"), small); y += 18;
            int nc = bgm && bgm.battleCandidates != null ? bgm.battleCandidates.Length : 0;
            for (int i = -1; i < nc; i++)
            {
                string nm = i < 0 ? "default (game)" : bgm.battleCandidateNames != null && i < bgm.battleCandidateNames.Length ? bgm.battleCandidateNames[i] : "candidate " + (i + 1);
                int col = (i + 1) % 2, row = (i + 1) / 2;
                bool on = BgmDirector.BattleOverride == i;
                if (GUI.Button(new Rect(x + col * (w * 0.5f + 2), y + row * 26, w * 0.5f - 2, 24), (on ? "> " : "") + nm, btn))
                {
                    BgmDirector.BattleOverride = i;
                    BgmDirector.UseSynthBackup = false;
                    BgmDirector.Forced = BgmDirector.Track.Battle;
                    if (bgm) bgm.Replay();
                }
            }
            y += ((nc + 2) / 2) * 26 + 4;

            // Revision19: attack telegraphs without the alarm beep - fire the kaiju attacks from the lab's EFFECTS column
            var gm = CombatGameManager.Current;
            GUI.Label(new Rect(x, y, w, 36), $"telegraph beep: {(gm && gm.telegraphBeep ? "ON" : "OFF")}   telegraphs seen: {CombatGameManager.TelegraphCount}", small);
            y += 34;
            GUI.Label(new Rect(x, y, w, r.yMax - y), $"last: {last}", small);
            GUI.matrix = m;
        }
    }
}
