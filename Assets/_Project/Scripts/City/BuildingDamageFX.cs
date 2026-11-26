using System.Collections.Generic;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.City
{
    /// <summary>
    /// Visual damage reactions of a section-based building (added at runtime by Building, visuals only — health,
    /// colliders and city damage are untouched):
    ///  - hit: the struck section's mesh jolts briefly, chips / dust burst from the contact point;
    ///  - accumulated damage: the section darkens (soot) as its health drops, so focused fire visibly "wears" it;
    ///  - destroyed: the section's mesh does not just vanish — it sags, tilts and drops into a dust cloud over ~1 s,
    ///    then is hidden (the collider is already off, so gameplay is unchanged).
    /// Requires the visual parts to be non-static-batched (moved at runtime).
    /// </summary>
    [DisallowMultipleComponent]
    public class BuildingDamageFX : MonoBehaviour
    {
        public const float CollapseTime = 1.1f;
        private const float CollapseGravity = 38f;
        private const float MaxTint = 0.5f; // darkest soot multiplier at 0 health

        private class Part
        {
            public Transform t;
            public Vector3 basePos;
            public Quaternion baseRot;
            public Renderer r;
            public Color[] baseColors;
        }

        private class State
        {
            public BuildingSection section;
            public Part[] parts;
            public float shake;
            public Vector3 shakeDir;
            public bool collapsing;
            public float collapseT;
            public Vector3 tiltAxis, pivot, slide;
            public Bounds heapArea;
            public Material heapMat;
            public float heapY;
            public int heapCount;
            public float nextDust;
        }

        private readonly Dictionary<BuildingSection, State> states = new Dictionary<BuildingSection, State>();
        private readonly List<State> active = new List<State>();
        private static MaterialPropertyBlock mpb;
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private float nextChipTime;

        public static BuildingDamageFX For(Building b)
        {
            if (!b) return null;
            var fx = b.GetComponent<BuildingDamageFX>();
            return fx ? fx : b.gameObject.AddComponent<BuildingDamageFX>();
        }

        private State Get(BuildingSection s)
        {
            if (states.TryGetValue(s, out var st)) return st;
            var list = new List<Part>();
            foreach (var go in s.VisualParts)
            {
                if (!go) continue;
                var r = go.GetComponent<Renderer>();
                var p = new Part { t = go.transform, basePos = go.transform.position, baseRot = go.transform.rotation, r = r };
                if (r)
                {
                    var mats = r.sharedMaterials;
                    p.baseColors = new Color[mats.Length];
                    for (int i = 0; i < mats.Length; i++)
                        p.baseColors[i] = mats[i] && mats[i].HasProperty(ColorId) ? mats[i].color : Color.white;
                }
                list.Add(p);
            }
            st = new State { section = s, parts = list.ToArray() };
            states[s] = st;
            return st;
        }

        /// <summary>A surviving section was hit at <paramref name="point"/>: jolt + chips + soot by remaining health.</summary>
        public void Hit(BuildingSection s, Vector3 point, float amount)
        {
            if (!s || s.IsDestroyed) return;
            var st = Get(s);
            if (st.collapsing) return;
            float k = Mathf.Clamp01(amount / Mathf.Max(1f, s.MaxHealth));
            st.shake = Mathf.Max(st.shake, Mathf.Lerp(0.12f, 1.1f, Mathf.Sqrt(k * 3f)));
            var d = Random.insideUnitCircle.normalized;
            st.shakeDir = new Vector3(d.x, 0f, d.y);
            if (!active.Contains(st)) active.Add(st);
            ApplyTint(st, 1f - MaxTint * (1f - s.HealthRatio));

            // Chips / dust at the contact (throttled: a minigun burst does not flood the particle systems).
            if (Time.time >= nextChipTime)
            {
                nextChipTime = Time.time + 0.05f;
                var dm = DebrisManager.Instance;
                if (dm)
                {
                    dm.EmitChips(point, Vector3.one * Mathf.Lerp(1.5f, 4f, k), Mathf.RoundToInt(Mathf.Lerp(3f, 14f, k)));
                    if (k > 0.08f || Random.value < 0.35f) dm.EmitDust(point, Mathf.Lerp(2f, 6f, k), k > 0.15f ? 5 : 2);
                }
            }
        }

        /// <summary>The section was destroyed: its mesh sags / tilts / drops and is hidden when done.</summary>
        public void Collapse(BuildingSection s, Vector3 lean)
        {
            if (!s) return;
            var st = Get(s);
            if (st.collapsing) return;
            st.collapsing = true;
            st.collapseT = 0f;
            st.shake = 0f;
            lean.y = 0f;
            if (lean.sqrMagnitude < 1e-3f) { var d = Random.insideUnitCircle.normalized; lean = new Vector3(d.x, 0f, d.y); }
            lean.Normalize();
            st.tiltAxis = Vector3.Cross(Vector3.up, lean);
            st.slide = lean;
            var b = s.WorldBounds;
            st.pivot = new Vector3(b.center.x, b.min.y, b.center.z);
            ApplyTint(st, 1f - MaxTint);
            if (!active.Contains(st)) active.Add(st);

            // Real remains: big facade / concrete chunks fall out of the collapsing section (Rigidbody, capped).
            var rs = RubbleSystem.Instance;
            var mat = st.parts.Length > 0 && st.parts[0].r ? st.parts[0].r.sharedMaterial : null;
            int n = Mathf.Clamp(Mathf.RoundToInt(b.size.x * b.size.z * b.size.y / 4000f), 4, 10);
            for (int i = 0; i < n; i++)
            {
                var size = new Vector3(Random.Range(4f, 9f), Random.Range(2.5f, 6f), Random.Range(4f, 9f));
                var pos = new Vector3(Random.Range(b.min.x + 3f, b.max.x - 3f), Random.Range(b.min.y + 2f, b.max.y), Random.Range(b.min.z + 3f, b.max.z - 3f));
                var vel = lean * Random.Range(2f, 7f) + Random.insideUnitSphere * 3f + Vector3.down * 4f;
                rs.Spawn(pos, size, Random.rotation, vel, i % 2 == 0 ? mat : null, null, GetComponent<Building>());
            }
            st.heapArea = new Bounds(new Vector3(b.center.x, 0f, b.center.z), new Vector3(b.size.x * 0.9f, 1f, b.size.z * 0.9f));
            st.heapMat = mat;
            st.heapY = GetComponent<Building>() ? GetComponent<Building>().transform.position.y : 0f;
            st.heapCount = Mathf.Clamp(Mathf.RoundToInt(b.size.x * b.size.z / 90f), 3, 12);
        }

        /// <summary>Health reset (editor / debug): everything back in place and visible.</summary>
        public void ResetAll()
        {
            foreach (var st in states.Values)
            {
                foreach (var p in st.parts)
                {
                    if (!p.t) continue;
                    p.t.SetPositionAndRotation(p.basePos, p.baseRot);
                    if (p.r) { tints.Remove(p.r); p.r.SetPropertyBlock(null); }
                }
                st.collapsing = false;
                st.shake = 0f;
            }
            active.Clear();
        }

        private void ApplyTint(State st, float k)
        {
            foreach (var p in st.parts)
            {
                if (!p.r) continue;
                tints[p.r] = k;
                ApplyBlock(p.r);
            }
        }

        // ---- per-renderer property block: soot tint + breach holes / scorch marks (BuildingBreach)
        private readonly Dictionary<Renderer, float> tints = new Dictionary<Renderer, float>();
        private readonly Dictionary<Renderer, Color[]> baseColorCache = new Dictionary<Renderer, Color[]>();
        private Renderer[] allRenderers;
        private Vector4[] holeMin, holeMax, scorch;
        private int holeCount, scorchCount;
        private static readonly int HoleCountId = Shader.PropertyToID("_HoleCount"), HoleMinId = Shader.PropertyToID("_HoleMin"),
                                    HoleMaxId = Shader.PropertyToID("_HoleMax"), ScorchCountId = Shader.PropertyToID("_ScorchCount"),
                                    ScorchId = Shader.PropertyToID("_Scorch");

        /// <summary>Breach clip boxes and scorch marks for every renderer of the building (arrays are copied by Unity).</summary>
        public void SetBreach(Vector4[] min, Vector4[] max, int count, Vector4[] marks, int markCount)
        {
            holeMin = min; holeMax = max; holeCount = count; scorch = marks; scorchCount = markCount;
            var b = GetComponent<Building>();
            if (allRenderers == null && b && b.ActiveVisual) allRenderers = b.ActiveVisual.GetComponentsInChildren<Renderer>(true);
            if (allRenderers == null) return;
            foreach (var r in allRenderers) if (r) ApplyBlock(r);
        }

        private void ApplyBlock(Renderer r)
        {
            if (mpb == null) mpb = new MaterialPropertyBlock();
            if (!baseColorCache.TryGetValue(r, out var cols))
            {
                var mats = r.sharedMaterials;
                cols = new Color[mats.Length];
                for (int i = 0; i < mats.Length; i++) cols[i] = mats[i] && mats[i].HasProperty(ColorId) ? mats[i].color : Color.white;
                baseColorCache[r] = cols;
            }
            float k = tints.TryGetValue(r, out var t) ? t : 1f;
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                mpb.Clear();
                mpb.SetColor(ColorId, new Color(c.r * k, c.g * k * 0.97f, c.b * k * 0.94f, c.a));
                if (holeMin != null)
                {
                    mpb.SetFloat(HoleCountId, holeCount);
                    mpb.SetVectorArray(HoleMinId, holeMin);
                    mpb.SetVectorArray(HoleMaxId, holeMax);
                    mpb.SetFloat(ScorchCountId, scorchCount);
                    mpb.SetVectorArray(ScorchId, scorch);
                }
                r.SetPropertyBlock(mpb, i);
            }
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var st = active[i];
                if (st.collapsing)
                {
                    st.collapseT += dt;
                    float t = st.collapseT;
                    // Sag first (structure gives), then accelerate down; lean toward the hit side.
                    float drop = 0.5f * CollapseGravity * t * t;
                    float tilt = Mathf.Lerp(0f, 9f, Mathf.SmoothStep(0f, 1f, t / CollapseTime));
                    var rot = Quaternion.AngleAxis(tilt, st.tiltAxis);
                    var shudder = Mathf.Sin(t * 70f) * 0.35f * (1f - t / CollapseTime);
                    foreach (var p in st.parts)
                    {
                        if (!p.t) continue;
                        var rel = p.basePos - st.pivot;
                        p.t.SetPositionAndRotation(st.pivot + rot * rel + Vector3.down * drop + st.slide * (drop * 0.15f + shudder),
                                                   rot * p.baseRot);
                    }
                    if (t >= st.nextDust)
                    {
                        st.nextDust = t + 0.18f;
                        var b = st.section.WorldBounds;
                        var dm = DebrisManager.Instance;
                        if (dm) dm.EmitDust(new Vector3(b.center.x, b.min.y - drop * 0.5f, b.center.z), Mathf.Max(b.extents.x, b.extents.z), 6);
                    }
                    if (t >= CollapseTime)
                    {
                        foreach (var p in st.parts)
                        {
                            if (!p.t) continue;
                            p.t.gameObject.SetActive(false);
                            p.t.SetPositionAndRotation(p.basePos, p.baseRot);
                        }
                        st.collapsing = false;
                        active.RemoveAt(i);
                        // Settled remains on the plot: a heap of static slabs at the foot of the building.
                        if (st.heapCount > 0) RubbleSystem.Instance.Heap(st.heapArea, st.heapY, st.heapCount, st.heapMat);
                        st.heapCount = 0;
                    }
                    continue;
                }

                if (st.shake > 0.01f)
                {
                    float s = st.shake * Mathf.Sin(Time.time * 85f);
                    foreach (var p in st.parts)
                        if (p.t) p.t.position = p.basePos + st.shakeDir * s;
                    st.shake *= Mathf.Exp(-14f * dt);
                }
                else
                {
                    st.shake = 0f;
                    foreach (var p in st.parts) if (p.t) p.t.position = p.basePos;
                    active.RemoveAt(i);
                }
            }
        }
    }
}
