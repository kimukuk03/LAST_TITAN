using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>Beam visuals only: telegraph aim laser, beam core/glow lines, impact flash + lights. World-space lines.</summary>
    public class KaijuBeam : MonoBehaviour
    {
        public LineRenderer aimLine;
        public LineRenderer coreLine;
        public LineRenderer glowLine;
        public Transform impact;
        public Light impactLight;
        public Light mouthLight;

        public Color beamColor = new Color(0.55f, 0.45f, 1f);
        public Color aimColor = new Color(1f, 0.15f, 0.1f);
        public Color lockColor = new Color(1f, 0.9f, 0.3f);
        public float coreWidth = 5f;
        public float glowWidth = 13f;
        public float impactSize = 16f;

        [Header("Look")]
        [Tooltip("Outer energy-flow layer (scrolling streak texture) width multiplier of glowWidth.")]
        public float flowWidthScale = 1.35f;
        public float flowScroll = 7f;

        private AudioSource loop;
        private LineRenderer flowLine;
        private Material flowMat;
        private float nextChunks;
        private float nextImpactFx;
        private Transform orb;
        private Material orbMat;
        private static readonly int TintId = Shader.PropertyToID("_TintColor");

        private void Awake()
        {
            // Charge orb: a copy of the impact sphere (same additive material, own instance for its colour).
            if (impact)
            {
                var go = Instantiate(impact.gameObject, transform);
                go.name = "ChargeOrb";
                orb = go.transform;
                var r = go.GetComponent<Renderer>();
                if (r) { orbMat = new Material(r.sharedMaterial); r.sharedMaterial = orbMat; }
            }
            // Outer energy flow: a third, wider line with a scrolling streak texture around the glow (additive).
            if (glowLine)
            {
                var go = new GameObject("BeamFlow");
                go.transform.SetParent(transform, false);
                flowLine = go.AddComponent<LineRenderer>();
                flowLine.useWorldSpace = true;
                flowLine.positionCount = 2;
                flowLine.numCapVertices = 4;
                flowLine.textureMode = LineTextureMode.Tile;
                flowLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                flowLine.receiveShadows = false;
                flowMat = new Material(Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Sprites/Default")) { name = "BeamFlow" };
                flowMat.mainTexture = StreakTexture();
                flowMat.mainTextureScale = new Vector2(0.04f, 1f); // one streak tile per 25 m
                flowLine.sharedMaterial = flowMat;
                flowLine.enabled = false;
            }
            HideAll();
        }

        /// <summary>Soft horizontal streaks across the beam (tiles along it): reads as energy flowing out of the mouth.</summary>
        private static Texture2D StreakTexture()
        {
            const int W = 128, H = 32;
            var t = new Texture2D(W, H, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Repeat };
            var rnd = new System.Random(7);
            var streaks = new float[6, 3];
            for (int i = 0; i < 6; i++) { streaks[i, 0] = (float)rnd.NextDouble(); streaks[i, 1] = 0.15f + 0.7f * (float)rnd.NextDouble(); streaks[i, 2] = 0.2f + 0.5f * (float)rnd.NextDouble(); }
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float v = y / (float)(H - 1), u = x / (float)W;
                    float edge = Mathf.Sin(v * Mathf.PI); // fades at the beam's edges
                    float a = 0f;
                    for (int i = 0; i < 6; i++)
                    {
                        float dv = Mathf.Abs(v - streaks[i, 1]) * 9f;
                        float du = Mathf.Repeat(u - streaks[i, 0], 1f);
                        a += Mathf.Exp(-dv * dv) * Mathf.Clamp01(1f - du / streaks[i, 2]) * Mathf.Clamp01(du * 12f);
                    }
                    a = Mathf.Clamp01(a * 0.9f + 0.18f) * edge;
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            t.Apply();
            return t;
        }

        /// <summary>
        /// Energy orb in front of the mouth (charge telegraph, then the root of the beam). size in metres,
        /// fill 0..1 = brightness, pulse 0..1 = throb; final = last moments of the charge (white flicker).
        /// </summary>
        public void ShowOrb(Vector3 position, float size, float fill, float pulse, bool final)
        {
            if (!orb) return;
            orb.gameObject.SetActive(true);
            orb.position = position;
            orb.localScale = Vector3.one * size;
            var c = Color.Lerp(beamColor, Color.white, 0.25f + 0.35f * pulse + (final && Mathf.Repeat(Time.time * 18f, 1f) < 0.5f ? 0.35f : 0f));
            float a = Mathf.Lerp(0.25f, 0.95f, fill);
            if (orbMat)
            {
                if (orbMat.HasProperty(TintId)) orbMat.SetColor(TintId, new Color(c.r * 0.5f, c.g * 0.5f, c.b * 0.5f, a * 0.5f));
                else orbMat.color = new Color(c.r, c.g, c.b, a);
            }
        }

        public void HideOrb()
        {
            if (orb) orb.gameObject.SetActive(false);
        }

        /// <summary>Charge start: rising charge sound.</summary>
        public void BeginCharge(Vector3 mouth) => CowMeat.Combat.CombatFX.Play(CowMeat.Combat.CombatFX.Sfx.Charge, mouth, 0.9f);

        /// <summary>During the charge (u 0..1): energy particles converge on the mouth, denser as it fills.</summary>
        public void ChargeFx(Vector3 mouth, float u) =>
            CowMeat.Combat.CombatFX.Charge(mouth, Color.Lerp(beamColor, Color.white, 0.35f), u);

        /// <summary>Beam start: muzzle flash, light camera kick, looping beam sound (stopped by HideBeam).</summary>
        public void BeginFire(Vector3 mouth)
        {
            CowMeat.Combat.CombatFX.Flash(mouth, beamColor, 12f, 120f, 0.3f);
            CowMeat.Player.ThirdPersonCamera.Shake(1.2f, 0.3f);
            loop = CowMeat.Combat.CombatFX.StartLoop(CowMeat.Combat.CombatFX.Sfx.BeamLoop, transform, 0.5f);
        }

        public void ShowAim(Vector3 from, Vector3 to, bool locked)
        {
            if (!aimLine) return;
            aimLine.enabled = true;
            aimLine.SetPosition(0, from);
            aimLine.SetPosition(1, to);
            bool blink = locked && Mathf.Repeat(Time.time * 16f, 1f) < 0.5f;
            var col = locked ? (blink ? Color.white : lockColor) : aimColor;
            aimLine.startColor = col;
            aimLine.endColor = col;
            float wdt = locked ? 1.2f : 0.5f;
            aimLine.startWidth = wdt;
            aimLine.endWidth = wdt;
        }

        public void HideAim()
        {
            if (aimLine) aimLine.enabled = false;
        }

        /// <summary>Charge glow at the mouth (0..1).</summary>
        public void SetMouthGlow(Vector3 mouthPos, float amount)
        {
            if (!mouthLight) return;
            mouthLight.enabled = amount > 0.01f;
            mouthLight.transform.position = mouthPos;
            mouthLight.intensity = amount * 8f;
            mouthLight.color = beamColor;
        }

        public void ShowBeam(Vector3 from, Vector3 to, bool impactVisible)
        {
            float flicker = Random.Range(0.9f, 1.1f);
            foreach (var lr in new[] { coreLine, glowLine, flowLine })
            {
                if (!lr) continue;
                lr.enabled = true;
                lr.SetPosition(0, from);
                lr.SetPosition(1, to);
            }
            if (coreLine)
            {
                // Sharp, nearly white core (thin enough that the fighters stay visible).
                coreLine.startWidth = coreWidth * 0.55f * flicker;
                coreLine.endWidth = coreWidth * 0.75f * flicker;
                coreLine.startColor = Color.white;
                coreLine.endColor = Color.Lerp(Color.white, beamColor, 0.15f);
            }
            if (glowLine)
            {
                // Bright glow layer in the beam colour hugging the core.
                glowLine.startWidth = glowWidth * 0.5f * flicker;
                glowLine.endWidth = glowWidth * 0.75f * flicker;
                var g = Color.Lerp(beamColor, Color.white, 0.15f);
                g.a = 0.8f;
                glowLine.startColor = g;
                glowLine.endColor = new Color(g.r, g.g, g.b, 0.65f);
            }
            if (flowLine)
            {
                // Outer energy flow: wider, translucent, streaks scrolling away from the mouth.
                flowLine.startWidth = glowWidth * flowWidthScale * 0.8f;
                flowLine.endWidth = glowWidth * flowWidthScale * (1f + 0.08f * Mathf.Sin(Time.time * 20f));
                var f = beamColor;
                flowLine.startColor = new Color(f.r, f.g, f.b, 0.55f);
                flowLine.endColor = new Color(f.r, f.g, f.b, 0.35f);
                flowMat.mainTextureScale = new Vector2(Vector3.Distance(from, to) / 25f, 1f);
                flowMat.mainTextureOffset = new Vector2(-Time.time * flowScroll * 0.1f, 0f);
            }
            if (impactVisible && Time.time >= nextImpactFx)
            {
                nextImpactFx = Time.time + 0.06f;
                var dir = (to - from).normalized;
                CowMeat.Combat.CombatFX.Sparks(to, Color.Lerp(beamColor, Color.white, 0.4f), 12, 45f);
                CowMeat.Combat.CombatFX.Flash(to - dir * 2f, Color.Lerp(beamColor, Color.white, 0.5f), 9f, 60f, 0.05f);
                var dm = CowMeat.Destruction.DebrisManager.Instance;
                dm.EmitDust(to, 6f, 4);
                if (Time.time >= nextChunks)
                {
                    // Where it bites into a building: concrete chunks / debris thrown back out of the impact.
                    nextChunks = Time.time + 0.15f;
                    dm.EmitChunks(new Bounds(to, Vector3.one * 4f), -dir * 10f + Vector3.up * 6f, 8f, 5);
                    dm.EmitChips(to, Vector3.one * 3f, 8);
                }
            }
            if (impact)
            {
                impact.gameObject.SetActive(impactVisible);
                impact.position = to;
                impact.localScale = Vector3.one * impactSize * Random.Range(0.75f, 1.25f);
            }
            if (impactLight)
            {
                impactLight.enabled = true;
                impactLight.transform.position = to - (to - from).normalized * 3f;
                impactLight.intensity = Random.Range(5f, 8f);
                impactLight.color = beamColor;
            }
            SetMouthGlow(from, 1.6f); // strong light at the mouth while it fires
        }

        public void HideBeam()
        {
            if (coreLine) coreLine.enabled = false;
            if (glowLine) glowLine.enabled = false;
            if (flowLine) flowLine.enabled = false;
            if (impact) impact.gameObject.SetActive(false);
            if (impactLight) impactLight.enabled = false;
            if (mouthLight) mouthLight.enabled = false;
            if (loop) loop.Stop();
            HideOrb();
        }

        public void HideAll()
        {
            HideAim();
            HideBeam();
        }
    }
}
