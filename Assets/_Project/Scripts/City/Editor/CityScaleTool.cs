using System.Collections.Generic;
using CowMeat.Destruction;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CowMeat.City.EditorTools
{
    /// <summary>
    /// Rescales the city's building heights to the 50 m robot / 60 m kaiju (work on a COPY of the combat scene):
    ///   low 25-45 m (~15 %), mid-rise 50-85 m (~50 %), high 90-120 m (~25 %), landmarks 130-160 m (~10 %).
    /// Lower bands near the central arena (kaiju stays visible), taller towards the edge, with jitter for a natural
    /// skyline. Every building is REBUILT with the existing factories (same id / position / footprint / archetype) so
    /// sections, colliders and HP match the new height; the 5 piece-based buildings get 60-85 m (6-8 levels, counted in the mid-rise share) and keep
    /// their facade materials. Backdrop (visual-only) towers are scaled to match. Then the Urban visuals are re-applied
    /// (UrbanCityTool picks models whose proportions suit the new heights).
    /// </summary>
    public static class CityScaleTool
    {
        private static readonly string[] Protected =
        {
            "Assets/_Project/Scenes/Archive/CityMapLarge.unity", "Assets/_Project/Scenes/Archive/CombatTest.unity",
            "Assets/_Project/Scenes/Archive/CombatTest_Assets.unity", "Assets/_Project/Scenes/Archive/DestructionTest.unity",
            "Assets/_Project/Scenes/Archive/CombatCity_Urban.unity",
        };

        private struct Band { public float min, max, share; }

        private static Band[] Bands = DefaultBands;
        private static float dsMin = 60f, dsMax = 85f;
        private static bool bandedBackdrop;

        private static readonly Band[] DefaultBands =
        {
            new Band { min = 25f, max = 45f, share = 0.15f },
            new Band { min = 50f, max = 85f, share = 0.50f },
            new Band { min = 90f, max = 120f, share = 0.25f },
            new Band { min = 130f, max = 160f, share = 0.10f },
        };

        /// <summary>
        /// Revision 02 height mix (robot 50 m / kaiju 60 m stay): 25-45 m 5 %, 50-80 m 70 %, 80-110 m 20 %, 110-150 m 5 %.
        /// Piece-based buildings 60-80 m (mid band); backdrop towers get the same mix (deterministic per name).
        /// </summary>
        [MenuItem("Tools/City/Rescale Building Heights (Revision02 mix, Active Scene)", priority = 61)]
        public static void RescaleRevision02()
        {
            var keep = Bands;
            Bands = new[]
            {
                new Band { min = 25f, max = 45f, share = 0.05f },
                new Band { min = 50f, max = 80f, share = 0.70f },
                new Band { min = 80f, max = 110f, share = 0.20f },
                new Band { min = 110f, max = 150f, share = 0.05f },
            };
            dsMin = 60f; dsMax = 80f; bandedBackdrop = true;
            try { RescaleActiveScene(); }
            finally { Bands = keep; dsMin = 60f; dsMax = 85f; bandedBackdrop = false; }
        }

        /// <summary>Height for a backdrop tower from the active band mix (deterministic per name).</summary>
        public static float BandedHeight(string key)
        {
            var rng = new System.Random(Hash(key));
            double u = rng.NextDouble(), acc = 0;
            foreach (var band in Bands)
            {
                acc += band.share;
                if (u <= acc) return Mathf.Round(Mathf.Lerp(band.min, band.max, (float)rng.NextDouble()) / 5f) * 5f;
            }
            return Bands[Bands.Length - 1].max;
        }

        [MenuItem("Tools/City/Rescale Building Heights (Active Scene)", priority = 60)]
        public static void RescaleActiveScene()
        {
            var scene = SceneManager.GetActiveScene();
            foreach (var p in Protected)
                if (scene.path == p) { Debug.LogError($"[CityScaleTool] {p} is protected: run on a copy."); return; }
            var tracker = Object.FindObjectOfType<CityDamageTracker>();
            if (!tracker) { Debug.LogError("[CityScaleTool] No CityDamageTracker in the scene."); return; }

            var all = new List<Building>(tracker.GetComponentsInChildren<Building>(true));
            var heights = AssignHeights(all);
            var pal = CityGenerator.BuildPalette();
            int layer = LayerMask.NameToLayer("Building");
            int rebuilt = 0, destructible = 0;
            var hist = new int[Bands.Length];

            foreach (var b in all)
            {
                float h = heights[b];
                var ds = b.GetComponent<DestructibleStructure>();
                if (ds) { RebuildDestructible(b, ds, h, layer); destructible++; }
                else { RebuildSection(b, h, pal, layer); rebuilt++; }
                for (int i = 0; i < Bands.Length; i++) if (h >= Bands[i].min - 0.1f && h <= Bands[i].max + 0.1f) hist[i]++;
            }
            int backdrop = ScaleBackdrop(tracker.transform);

            tracker.Collect();
            EditorUtility.SetDirty(tracker);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[CityScaleTool] Rebuilt {rebuilt} section + {destructible} piece buildings | heights 25-45: {hist[0]}, 50-85: {hist[1]}, " +
                      $"90-120: {hist[2]}, 130-160: {hist[3]} (destructibles 60-85 m) | {backdrop} backdrop towers scaled | total HP {tracker.TotalMaxHealth:0}");
        }

        /// <summary>Rank by distance from the arena (jittered), fill the bands nearest-first.</summary>
        private static Dictionary<Building, float> AssignHeights(List<Building> all)
        {
            var keyed = new List<(float key, Building b)>();
            foreach (var b in all)
            {
                var rng = new System.Random(Hash(b.BuildingId));
                float d = new Vector2(b.transform.position.x, b.transform.position.z).magnitude;
                keyed.Add((d * (0.75f + 0.5f * (float)rng.NextDouble()), b));
            }
            keyed.Sort((a, c) => a.key.CompareTo(c.key));

            // Band quotas over the WHOLE city. Piece-based buildings always take mid-rise slots (60-85 m = 6-8 levels,
            // a real multi-level collapse); filling them into the low band and clamping afterwards would leave that
            // band short (they stand near the arena, where the low band is filled first).
            var result = new Dictionary<Building, float>();
            int n = keyed.Count;
            var quota = new int[Bands.Length];
            int assigned = 0;
            for (int band = 0; band < Bands.Length - 1; band++) { quota[band] = Mathf.RoundToInt(n * Bands[band].share); assigned += quota[band]; }
            quota[Bands.Length - 1] = n - assigned;

            const int MidBand = 1;
            var sections = new List<Building>();
            foreach (var (_, b) in keyed)
            {
                var rng = new System.Random(Hash(b.BuildingId) ^ 0x5bd1e995);
                if (b.GetComponent<DestructibleStructure>())
                {
                    result[b] = Mathf.Round(Mathf.Lerp(dsMin, dsMax, (float)rng.NextDouble()) / 5f) * 5f;
                    quota[MidBand]--;
                }
                else sections.Add(b);
            }
            int index = 0;
            for (int band = 0; band < Bands.Length; band++)
            {
                int count = band == Bands.Length - 1 ? sections.Count - index : Mathf.Max(0, quota[band]);
                for (int k = 0; k < count && index < sections.Count; k++, index++)
                {
                    var b = sections[index];
                    var rng = new System.Random(Hash(b.BuildingId) ^ 0x5bd1e995);
                    float h = Mathf.Lerp(Bands[band].min, Bands[band].max, (float)rng.NextDouble());
                    result[b] = Mathf.Round(h / 5f) * 5f;
                }
            }
            return result;
        }

        private static void RebuildSection(Building old, float h, CityGenerator.Palette pal, int layer)
        {
            var t = old.transform;
            var spec = new BuildingSpec
            {
                id = old.BuildingId,
                position = t.position,
                yaw = t.eulerAngles.y,
                footprint = old.Footprint,
                height = h,
                archetype = old.Archetype,
                seed = Hash(old.BuildingId),
                maxHealth = Mathf.Max(100f, Mathf.Round(old.Footprint.x * old.Footprint.y * h / 1000f) * 10f), // generator formula
            };
            var parent = t.parent;
            int sibling = t.GetSiblingIndex();
            var set = pal.buildingSets[Mathf.Abs(spec.seed) % pal.buildingSets.Length];
            Object.DestroyImmediate(old.gameObject);
            var nb = BuildingFactory.Create(spec, set, parent, layer);
            nb.transform.SetSiblingIndex(sibling);
        }

        private static void RebuildDestructible(Building old, DestructibleStructure ds, float h, int layer)
        {
            // Keep the current materials (Urban facade on walls, columns, slabs).
            Material wall = null, column = null, slab = null;
            foreach (var p in ds.Pieces)
            {
                if (!p || !p.Renderer) continue;
                var m = p.Renderer.sharedMaterial;
                if (p.Kind == PieceKind.Wall && !wall) wall = m;
                else if (p.Kind == PieceKind.Column && !column) column = m;
                else if (p.Kind == PieceKind.Slab && !slab) slab = m;
            }
            var t = old.transform;
            var s = DestructibleTowerBuilder.Settings.Default;
            s.width = Mathf.Round(old.Footprint.x);
            s.depth = Mathf.Round(old.Footprint.y);
            s.levels = Mathf.Clamp(Mathf.RoundToInt(h / s.levelHeight), 4, 16);
            s.panelsPerFace = Mathf.Clamp(Mathf.RoundToInt(Mathf.Min(s.width, s.depth) / 11f), 2, 4); // generator rule
            var spec = new BuildingSpec
            {
                id = old.BuildingId,
                position = t.position,
                yaw = t.eulerAngles.y,
                footprint = old.Footprint,
                height = s.levels * s.levelHeight,
                archetype = old.Archetype,
                seed = Hash(old.BuildingId),
                maxHealth = Mathf.Max(100f, Mathf.Round(s.width * s.depth * s.levels * s.levelHeight / 1000f) * 10f), // generator formula
            };
            var parent = t.parent;
            int sibling = t.GetSiblingIndex();
            Object.DestroyImmediate(old.gameObject);
            var st = DestructibleTowerBuilder.CreateBuilding(spec, s, parent, wall, column ? column : wall, slab ? slab : wall, layer);
            st.transform.SetSiblingIndex(sibling);
        }

        /// <summary>Visual-only skyline boxes around the map: same proportional height reduction (pivot at their centre).</summary>
        private static int ScaleBackdrop(Transform cityRoot)
        {
            var backdrop = cityRoot.Find("Backdrop");
            if (!backdrop) return 0;
            int n = 0;
            foreach (Transform t in backdrop)
            {
                const float k = 0.55f; // 80-280 m -> 44-154 m, like the new city bands
                var s = t.localScale;
                var p = t.localPosition;
                float bottom = p.y - s.y * 0.5f;
                if (bandedBackdrop) { bottom = 0f; s.y = BandedHeight(t.name); } // same mix as the city, standing on the street
                else s.y *= k;
                t.localScale = s;
                t.localPosition = new Vector3(p.x, bottom + s.y * 0.5f, p.z);
                n++;
            }
            return n;
        }

        private static int Hash(string s)
        {
            unchecked
            {
                int h = 23;
                foreach (char c in s) h = h * 31 + c;
                return h & 0x7fffffff;
            }
        }
    }
}
