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

        /// <summary>
        /// Revision15: the reach ring reads as a debug range circle, so it is drawn only while a lab (KaijuAttackLab /
        /// VFXLab) is running; battle scenes never show it (the attack's own windup / trails remain the telegraph).
        /// </summary>
        public static bool LabRangeRings;

        /// <summary>Pulsing ground ring showing an attack's reach (lab only, see LabRangeRings), removed after <paramref name="time"/> s.</summary>
        public static void RangeRing(Transform follow, float radius, Color color, float time)
        {
            if (!LabRangeRings) return;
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

        // ------------------------------------------------------------------ warning icon (debris marker, Revision15 HUD style)

        // Revision15: the thrown-debris warning is drawn as a HUD overlay, not a road sign: a translucent red-orange
        // triangle (no white field), a bright orange stroke with a thin inner line and a soft outer glow, faint scan lines,
        // and an amber '!'. The off-screen arrow is an open chevron in the same tone. All generated here (no image).
        private static readonly Color HudWarnStroke = new Color(1f, 0.42f, 0.14f);
        private static readonly Color HudWarnFill = new Color(0.95f, 0.2f, 0.06f);
        private static readonly Color HudWarnMark = new Color(1f, 0.74f, 0.3f);

        private static Texture2D warnIcon, warnArrow;

        /// <summary>Small debris marker (Revision09 slabs): the same HUD triangle as the large one.</summary>
        public static Texture2D WarningIcon => WarningIconR11;

        /// <summary>HUD warning triangle (256 px, transparent outside, no white): translucent fill, stroke, glow, amber '!'.</summary>
        public static Texture2D WarningIconR11
        {
            get
            {
                if (warnIcon) return warnIcon;
                const int N = 256;
                var t = new Texture2D(N, N, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "HudWarnIcon", filterMode = FilterMode.Trilinear };
                var px = new Color32[N * N];
                // rounded triangle = distance to a smaller core triangle minus the corner radius
                const float Round = 12f;
                Vector2 A = new Vector2(128f, 230f - Round), B = new Vector2(20f + Round * 1.2f, 26f + Round * 0.6f), C = new Vector2(236f - Round * 1.2f, 26f + Round * 0.6f);
                const float Stroke = 9f, Glow = 12f;
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        bool inside = EdgeSide(p, A, B) >= 0f && EdgeSide(p, B, C) >= 0f && EdgeSide(p, C, A) >= 0f;
                        float de = Mathf.Min(SegDist(p, A, B), Mathf.Min(SegDist(p, B, C), SegDist(p, C, A)));
                        float d = (inside ? -de : de) - Round; // < 0 inside the rounded triangle
                        var col = Color.clear;
                        if (d > 0f)
                        {
                            float g = Mathf.Clamp01(1f - d / Glow);
                            col = WithA(HudWarnStroke, 0.32f * g * g); // soft outer glow
                        }
                        else
                        {
                            // translucent fill with faint scan lines (HUD, not a painted sign)
                            float scan = (y / 3) % 2 == 0 ? 0.05f : 0f;
                            col = WithA(HudWarnFill, 0.2f + scan);
                            // inner thin line, a few px inside the stroke
                            float inner = 1f - Mathf.Clamp01(Mathf.Abs(d + Stroke + 5f) - 0.8f);
                            col = Over(WithA(HudWarnStroke, 0.55f * inner), col);
                        }
                        // main stroke (anti-aliased on both sides)
                        float s = Mathf.Clamp01(0.5f - d) * Mathf.Clamp01(d + Stroke + 0.5f);
                        col = Over(WithA(Color.Lerp(HudWarnStroke, Color.white, 0.12f), 0.95f * s), col);
                        if (d < -Stroke)
                        {
                            // '!': tapered bar (capsule) + round dot, amber with a faint halo
                            float bar = SegDist(p, new Vector2(128f, 104f), new Vector2(128f, 176f)) - Mathf.Lerp(8f, 11.5f, Mathf.InverseLerp(104f, 176f, y));
                            float dot = (p - new Vector2(128f, 72f)).magnitude - 11f;
                            float m = Mathf.Min(bar, dot);
                            if (m < 6f) col = Over(WithA(HudWarnMark, 0.28f * Mathf.Clamp01(1f - m / 6f)), col);
                            col = Over(WithA(HudWarnMark, 0.95f * Mathf.Clamp01(0.5f - m)), col);
                        }
                        px[y * N + x] = col;
                    }
                t.SetPixels32(px);
                t.Apply(true);
                warnIcon = t;
                return t;
            }
        }

        /// <summary>Off-screen pointer (points up in the texture): an open HUD chevron in the warning tone, with glow.</summary>
        public static Texture2D WarningArrow
        {
            get
            {
                if (warnArrow) return warnArrow;
                const int N = 128;
                var t = new Texture2D(N, N, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "HudWarnArrow", filterMode = FilterMode.Trilinear };
                var px = new Color32[N * N];
                Vector2 L = new Vector2(22f, 42f), T = new Vector2(64f, 98f), R = new Vector2(106f, 42f);
                Vector2 L2 = new Vector2(38f, 22f), T2 = new Vector2(64f, 56f), R2 = new Vector2(90f, 22f);
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        float d1 = Mathf.Min(SegDist(p, L, T), SegDist(p, T, R)) - 7f;    // main chevron
                        float d2 = Mathf.Min(SegDist(p, L2, T2), SegDist(p, T2, R2)) - 4f; // trailing, fainter
                        var col = Color.clear;
                        float m = Mathf.Min(d1, d2);
                        if (m < 10f) col = WithA(HudWarnStroke, 0.3f * Mathf.Pow(Mathf.Clamp01(1f - m / 10f), 2f));
                        col = Over(WithA(HudWarnStroke, 0.5f * Mathf.Clamp01(0.5f - d2)), col);
                        col = Over(WithA(Color.Lerp(HudWarnStroke, Color.white, 0.12f), 0.95f * Mathf.Clamp01(0.5f - d1)), col);
                        px[y * N + x] = col;
                    }
                t.SetPixels32(px);
                t.Apply(true);
                warnArrow = t;
                return t;
            }
        }

        private static float EdgeSide(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            return (ab.x * (p.y - a.y) - ab.y * (p.x - a.x)) / ab.magnitude;
        }

        private static float SegDist(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            float u = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return (a + ab * u - p).magnitude;
        }

        private static Color WithA(Color c, float a) => new Color(c.r, c.g, c.b, Mathf.Clamp01(a));

        /// <summary>Straight-alpha "over" composite.</summary>
        private static Color Over(Color top, Color under)
        {
            float a = top.a + under.a * (1f - top.a);
            if (a <= 1e-5f) return Color.clear;
            var rgb = ((Vector4)top * top.a + (Vector4)under * under.a * (1f - top.a)) / a;
            return new Color(rgb.x, rgb.y, rgb.z, a);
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
