using System.Collections;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Combat feedback: hit sparks (additive particles), short flash lights, hit-stop and sound effects. Sounds come from
    /// the recorded bank (Revision18, Resources/Audio/SfxBank: CC0 recordings edited into 2-4 variants per event, see
    /// Audio/AUDIO_CREDITS.md) and fall back to the Revision13 procedurally synthesized clips for keys it does not
    /// cover (UseRecorded = false plays the synthesized set only). Created on first use.
    /// Callers: robot/kaiju attacks, kaiju beam, building destruction (CombatGameManager).
    /// </summary>
    public class CombatFX : MonoBehaviour
    {
        public enum Sfx { Punch, Heavy, Shot, Crash, Crumble, Charge, BeamLoop,
                          Roar, Boom, Thump, Thruster, Parry, Alarm, Missile, Step, Swing, UI,
                          // Revision18 keys (recorded bank only; silent with the synthesized set, which never had them)
                          KaijuHurt, Casing, BulletHit, BoostLoop, BoostStop, MinigunStart, MinigunStop, CannonTail, RubbleSmall,
                          MinigunLoop }

        /// <summary>A recorded clip for a key (first variant) when recorded sound is on, else null (dedicated looping
        /// sources such as the minigun use it).</summary>
        public static AudioClip RecordedClip(Sfx s)
        {
            var e = Instance.Recorded(s);
            return e != null ? e.variants[0] : null;
        }

        /// <summary>Revision18: play the recorded bank (Resources/Audio/SfxBank) where it has a sound; false = the
        /// Revision13 synthesized set only (VFXLab A/B).</summary>
        public static bool UseRecorded = true;
        private SfxBank bank;
        private readonly int[] lastVariant = new int[64];

        private static CombatFX instance;

        public static CombatFX Instance
        {
            get
            {
                if (instance) return instance;
                instance = FindObjectOfType<CombatFX>();
                if (!instance) instance = new GameObject("CombatFX").AddComponent<CombatFX>();
                return instance;
            }
        }

        [Range(0f, 1f)] public float masterVolume = 0.8f;
        public int maxVoices = 16;

        private ParticleSystem sparks, glow;
        private Light[] flashes;
        private float[] flashUntil, flashStart, flashPeak;
        private AudioSource[] voices;
        private int nextVoice;
        private AudioClip[] clips;
        private bool hitStopping;
        private readonly float[] lastPlay = new float[32];
        private AudioSource uiVoice; // 2D, keeps playing while the listener is paused (menus)

        private void Awake()
        {
            if (instance && instance != this) { Destroy(gameObject); return; }
            instance = this;
            CreateParticles();
            flashes = new Light[6];
            flashUntil = new float[flashes.Length];
            flashStart = new float[flashes.Length];
            flashPeak = new float[flashes.Length];
            for (int i = 0; i < flashes.Length; i++)
            {
                var l = new GameObject("Flash" + i).AddComponent<Light>();
                l.transform.SetParent(transform, false);
                l.type = LightType.Point;
                l.shadows = LightShadows.None;
                l.enabled = false;
                flashes[i] = l;
            }
            voices = new AudioSource[maxVoices];
            for (int i = 0; i < voices.Length; i++)
            {
                var a = new GameObject("Voice" + i).AddComponent<AudioSource>();
                a.transform.SetParent(transform, false);
                a.playOnAwake = false;
                a.spatialBlend = 0.7f; // positional but still audible across a 600 m map
                a.rolloffMode = AudioRolloffMode.Linear;
                a.minDistance = 120f;
                a.maxDistance = 1500f;
                a.dopplerLevel = 0f;
                voices[i] = a;
            }
            clips = SfxSynth.CreateAll();
            // new keys have no synthesized clip (null = silent unless the recorded bank has them)
            int keys = System.Enum.GetValues(typeof(Sfx)).Length;
            if (clips.Length < keys) System.Array.Resize(ref clips, keys);
            bank = Resources.Load<SfxBank>("Audio/SfxBank");
            uiVoice = new GameObject("VoiceUI").AddComponent<AudioSource>();
            uiVoice.transform.SetParent(transform, false);
            uiVoice.playOnAwake = false;
            uiVoice.spatialBlend = 0f;
            uiVoice.ignoreListenerPause = true;
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < flashes.Length; i++)
            {
                if (!flashes[i].enabled) continue;
                float k = Mathf.InverseLerp(flashUntil[i], flashStart[i], now);
                if (k <= 0f) { flashes[i].enabled = false; continue; }
                flashes[i].intensity = flashPeak[i] * k * k;
            }
        }

        // ------------------------------------------------------------------ public API

        /// <summary>Melee / claw impact: sparks, flash, punchy sound. size 1 = robot punch.</summary>
        /// <param name="lightScale">Final build: size used for the flash light only (default = size). Rapid repeated hits
        /// (a 12-missile salvo on a weak point) pass a smaller value: at size 3 each hit lit 18 / 135 m and the salvo washed
        /// the whole block out to white, while the sparks / glow / sound keep their full size.</param>
        public static void Hit(Vector3 point, Color color, float size, Sfx sound = Sfx.Punch, float lightScale = -1f)
        {
            var fx = Instance;
            float ls = lightScale > 0f ? lightScale : size;
            fx.EmitSparks(point, color, Mathf.RoundToInt(18 * size), 25f * Mathf.Sqrt(size), 1.6f * size);
            fx.EmitGlow(point, color, 9f * size, 0.18f);
            fx.FlashInternal(point, color, 6f * ls, 45f * ls, 0.12f);
            fx.PlayInternal(sound, point, Mathf.Clamp01(0.55f + 0.25f * size), Random.Range(0.92f, 1.08f));
        }

        /// <summary>Small impact (cannon round, beam scorch): few sparks, no flash spam.</summary>
        public static void Sparks(Vector3 point, Color color, int count, float speed = 20f)
        {
            Instance.EmitSparks(point, color, count, speed, 1.2f);
        }

        /// <summary>Energy gathering at the mouth during the beam charge (call every frame, amount 0..1).</summary>
        public static void Charge(Vector3 mouth, Color color, float amount)
        {
            var fx = Instance;
            int n = Random.value < amount ? 1 + Mathf.RoundToInt(amount * 2f) : 0;
            for (int i = 0; i < n; i++)
            {
                var from = mouth + Random.onUnitSphere * Random.Range(10f, 22f);
                var ep = new ParticleSystem.EmitParams
                {
                    position = from, velocity = (mouth - from) * 2.6f, startColor = color,
                    startSize = Random.Range(1.2f, 2.6f), startLifetime = 0.38f,
                };
                fx.glow.Emit(ep, 1);
            }
        }

        public static void Flash(Vector3 point, Color color, float intensity, float range, float duration) =>
            Instance.FlashInternal(point, color, intensity, range, duration);

        /// <summary>Plays a one-shot sound (rate-limited per sound so mass destruction does not stack hundreds).</summary>
        public static void Play(Sfx s, Vector3 point, float volume = 1f, float pitch = 1f) => Instance.PlayInternal(s, point, volume, pitch);

        /// <summary>Non-positional cue (menus, countdown, attack warning, HUD alerts); also plays while paused.</summary>
        public static void PlayUI(Sfx s, float volume = 1f, float pitch = 1f)
        {
            var fx = Instance;
            int id = (int)s;
            if (Time.unscaledTime - fx.lastPlay[id] < 0.05f) return;
            fx.lastPlay[id] = Time.unscaledTime;
            var clip = fx.Pick(s, ref pitch, ref volume, out _);
            if (!clip) return;
            fx.uiVoice.pitch = pitch;
            fx.uiVoice.PlayOneShot(clip, Mathf.Clamp01(volume) * fx.masterVolume);
        }

        /// <summary>The recorded bank entry for this key, if recorded sound is on and the bank has it.</summary>
        private SfxBank.Entry Recorded(Sfx s) => UseRecorded && bank ? bank.Get(s) : null;

        /// <summary>
        /// Clip for a play: a random recorded variant (never the previous one; pitch = jitter x part of the caller's
        /// pitch; gain trim) or the synthesized clip. Null = nothing to play for this key.
        /// </summary>
        private AudioClip Pick(Sfx s, ref float pitch, ref float volume, out SfxBank.Entry entry)
        {
            entry = Recorded(s);
            int id = (int)s;
            if (entry == null) return id < clips.Length ? clips[id] : null;
            var v = entry.variants;
            int i = v.Length == 1 ? 0 : Random.Range(0, v.Length);
            if (v.Length > 1 && i == lastVariant[id]) i = (i + 1 + Random.Range(0, v.Length - 1)) % v.Length;
            lastVariant[id] = i;
            pitch = Mathf.Lerp(1f, pitch, entry.pitchFollow) * Random.Range(entry.pitchJitter.x, entry.pitchJitter.y);
            volume *= entry.gain;
            return v[i];
        }

        /// <summary>Starts a looping sound on a dedicated source (e.g. the beam). Returns the source to stop later.</summary>
        public static AudioSource StartLoop(Sfx s, Transform follow, float volume)
        {
            var fx = Instance;
            var a = follow.GetComponent<AudioSource>();
            if (!a)
            {
                a = follow.gameObject.AddComponent<AudioSource>();
                a.playOnAwake = false;
                a.spatialBlend = 0.6f;
                a.rolloffMode = AudioRolloffMode.Linear;
                a.minDistance = 150f;
                a.maxDistance = 1500f;
                a.dopplerLevel = 0f;
            }
            float pitch = 1f;
            var clip = fx.Pick(s, ref pitch, ref volume, out var e);
            if (!clip) return a;
            a.clip = clip;
            a.loop = true;
            a.pitch = e != null ? pitch : 1f;
            if (e != null) { a.spatialBlend = e.spatialBlend; a.minDistance = e.minDistance; a.maxDistance = e.maxDistance; }
            a.volume = Mathf.Clamp01(volume) * fx.masterVolume;
            a.Play();
            return a;
        }

        /// <summary>Very short freeze on a solid hit (unscaled). Ignored while time is already scaled (slow-mo, pause).</summary>
        public static void HitStop(float seconds)
        {
            var fx = Instance;
            if (fx.hitStopping || !Mathf.Approximately(Time.timeScale, 1f)) return;
            fx.StartCoroutine(fx.HitStopRoutine(seconds));
        }

        // ------------------------------------------------------------------ internals

        private IEnumerator HitStopRoutine(float seconds)
        {
            hitStopping = true;
            Time.timeScale = 0.05f;
            yield return new WaitForSecondsRealtime(seconds);
            if (Mathf.Approximately(Time.timeScale, 0.05f)) Time.timeScale = 1f;
            hitStopping = false;
        }

        private void EmitSparks(Vector3 p, Color c, int count, float speed, float size)
        {
            if (count <= 0) return;
            var hot = Color.Lerp(c, Color.white, 0.55f);
            for (int i = 0; i < count; i++)
            {
                var ep = new ParticleSystem.EmitParams
                {
                    position = p + Random.insideUnitSphere * 1.5f,
                    velocity = Random.onUnitSphere * speed * Random.Range(0.4f, 1.2f) + Vector3.up * speed * 0.3f,
                    startColor = Color.Lerp(hot, c, Random.value),
                    startSize = size * Random.Range(0.6f, 1.4f),
                    startLifetime = Random.Range(0.25f, 0.6f),
                };
                sparks.Emit(ep, 1);
            }
        }

        private void EmitGlow(Vector3 p, Color c, float size, float life)
        {
            var ep = new ParticleSystem.EmitParams { position = p, velocity = Vector3.zero, startColor = c, startSize = size, startLifetime = life };
            glow.Emit(ep, 1);
        }

        private void FlashInternal(Vector3 p, Color c, float intensity, float range, float duration)
        {
            int best = 0;
            for (int i = 0; i < flashes.Length; i++)
            {
                if (!flashes[i].enabled) { best = i; break; }
                if (flashUntil[i] < flashUntil[best]) best = i;
            }
            var l = flashes[best];
            l.transform.position = p;
            l.color = c;
            l.range = range;
            l.intensity = intensity;
            l.enabled = true;
            flashStart[best] = Time.unscaledTime;
            flashUntil[best] = Time.unscaledTime + duration;
            flashPeak[best] = intensity;
        }

        private void PlayInternal(Sfx s, Vector3 p, float volume, float pitch)
        {
            int id = (int)s;
            float minGap = s == Sfx.Crash || s == Sfx.Crumble || s == Sfx.Boom || s == Sfx.Thump ? 0.12f
                         : s == Sfx.Shot || s == Sfx.Step ? 0.05f : s == Sfx.Roar ? 0.4f
                         : s == Sfx.KaijuHurt ? 0.5f : s == Sfx.RubbleSmall || s == Sfx.Casing ? 0.09f : s == Sfx.BulletHit ? 0.06f : 0.03f;
            if (Time.unscaledTime - lastPlay[id] < minGap) return;
            var clip = Pick(s, ref pitch, ref volume, out var e);
            if (!clip) return;
            lastPlay[id] = Time.unscaledTime;
            // Revision14 mix: rubble pile-ups (many buildings at once) get quieter per extra sound instead of louder
            if (s == Sfx.Crash || s == Sfx.Crumble || s == Sfx.RubbleSmall)
            {
                if (Time.unscaledTime - rubbleWindow > 0.5f) { rubbleWindow = Time.unscaledTime; rubbleCount = 0; }
                rubbleCount++;
                if (rubbleCount > 2) volume /= Mathf.Sqrt(rubbleCount - 1);
            }
            int pr = Priority(s);
            var a = PickVoice(pr);
            if (!a) return; // every voice busy with something more important: a minor sound is dropped
            Configure(a, e);
            a.transform.position = p;
            a.clip = clip;
            a.loop = false;
            a.pitch = pitch;
            a.priority = 128 - pr * 30; // Unity voice priority follows ours (0 = most important)
            a.volume = Mathf.Clamp01(volume) * masterVolume;
            a.Play();
            voicePriority[System.Array.IndexOf(voices, a)] = pr;
            // Revision18 layer (e.g. the low boom under a metal crack): a second voice at the same spot, one priority lower
            if (e != null && e.layer != null && e.layer.Length > 0 && pr > 0)
            {
                var b = PickVoice(pr - 1);
                if (!b) return;
                Configure(b, e);
                b.transform.position = p;
                b.clip = e.layer[Random.Range(0, e.layer.Length)];
                b.loop = false;
                b.pitch = pitch * Random.Range(0.96f, 1.04f);
                b.priority = 128 - (pr - 1) * 30;
                b.volume = Mathf.Clamp01(volume * e.layerGain) * masterVolume;
                b.Play();
                voicePriority[System.Array.IndexOf(voices, b)] = pr - 1;
            }
        }

        /// <summary>Per-play 3D settings: the bank entry's curve, else the Revision13 defaults.</summary>
        private static void Configure(AudioSource a, SfxBank.Entry e)
        {
            a.spatialBlend = e != null ? e.spatialBlend : 0.7f;
            a.minDistance = e != null ? e.minDistance : 120f;
            a.maxDistance = e != null ? e.maxDistance : 1500f;
        }

        // ---- Revision14 voice priorities: heavy hits / roars / beam / blasts > crashes > shots / steps / swings
        private int[] voicePriority;
        private float rubbleWindow;
        private int rubbleCount;

        private static int Priority(Sfx s)
        {
            switch (s)
            {
                case Sfx.Heavy: case Sfx.Boom: case Sfx.Roar: case Sfx.Charge: case Sfx.Parry: case Sfx.Alarm: return 3;
                case Sfx.Crash: case Sfx.Crumble: case Sfx.Thump: case Sfx.Missile: case Sfx.KaijuHurt: case Sfx.CannonTail: return 2;
                case Sfx.Punch: case Sfx.Thruster: case Sfx.BoostStop: case Sfx.MinigunStart: case Sfx.MinigunStop: return 1;
                default: return 0; // Shot, Step, Swing, UI, Casing, BulletHit, RubbleSmall (debris never masks a boss attack)
            }
        }

        /// <summary>A free voice; else the round-robin one if it is not more important than this sound; else the least
        /// important busy voice (never steals from a more important one).</summary>
        private AudioSource PickVoice(int pr)
        {
            if (voicePriority == null || voicePriority.Length != voices.Length) voicePriority = new int[voices.Length];
            for (int k = 0; k < voices.Length; k++)
            {
                int i = (nextVoice + k) % voices.Length;
                if (!voices[i].isPlaying) { nextVoice = (i + 1) % voices.Length; return voices[i]; }
            }
            int best = -1, bestPr = int.MaxValue;
            for (int k = 0; k < voices.Length; k++)
            {
                int i = (nextVoice + k) % voices.Length;
                if (voicePriority[i] < bestPr) { bestPr = voicePriority[i]; best = i; }
            }
            if (best < 0 || bestPr > pr) return null;
            nextVoice = (best + 1) % voices.Length;
            return voices[best];
        }

        private void CreateParticles()
        {
            var mat = AdditiveMaterial();
            sparks = MakeSystem("Sparks", mat, 600, 1f, true);
            glow = MakeSystem("Glow", mat, 300, 0f, false);
        }

        private ParticleSystem MakeSystem(string name, Material mat, int max, float gravity, bool stretch)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = max;
            main.gravityModifier = gravity * 4f; // 50 m scale: sparks fall visibly
            main.useUnscaledTime = false;
            var em = ps.emission;
            em.enabled = false;
            var sh = ps.shape;
            sh.enabled = false;
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                      new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.8f, 0.4f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var sz = ps.sizeOverLifetime;
            sz.enabled = true;
            sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, stretch ? 0.3f : 1.8f));
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = mat;
            r.renderMode = stretch ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
            r.velocityScale = stretch ? 0.035f : 0f;
            r.lengthScale = stretch ? 2f : 1f;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Play();
            return ps;
        }

        private static Material AdditiveMaterial()
        {
            var shader = Shader.Find("Legacy Shaders/Particles/Additive");
            if (!shader) shader = Shader.Find("Particles/Standard Unlit");
            if (!shader) shader = Shader.Find("Sprites/Default");
            var m = new Material(shader) { name = "CombatFX_Additive" };
            m.mainTexture = DebrisManager.CreateSoftTexture(32);
            if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
            return m;
        }
    }

    /// <summary>Procedural sound effects (deterministic noise + oscillators), generated once at startup.</summary>
    internal static class SfxSynth
    {
        private const int Rate = 44100;

        public static AudioClip[] CreateAll()
        {
            var rng = new System.Random(1234);
            return new[]
            {
                Make("sfx_punch", 0.35f, (t, n) => Env(t, 0.004f, 0.16f) * (0.9f * Sweep(t, 140f, 45f, 0.18f) + 0.55f * n * Env(t, 0.001f, 0.05f)), rng),
                Make("sfx_heavy", 0.7f, (t, n) => Env(t, 0.006f, 0.32f) * (1.0f * Sweep(t, 90f, 30f, 0.4f) + 0.35f * n), rng, 0.15f),
                Make("sfx_shot", 0.16f, (t, n) => Env(t, 0.002f, 0.06f) * (0.6f * Sweep(t, 900f, 220f, 0.12f) + 0.4f * n), rng),
                Make("sfx_crash", 2.2f, (t, n) => Env(t, 0.02f, 0.9f) * (0.75f * n + 0.45f * Sweep(t, 60f, 28f, 1.2f)) * Crackle(t), rng, 0.08f),
                Make("sfx_crumble", 1.2f, (t, n) => Env(t, 0.03f, 0.55f) * 0.8f * n * Crackle(t * 1.7f), rng, 0.12f),
                Make("sfx_charge", 1.6f, (t, n) => Mathf.SmoothStep(0f, 1f, t / 1.5f) * Fade(t, 1.6f) *
                    (0.5f * Mathf.Sin(2f * Mathf.PI * (120f * t + 220f * t * t)) * (0.75f + 0.25f * Mathf.Sin(2f * Mathf.PI * 18f * t)) + 0.15f * n), rng, 0.3f),
                // Loopable: whole number of cycles of every partial in 1 s.
                Make("sfx_beam", 1f, (t, n) => 0.45f * Saw(t * 85f) + 0.3f * Mathf.Sin(2f * Mathf.PI * 170f * t) + 0.18f * Mathf.Sin(2f * Mathf.PI * 43f * t) + 0.2f * n, rng, 0.25f),
                // Kaiju roar: growling saw with vibrato + breathy noise, slow swell.
                Make("sfx_roar", 1.9f, (t, n) => Env(t, 0.18f, 0.9f) * Fade(t, 1.9f) *
                    (0.55f * Saw(78f * t + 0.6f * (1f - Mathf.Cos(2f * Mathf.PI * 6f * t))) * (0.7f + 0.3f * Mathf.Sin(2f * Mathf.PI * 11f * t))
                     + 0.25f * Saw(117f * t) + 0.6f * n * (0.6f + 0.4f * Mathf.Sin(2f * Mathf.PI * 9f * t))), rng, 0.2f),
                // Explosion: sub drop + long dark noise tail.
                Make("sfx_boom", 2.4f, (t, n) => Env(t, 0.004f, 0.75f) * (0.85f * Sweep(t, 75f, 24f, 0.8f) + 0.8f * n), rng, 0.06f),
                // Heavy rubble / landing thud.
                Make("sfx_thump", 0.7f, (t, n) => Env(t, 0.003f, 0.2f) * (1.0f * Sweep(t, 62f, 28f, 0.3f) + 0.45f * n), rng, 0.1f),
                // Booster ignition: hiss + low roar.
                Make("sfx_thruster", 0.9f, (t, n) => Env(t, 0.015f, 0.35f) * (0.9f * n + 0.25f * Saw(t * 55f)), rng, 0.4f),
                // Parry: bright metallic ring.
                Make("sfx_parry", 1.0f, (t, n) => Env(t, 0.001f, 0.3f) * (0.55f * Mathf.Sin(2f * Mathf.PI * 1250f * t) + 0.35f * Mathf.Sin(2f * Mathf.PI * 1870f * t)
                    + 0.25f * Mathf.Sin(2f * Mathf.PI * 2630f * t) + 0.6f * n * Env(t, 0.001f, 0.02f)), rng, 0.8f),
                // Warning: two-tone alarm beep.
                Make("sfx_alarm", 0.42f, (t, n) => (t < 0.17f ? 1f : t > 0.21f && t < 0.38f ? 1f : 0f) * Fade(t, 0.42f) *
                    0.5f * Mathf.Sign(Mathf.Sin(2f * Mathf.PI * (t < 0.2f ? 880f : 660f) * t)), rng),
                // Missile launch: rising whoosh.
                Make("sfx_missile", 0.9f, (t, n) => Env(t, 0.01f, 0.4f) * (0.75f * n + 0.3f * Sweep(t, 300f, 900f, 0.5f)), rng, 0.5f),
                // Footstep (giant robot): short low thud.
                Make("sfx_step", 0.4f, (t, n) => Env(t, 0.002f, 0.09f) * (1.0f * Sweep(t, 95f, 40f, 0.15f) + 0.3f * n), rng, 0.15f),
                // Claw / tail swing: band-limited whoosh.
                Make("sfx_swing", 0.55f, (t, n) => Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / 0.55f)) * n, rng, 0.3f),
                // UI blip.
                Make("sfx_ui", 0.12f, (t, n) => Env(t, 0.002f, 0.05f) * Mathf.Sin(2f * Mathf.PI * 1500f * t), rng),
            };
        }

        private static AudioClip Make(string name, float seconds, System.Func<float, float, float> f, System.Random rng, float lowpass = 0.5f)
        {
            int n = Mathf.CeilToInt(seconds * Rate);
            var data = new float[n];
            float lp = 0f, peak = 1e-4f;
            for (int i = 0; i < n; i++)
            {
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (white - lp) * lowpass; // one-pole low-pass: darker rumble for small coefficients
                data[i] = f(i / (float)Rate, lp);
                peak = Mathf.Max(peak, Mathf.Abs(data[i]));
            }
            for (int i = 0; i < n; i++) data[i] = data[i] / peak * 0.9f;
            var clip = AudioClip.Create(name, n, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static float Env(float t, float attack, float decay) => t < attack ? t / attack : Mathf.Exp(-(t - attack) / decay);
        private static float Fade(float t, float len) => Mathf.Clamp01((len - t) / 0.08f);
        private static float Saw(float phase) => 2f * (phase - Mathf.Floor(phase + 0.5f));

        /// <summary>Sine whose frequency glides from f0 to f1 over glide seconds (phase-continuous).</summary>
        private static float Sweep(float t, float f0, float f1, float glide)
        {
            float k = Mathf.Min(t, glide);
            float phase = f0 * k + (f1 - f0) * k * k / (2f * glide) + f1 * Mathf.Max(0f, t - glide);
            return Mathf.Sin(2f * Mathf.PI * phase);
        }

        /// <summary>Irregular amplitude bursts (breaking concrete).</summary>
        private static float Crackle(float t) => 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(t * 37f) * Mathf.Sin(t * 13.3f + 1.7f));
    }
}
