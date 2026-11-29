using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision09 battle weather (scene settings only: a runtime copy of the skybox material, RenderSettings ambient / fog,
    /// the sun light, a camera-centred cloud dome (CowMeat/CloudDome) - building materials are never touched).
    ///   Battle   overcast: grey sky with a broken cloud layer, weaker cooler sun, slightly cold ambient, light fog.
    ///   Victory  over victoryTransition s the clouds thin out, the sky and sun brighten and warm up.
    ///   Defeat   (robot destroyed or city lost) clouds darken over defeatTransition s and rain starts: a world-space
    ///            particle box that follows the camera (no rain over the whole city) + a procedural rain loop.
    /// Every blend runs on unscaled time (victory slow motion / cinematics never stall it). A scene reload (Restart /
    /// Title) starts overcast again. Lives on the CombatGameManager object (CombatGameManager.End calls OnBattleEnd).
    /// </summary>
    [DefaultExecutionOrder(1100)] // after the cameras (the dome / rain follow the final camera position)
    public class WeatherDirector : MonoBehaviour
    {
        public static WeatherDirector Instance { get; private set; }

        [System.Serializable]
        public struct Look
        {
            public Color skyTint, ground;
            public float exposure, atmosphere;
            public float sunIntensity;
            public Color sunColor;
            public float shadowStrength;
            public Color ambSky, ambEquator, ambGround;
            public Color fogColor;
            public float fogDensity;
            public Color cloudColor, cloudShade;
            public float cloudOpacity, cloudCoverage;
        }

        public Shader cloudShader;
        public Look overcast = new Look
        {
            skyTint = new Color(0.36f, 0.38f, 0.42f), ground = new Color(0.3f, 0.3f, 0.31f), exposure = 0.95f, atmosphere = 0.85f,
            sunIntensity = 0.72f, sunColor = new Color(0.84f, 0.87f, 0.95f), shadowStrength = 0.6f,
            ambSky = new Color(0.47f, 0.51f, 0.58f), ambEquator = new Color(0.43f, 0.45f, 0.48f), ambGround = new Color(0.26f, 0.26f, 0.27f),
            fogColor = new Color(0.56f, 0.59f, 0.63f), fogDensity = 0.0016f,
            cloudColor = new Color(0.66f, 0.68f, 0.71f), cloudShade = new Color(0.4f, 0.42f, 0.45f), cloudOpacity = 0.92f, cloudCoverage = 0.82f,
        };
        public Look clear = new Look
        {
            skyTint = new Color(0.5f, 0.56f, 0.66f), ground = new Color(0.38f, 0.35f, 0.32f), exposure = 1.4f, atmosphere = 1f,
            sunIntensity = 1.55f, sunColor = new Color(1f, 0.88f, 0.7f), shadowStrength = 0.95f,
            ambSky = new Color(0.62f, 0.66f, 0.74f), ambEquator = new Color(0.62f, 0.58f, 0.52f), ambGround = new Color(0.36f, 0.33f, 0.3f),
            fogColor = new Color(0.78f, 0.76f, 0.72f), fogDensity = 0.0007f,
            cloudColor = new Color(1f, 0.97f, 0.92f), cloudShade = new Color(0.8f, 0.78f, 0.75f), cloudOpacity = 0.85f, cloudCoverage = 0.22f,
        };
        public Look storm = new Look
        {
            skyTint = new Color(0.22f, 0.23f, 0.26f), ground = new Color(0.18f, 0.18f, 0.19f), exposure = 0.55f, atmosphere = 0.9f,
            sunIntensity = 0.32f, sunColor = new Color(0.7f, 0.75f, 0.85f), shadowStrength = 0.35f,
            ambSky = new Color(0.3f, 0.32f, 0.37f), ambEquator = new Color(0.27f, 0.28f, 0.3f), ambGround = new Color(0.16f, 0.16f, 0.17f),
            fogColor = new Color(0.34f, 0.36f, 0.4f), fogDensity = 0.0024f,
            cloudColor = new Color(0.36f, 0.37f, 0.4f), cloudShade = new Color(0.18f, 0.19f, 0.21f), cloudOpacity = 1f, cloudCoverage = 1f,
        };
        [Tooltip("Revision15 title screen only: dusk before the defence - low warm sun under a heavy deck, cool shadows, " +
                 "warm haze (bold silhouettes, calm sky behind the menu). Blends to the battle overcast when the title ends.")]
        public Look titleDusk = new Look
        {
            skyTint = new Color(0.3f, 0.32f, 0.4f), ground = new Color(0.2f, 0.18f, 0.17f), exposure = 0.72f, atmosphere = 1.35f,
            sunIntensity = 0.95f, sunColor = new Color(1f, 0.64f, 0.4f), shadowStrength = 0.8f,
            ambSky = new Color(0.3f, 0.34f, 0.44f), ambEquator = new Color(0.42f, 0.34f, 0.3f), ambGround = new Color(0.15f, 0.14f, 0.14f),
            fogColor = new Color(0.46f, 0.39f, 0.37f), fogDensity = 0.0021f,
            cloudColor = new Color(0.86f, 0.62f, 0.46f), cloudShade = new Color(0.24f, 0.24f, 0.3f), cloudOpacity = 0.95f, cloudCoverage = 0.72f,
        };
        public float victoryTransition = 4.5f, defeatTransition = 2.5f;
        private bool titleLook;

        [Header("Rain")]
        public float rainRate = 2600f;
        [Tooltip("Rain box around the camera (m).")]
        public float rainArea = 170f, rainHeight = 70f;
        public float rainSpeed = 95f;
        [Range(0f, 1f)] public float rainVolume = 0.55f;

        public enum Weather { Overcast, Clearing, Storm }
        public Weather Current { get; private set; } = Weather.Overcast;
        public float Blend01 => blend;

        private Look from, to, now;
        private float blend = 1f, blendTime = 1f;
        private Material skyMat, domeMat;
        private Transform dome;
        private Light sun;
        private ParticleSystem rain;
        private AudioSource rainAudio;
        private float rainTarget;
        private static readonly int SkyTintId = Shader.PropertyToID("_SkyTint"), GroundId = Shader.PropertyToID("_GroundColor"),
            ExposureId = Shader.PropertyToID("_Exposure"), AtmosId = Shader.PropertyToID("_AtmosphereThickness"),
            ColorId = Shader.PropertyToID("_Color"), ShadeId = Shader.PropertyToID("_Shade"), CoverId = Shader.PropertyToID("_Coverage");

        private void OnEnable() => Instance = this;
        private void OnDisable() { if (Instance == this) Instance = null; }

        private void Start()
        {
            sun = RenderSettings.sun;
            if (!sun)
                foreach (var l in FindObjectsOfType<Light>()) if (l.type == LightType.Directional) { sun = l; break; }
            if (RenderSettings.skybox)
            {
                skyMat = new Material(RenderSettings.skybox) { name = RenderSettings.skybox.name + " (weather)" }; // the asset stays as it is
                RenderSettings.skybox = skyMat;
            }
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            BuildDome();
            from = to = now = overcast;
            blend = 1f;
            Apply(overcast);
        }

        /// <summary>Battle over: victory clears the sky, a defeat brings the storm and the rain.</summary>
        public void OnBattleEnd(bool victory)
        {
            if (Current != Weather.Overcast) return;
            Current = victory ? Weather.Clearing : Weather.Storm;
            from = now;
            to = victory ? clear : storm;
            blend = 0f;
            blendTime = Mathf.Max(0.1f, victory ? victoryTransition : defeatTransition);
            if (!victory) StartRain();
        }

        private void LateUpdate()
        {
            float udt = Time.unscaledDeltaTime;
            // Revision15: the title key art gets its own dusk look; leaving the title (same-scene start) blends back
            bool onTitle = CombatGameManager.OnTitle && Current == Weather.Overcast;
            if (onTitle != titleLook)
            {
                titleLook = onTitle;
                if (onTitle) { from = to = now = titleDusk; blend = 1f; Apply(now); }
                else if (Current == Weather.Overcast) { from = now; to = overcast; blend = 0f; blendTime = 1.5f; }
            }
            if (blend < 1f)
            {
                blend = Mathf.Min(1f, blend + udt / blendTime);
                float e = blend * blend * (3f - 2f * blend);
                now = Lerp(from, to, e);
                Apply(now);
            }
            var cam = Camera.main;
            if (cam)
            {
                if (dome)
                {
                    dome.position = cam.transform.position;
                    float r = cam.farClipPlane * 0.86f;
                    dome.localScale = Vector3.one * r * 2f;
                }
                if (rain) rain.transform.position = cam.transform.position + Vector3.up * rainHeight * 0.6f;
            }
            if (rainAudio)
            {
                rainAudio.volume = Mathf.MoveTowards(rainAudio.volume, rainTarget, udt * 0.35f);
                if (!rainAudio.isPlaying && rainTarget > 0f) rainAudio.Play();
            }
        }

        private static Look Lerp(Look a, Look b, float t)
        {
            return new Look
            {
                skyTint = Color.Lerp(a.skyTint, b.skyTint, t), ground = Color.Lerp(a.ground, b.ground, t),
                exposure = Mathf.Lerp(a.exposure, b.exposure, t), atmosphere = Mathf.Lerp(a.atmosphere, b.atmosphere, t),
                sunIntensity = Mathf.Lerp(a.sunIntensity, b.sunIntensity, t), sunColor = Color.Lerp(a.sunColor, b.sunColor, t),
                shadowStrength = Mathf.Lerp(a.shadowStrength, b.shadowStrength, t),
                ambSky = Color.Lerp(a.ambSky, b.ambSky, t), ambEquator = Color.Lerp(a.ambEquator, b.ambEquator, t), ambGround = Color.Lerp(a.ambGround, b.ambGround, t),
                fogColor = Color.Lerp(a.fogColor, b.fogColor, t), fogDensity = Mathf.Lerp(a.fogDensity, b.fogDensity, t),
                cloudColor = Color.Lerp(a.cloudColor, b.cloudColor, t), cloudShade = Color.Lerp(a.cloudShade, b.cloudShade, t),
                cloudOpacity = Mathf.Lerp(a.cloudOpacity, b.cloudOpacity, t), cloudCoverage = Mathf.Lerp(a.cloudCoverage, b.cloudCoverage, t),
            };
        }

        private void Apply(Look l)
        {
            if (skyMat)
            {
                if (skyMat.HasProperty(SkyTintId)) skyMat.SetColor(SkyTintId, l.skyTint);
                if (skyMat.HasProperty(GroundId)) skyMat.SetColor(GroundId, l.ground);
                if (skyMat.HasProperty(ExposureId)) skyMat.SetFloat(ExposureId, l.exposure);
                if (skyMat.HasProperty(AtmosId)) skyMat.SetFloat(AtmosId, l.atmosphere);
            }
            if (sun)
            {
                sun.intensity = l.sunIntensity;
                sun.color = l.sunColor;
                sun.shadowStrength = l.shadowStrength;
            }
            RenderSettings.ambientSkyColor = l.ambSky;
            RenderSettings.ambientEquatorColor = l.ambEquator;
            RenderSettings.ambientGroundColor = l.ambGround;
            RenderSettings.fogColor = l.fogColor;
            RenderSettings.fogDensity = l.fogDensity;
            if (domeMat)
            {
                var c = l.cloudColor;
                c.a = l.cloudOpacity;
                domeMat.SetColor(ColorId, c);
                domeMat.SetColor(ShadeId, l.cloudShade);
                domeMat.SetFloat(CoverId, l.cloudCoverage);
            }
        }

        // ------------------------------------------------------------------ cloud dome

        private void BuildDome()
        {
            var sh = cloudShader ? cloudShader : Shader.Find("CowMeat/CloudDome");
            if (!sh) { Debug.LogWarning("[WeatherDirector] CowMeat/CloudDome shader missing: no cloud layer."); return; }
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "WeatherCloudDome";
            Destroy(go.GetComponent<Collider>());
            go.layer = 2;
            var r = go.GetComponent<Renderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            domeMat = new Material(sh) { name = "CloudDome (runtime)", mainTexture = NoiseTexture(256) };
            domeMat.mainTextureScale = new Vector2(5f, 2.5f);
            r.sharedMaterial = domeMat;
            dome = go.transform;
        }

        /// <summary>Tileable fractal noise (4 octaves of periodic value noise), white = thick cloud.</summary>
        private static Texture2D NoiseTexture(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.R8, true) { wrapMode = TextureWrapMode.Repeat, name = "CloudNoise" };
            var px = new Color[n * n];
            var rnd = new System.Random(1234);
            int[] cells = { 4, 8, 16, 32 };
            float[] amp = { 0.5f, 0.27f, 0.15f, 0.08f };
            var grids = new float[cells.Length][];
            for (int o = 0; o < cells.Length; o++)
            {
                grids[o] = new float[cells[o] * cells[o]];
                for (int i = 0; i < grids[o].Length; i++) grids[o][i] = (float)rnd.NextDouble();
            }
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float v = 0f;
                    for (int o = 0; o < cells.Length; o++)
                    {
                        int c = cells[o];
                        float fx = (float)x / n * c, fy = (float)y / n * c;
                        int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
                        float tx = fx - x0, ty = fy - y0;
                        tx = tx * tx * (3f - 2f * tx); ty = ty * ty * (3f - 2f * ty);
                        float G(int gx, int gy) => grids[o][((gy % c + c) % c) * c + ((gx % c + c) % c)];
                        float a = Mathf.Lerp(G(x0, y0), G(x0 + 1, y0), tx), b = Mathf.Lerp(G(x0, y0 + 1), G(x0 + 1, y0 + 1), tx);
                        v += Mathf.Lerp(a, b, ty) * amp[o];
                    }
                    px[y * n + x] = new Color(v, v, v, 1f);
                }
            t.SetPixels(px);
            t.Apply(true);
            return t;
        }

        // ------------------------------------------------------------------ rain

        private void StartRain()
        {
            if (!rain) BuildRain();
            rain.Play();
            rainTarget = rainVolume;
        }

        private void BuildRain()
        {
            var go = new GameObject("WeatherRain");
            rain = go.AddComponent<ParticleSystem>();
            rain.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = rain.main;
            main.useUnscaledTime = true; // never frozen by slow motion / pause-like states
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.loop = true;
            main.startLifetime = rainHeight * 1.1f / rainSpeed;
            main.startSpeed = 0f;
            main.startSize = 0.22f;
            main.startColor = new Color(0.72f, 0.76f, 0.84f, 0.45f);
            main.maxParticles = Mathf.CeilToInt(rainRate * rainHeight * 1.2f / rainSpeed) + 200;
            main.gravityModifier = 0f;
            var em = rain.emission;
            em.rateOverTime = rainRate;
            var sh = rain.shape;
            sh.shapeType = ParticleSystemShapeType.Box;
            sh.scale = new Vector3(rainArea, 1f, rainArea);
            var vel = rain.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(-6f, -3f);
            vel.y = new ParticleSystem.MinMaxCurve(-rainSpeed * 1.1f, -rainSpeed * 0.9f);
            vel.z = new ParticleSystem.MinMaxCurve(1f, 3f);
            var r = rain.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.035f;
            r.lengthScale = 1f;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            var mshader = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            if (!mshader) mshader = Shader.Find("Sprites/Default");
            r.sharedMaterial = new Material(mshader) { name = "Rain" };

            rainAudio = go.AddComponent<AudioSource>();
            rainAudio.clip = RainClip();
            rainAudio.loop = true;
            rainAudio.spatialBlend = 0f;
            rainAudio.volume = 0f;
            rainAudio.ignoreListenerPause = true;
        }

        /// <summary>Procedural rain loop: filtered noise with a soft patter of drops (2 s, seamless).</summary>
        private static AudioClip RainClip()
        {
            const int rate = 22050, len = rate * 2;
            var d = new float[len];
            var rnd = new System.Random(77);
            float lp = 0f, lp2 = 0f;
            for (int i = 0; i < len; i++)
            {
                float w = (float)rnd.NextDouble() * 2f - 1f;
                lp += (w - lp) * 0.35f;      // hiss
                lp2 += (w - lp2) * 0.05f;    // rumble
                float drop = rnd.NextDouble() < 0.0025 ? ((float)rnd.NextDouble() * 0.6f) : 0f;
                d[i] = lp * 0.35f + lp2 * 0.5f + drop;
            }
            // seamless loop: crossfade the last 0.1 s into the start
            int fade = rate / 10;
            for (int i = 0; i < fade; i++)
            {
                float k = (float)i / fade;
                d[len - fade + i] = Mathf.Lerp(d[len - fade + i], d[i], k);
            }
            var clip = AudioClip.Create("RainLoop", len, 1, rate, false);
            clip.SetData(d, 0);
            return clip;
        }
    }
}
