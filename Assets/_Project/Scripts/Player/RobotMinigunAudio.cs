using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Continuous minigun sound (temporary procedural effect: the project has no minigun clip). One looping AudioSource on
    /// the robot plays a generated 1 s loop of 24 short gun pulses (noise crack + low thump), so 24 rounds/s sound as one
    /// "brrrt" instead of 24 one-shots fighting for CombatFX voices. Fades in / out in ~0.06 s.
    /// </summary>
    public class RobotMinigunAudio : MonoBehaviour
    {
        public float volume = 0.55f;
        private AudioSource source;
        private bool firing;
        private static AudioClip clip;

        public static RobotMinigunAudio Attach(Transform robot)
        {
            var a = robot.GetComponentInChildren<RobotMinigunAudio>();
            if (a) return a;
            var go = new GameObject("MinigunAudio");
            go.transform.SetParent(robot, false);
            go.transform.localPosition = Vector3.up * 40f;
            a = go.AddComponent<RobotMinigunAudio>();
            a.source = go.AddComponent<AudioSource>();
            a.source.clip = Clip();
            a.source.loop = true;
            a.source.playOnAwake = false;
            a.source.spatialBlend = 0.5f;
            a.source.rolloffMode = AudioRolloffMode.Linear;
            a.source.minDistance = 150f;
            a.source.maxDistance = 1500f;
            a.source.dopplerLevel = 0f;
            a.source.volume = 0f;
            return a;
        }

        public void SetFiring(bool on)
        {
            if (on && !firing && source)
            {
                // Revision18: the recorded 24-round loop (bank key MinigunLoop) when recorded sound is on, else the
                // generated one; a short spin-up on the trigger, a spin-down + rattle on release
                var rec = CowMeat.Combat.CombatFX.RecordedClip(CowMeat.Combat.CombatFX.Sfx.MinigunLoop);
                var want = rec ? rec : Clip();
                if (source.clip != want) { source.Stop(); source.clip = want; }
                source.time = 0f;
                if (!source.isPlaying) source.Play();
                CowMeat.Combat.CombatFX.Play(CowMeat.Combat.CombatFX.Sfx.MinigunStart, transform.position, 0.8f);
            }
            else if (!on && firing && source)
                CowMeat.Combat.CombatFX.Play(CowMeat.Combat.CombatFX.Sfx.MinigunStop, transform.position, 0.75f);
            firing = on;
        }

        private void Update()
        {
            if (!source) return;
            float target = firing ? volume : 0f;
            source.volume = Mathf.MoveTowards(source.volume, target, Time.unscaledDeltaTime * volume / 0.06f);
            if (!firing && source.volume <= 0f && source.isPlaying) source.Stop();
        }

        /// <summary>1 s, 24 pulses: each a decaying filtered noise crack plus a 90 Hz thump (deterministic noise).</summary>
        private static AudioClip Clip()
        {
            if (clip) return clip;
            const int rate = 44100;
            int n = rate;
            var data = new float[n];
            var rng = new System.Random(1234);
            float lp = 0f;
            int pulse = rate / 24;
            for (int i = 0; i < n; i++)
            {
                int k = i % pulse;
                float t = k / (float)rate;
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (noise - lp) * 0.45f; // soften the hiss
                float crack = lp * Mathf.Exp(-t / 0.012f);
                float thump = Mathf.Sin(2f * Mathf.PI * 90f * t) * Mathf.Exp(-t / 0.02f);
                data[i] = Mathf.Clamp(crack * 0.7f + thump * 0.6f, -1f, 1f);
            }
            clip = AudioClip.Create("MinigunLoop", n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
