using System.Collections.Generic;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.City
{
    /// <summary>
    /// Hit-position based damage for section buildings (added at runtime by Building, play mode only).
    ///
    /// A section is "panelized" the first time a localized attack (robot gun / punches / missiles / booster uppercut,
    /// kaiju beam) touches it: its single BoxCollider becomes a trigger (kept for bounds / section lookup only) and a
    /// shell of wall + roof panel BoxColliders (~6 m grid, 3 m thick) takes over collision. Each panel has its own
    /// durability: hits first jolt / chip / scorch the wall, then knock the panel out. A knocked-out panel disables its
    /// collider AND clips exactly that box out of the facade mesh (UrbanDoubleSided shader), so what looks open is open
    /// and what looks solid is solid. Holes can be widened by more hits; the inside is hollow (back faces drawn dark).
    ///
    /// Structure: every knocked-out panel costs the section a share of its HP (city damage); losing too much of a
    /// section's bottom ring (supports) or too many panels collapses that section and everything above it (Building).
    /// Panels that come off fall as real rubble (RubbleSystem). No runtime mesh cutting: only collider toggles and a
    /// small per-building list of clip boxes.
    /// </summary>
    [DisallowMultipleComponent]
    public class BuildingBreach : MonoBehaviour
    {
        public const float PanelSize = 6f;
        public const float WallThickness = 3f;
        /// <summary>Durability of one panel (minigun focus ~1 s, 2 jabs, one booster uppercut).</summary>
        public static float PanelHealth = 140f;
        /// <summary>Section HP lost per knocked-out panel = section max HP / panel count x this (~25 % of panels = section gone).</summary>
        public static float PanelValueFactor = 3f;
        /// <summary>Fraction of a section's bottom wall ring that may be lost before the section (and all above) collapses.</summary>
        public static float SupportLossLimit = 0.65f;
        public const int MaxHoles = 48, MaxScorch = 32;

        /// <summary>Optional collider that the rubble of the current breach never collides with (robot breaking through).</summary>
        public static Collider IgnoreForRubble;

        private class Panel
        {
            public BoxCollider col;
            public Bounds b;
            public float hp;
            public bool gone;
            public bool bottom;
            public Vector3 normal;
            public int scorch = -1;
        }

        private class Section
        {
            public BuildingSection s;
            public readonly List<Panel> panels = new List<Panel>();
            public Transform root;
            public float value;
            public int bottomTotal, bottomGone, gone;
        }

        private Building building;
        private BuildingDamageFX fx;
        private readonly Dictionary<BuildingSection, Section> map = new Dictionary<BuildingSection, Section>();
        private readonly Vector4[] holeMin = new Vector4[MaxHoles], holeMax = new Vector4[MaxHoles], scorch = new Vector4[MaxScorch];
        private int holeCount, scorchCount, scorchNext;
        private Material facade;
        private float nextFx;

        public static BuildingBreach For(Building b)
        {
            if (!b) return null;
            var x = b.GetComponent<BuildingBreach>();
            if (!x) { x = b.gameObject.AddComponent<BuildingBreach>(); x.building = b; }
            return x;
        }

        public int HoleCount => holeCount;
        public bool IsPanelized(BuildingSection s) => map.ContainsKey(s);

        private void Awake()
        {
            if (!building) building = GetComponent<Building>();
        }

        private BuildingDamageFX Fx => fx ? fx : (fx = BuildingDamageFX.For(building));

        // ------------------------------------------------------------------ panelization

        private Section Get(BuildingSection s)
        {
            if (!s || s.IsDestroyed) return null;
            if (map.TryGetValue(s, out var sec)) return sec;
            if (!(s.Collider is BoxCollider) || !s.Collider.enabled) return null;
            var wb = s.Collider.bounds;
            sec = new Section { s = s };
            sec.root = new GameObject("Panels_" + s.Index).transform;
            sec.root.SetParent(building.transform, true);
            int layer = s.gameObject.layer;
            float T = Mathf.Min(WallThickness, Mathf.Min(wb.size.x, wb.size.z) * 0.25f);
            int rows = Mathf.Max(1, Mathf.RoundToInt(wb.size.y / PanelSize));
            float rh = wb.size.y / rows;
            // X faces span the full depth; Z faces stop at the X walls (no shared corner volume).
            int nz = Mathf.Max(1, Mathf.RoundToInt(wb.size.z / PanelSize));
            int nx = Mathf.Max(1, Mathf.RoundToInt((wb.size.x - 2f * T) / PanelSize));
            for (int r = 0; r < rows; r++)
            {
                float y0 = wb.min.y + r * rh, y1 = y0 + rh;
                for (int i = 0; i < nz; i++)
                {
                    float z0 = wb.min.z + wb.size.z * i / nz, z1 = wb.min.z + wb.size.z * (i + 1) / nz;
                    Add(sec, new Vector3(wb.max.x - T, y0, z0), new Vector3(wb.max.x, y1, z1), Vector3.right, r == 0, layer);
                    Add(sec, new Vector3(wb.min.x, y0, z0), new Vector3(wb.min.x + T, y1, z1), Vector3.left, r == 0, layer);
                }
                float ix0 = wb.min.x + T, iw = wb.size.x - 2f * T;
                for (int i = 0; i < nx; i++)
                {
                    float x0 = ix0 + iw * i / nx, x1 = ix0 + iw * (i + 1) / nx;
                    Add(sec, new Vector3(x0, y0, wb.max.z - T), new Vector3(x1, y1, wb.max.z), Vector3.forward, r == 0, layer);
                    Add(sec, new Vector3(x0, y0, wb.min.z), new Vector3(x1, y1, wb.min.z + T), Vector3.back, r == 0, layer);
                }
            }
            // Roof slab (inner area between the walls).
            int rx = Mathf.Max(1, Mathf.RoundToInt((wb.size.x - 2f * T) / PanelSize));
            int rz = Mathf.Max(1, Mathf.RoundToInt((wb.size.z - 2f * T) / PanelSize));
            for (int i = 0; i < rx; i++)
                for (int j = 0; j < rz; j++)
                {
                    float x0 = wb.min.x + T + (wb.size.x - 2f * T) * i / rx, x1 = wb.min.x + T + (wb.size.x - 2f * T) * (i + 1) / rx;
                    float z0 = wb.min.z + T + (wb.size.z - 2f * T) * j / rz, z1 = wb.min.z + T + (wb.size.z - 2f * T) * (j + 1) / rz;
                    Add(sec, new Vector3(x0, wb.max.y - T, z0), new Vector3(x1, wb.max.y, z1), Vector3.up, false, layer);
                }
            sec.value = s.MaxHealth / Mathf.Max(1, sec.panels.Count) * PanelValueFactor;
            s.Collider.isTrigger = true; // bounds / section lookup only; the panels collide from now on
            map[s] = sec;
            if (!facade)
            {
                var r0 = building.ActiveVisual ? building.ActiveVisual.GetComponentInChildren<Renderer>() : null;
                if (r0) facade = r0.sharedMaterial;
            }
            return sec;
        }

        private static void Add(Section sec, Vector3 min, Vector3 max, Vector3 normal, bool bottom, int layer)
        {
            var go = new GameObject("Panel") { layer = layer };
            go.transform.SetParent(sec.root, false);
            go.transform.position = (min + max) * 0.5f;
            var col = go.AddComponent<BoxCollider>();
            col.size = max - min;
            sec.panels.Add(new Panel { col = col, b = new Bounds((min + max) * 0.5f, max - min), hp = PanelHealth, bottom = bottom, normal = normal });
            if (bottom && normal.y == 0f) sec.bottomTotal++;
        }

        // ------------------------------------------------------------------ damage

        /// <summary>
        /// Localized hit on <paramref name="s"/> at <paramref name="point"/>: panels within <paramref name="radius"/> take
        /// damage (the nearest one in full). Returns false if the section cannot be panelized (caller falls back).
        /// </summary>
        public bool Hit(BuildingSection s, Vector3 point, float amount, float radius) => Hit(s, point, amount, radius, 0f, Vector3.zero);

        /// <param name="breakRadius">&gt; 0: every panel within it breaks at once (punch / uppercut / ultimate), panels
        /// further out up to <paramref name="radius"/> take the hit as a shock.</param>
        public bool Hit(BuildingSection s, Vector3 point, float amount, float radius, float breakRadius, Vector3 push)
        {
            var sec = Get(s);
            if (sec == null) return false;
            Panel nearest = null;
            float best = float.MaxValue;
            foreach (var p in sec.panels)
            {
                if (p.gone) continue;
                float d = p.b.SqrDistance(point);
                if (d < best) { best = d; nearest = p; }
            }
            if (nearest == null || best > 100f) return false; // no wall / roof of this section there
            var pushDir = push.sqrMagnitude > 0.01f ? push.normalized : -nearest.normal;
            if (breakRadius > 0f)
            {
                // One-blow break: the panel struck and every panel within breakRadius go at once; the ring around shakes.
                float b2 = breakRadius * breakRadius, r2b = Mathf.Max(radius, breakRadius + PanelSize) * Mathf.Max(radius, breakRadius + PanelSize);
                int broken = 0;
                foreach (var p in sec.panels.ToArray())
                {
                    if (p.gone) continue;
                    float d = p.b.SqrDistance(point);
                    if (p == nearest || d <= b2) { if (Remove(sec, p, pushDir)) broken++; if (s.IsDestroyed) break; }
                    else if (d <= r2b) { p.hp -= PanelHealth * 0.35f; if (p.hp <= 0f) { if (Remove(sec, p, pushDir)) broken++; if (s.IsDestroyed) break; } else Scorch(p, 1f - p.hp / PanelHealth); }
                }
                if (!s.IsDestroyed) Fx.Hit(s, point, s.MaxHealth * 0.2f);
                Apply();
                if (broken > 0)
                {
                    CowMeat.Combat.CombatFX.Play(CowMeat.Combat.CombatFX.Sfx.Crash, point, 0.9f, Random.Range(0.85f, 1.05f));
                    var dm = DebrisManager.Instance;
                    if (dm) dm.EmitChunks(new Bounds(point, Vector3.one * (breakRadius + 3f)), pushDir * 14f + Vector3.up * 3f, 8f, 10 + broken * 2);
                }
                return true;
            }
            float r2 = radius * radius;
            int removed = 0;
            // Copy: removing panels can collapse the section (lists stay valid, but keep it simple and safe).
            foreach (var p in sec.panels.ToArray())
            {
                if (p.gone) continue;
                float d = p.b.SqrDistance(point);
                if (p != nearest && d > r2) continue;
                float dmg = p == nearest ? amount : amount * Mathf.Lerp(0.8f, 0.3f, Mathf.Sqrt(d) / Mathf.Max(0.1f, radius));
                p.hp -= dmg;
                if (p.hp <= 0f) { if (Remove(sec, p, pushDir)) removed++; if (s.IsDestroyed) break; }
                else Scorch(p, 1f - p.hp / PanelHealth);
            }
            if (!s.IsDestroyed) Fx.Hit(s, point, Mathf.Min(amount, s.MaxHealth * 0.15f));
            Apply();
            if (removed > 0 && Time.time >= nextFx)
            {
                nextFx = Time.time + 0.08f;
                CowMeat.Combat.CombatFX.Play(CowMeat.Combat.CombatFX.Sfx.Crumble, point, 0.7f, Random.Range(0.9f, 1.15f));
            }
            return true;
        }

        /// <summary>
        /// Breaks every panel inside <paramref name="region"/> (world AABB), panelizing touched sections first: an opening
        /// as big as the region (booster uppercut breaking through). Returns the number of panels knocked out.
        /// </summary>
        public int Breach(Bounds region, Vector3 pushDir)
        {
            int removed = 0;
            foreach (var s in building.Sections)
            {
                if (!s || s.IsDestroyed || !s.Collider.enabled || !s.Collider.bounds.Intersects(region)) continue;
                var sec = Get(s);
                if (sec == null) continue;
                foreach (var p in sec.panels.ToArray())
                {
                    if (p.gone || !p.b.Intersects(region)) continue;
                    if (Remove(sec, p, pushDir)) removed++;
                    if (s.IsDestroyed) break;
                }
            }
            if (removed > 0) Apply();
            return removed;
        }

        private bool Remove(Section sec, Panel p, Vector3 pushDir)
        {
            if (p.gone) return false;
            p.gone = true;
            p.col.enabled = false;
            sec.gone++;
            if (p.bottom && p.normal.y == 0f) sec.bottomGone++;

            var b = p.b;
            var n = p.normal;
            // A roof slab under an intact section is an interior floor: it only has to stop colliding (nothing to show,
            // no city value).
            bool interior = n.y > 0.5f && HasIntactAbove(sec.s);
            if (!interior)
            {
                // Clip box = the panel, pushed well out along its normal (facade relief) and a little inward.
                var lo = b.min - Vector3.one * 0.05f;
                var hi = b.max + Vector3.one * 0.05f;
                for (int a = 0; a < 3; a++)
                {
                    if (n[a] > 0.5f) { hi[a] += 6f; lo[a] -= 2f; }
                    else if (n[a] < -0.5f) { lo[a] -= 6f; hi[a] += 2f; }
                }
                AddHole(lo, hi, NormalKey(n));
                AddScorch(b.center, PanelSize * 0.95f, -1);
            }
            if (p.scorch >= 0) scorch[p.scorch].w = 0.01f; // the panel's own crack mark went with it

            // Rubble: the panel breaks into a couple of big chunks + dust / chips.
            var rs = RubbleSystem.Instance;
            var size = b.size;
            for (int i = 0; i < 2; i++)
            {
                var cs = new Vector3(Mathf.Max(1.5f, size.x * Random.Range(0.35f, 0.55f)), Mathf.Max(1.5f, size.y * Random.Range(0.35f, 0.55f)),
                                     Mathf.Max(1.5f, size.z * Random.Range(0.35f, 0.55f)));
                var pos = b.center + Vector3.Scale(Random.insideUnitSphere, b.extents * 0.5f);
                var vel = pushDir * Random.Range(4f, 10f) + Vector3.up * Random.Range(1f, 4f) + Random.insideUnitSphere * 2f;
                rs.Spawn(pos, cs, Random.rotation, vel, facade, IgnoreForRubble, building);
            }
            var dm = DebrisManager.Instance;
            if (dm)
            {
                dm.EmitDust(b.center + pushDir * 2f, 4f, 6);
                dm.EmitChunks(b, pushDir * 6f + Vector3.up * 2f, 6f, 6);
                var up = b;
                up.Expand(new Vector3(0.5f, 3f, 0.5f));
                dm.ReleaseRestingOn(up);
            }
            rs.ReleaseResting(new Bounds(b.center + Vector3.up * 1.5f, b.size + new Vector3(0.5f, 3f, 0.5f)));

            // Structure: HP share (city damage); supports or overall loss -> the section (and all above) comes down.
            var s = sec.s;
            if (!interior) building.ApplyDamage(sec.value, s);
            if (!s.IsDestroyed && (sec.bottomTotal > 0 && sec.bottomGone > sec.bottomTotal * SupportLossLimit || holesFull))
                building.ApplyDamage(s.CurrentHealth + 1f, s);
            return true;
        }

        private bool holesFull;

        private bool HasIntactAbove(BuildingSection s)
        {
            var a = s.WorldBounds;
            foreach (var o in building.Sections)
            {
                if (!o || o == s || o.IsDestroyed) continue;
                var b = o.WorldBounds;
                if (Mathf.Abs(b.min.y - a.max.y) < 1f && b.min.x < a.max.x && b.max.x > a.min.x && b.min.z < a.max.z && b.max.z > a.min.z) return true;
            }
            return false;
        }

        private static float NormalKey(Vector3 n) => n.x > 0.5f ? 1f : n.x < -0.5f ? 2f : n.z > 0.5f ? 3f : n.z < -0.5f ? 4f : 5f;

        /// <summary>
        /// Adds a clip box, merging it with boxes of the same face whenever the union is still an exact box (neighbouring
        /// cells of a row / column, a breach growing along its path): few boxes, and never anything clipped that is not open.
        /// </summary>
        private void AddHole(Vector3 lo, Vector3 hi, float key)
        {
            var bmin = new Vector4(lo.x, lo.y, lo.z, key);
            var bmax = new Vector4(hi.x, hi.y, hi.z, 0f);
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < holeCount; i++)
                {
                    if (holeMin[i].w != key || !Mergeable(holeMin[i], holeMax[i], bmin, bmax)) continue;
                    bmin = new Vector4(Mathf.Min(bmin.x, holeMin[i].x), Mathf.Min(bmin.y, holeMin[i].y), Mathf.Min(bmin.z, holeMin[i].z), key);
                    bmax = new Vector4(Mathf.Max(bmax.x, holeMax[i].x), Mathf.Max(bmax.y, holeMax[i].y), Mathf.Max(bmax.z, holeMax[i].z), 0f);
                    holeCount--; // remove i (swap with last), retry with the grown box
                    holeMin[i] = holeMin[holeCount];
                    holeMax[i] = holeMax[holeCount];
                    merged = true;
                    break;
                }
            }
            if (holeCount < MaxHoles)
            {
                holeMin[holeCount] = bmin;
                holeMax[holeCount] = bmax;
                holeCount++;
            }
            else holesFull = true; // no clip slot left: the section is a ruin anyway - it comes down (keeps look == collision)
        }

        /// <summary>Two boxes whose union is a box: equal on two axes, touching / overlapping on the third.</summary>
        private static bool Mergeable(Vector4 amin, Vector4 amax, Vector4 bmin, Vector4 bmax)
        {
            const float e = 0.2f;
            int same = 0, touch = 0;
            for (int a = 0; a < 3; a++)
            {
                if (Mathf.Abs(amin[a] - bmin[a]) < e && Mathf.Abs(amax[a] - bmax[a]) < e) same++;
                else if (amin[a] <= bmax[a] + e && bmin[a] <= amax[a] + e) touch++;
            }
            return same == 3 || (same == 2 && touch == 1);
        }

        private void Scorch(Panel p, float k)
        {
            if (k < 0.3f) return;
            float r = Mathf.Lerp(2f, PanelSize * 0.7f, k);
            if (p.scorch >= 0 && p.scorch < scorchCount) scorch[p.scorch] = new Vector4(p.b.center.x, p.b.center.y, p.b.center.z, r);
            else p.scorch = AddScorch(p.b.center, r, -1);
        }

        private int AddScorch(Vector3 c, float r, int slot)
        {
            int i = slot >= 0 ? slot : scorchCount < MaxScorch ? scorchCount++ : (scorchNext++ % MaxScorch);
            scorch[i] = new Vector4(c.x, c.y, c.z, r);
            return i;
        }

        private void Apply() => Fx.SetBreach(holeMin, holeMax, holeCount, scorch, scorchCount);

        /// <summary>Section destroyed (collapse): its panels stop colliding.</summary>
        public void OnSectionDestroyed(BuildingSection s)
        {
            if (!map.TryGetValue(s, out var sec)) return;
            foreach (var p in sec.panels) if (p.col) p.col.enabled = false;
        }

        /// <summary>Health reset: panels removed, holes cleared, section colliders solid again.</summary>
        public void ResetAll()
        {
            foreach (var sec in map.Values)
            {
                if (sec.root) Destroy(sec.root.gameObject);
                if (sec.s) sec.s.Collider.isTrigger = false;
            }
            map.Clear();
            holeCount = scorchCount = 0;
            holesFull = false;
            Apply();
        }
    }
}
