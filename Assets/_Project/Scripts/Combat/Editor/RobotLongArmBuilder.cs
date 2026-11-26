using System.Text;
using CowMeat.Player;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CowMeat.Combat.EditorTools
{
    /// <summary>
    /// Builds the longer-arm test robot WITHOUT touching the MediumMechStriker FBX / prefabs or PlayerRobot_MechStriker:
    ///  1) copies of the two arm meshes (Assets/_Project/Prefabs/Characters/LongArm/): the rig is rigid-skinned, so each
    ///     vertex is remapped in its own bone's bind space along the bone axis (Y) with a piecewise-linear map - joint
    ///     ends stay rigid, only the middle tube stretches, the far end is shifted. Normals / tangents follow the stretch.
    ///       upper arm: shoulder -> elbow 1.85 -> 1.85 * UpperArmFactor (the elbow bone moves the same amount at runtime,
    ///                  RobotArmExtender), forearm: elbow -> fist / gun head + ForearmDelta (head and muzzle shifted).
    ///  2) prefab VARIANT PlayerRobot_MechStriker_LongArm: new arm meshes, Muzzle moved with the gun head,
    ///     RobotArmExtender, and punchReachBonus / punchHeightBonus = measured fist shift at the jab impact frames.
    ///  3) ArmLengthCompare.unity: base and long-arm robots side by side cycling the punch combo with the hit spheres.
    ///  4) CombatCity_Scaled_LongArm.unity: copy of CombatCity_Scaled with the player robot swapped to the variant.
    /// </summary>
    public static class RobotLongArmBuilder
    {
        public const float UpperArmFactor = 1.18f;   // shoulder -> elbow +18 %
        public const float ForearmDelta = 0.40f;     // bone units: elbow -> muzzle 3.30 -> 3.70 (+12 %)
        private const float ElbowRest = 1.85f;       // LowerArm rest localPosition.y
        // Bone-space stretch windows (measured profiles: upper arm verts -0.30..1.99, forearm -0.48..3.11 with a thin
        // wrist at ~2.0-2.3 and the fist / gun head above 2.4).
        private const float UpperA = 0.25f, UpperB = 1.35f;
        private const float LowerA = 0.60f, LowerB = 2.30f;
        private const float FistCenterY = 2.75f;     // middle of the fist / gun head (LowerArm space)

        private const string Folder = "Assets/_Project/Prefabs/Characters/LongArm";
        public const string VariantPath = "Assets/_Project/Prefabs/Characters/PlayerRobot_MechStriker_LongArm.prefab";
        private const string CompareScenePath = "Assets/_Project/Scenes/ArmLengthCompare.unity";
        private const string SourceCombatScene = "Assets/_Project/Scenes/CombatCity_Scaled.unity";
        private const string LongArmCombatScene = "Assets/_Project/Scenes/CombatCity_Scaled_LongArm.unity";

        [MenuItem("Tools/Combat/Long Arm/Build Variant + Compare Scene + Combat Scene", priority = 50)]
        public static void BuildAll()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var variant = BuildVariant(out var report);
            BuildCompareScene(variant);
            BuildCombatScene(variant);
            Debug.Log("[RobotLongArmBuilder]\n" + report);
        }

        // ================================================================== meshes + variant

        public static GameObject BuildVariant(out string report)
        {
            var sb = new StringBuilder();
            var basePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterAssetBuilder.RobotPrefabPath);
            EnsureFolder(Folder);

            var inst = (GameObject)PrefabUtility.InstantiatePrefab(basePrefab);
            try
            {
                inst.name = "PlayerRobot_MechStriker_LongArm";
                Transform lowerL = FindDeep(inst.transform, "LowerArm_L"), lowerR = FindDeep(inst.transform, "LowerArm_R");
                foreach (var smr in inst.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    bool left = smr.name.EndsWith("ArmLeft"), right = smr.name.EndsWith("ArmRight");
                    if (!left && !right) continue;
                    var mesh = BuildArmMesh(smr, left ? "_L" : "_R", sb);
                    smr.sharedMesh = mesh;
                    var b = smr.localBounds;
                    b.Expand(2f); // the arm reaches a little further than the original bounds
                    smr.localBounds = b;
                }

                var muzzle = FindDeep(inst.transform, "Muzzle");
                if (muzzle) muzzle.localPosition += Vector3.up * ForearmDelta; // rides on the shifted gun head

                var ext = inst.GetComponent<RobotArmExtender>() ?? inst.AddComponent<RobotArmExtender>();
                ext.lowerArmL = lowerL;
                ext.lowerArmR = lowerR;
                ext.upperArmFactor = UpperArmFactor;

                // Hit sphere follows the fist: same calibration as the base robot, shifted by the measured fist move.
                var baseFist = MeasureJabFists(basePrefab, false, sb, "base", out _);
                var longFist = MeasureJabFists(inst, true, sb, "long", out float longFistSide);
                var pc = inst.GetComponent<PlayerRobotController>();
                pc.punchReachBonus = Mathf.Round((longFist.z - baseFist.z) * 10f) / 10f;
                pc.punchHeightBonus = Mathf.Round((longFist.y - baseFist.y) * 10f) / 10f;
                pc.punchSideOffset = Mathf.Round(longFistSide * 10f) / 10f; // right jab fist x (left jab mirrored)
                sb.AppendLine($"punchReachBonus={pc.punchReachBonus} punchHeightBonus={pc.punchHeightBonus} punchSideOffset={pc.punchSideOffset} " +
                              $"(base hit sphere fwd {pc.meleeReach} up {pc.meleeHeight} r {pc.meleeRadius})");

                var variant = PrefabUtility.SaveAsPrefabAsset(inst, VariantPath);
                sb.AppendLine("variant: " + VariantPath);
                report = sb.ToString();
                return variant;
            }
            finally { Object.DestroyImmediate(inst); }
        }

        private static Mesh BuildArmMesh(SkinnedMeshRenderer smr, string side, StringBuilder sb)
        {
            var src = smr.sharedMesh;
            int upper = -1, lower = -1;
            for (int i = 0; i < smr.bones.Length; i++)
            {
                if (!smr.bones[i]) continue;
                if (smr.bones[i].name == "UpperArm" + side) upper = i;
                else if (smr.bones[i].name == "LowerArm" + side) lower = i;
            }
            var mesh = Object.Instantiate(src);
            mesh.name = src.name + "_LongArm";
            var v = mesh.vertices;
            var n = mesh.normals;
            var t = mesh.tangents;
            var bw = mesh.boneWeights;
            var bp = mesh.bindposes;
            float du = ElbowRest * (UpperArmFactor - 1f);
            int movedU = 0, movedL = 0;
            for (int i = 0; i < v.Length; i++)
            {
                int bi = bw[i].boneIndex0; // rigid skin: one bone per vertex
                if (bi == upper) { Remap(bp[bi], ref v[i], n, t, i, UpperA, UpperB, du); movedU++; }
                else if (bi == lower) { Remap(bp[bi], ref v[i], n, t, i, LowerA, LowerB, ForearmDelta); movedL++; }
            }
            mesh.vertices = v;
            if (n != null && n.Length == v.Length) mesh.normals = n;
            if (t != null && t.Length == v.Length) mesh.tangents = t;
            mesh.RecalculateBounds();

            string path = $"{Folder}/{mesh.name}.asset";
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing)
            {
                EditorUtility.CopySerialized(mesh, existing);
                Object.DestroyImmediate(mesh);
                mesh = existing;
            }
            else AssetDatabase.CreateAsset(mesh, path);
            sb.AppendLine($"{smr.name}: {movedU} upper-arm + {movedL} forearm verts remapped -> {path}");
            return mesh;
        }

        /// <summary>
        /// Piecewise-linear remap of the bone-space Y: y &lt; a unchanged, a..b stretched by (b - a + delta) / (b - a),
        /// y &gt; b shifted by delta. Normals scale with the inverse stretch, tangents with the stretch.
        /// </summary>
        private static void Remap(Matrix4x4 bind, ref Vector3 vertex, Vector3[] normals, Vector4[] tangents, int i, float a, float b, float delta)
        {
            var inv = bind.inverse;
            var p = bind.MultiplyPoint3x4(vertex);
            float s = (b - a + delta) / (b - a);
            bool inWindow = p.y > a && p.y < b;
            if (p.y >= b) p.y += delta;
            else if (inWindow) p.y = a + (p.y - a) * s;
            vertex = inv.MultiplyPoint3x4(p);
            if (!inWindow) return;
            if (normals != null && i < normals.Length)
            {
                var nb = bind.MultiplyVector(normals[i]);
                nb.y /= s;
                normals[i] = inv.MultiplyVector(nb.normalized).normalized;
            }
            if (tangents != null && i < tangents.Length)
            {
                var tb = bind.MultiplyVector(tangents[i]);
                tb.y *= s;
                var tw = inv.MultiplyVector(tb.normalized).normalized;
                tangents[i] = new Vector4(tw.x, tw.y, tw.z, tangents[i].w);
            }
        }

        /// <summary>
        /// Fist centre (root space: x right, y up, z forward) at the impact frame of the right jab (combo 0) and left
        /// jab (combo 1), averaged. Samples the project clips the Animator plays; long arm = elbow moved like at runtime.
        /// </summary>
        private static Vector3 MeasureJabFists(GameObject source, bool longArm, StringBuilder sb, string label, out float rightJabSide)
        {
            var go = source.scene.IsValid() ? Object.Instantiate(source) : (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var rig = go.GetComponent<PlayerRobotRig>();
                var animGo = go.GetComponentInChildren<Animator>().gameObject;
                Vector3 sum = Vector3.zero;
                float sideSum = 0f;
                foreach (var (clipName, side) in new[] { (rig.punchClip, "_R"), ("c1PunchLeft", "_L") })
                {
                    var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>($"{CharacterAssetBuilder.AnimRoot}/Robot/Clips/{clipName}.anim");
                    clip.SampleAnimation(animGo, clip.length * rig.punchImpact);
                    var lowerArm = FindDeep(go.transform, "LowerArm" + side);
                    if (longArm) lowerArm.localPosition = new Vector3(0f, ElbowRest * UpperArmFactor, 0f);
                    var fist = lowerArm.TransformPoint(0f, FistCenterY + (longArm ? ForearmDelta : 0f), 0f);
                    var shoulder = FindDeep(go.transform, "Shoulder" + side).position;
                    sb.AppendLine($"  {label} {clipName}: fist fwd {fist.z:0.0} up {fist.y:0.0} side {fist.x:0.0} | shoulder->fist {Vector3.Distance(shoulder, fist):0.0} m");
                    sum += fist;
                    sideSum += side == "_R" ? fist.x : -fist.x;
                }
                rightJabSide = sideSum * 0.5f;
                return sum * 0.5f;
            }
            finally { Object.DestroyImmediate(go); }
        }

        // ================================================================== scenes

        private static void BuildCompareScene(GameObject variant)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.localScale = new Vector3(40f, 1f, 40f);
            ground.layer = CombatLayers.Ground;
            const string matPath = Folder + "/CompareGround.mat";
            var gm = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (!gm)
            {
                gm = new Material(Shader.Find("Standard")) { color = new Color(0.35f, 0.37f, 0.4f) };
                AssetDatabase.CreateAsset(gm, matPath);
            }
            ground.GetComponent<Renderer>().sharedMaterial = gm;

            var basePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterAssetBuilder.RobotPrefabPath);
            var a = Showcase(basePrefab, new Vector3(-28f, 0f, 0f), "Robot_Base");
            var b = Showcase(variant, new Vector3(28f, 0f, 0f), "Robot_LongArm");

            var demo = new GameObject("ArmCompareDemo").AddComponent<ArmCompareDemo>();
            demo.robots = new[] { a.GetComponent<PlayerRobotRig>(), b.GetComponent<PlayerRobotRig>() };
            demo.labels = new[] { "BASE", "LONG ARM (+18% upper / +12% forearm)" };
            demo.settingsFrom = new[] { basePrefab.GetComponent<PlayerRobotController>(), variant.GetComponent<PlayerRobotController>() };

            var cam = Camera.main;
            cam.transform.position = new Vector3(95f, 48f, 95f);
            cam.transform.LookAt(new Vector3(0f, 28f, 10f));
            cam.farClipPlane = 3000f;
            demo.cam = cam;

            EditorSceneManager.SaveScene(scene, CompareScenePath);
        }

        /// <summary>Display-only robot: gameplay controller removed (it reads player input), rig / animator / FX kept.</summary>
        private static GameObject Showcase(GameObject prefab, Vector3 pos, string name)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            go.name = name;
            go.transform.SetPositionAndRotation(pos, Quaternion.identity);
            Object.DestroyImmediate(go.GetComponent<PlayerRobotController>());
            return go;
        }

        private static void BuildCombatScene(GameObject variant)
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(LongArmCombatScene) == null && !AssetDatabase.CopyAsset(SourceCombatScene, LongArmCombatScene))
            {
                Debug.LogError("[RobotLongArmBuilder] could not copy " + SourceCombatScene);
                return;
            }
            var scene = EditorSceneManager.OpenScene(LongArmCombatScene);
            int swapped = 0;
            foreach (var pc in Object.FindObjectsOfType<PlayerRobotController>(true))
            {
                var root = PrefabUtility.GetOutermostPrefabInstanceRoot(pc.gameObject);
                if (!root || PrefabUtility.GetCorrespondingObjectFromSource(root) == variant) continue;
                // The variant derives from the robot prefab: object references (HUD, camera, kaiju target) are kept.
                PrefabUtility.ReplacePrefabAssetOfPrefabInstance(root, variant, InteractionMode.AutomatedAction);
                swapped++;
            }
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[RobotLongArmBuilder] {LongArmCombatScene}: {swapped} robot(s) swapped to the long-arm variant");
        }

        private static Transform FindDeep(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform c in t)
            {
                var r = FindDeep(c, name);
                if (r) return r;
            }
            return null;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            var parent = System.IO.Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(folder));
        }
    }
}
