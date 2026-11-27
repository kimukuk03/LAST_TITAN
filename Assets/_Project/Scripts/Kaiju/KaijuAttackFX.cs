using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// Revision08 kaiju attack visuals (Built-in pipeline, no external assets): additive TrailRenderers on the real bones
    /// (claw tips, tail), short bright billboard bursts, glowing ground rings (KaijuShockwave + glow line) and the existing
    /// pooled dust / debris / sparks at a larger scale. Only active when the scene's kaiju has enhancedFx on (Revision08
    /// scenes); older scenes look exactly as before.
    /// </summary>
    public static class KaijuAttackFX
    {
        /// <summary>The scene's kaiju asks for the Revision08 attack visuals.</summary>
        public static bool Enhanced => KaijuController.Instance && KaijuController.Instance.enhancedFx;

        private static Material additive, burstMat;
        private static Texture2D soft;
        private static readonly int TintId = Shader.PropertyToID("_TintColor");

        public static Material Additive
        {
            get
            {
                if (additive) return additive;
                var sh = Shader.Find("Legacy Shaders/Particles/Additive");
                if (!sh) sh = Shader.Find("Sprites/Default");
                additive = new Material(sh) { name = "KaijuFxAdditive" };
                if (additive.HasProperty(TintId)) additive.SetColor(TintId, new Color(0.5f, 0.5f, 0.5f, 0.5f));
                return additive;
            }
        }

        private static Material BurstMaterial
        {
            get
            {
                if (burstMat) return burstMat;
                if (!soft) soft = DebrisManager.CreateSoftTexture(64);
                burstMat = new Material(Additive) { name = "KaijuFxBurst", mainTexture = soft };
                return burstMat;
            }
        }

        // ------------------------------------------------------------------ trails

        /// <summary>
        /// Additive trail on a bone (created once, toggled with emitting). Colour fades from <paramref name="head"/> at
        /// the bone to transparent at the end; width tapers.
        /// </summary>
        public static TrailRenderer Trail(Transform bone, string name, Vector3 localOffset, float width, float time, Color head, Color tail)
        {
            if (!bone) return null;
            var t = bone.Find(name);
            TrailRenderer tr;
            if (t) tr = t.GetComponent<TrailRenderer>();
            else
            {
                var go = new GameObject(name);
                go.transform.SetParent(bone, false);
                go.transform.localPosition = localOffset;
                tr = go.AddComponent<TrailRenderer>();
                tr.sharedMaterial = Additive;
                tr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                tr.receiveShadows = false;
                tr.minVertexDistance = 0.8f;
                tr.numCapVertices = 2;
                tr.alignment = LineAlignment.View;
                tr.emitting = false;
            }
            tr.time = time;
            tr.widthMultiplier = width;
            tr.widthCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0.1f));
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(head, 0f), new GradientColorKey(tail, 1f) },
                      new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.6f, 0.35f), new GradientAlphaKey(0f, 1f) });
            tr.colorGradient = g;
            return tr;
        }

        public static void SetEmitting(TrailRenderer t, bool on)
        {
            if (!t) return;
            if (on && !t.emitting) t.Clear();
            t.emitting = on;
        }

        // ------------------------------------------------------------------ bursts

        /// <summary>Short bright billboard flash (expands and fades in <paramref name="time"/> s) + a point light.</summary>
        public static void Burst(Vector3 p, Color c, float size, float time = 0.22f, bool light = true)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "KaijuFxBurst";
            Object.Destroy(go.GetComponent<Collider>());
            go.layer = 2;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = BurstMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            var b = go.AddComponent<FxBurst>();
            b.Init(p, c, size, time);
            if (light) CombatFX.Flash(p, c, 6f + size * 0.15f, size * 2.2f, time * 0.8f);
        }

        private class FxBurst : MonoBehaviour
        {
            private Vector3 pos;
            private Color color;
            private float size, time, t;
            private Renderer r;
            private MaterialPropertyBlock mpb;

            public void Init(Vector3 p, Color c, float s, float tt)
            {
                pos = p; color = c; size = s; time = Mathf.Max(0.05f, tt);
                r = GetComponent<Renderer>();
                mpb = new MaterialPropertyBlock();
                Apply();
            }

            private void LateUpdate()
            {
                t += Time.deltaTime;
                if (t >= time) { Destroy(gameObject); return; }
                Apply();
            }

            private void Apply()
            {
                float u = t / time;
                var cam = Camera.main;
                transform.position = pos;
                if (cam) transform.rotation = Quaternion.LookRotation(transform.position - cam.transform.position);
                transform.localScale = Vector3.one * size * Mathf.Lerp(0.55f, 1.25f, Mathf.Sqrt(u));
                var c = color * (1f - u * u);
                c.a = 1f - u;
                mpb.SetColor(TintId, c);
                r.SetPropertyBlock(mpb);
            }
        }

        // ------------------------------------------------------------------ rings

        /// <summary>Visual-only glowing ring along the ground (or at a height above <paramref name="center"/>).</summary>
        public static void Ring(Vector3 center, float startRadius, float maxRadius, float speed, Color color, float width, float height, bool dust)
        {
            KaijuShockwave.Spawn(null, center, new KaijuShockwave.Settings
            {
                startRadius = startRadius, maxRadius = maxRadius, speed = speed, color = color,
                lineWidth = width, lineHeight = height, dust = dust, glow = 2.2f,
            });
        }

        /// <summary>Pulsing ground ring showing an attack's reach (telegraph), removed after <paramref name="time"/> s.</summary>
        public static void RangeRing(Transform follow, float radius, Color color, float time)
        {
            var go = new GameObject("KaijuFxRange");
            var rr = go.AddComponent<RangeRingFx>();
            rr.Init(follow, radius, color, time);
        }

        private class RangeRingFx : MonoBehaviour
        {
            private Transform follow;
            private float radius, time, t;
            private Color color;
            private LineRenderer line;
            private const int Seg = 64;

            public void Init(Transform f, float r, Color c, float tt)
            {
                follow = f; radius = r; color = c; time = tt;
                line = gameObject.AddComponent<LineRenderer>();
                line.sharedMaterial = Additive;
                line.loop = true;
                line.positionCount = Seg;
                line.useWorldSpace = true;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.widthMultiplier = 3.5f;
            }

            private void LateUpdate()
            {
                t += Time.deltaTime;
                if (t >= time || !follow) { Destroy(gameObject); return; }
                var c0 = follow.position;
                float pulse = 0.55f + 0.45f * Mathf.Sin(t * 18f);
                var c = color * pulse;
                c.a = Mathf.Clamp01(1f - (t / time) * 0.4f);
                line.startColor = line.endColor = c;
                for (int i = 0; i < Seg; i++)
                {
                    float a = i * Mathf.PI * 2f / Seg;
                    line.SetPosition(i, new Vector3(c0.x + Mathf.Cos(a) * radius, c0.y + 1.2f, c0.z + Mathf.Sin(a) * radius));
                }
            }
        }

        // ------------------------------------------------------------------ warning icon (Revision09 debris marker)

        private static Texture2D warnIcon;

        /// <summary>Red warning triangle, dark outline, white exclamation mark (generated once, 128 px, transparent outside).</summary>
        public static Texture2D WarningIcon
        {
            get
            {
                if (warnIcon) return warnIcon;
                const int N = 128;
                var t = new Texture2D(N, N, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "WarnIcon" };
                var px = new Color32[N * N];
                // triangle: apex top centre, base at the bottom (texture y up)
                Vector2 A = new Vector2(64f, 120f), B = new Vector2(6f, 12f), C = new Vector2(122f, 12f);
                float Edge(Vector2 p, Vector2 a, Vector2 b)
                {
                    var ab = b - a;
                    return (ab.x * (p.y - a.y) - ab.y * (p.x - a.x)) / ab.magnitude;
                }
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        // signed distance inside the triangle (min distance to the three edges; >0 inside)
                        float d = Mathf.Min(Edge(p, A, B), Mathf.Min(Edge(p, B, C), Edge(p, C, A))); // vertices counter-clockwise: > 0 inside
                        Color c = Color.clear;
                        if (d > -1.5f)
                        {
                            float a = Mathf.Clamp01(d + 1.5f);
                            c = d < 7f ? new Color(0.08f, 0.02f, 0.02f, a) : new Color(0.92f, 0.08f, 0.06f, 1f); // outline / red fill
                            // exclamation mark: bar + dot
                            bool bar = Mathf.Abs(x - 64f) < 7.5f && y > 44f && y < 96f;
                            bool dot = (new Vector2(x, y) - new Vector2(64f, 31f)).magnitude < 8.5f;
                            if (d >= 7f && (bar || dot)) c = new Color(1f, 0.97f, 0.9f, 1f);
                        }
                        px[y * N + x] = c;
                    }
                t.SetPixels32(px);
                t.Apply();
                warnIcon = t;
                return t;
            }
        }

        private static Texture2D warnIconR11, warnArrow;

        /// <summary>
        /// Revision11 thrown-debris warning sign (drawn here, no external image): thick red triangle border with rounded
        /// corners, white inside, bold red '!' (bar + dot), thin dark outer rim so it reads on sky and on concrete.
        /// </summary>
        public static Texture2D WarningIconR11
        {
            get
            {
                if (warnIconR11) return warnIconR11;
                const int N = 256;
                var t = new Texture2D(N, N, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "WarnIconR11", filterMode = FilterMode.Trilinear };
                var px = new Color32[N * N];
                // inset triangle; rounded by measuring the distance to a smaller triangle (offset outward by the radius)
                const float Round = 14f;
                Vector2 A = new Vector2(128f, 236f - Round), B = new Vector2(14f + Round * 1.2f, 22f + Round * 0.6f), C = new Vector2(242f - Round * 1.2f, 22f + Round * 0.6f);
                float Edge(Vector2 p, Vector2 a, Vector2 b)
                {
                    var ab = b - a;
                    return (ab.x * (p.y - a.y) - ab.y * (p.x - a.x)) / ab.magnitude;
                }
                float SegDist(Vector2 p, Vector2 a, Vector2 b)
                {
                    var ab = b - a;
                    float u = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
                    return (a + ab * u - p).magnitude;
                }
                var red = new Color(0.86f, 0.06f, 0.05f, 1f);
                var rim = new Color(0.12f, 0.02f, 0.02f, 1f);
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        bool inside = Edge(p, A, B) >= 0f && Edge(p, B, C) >= 0f && Edge(p, C, A) >= 0f;
                        float de = Mathf.Min(SegDist(p, A, B), Mathf.Min(SegDist(p, B, C), SegDist(p, C, A)));
                        float sd = inside ? -de : de;     // signed distance to the core triangle
                        float d = sd - Round;             // rounded outline at distance Round
                        Color c = Color.clear;
                        if (d < 1.5f)
                        {
                            float a = Mathf.Clamp01(1.5f - d);
                            if (d > -4f) c = new Color(rim.r, rim.g, rim.b, a * 0.9f);  // dark outer rim
                            else if (d > -26f) c = red;                                  // thick red border
                            else c = Color.white;                                         // white field
                            if (d <= -26f && d > -27.5f) c = Color.Lerp(red, Color.white, (-26f - d) / 1.5f);
                            // red '!': tapered bar + round dot
                            float barW = Mathf.Lerp(9f, 13f, Mathf.InverseLerp(92f, 186f, y));
                            bool bar = Mathf.Abs(x + 0.5f - 128f) < barW && y > 92f && y < 186f;
                            bool barCap = (p - new Vector2(128f, 186f)).magnitude < 13f && y >= 186f;
                            bool dot = (p - new Vector2(128f, 66f)).magnitude < 14f;
                            if (d <= -26f && (bar || barCap || dot)) c = red;
                        }
                        px[y * N + x] = c;
                    }
                t.SetPixels32(px);
                t.Apply(true);
                warnIconR11 = t;
                return t;
            }
        }

        /// <summary>Red arrow head (points up in the texture) for the off-screen debris warning.</summary>
        public static Texture2D WarningArrow
        {
            get
            {
                if (warnArrow) return warnArrow;
                const int N = 64;
                var t = new Texture2D(N, N, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "WarnArrow" };
                var px = new Color32[N * N];
                Vector2 A = new Vector2(32f, 60f), B = new Vector2(4f, 8f), C = new Vector2(60f, 8f);
                float Edge(Vector2 p, Vector2 a, Vector2 b)
                {
                    var ab = b - a;
                    return (ab.x * (p.y - a.y) - ab.y * (p.x - a.x)) / ab.magnitude;
                }
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        float d = Mathf.Min(Edge(p, A, B), Mathf.Min(Edge(p, B, C), Edge(p, C, A)));
                        // notch at the base so it reads as an arrow head
                        if (Edge(p, B, new Vector2(32f, 24f)) < 0f && Edge(p, new Vector2(32f, 24f), C) < 0f) d = -1f;
                        Color c = Color.clear;
                        if (d > -1.5f) c = d < 3f ? new Color(0.12f, 0.02f, 0.02f, Mathf.Clamp01(d + 1.5f)) : new Color(0.9f, 0.06f, 0.05f, 1f);
                        px[y * N + x] = c;
                    }
                t.SetPixels32(px);
                t.Apply(true);
                warnArrow = t;
                return t;
            }
        }

        // ------------------------------------------------------------------ composite impacts

        /// <summary>Something heavy (robot, thrown slab) smashed into a building: big concrete burst.</summary>
        public static void BuildingImpact(Vector3 p, Vector3 normal, float strength)
        {
            float k = Mathf.Clamp(strength, 0.5f, 2f);
            var dm = DebrisManager.Instance;
            dm.EmitCloud(p + normal * 4f, 14f * k, Mathf.RoundToInt(10 * k), 10f * k);
            dm.EmitChunks(new Bounds(p, Vector3.one * 12f * k), normal * 10f + Vector3.up * 8f, 12f, Mathf.RoundToInt(14 * k));
            dm.EmitChips(p, Vector3.one * 8f * k, Mathf.RoundToInt(24 * k));
            Burst(p + normal * 3f, new Color(1f, 0.75f, 0.45f), 30f * k, 0.25f);
            CombatFX.Sparks(p, new Color(1f, 0.8f, 0.5f), Mathf.RoundToInt(30 * k), 45f);
        }

        /// <summary>Kaiju strike landing on the robot: hot flash, sparks, small shock ring.</summary>
        public static void RobotImpact(Vector3 p, Color c, float strength)
        {
            float k = Mathf.Clamp(strength, 0.5f, 2.5f);
            Burst(p, c, 34f * k, 0.2f);
            Burst(p, Color.white, 14f * k, 0.12f, false);
            CombatFX.Sparks(p, Color.Lerp(c, Color.white, 0.4f), Mathf.RoundToInt(40 * k), 60f);
            Ring(new Vector3(p.x, 0f, p.z), 4f, 35f * k, 110f, new Color(1f, 0.7f, 0.45f, 1f), 3f, p.y * 0.5f, false);
        }
    }
}
