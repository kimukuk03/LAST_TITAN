using System;
using System.Collections.Generic;
using System.IO;
using CowMeat.Destruction;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace CowMeat.City.EditorTools
{
    /// <summary>
    /// Applies the Urban Skyscrapers models to the section-based buildings of the ACTIVE scene (a combat scene copy),
    /// keeping every Building's colliders, sections, HP and CityDamageTracker registration untouched:
    ///  1) CreateProfilesAndCatalog: picks, per building, the model whose proportions need the least stretching
    ///     (with a diversity penalty) and writes BuildingVisualProfiles + a BuildingVisualCatalog.
    ///  2) ApplyCatalogToActiveScene: Building.ApplyVisual(profile), then the model mesh is split into one mesh per
    ///     section (triangles classified by height), so a destroyed section hides exactly its own part.
    ///  3) ApplyDestructibleFacadesToActiveScene: the 5 piece-based DestructibleStructures keep their pieces; only
    ///     their wall facade material is swapped for Urban-looking copies (same procedural facade shader).
    /// Original assets (Urban Skyscrapers, Assets/_Project/Materials) are never modified.
    /// </summary>
    public static class UrbanCityTool
    {
        private const string PrefabFolder = "Assets/Urban Skyscrapers/Prefabs";
        private const string DataRoot = "Assets/_Project/Data/UrbanVisuals";
        private const string ProfileFolder = DataRoot + "/Profiles";
        private const string MeshFolder = DataRoot + "/Meshes";
        private const string MaterialFolder = DataRoot + "/Materials";
        /// <summary>
        /// Catalog of the ACTIVE scene: one per scene, so regenerating one city never rewrites another's assignments
        /// (CombatCity_Urban keeps the original file name).
        /// </summary>
        public static string CatalogPath
        {
            get
            {
                string scene = SceneManager.GetActiveScene().name;
                return scene == "CombatCity_Urban" || string.IsNullOrEmpty(scene)
                    ? DataRoot + "/UrbanVisualCatalog.asset"
                    : $"{DataRoot}/UrbanVisualCatalog_{scene}.asset";
            }
        }
        private const string FacadeShader = "CowMeat/BuildingFacade";

        /// <summary>Odd pivots / very wide blocks / low-detail fillers: not usable as city towers.</summary>
        private static readonly HashSet<int> ExcludedFamilies = new HashSet<int> { 8, 10, 12, 13, 15, 16, 19 };

        private static readonly string[] ProtectedScenes =
        {
            "Assets/_Project/Scenes/Archive/CityMapLarge.unity",
            "Assets/_Project/Scenes/Archive/CombatTest.unity",
            "Assets/_Project/Scenes/Archive/CombatTest_Assets.unity",
            "Assets/_Project/Scenes/Archive/DestructionTest.unity",
            "Assets/_Project/Scenes/Archive/CombatCity_Urban.unity", // finished city: preserved (work on a copy)
        };

        // ================================================================== menu

        [MenuItem("Tools/City/Urban/1 Create Profiles + Catalog (active scene)", priority = 60)]
        public static void CreateProfilesAndCatalogMenu() => CreateProfilesAndCatalog();

        [MenuItem("Tools/City/Urban/2 Apply Catalog To Active Scene", priority = 61)]
        public static void ApplyCatalogMenu() => ApplyCatalogToActiveScene();

        [MenuItem("Tools/City/Urban/3 Apply Urban Facades To Destructible Buildings", priority = 62)]
        public static void ApplyFacadesMenu() => ApplyDestructibleFacadesToActiveScene();

        [MenuItem("Tools/City/Urban/Apply All To Active Scene", priority = 80)]
        public static void ApplyAllToActiveScene()
        {
            if (!CheckScene()) return;
            var catalog = AssetDatabase.LoadAssetAtPath<BuildingVisualCatalog>(CatalogPath);
            if (!catalog || catalog.entries.Count == 0) CreateProfilesAndCatalog();
            ApplyCatalogToActiveScene();
            ApplyDestructibleFacadesToActiveScene();
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }

        // ================================================================== 1) selection

        private class Candidate
        {
            public GameObject prefab;
            public string name;
            public int family, tier, variant;
            public Vector3 rotation;
            public float w, h, d;
            public int verts;
            public string Key => rotation.y == 0f ? name : name + " r90";
        }

        /// <summary>Picks a model per section-based building of the active scene and writes profiles + catalog.</summary>
        public static BuildingVisualCatalog CreateProfilesAndCatalog()
        {
            var candidates = LoadCandidates();
            if (candidates.Count == 0)
            {
                Debug.LogError($"[UrbanCityTool] No usable prefabs in {PrefabFolder}");
                return null;
            }

            var buildings = SectionBuildings();
            var familyUse = new Dictionary<int, int>();
            var prefabUse = new Dictionary<string, int>();
            var placed = new List<(Vector3 pos, int family, string name)>();
            var chosen = new Dictionary<Building, Candidate>();
            float distortionSum = 0f, distortionMax = 0f;

            foreach (var b in buildings)
            {
                float W = b.Footprint.x, D = b.Footprint.y, H = BuildingHeight(b);
                Candidate best = null;
                float bestCost = float.MaxValue, bestDist = 0f;
                foreach (var c in candidates)
                {
                    // Uniformly scale the model to the building height, then measure how much the footprint
                    // still has to be stretched (log ratios: 0 = perfect fit).
                    float s = H / c.h;
                    float dist = Mathf.Abs(Mathf.Log(W / (c.w * s))) + Mathf.Abs(Mathf.Log(D / (c.d * s)));
                    float cost = dist
                                 + 0.06f * Get(familyUse, c.family)
                                 + 0.10f * Get(prefabUse, c.name)
                                 + 0.15f * c.verts / 40000f;
                    foreach (var p in placed)
                        if (p.family == c.family && (p.pos - b.transform.position).sqrMagnitude < 70f * 70f) cost += 0.35f;
                    if (cost < bestCost - 1e-5f)
                    {
                        bestCost = cost;
                        best = c;
                        bestDist = dist;
                    }
                }
                if (best == null) continue;
                chosen[b] = best;
                familyUse[best.family] = Get(familyUse, best.family) + 1;
                prefabUse[best.name] = Get(prefabUse, best.name) + 1;
                placed.Add((b.transform.position, best.family, best.name));
                distortionSum += bestDist;
                distortionMax = Mathf.Max(distortionMax, bestDist);
            }

            EnsureFolder(ProfileFolder);
            var profiles = new Dictionary<string, BuildingVisualProfile>();
            var catalog = AssetDatabase.LoadAssetAtPath<BuildingVisualCatalog>(CatalogPath);
            if (!catalog)
            {
                EnsureFolder(DataRoot);
                catalog = ScriptableObject.CreateInstance<BuildingVisualCatalog>();
                AssetDatabase.CreateAsset(catalog, CatalogPath);
            }
            catalog.entries.Clear();
            foreach (var b in buildings)
            {
                if (!chosen.TryGetValue(b, out var c)) continue;
                if (!profiles.TryGetValue(c.Key, out var profile))
                {
                    profile = GetOrCreateProfile(c);
                    profiles[c.Key] = profile;
                }
                catalog.entries.Add(new BuildingVisualCatalog.Entry { buildingId = b.BuildingId, profile = profile });
            }
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();

            var fam = new List<string>();
            foreach (var kv in familyUse) fam.Add($"{kv.Key}:{kv.Value}");
            fam.Sort(string.CompareOrdinal);
            Debug.Log($"[UrbanCityTool] Catalog: {catalog.entries.Count} buildings -> {profiles.Count} profiles from {familyUse.Count} families " +
                      $"({string.Join(", ", fam)}) out of {candidates.Count} candidates | stretch avg {(chosen.Count > 0 ? distortionSum / chosen.Count : 0f):0.00} " +
                      $"max {distortionMax:0.00} (sum of |log| footprint ratios) -> {CatalogPath}");
            return catalog;
        }

        private static List<Candidate> LoadCandidates()
        {
            var list = new List<Candidate>();
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { PrefabFolder }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!go || !ParseName(go.name, out int family, out int tier, out int variant) || ExcludedFamilies.Contains(family)) continue;
                var mf = go.GetComponentInChildren<MeshFilter>(true);
                if (!mf || !mf.sharedMesh) continue;

                float tilt = DetectTilt(go.transform, mf);
                foreach (float yaw in new[] { 0f, 90f })
                {
                    var rot = new Vector3(tilt, yaw, 0f);
                    var m = Matrix4x4.Rotate(Quaternion.Euler(rot)) *
                            Matrix4x4.TRS(Vector3.zero, go.transform.localRotation, go.transform.localScale);
                    if (!VisualBounds.TryCompute(go.transform, m, out var bounds) || bounds.size.y < 1f) continue;
                    list.Add(new Candidate
                    {
                        prefab = go, name = go.name, family = family, tier = tier, variant = variant, rotation = rot,
                        w = Mathf.Max(0.1f, bounds.size.x), h = bounds.size.y, d = Mathf.Max(0.1f, bounds.size.z),
                        verts = mf.sharedMesh.vertexCount,
                    });
                }
            }
            list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key)); // deterministic tie-breaking
            return list;
        }

        /// <summary>"building 1.2.3" -> family 1, tier 2, variant 3.</summary>
        private static bool ParseName(string n, out int family, out int tier, out int variant)
        {
            family = tier = variant = 0;
            if (!n.StartsWith("building ")) return false;
            var token = n.Substring(9).Split(' ')[0].Split('.');
            return token.Length >= 3 && int.TryParse(token[0], out family) && int.TryParse(token[1], out tier) && int.TryParse(token[2], out variant);
        }

        /// <summary>
        /// The models are Z-up. Euler(-90,0,0) maps +Z to +Y (Unity: Euler(90,0,0) * forward = down). Sanity check
        /// with the geometry: a tower's base is at least as wide as its top; if the +Z end is clearly wider, the
        /// model is upside down and +90 is used instead.
        /// </summary>
        private static float DetectTilt(Transform root, MeshFilter mf)
        {
            try
            {
                var v = mf.sharedMesh.vertices;
                if (v == null || v.Length == 0) return -90f;
                var m = root.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                float minZ = float.MaxValue, maxZ = float.MinValue;
                var p = new Vector3[v.Length];
                for (int i = 0; i < v.Length; i++)
                {
                    p[i] = m.MultiplyPoint3x4(v[i]);
                    minZ = Mathf.Min(minZ, p[i].z);
                    maxZ = Mathf.Max(maxZ, p[i].z);
                }
                float slice = (maxZ - minZ) * 0.1f;
                float baseArea = SliceArea(p, minZ - 1e-3f, minZ + slice), topArea = SliceArea(p, maxZ - slice, maxZ + 1e-3f);
                return topArea > baseArea * 1.3f ? 90f : -90f;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[UrbanCityTool] Could not read {mf.sharedMesh.name} for up-axis check ({e.Message}); assuming Z-up.");
                return -90f;
            }
        }

        private static float SliceArea(Vector3[] p, float z0, float z1)
        {
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
            bool any = false;
            foreach (var q in p)
            {
                if (q.z < z0 || q.z > z1) continue;
                any = true;
                minX = Mathf.Min(minX, q.x); maxX = Mathf.Max(maxX, q.x);
                minY = Mathf.Min(minY, q.y); maxY = Mathf.Max(maxY, q.y);
            }
            return any ? (maxX - minX) * (maxY - minY) : 0f;
        }

        private static BuildingVisualProfile GetOrCreateProfile(Candidate c)
        {
            string file = "BVP_" + c.name.Replace("building ", "").Replace(' ', '_').Replace('.', '_') + (c.rotation.y != 0f ? "_r90" : "");
            string path = $"{ProfileFolder}/{file}.asset";
            var profile = AssetDatabase.LoadAssetAtPath<BuildingVisualProfile>(path);
            if (!profile)
            {
                profile = ScriptableObject.CreateInstance<BuildingVisualProfile>();
                AssetDatabase.CreateAsset(profile, path);
            }
            profile.prefab = c.prefab;
            profile.rotationOffset = c.rotation;
            profile.fitMode = VisualFitMode.Stretch; // visual envelope == collider envelope
            profile.fracturedPrefab = null;
            EditorUtility.SetDirty(profile);
            return profile;
        }

        // ================================================================== 2) apply + per-section split

        /// <summary>Applies the catalog to the active scene and splits every model into per-section meshes.</summary>
        public static void ApplyCatalogToActiveScene()
        {
            if (!CheckScene()) return;
            var catalog = AssetDatabase.LoadAssetAtPath<BuildingVisualCatalog>(CatalogPath);
            if (!catalog) catalog = CreateProfilesAndCatalog();
            if (!catalog) return;

            var scene = SceneManager.GetActiveScene();
            string meshDir = $"{MeshFolder}/{scene.name}";
            EnsureFolder(meshDir);

            int applied = 0, skipped = 0, verts = 0, draws = 0, meshes = 0;
            foreach (var b in SectionBuildings())
            {
                var profile = catalog.Find(b.BuildingId);
                if (!profile) { skipped++; continue; }
                var instance = b.ApplyVisual(profile); // removes a previous external visual first
                if (!instance) { skipped++; continue; }
                if (PrefabUtility.IsOutermostPrefabInstanceRoot(instance))
                    PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

                var parts = SplitIntoSections(b, instance, ref verts, ref draws);
                if (parts.Count < b.Sections.Length)
                {
                    // Some model faces span a whole section (no triangle centred in it): destroying that section would
                    // leave its visual standing. Keep the section structure and use the best-fitting model that splits cleanly.
                    foreach (var alt in AlternativesFor(b, catalog, profile))
                    {
                        instance = b.ApplyVisual(alt);
                        if (!instance) continue;
                        if (PrefabUtility.IsOutermostPrefabInstanceRoot(instance))
                            PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                        int v2 = 0, d2 = 0;
                        var p2 = SplitIntoSections(b, instance, ref v2, ref d2);
                        if (p2.Count < b.Sections.Length) continue;
                        Debug.Log($"[UrbanCityTool] {b.BuildingId}: {profile.name} left a section empty -> {alt.name}");
                        parts = p2;
                        profile = alt;
                        foreach (var e in catalog.entries) if (e.buildingId == b.BuildingId) e.profile = alt;
                        EditorUtility.SetDirty(catalog);
                        verts += v2;
                        draws += d2;
                        break;
                    }
                }
                string path = $"{meshDir}/{SafeName(b.BuildingId)}.asset";
                AssetDatabase.DeleteAsset(path); // re-run: the old meshes belonged to the visual ApplyVisual just removed
                if (parts.Count > 0)
                {
                    AssetDatabase.CreateAsset(parts[0], path);
                    for (int i = 1; i < parts.Count; i++) AssetDatabase.AddObjectToAsset(parts[i], path);
                    meshes += parts.Count;
                }
                b.RemapVisualToSections();
                EditorUtility.SetDirty(b);
                applied++;
            }
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            Debug.Log($"[UrbanCityTool] Applied {applied} building visuals ({skipped} skipped) | {meshes} section meshes, {verts} vertices, " +
                      $"~{draws} draw calls before static batching (meshes in {meshDir})");
        }

        /// <summary>Other catalog profiles ordered by footprint stretch for this building (same measure as the catalog).</summary>
        private static List<BuildingVisualProfile> AlternativesFor(Building b, BuildingVisualCatalog catalog, BuildingVisualProfile current)
        {
            float W = b.Footprint.x, D = b.Footprint.y, H = BuildingHeight(b);
            var scored = new List<(float cost, BuildingVisualProfile p)>();
            var seen = new HashSet<BuildingVisualProfile> { current };
            foreach (var e in catalog.entries)
            {
                if (e == null || !e.profile || !seen.Add(e.profile) || !e.profile.TryGetPrefabBounds(out var pb) || pb.size.y <= 0f) continue;
                float s = H / pb.size.y;
                scored.Add((Mathf.Abs(Mathf.Log(W / (pb.size.x * s))) + Mathf.Abs(Mathf.Log(D / (pb.size.z * s))), e.profile));
            }
            scored.Sort((a, c) => a.cost.CompareTo(c.cost));
            var list = new List<BuildingVisualProfile>();
            foreach (var x in scored) list.Add(x.p);
            return list;
        }

        /// <summary>
        /// Fits the model to the building's EXISTING sections (colliders/HP untouched): each section gets the slice of
        /// the model at the same height fraction (section y-range / building height), clipped exactly at the slice
        /// planes and stretched into that section's box. Setback tiers therefore follow their narrower colliders, and a
        /// Cluster's side wing shows the lower part of the tower, so the visual never extends where there is no
        /// collider, and destroying a section removes exactly its visual. One child "Section_i" per section, under the
        /// original renderer (vertices stay in its local space).
        /// </summary>
        private static List<Mesh> SplitIntoSections(Building b, GameObject instance, ref int vertTotal, ref int drawTotal)
        {
            var result = new List<Mesh>();
            var sections = b.Sections;
            float H = Mathf.Max(1f, BuildingHeight(b));

            foreach (var mf in instance.GetComponentsInChildren<MeshFilter>(true))
            {
                var mr = mf.GetComponent<MeshRenderer>();
                var src = mf.sharedMesh;
                if (!mr || !src) continue;

                Vector3[] v;
                try { v = src.vertices; }
                catch (Exception e)
                {
                    Debug.LogWarning($"[UrbanCityTool] {b.BuildingId}: cannot read mesh {src.name} ({e.Message}); left unsplit (maps to all sections).");
                    continue;
                }
                if (v == null || v.Length == 0)
                {
                    Debug.LogWarning($"[UrbanCityTool] {b.BuildingId}: mesh {src.name} has no readable vertices; left unsplit.");
                    continue;
                }
                var src3 = new MeshData(src, v);

                var M = b.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix; // renderer local -> building local
                var Minv = M.inverse;
                var MinvT = Minv.transpose; // normals local -> building
                var MT = M.transpose;       // normals building -> local
                var by = new float[v.Length];
                var vb = new Bounds(M.MultiplyPoint3x4(v[0]), Vector3.zero);
                for (int i = 0; i < v.Length; i++)
                {
                    var p = M.MultiplyPoint3x4(v[i]);
                    by[i] = p.y;
                    vb.Encapsulate(p);
                }
                if (vb.size.x < 1e-3f || vb.size.y < 1e-3f || vb.size.z < 1e-3f) continue;

                int subCount = src.subMeshCount;
                var idx = new int[subCount][];
                for (int k = 0; k < subCount; k++) idx[k] = src.GetTriangles(k);
                var mats = mr.sharedMaterials;

                for (int s = 0; s < sections.Length; s++)
                {
                    if (!sections[s]) continue;
                    var lb = sections[s].GetLocalBounds();
                    float y0 = vb.min.y + Mathf.Clamp01(lb.min.y / H) * vb.size.y;
                    float y1 = vb.min.y + Mathf.Clamp01(lb.max.y / H) * vb.size.y;
                    if (y1 - y0 < 1e-3f) continue;
                    bool top = Mathf.Abs(lb.max.y - H) < 0.5f;
                    var S = new Vector3(lb.size.x / vb.size.x, lb.size.y / (y1 - y0), lb.size.z / vb.size.z);
                    var from = new Vector3(vb.min.x, y0, vb.min.z);
                    var fit = new SliceFit { M = M, Minv = Minv, MinvT = MinvT, MT = MT, S = S, from = from, to = lb.min };

                    var outV = new MeshBuilder(src3);
                    var shared = new Dictionary<int, int>();
                    var subTris = new List<int>[subCount];
                    for (int k = 0; k < subCount; k++)
                    {
                        subTris[k] = new List<int>();
                        var t = idx[k];
                        for (int i = 0; i + 2 < t.Length; i += 3)
                        {
                            int a = t[i], c1 = t[i + 1], c2 = t[i + 2];
                            float lo = Mathf.Min(by[a], Mathf.Min(by[c1], by[c2])), hi = Mathf.Max(by[a], Mathf.Max(by[c1], by[c2]));
                            if (hi - lo < 1e-4f)
                            {
                                // Flat (floor/roof) face: belongs to the slice it sits in (top slice keeps the roof).
                                if (lo < y0 - 1e-4f || lo > y1 + 1e-4f || (lo > y1 - 1e-4f && !top)) continue;
                            }
                            else if (hi <= y0 || lo >= y1) continue;

                            if (lo >= y0 - 1e-4f && hi <= y1 + 1e-4f)
                            {
                                subTris[k].Add(outV.Shared(a, shared, fit));
                                subTris[k].Add(outV.Shared(c1, shared, fit));
                                subTris[k].Add(outV.Shared(c2, shared, fit));
                                continue;
                            }
                            // Crosses a slice plane: clip the triangle to [y0, y1] and fan-triangulate.
                            var poly = new List<(MeshData.V v, float y)> { (src3.Get(a), by[a]), (src3.Get(c1), by[c1]), (src3.Get(c2), by[c2]) };
                            poly = Clip(poly, y0, true);
                            poly = Clip(poly, y1, false);
                            for (int j = 1; j + 1 < poly.Count; j++)
                            {
                                subTris[k].Add(outV.Add(poly[0].v, fit));
                                subTris[k].Add(outV.Add(poly[j].v, fit));
                                subTris[k].Add(outV.Add(poly[j + 1].v, fit));
                            }
                        }
                    }

                    int triCount = 0;
                    for (int k = 0; k < subCount; k++) triCount += subTris[k].Count;
                    if (triCount == 0) continue;

                    // The model may narrow inside this slice (its own setback): stretch the slice's actual X/Z extent
                    // onto the collider box so visual and collider match on every side (Y already matches by clipping).
                    outV.FitXZ(M, Minv, lb);
                    var mesh = outV.Build($"{b.BuildingId}_Section_{s}", subTris);
                    for (int k = 0; k < subCount; k++) if (subTris[k].Count > 0) drawTotal++;

                    var go = new GameObject("Section_" + s); // Building.MapRenderersToSections maps "Section_i" -> sections[i]
                    go.layer = mf.gameObject.layer;
                    go.transform.SetParent(mf.transform, false);
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var r = go.AddComponent<MeshRenderer>();
                    r.sharedMaterials = mats;
                    r.shadowCastingMode = mr.shadowCastingMode;
                    r.receiveShadows = mr.receiveShadows;
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
                    vertTotal += mesh.vertexCount;
                    result.Add(mesh);
                }

                // The unsplit renderer must go: left in place it would map to every section.
                Object.DestroyImmediate(mr);
                Object.DestroyImmediate(mf);
            }
            return result;
        }

        /// <summary>Sutherland-Hodgman against one horizontal plane (building-space y): keeps y >= plane (keepAbove) or y <= plane.</summary>
        private static List<(MeshData.V v, float y)> Clip(List<(MeshData.V v, float y)> poly, float plane, bool keepAbove)
        {
            var res = new List<(MeshData.V v, float y)>(poly.Count + 2);
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i];
                var c = poly[(i + 1) % poly.Count];
                bool ina = keepAbove ? a.y >= plane : a.y <= plane;
                bool inc = keepAbove ? c.y >= plane : c.y <= plane;
                if (ina) res.Add(a);
                if (ina != inc)
                {
                    float t = (plane - a.y) / (c.y - a.y);
                    res.Add((MeshData.V.Lerp(a.v, c.v, t), plane));
                }
            }
            return res;
        }

        /// <summary>Maps a renderer-local vertex: to building space, stretch the slice into the section box, back to local.</summary>
        private struct SliceFit
        {
            public Matrix4x4 M, Minv, MinvT, MT;
            public Vector3 S, from, to;

            public MeshData.V Apply(MeshData.V x)
            {
                var pb = M.MultiplyPoint3x4(x.p);
                x.p = Minv.MultiplyPoint3x4(to + Vector3.Scale(pb - from, S));
                var nb = MinvT.MultiplyVector(x.n);
                nb = new Vector3(nb.x / S.x, nb.y / S.y, nb.z / S.z);
                x.n = MT.MultiplyVector(nb).normalized;
                var tb = Vector3.Scale(M.MultiplyVector(new Vector3(x.t.x, x.t.y, x.t.z)), S);
                var tl = Minv.MultiplyVector(tb).normalized;
                x.t = new Vector4(tl.x, tl.y, tl.z, x.t.w);
                return x;
            }
        }

        /// <summary>Source mesh attributes (only the channels the mesh has).</summary>
        private class MeshData
        {
            public struct V
            {
                public Vector3 p, n;
                public Vector4 t;
                public Vector2 u0, u1;
                public Color c;

                public static V Lerp(V a, V b, float t) => new V
                {
                    p = Vector3.LerpUnclamped(a.p, b.p, t), n = Vector3.LerpUnclamped(a.n, b.n, t).normalized,
                    t = new Vector4(Mathf.LerpUnclamped(a.t.x, b.t.x, t), Mathf.LerpUnclamped(a.t.y, b.t.y, t), Mathf.LerpUnclamped(a.t.z, b.t.z, t), a.t.w),
                    u0 = Vector2.LerpUnclamped(a.u0, b.u0, t), u1 = Vector2.LerpUnclamped(a.u1, b.u1, t), c = Color.LerpUnclamped(a.c, b.c, t),
                };
            }

            public readonly Vector3[] v, n;
            public readonly Vector4[] t;
            public readonly List<Vector2> uv0 = new List<Vector2>(), uv1 = new List<Vector2>();
            public readonly Color32[] col;
            public readonly bool hasN, hasT, hasUv0, hasUv1, hasCol;

            public MeshData(Mesh m, Vector3[] verts)
            {
                v = verts;
                n = m.normals;
                t = m.tangents;
                m.GetUVs(0, uv0);
                m.GetUVs(1, uv1);
                col = m.colors32;
                hasN = n != null && n.Length == v.Length;
                hasT = t != null && t.Length == v.Length;
                hasUv0 = uv0.Count == v.Length;
                hasUv1 = uv1.Count == v.Length;
                hasCol = col != null && col.Length == v.Length;
            }

            public V Get(int i) => new V
            {
                p = v[i], n = hasN ? n[i] : Vector3.up, t = hasT ? t[i] : new Vector4(1f, 0f, 0f, 1f),
                u0 = hasUv0 ? uv0[i] : Vector2.zero, u1 = hasUv1 ? uv1[i] : Vector2.zero, c = hasCol ? (Color)col[i] : Color.white,
            };
        }

        /// <summary>Output vertex lists for one section mesh.</summary>
        private class MeshBuilder
        {
            private readonly MeshData src;
            private readonly List<Vector3> p = new List<Vector3>(), n = new List<Vector3>();
            private readonly List<Vector4> t = new List<Vector4>();
            private readonly List<Vector2> u0 = new List<Vector2>(), u1 = new List<Vector2>();
            private readonly List<Color> c = new List<Color>();

            public MeshBuilder(MeshData source) => src = source;

            public int Shared(int original, Dictionary<int, int> map, SliceFit fit)
            {
                if (map.TryGetValue(original, out int i)) return i;
                i = Add(src.Get(original), fit);
                map[original] = i;
                return i;
            }

            public int Add(MeshData.V x, SliceFit fit)
            {
                x = fit.Apply(x);
                p.Add(x.p); n.Add(x.n); t.Add(x.t); u0.Add(x.u0); u1.Add(x.u1); c.Add(x.c);
                return p.Count - 1;
            }

            /// <summary>Linear X/Z remap (building space) so the vertices' extent equals the box's X/Z extent.</summary>
            public void FitXZ(Matrix4x4 M, Matrix4x4 Minv, Bounds box)
            {
                if (p.Count == 0) return;
                var bb = new Bounds(M.MultiplyPoint3x4(p[0]), Vector3.zero);
                for (int i = 1; i < p.Count; i++) bb.Encapsulate(M.MultiplyPoint3x4(p[i]));
                if (bb.size.x < 1e-3f || bb.size.z < 1e-3f) return;
                float sx = box.size.x / bb.size.x, sz = box.size.z / bb.size.z;
                if (Mathf.Abs(sx - 1f) < 1e-3f && Mathf.Abs(sz - 1f) < 1e-3f && (bb.min - box.min).sqrMagnitude < 1e-4f) return;
                for (int i = 0; i < p.Count; i++)
                {
                    var q = M.MultiplyPoint3x4(p[i]);
                    q.x = box.min.x + (q.x - bb.min.x) * sx;
                    q.z = box.min.z + (q.z - bb.min.z) * sz;
                    p[i] = Minv.MultiplyPoint3x4(q);
                }
            }

            public Mesh Build(string name, List<int>[] subTris)
            {
                var mesh = new Mesh { name = name };
                if (p.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
                mesh.SetVertices(p);
                if (src.hasN) mesh.SetNormals(n);
                if (src.hasT) mesh.SetTangents(t);
                if (src.hasUv0) mesh.SetUVs(0, u0);
                if (src.hasUv1) mesh.SetUVs(1, u1);
                if (src.hasCol) mesh.SetColors(c);
                mesh.subMeshCount = subTris.Length;
                for (int k = 0; k < subTris.Length; k++) mesh.SetTriangles(subTris[k], k, false);
                mesh.RecalculateBounds();
                return mesh;
            }
        }

        // ================================================================== 3) destructible facades

        private struct FacadePreset
        {
            public Color wall, window, lit, roof;
            public float bay, floor, litRatio, litIntensity, wallSmooth, windowSmooth, metallic;
            public Vector2 windowSize;
        }

        // Palettes read from the Urban Skyscrapers facade textures (t3.png, city textures.png): dense curtain walls,
        // narrow bays, few lit windows (daylight), dark mullions.
        private static readonly FacadePreset BlueGlass = new FacadePreset
        {
            wall = new Color(0.13f, 0.22f, 0.32f), window = new Color(0.38f, 0.60f, 0.78f), lit = new Color(1f, 0.85f, 0.6f),
            roof = new Color(0.24f, 0.25f, 0.27f), bay = 1.6f, floor = 3.6f, windowSize = new Vector2(0.88f, 0.86f),
            litRatio = 0.05f, litIntensity = 0.6f, wallSmooth = 0.5f, windowSmooth = 0.92f, metallic = 0.55f,
        };
        private static readonly FacadePreset SilverGlass = new FacadePreset
        {
            wall = new Color(0.30f, 0.31f, 0.33f), window = new Color(0.68f, 0.69f, 0.72f), lit = new Color(1f, 0.85f, 0.6f),
            roof = new Color(0.24f, 0.25f, 0.27f), bay = 1.5f, floor = 3.6f, windowSize = new Vector2(0.9f, 0.88f),
            litRatio = 0.04f, litIntensity = 0.5f, wallSmooth = 0.45f, windowSmooth = 0.95f, metallic = 0.7f,
        };
        private static readonly FacadePreset SlateGlass = new FacadePreset
        {
            wall = new Color(0.56f, 0.58f, 0.62f), window = new Color(0.22f, 0.31f, 0.43f), lit = new Color(1f, 0.85f, 0.6f),
            roof = new Color(0.24f, 0.25f, 0.27f), bay = 2.0f, floor = 3.8f, windowSize = new Vector2(0.55f, 0.82f),
            litRatio = 0.08f, litIntensity = 0.7f, wallSmooth = 0.3f, windowSmooth = 0.9f, metallic = 0.5f,
        };
        private static readonly FacadePreset Terracotta = new FacadePreset
        {
            wall = new Color(0.30f, 0.24f, 0.30f), window = new Color(0.83f, 0.66f, 0.60f), lit = new Color(1f, 0.85f, 0.6f),
            roof = new Color(0.24f, 0.25f, 0.27f), bay = 2.4f, floor = 3.8f, windowSize = new Vector2(0.62f, 0.78f),
            litRatio = 0.06f, litIntensity = 0.6f, wallSmooth = 0.25f, windowSmooth = 0.7f, metallic = 0.3f,
        };

        /// <summary>Swaps the wall facade material of every DestructibleStructure piece for an Urban-styled copy.</summary>
        public static void ApplyDestructibleFacadesToActiveScene()
        {
            if (!CheckScene()) return;
            var map = new Dictionary<Material, Material>();
            int pieces = 0, structures = 0;
            foreach (var ds in Object.FindObjectsOfType<DestructibleStructure>(true))
            {
                structures++;
                foreach (var p in ds.Pieces)
                {
                    if (!p || !p.Renderer) continue;
                    var r = p.Renderer;
                    var m = r.sharedMaterial;
                    if (!m || !m.shader || m.shader.name != FacadeShader) continue;
                    if (!map.TryGetValue(m, out var urban)) map[m] = urban = UrbanFacadeFor(m);
                    if (r.sharedMaterial == urban) continue;
                    r.sharedMaterial = urban;
                    EditorUtility.SetDirty(r);
                    pieces++;
                }
            }
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            Debug.Log($"[UrbanCityTool] Urban facades: {pieces} wall pieces in {structures} destructible buildings, {map.Count} material(s) in {MaterialFolder}");
        }

        private static Material UrbanFacadeFor(Material original)
        {
            EnsureFolder(MaterialFolder);
            string originalPath = AssetDatabase.GetAssetPath(original);
            bool alreadyUrban = originalPath.StartsWith(MaterialFolder);
            string baseName = alreadyUrban ? original.name.Replace("Urban_", "") : original.name;
            string path = alreadyUrban ? originalPath : $"{MaterialFolder}/Urban_{baseName}.mat";

            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!mat)
            {
                mat = new Material(original) { name = "Urban_" + baseName }; // copy: the shared original stays untouched
                AssetDatabase.CreateAsset(mat, path);
            }
            ApplyPreset(mat, PresetFor(baseName));
            mat.enableInstancing = true; // debris pieces keep instancing (per-renderer _OrigObjectToWorld is an instanced prop)
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static FacadePreset PresetFor(string name)
        {
            string n = name.ToLowerInvariant();
            if (n.Contains("glassblue") || n.Contains("teal")) return BlueGlass;
            if (n.Contains("white")) return SilverGlass;
            if (n.Contains("steel") || n.Contains("dark")) return SlateGlass;
            if (n.Contains("sand") || n.Contains("concrete")) return Terracotta;
            var all = new[] { BlueGlass, SilverGlass, SlateGlass, Terracotta };
            return all[Mathf.Abs(name.GetHashCode()) % all.Length];
        }

        private static void ApplyPreset(Material m, FacadePreset p)
        {
            m.SetColor("_WallColor", p.wall);
            m.SetColor("_WindowColor", p.window);
            m.SetColor("_WindowLitColor", p.lit);
            m.SetColor("_RoofColor", p.roof);
            m.SetFloat("_BayWidth", p.bay);
            m.SetFloat("_FloorHeight", p.floor);
            m.SetVector("_WindowSize", new Vector4(p.windowSize.x, p.windowSize.y, 0f, 0f));
            m.SetFloat("_LitRatio", p.litRatio);
            m.SetFloat("_LitIntensity", p.litIntensity);
            m.SetFloat("_WallSmoothness", p.wallSmooth);
            m.SetFloat("_WindowSmoothness", p.windowSmooth);
            m.SetFloat("_Metallic", p.metallic);
        }

        // ================================================================== utils

        /// <summary>Section-based buildings of the active scene (piece-based DestructibleStructures excluded), sorted by ID.</summary>
        /// <summary>
        /// Visual-only skyline around the map (CityRoot/Backdrop boxes): each box gets an Urban Skyscrapers model fitted to
        /// it (height exact, footprint stretch limited to x0.8-1.25 of the uniform scale, so nothing looks squashed;
        /// models only rotated by their up-axis fix and 0/90 deg), double-sided project material copies (no see-through
        /// faces), no colliders, static-batched. The boxes are kept but hidden. Original assets untouched.
        /// </summary>
        [MenuItem("Tools/City/Urban/4 Apply Urban Models To Backdrop", priority = 63)]
        public static int ApplyUrbanToBackdrop()
        {
            if (!CheckScene()) return 0;
            var root = GameObject.Find("CityRoot/Backdrop");
            if (!root) return 0;
            var old = root.transform.Find("__UrbanBackdrop");
            if (old) Object.DestroyImmediate(old.gameObject);
            var boxes = new List<Transform>();
            foreach (Transform t in root.transform) boxes.Add(t);
            var holder = new GameObject("__UrbanBackdrop").transform;
            holder.SetParent(root.transform, false);

            var candidates = LoadCandidates();
            var use = new Dictionary<string, int>();
            var ds = Shader.Find("CowMeat/UrbanDoubleSided");
            string dsDir = MaterialFolder + "/DoubleSided";
            EnsureFolder(dsDir);
            var matMap = new Dictionary<Material, Material>();
            int placed = 0;
            foreach (var t in boxes)
            {
                var r = t.GetComponent<Renderer>();
                if (!r) continue;
                t.gameObject.SetActive(true);
                var bb = r.bounds;
                float W = bb.size.x, H = bb.size.y, D = bb.size.z;
                Candidate best = null;
                float bestCost = float.MaxValue;
                foreach (var c in candidates)
                {
                    float s = H / c.h;
                    float cost = Mathf.Abs(Mathf.Log(W / (c.w * s))) + Mathf.Abs(Mathf.Log(D / (c.d * s))) + 0.08f * Get(use, c.Key);
                    if (cost < bestCost) { bestCost = cost; best = c; }
                }
                if (best == null) continue;
                use[best.Key] = Get(use, best.Key) + 1;

                var wrap = new GameObject("BackdropUrban_" + t.name).transform;
                wrap.SetParent(holder, false);
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(best.prefab, wrap);
                PrefabUtility.UnpackPrefabInstance(inst, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                inst.transform.localPosition = Vector3.zero;
                inst.transform.localRotation = Quaternion.Euler(best.rotation) * best.prefab.transform.localRotation;
                inst.transform.localScale = best.prefab.transform.localScale;
                foreach (var c in inst.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
                // Fit: exact height, footprint stretch limited around the uniform scale (no squashed / stretched look).
                var vb = WorldBounds(inst);
                float sy = H / Mathf.Max(0.1f, vb.size.y);
                float sx = Mathf.Clamp(W / Mathf.Max(0.1f, vb.size.x), sy * 0.8f, sy * 1.25f);
                float sz = Mathf.Clamp(D / Mathf.Max(0.1f, vb.size.z), sy * 0.8f, sy * 1.25f);
                wrap.localScale = new Vector3(sx, sy, sz);
                vb = WorldBounds(inst);
                wrap.position += new Vector3(bb.center.x - vb.center.x, bb.min.y - vb.min.y, bb.center.z - vb.center.z);
                foreach (var mr in inst.GetComponentsInChildren<Renderer>(true))
                {
                    var mats = mr.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var src = mats[i];
                        if (!src || !ds) continue;
                        if (!matMap.TryGetValue(src, out var copy))
                        {
                            string path = dsDir + "/" + src.name.Replace(".", "_") + "_DS.mat";
                            copy = AssetDatabase.LoadAssetAtPath<Material>(path);
                            if (!copy)
                            {
                                copy = new Material(ds) { name = src.name + "_DS" };
                                copy.color = src.color;
                                copy.mainTexture = src.mainTexture;
                                if (src.HasProperty("_Glossiness")) copy.SetFloat("_Glossiness", src.GetFloat("_Glossiness"));
                                if (src.HasProperty("_Metallic")) copy.SetFloat("_Metallic", src.GetFloat("_Metallic"));
                                copy.enableInstancing = true;
                                AssetDatabase.CreateAsset(copy, path);
                            }
                            matMap[src] = copy;
                        }
                        mats[i] = copy;
                    }
                    mr.sharedMaterials = mats;
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                }
                SetStaticRecursive(wrap.gameObject);
                t.gameObject.SetActive(false); // the old box stays (hidden) for reference / revert
                placed++;
            }
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            Debug.Log($"[UrbanCityTool] Backdrop: {placed} Urban models placed ({use.Count} distinct models)");
            return placed;
        }

        private static Bounds WorldBounds(GameObject go)
        {
            var rs = go.GetComponentsInChildren<Renderer>(true);
            var b = rs.Length > 0 ? rs[0].bounds : new Bounds(go.transform.position, Vector3.zero);
            foreach (var r in rs) b.Encapsulate(r.bounds);
            return b;
        }

        private static void SetStaticRecursive(GameObject go)
        {
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
            foreach (Transform c in go.transform) SetStaticRecursive(c.gameObject);
        }

        private static List<Building> SectionBuildings()
        {
            var list = new List<Building>();
            foreach (var b in Object.FindObjectsOfType<Building>(true))
                if (b && b.Sections != null && b.Sections.Length > 0 && !b.GetComponent<DestructibleStructure>()) list.Add(b);
            list.Sort((a, c) => string.CompareOrdinal(a.BuildingId, c.BuildingId));
            return list;
        }

        private static float BuildingHeight(Building b)
        {
            if (b.Height > 1f) return b.Height;
            float h = 0f;
            foreach (var s in b.Sections) if (s) h = Mathf.Max(h, s.GetLocalBounds().max.y);
            return Mathf.Max(1f, h);
        }

        private static bool CheckScene()
        {
            var scene = SceneManager.GetActiveScene();
            if (string.IsNullOrEmpty(scene.path))
            {
                Debug.LogError("[UrbanCityTool] Save the active scene first (generated meshes are stored per scene).");
                return false;
            }
            foreach (var p in ProtectedScenes)
            {
                if (scene.path != p) continue;
                Debug.LogError($"[UrbanCityTool] Refusing to modify protected scene {scene.path}. Work on a copy.");
                return false;
            }
            return true;
        }

        private static int Get<T>(Dictionary<T, int> d, T key) => d.TryGetValue(key, out int v) ? v : 0;

        private static string SafeName(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
