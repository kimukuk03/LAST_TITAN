using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CowMeat.Combat.EditorTools
{
    /// <summary>
    /// Replaces the primitive robot / kaiju with the imported assets, without touching the original asset files:
    ///  1) copies the used clips into Assets/_Project/Animation (own Loop settings),
    ///  2) builds project Animator Controllers (parameters + transitions match the clips that exist),
    ///  3) builds project prefabs: factory gameplay root (controller, health, CharacterController, beam FX) + model,
    ///  4) copies CombatTest.unity to CombatTest_Assets.unity and swaps the characters there (CombatTest is preserved).
    /// Root motion is off on both: CharacterControllers move the characters, clips are visual only.
    /// </summary>
    public static class CharacterAssetBuilder
    {
        private const string MechPrefab = "Assets/MediumMechStriker/Prefabs/MediumMechStriker/Blue/MediumMechStrikerBlue.prefab";
        internal const string MechFbx = "Assets/MediumMechStriker/FBX/MediumMechStriker/MediumMechStriker.fbx";
        private const string LizardPrefab = "Assets/Hatogame_new/Lizard/Perfabs/Lizard_A.prefab";
        private const string LizardAnim = "Assets/Hatogame_new/Lizard/Animation/Lizard@";

        internal const string AnimRoot = "Assets/_Project/Animation";
        private const string PrefabRoot = "Assets/_Project/Prefabs/Characters";
        internal const string RobotControllerPath = AnimRoot + "/Robot/RobotMech.controller";
        private const string KaijuControllerPath = AnimRoot + "/Kaiju/KaijuLizard.controller";
        public const string RobotPrefabPath = PrefabRoot + "/PlayerRobot_MechStriker.prefab";
        public const string KaijuPrefabPath = PrefabRoot + "/Kaiju_Lizard.prefab";
        public const string ScenePath = "Assets/_Project/Scenes/Archive/CombatTest_Assets.unity";

        // Scales measured from the clips' bounds: mech idle 15.46 m tall, lizard idle 2.50 m tall.
        private const float RobotScale = PlayerRobotFactory.Height / 15.46f;
        private const float KaijuScale = 60f / 2.5f;

        // Lizard clip ground speeds (feet travel per second, model units, measured): walk 3.52, run 5.40.
        // At 60 m that is 84 / 130 m/s. The kaiju walks at 22 m/s (was 14): walk plays at 22/84 = 0.26x, a heavy
        // stride without foot sliding; 14 m/s would need 0.17x (near slow motion). Run sits at the proportional
        // threshold so the same playback rate keeps the feet planted across the whole blend.
        private const float LizardWalkGround = 3.52f, LizardRunGround = 5.40f;
        private const float KaijuWalkSpeed = 22f;

        [MenuItem("Tools/Combat/Build Asset Characters + CombatTest_Assets Scene", priority = 41)]
        public static void BuildAll()
        {
            if (EditorSceneManager.GetActiveScene().isDirty && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var robotCtrl = BuildRobotController();
            var kaijuCtrl = BuildKaijuController();
            var robot = BuildRobotPrefab(robotCtrl);
            var kaiju = BuildKaijuPrefab(kaijuCtrl);
            BuildScene(robot, kaiju);
            Debug.Log($"[CharacterAssetBuilder] Built {RobotPrefabPath}, {KaijuPrefabPath}, {ScenePath}");
        }

        // ================================================================== clips

        internal static AnimationClip CopyClip(string fbx, string name, string folder, bool loop)
        {
            AnimationClip src = null;
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(fbx))
                if (o is AnimationClip c && c.name == name) { src = c; break; }
            if (!src) throw new System.Exception($"Clip '{name}' not found in {fbx}");

            EnsureFolder(folder);
            string path = $"{folder}/{name}.anim";
            var copy = Object.Instantiate(src);
            copy.name = name;
            var s = AnimationUtility.GetAnimationClipSettings(copy);
            s.loopTime = loop;
            AnimationUtility.SetAnimationClipSettings(copy, s);
            var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (existing) { EditorUtility.CopySerialized(copy, existing); Object.DestroyImmediate(copy); return existing; }
            AssetDatabase.CreateAsset(copy, path);
            return copy;
        }

        // ================================================================== controllers

        private static AnimatorController NewController(string path)
        {
            EnsureFolder(System.IO.Path.GetDirectoryName(path).Replace('\\', '/'));
            AssetDatabase.DeleteAsset(path);
            var ac = AnimatorController.CreateAnimatorControllerAtPath(path);
            // Delete + recreate at the same path leaves stale in-memory references (a prefab saved right after showed a
            // null controller until reimport): write and reimport now.
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<AnimatorController>(path) ?? ac;
        }

        private static AnimatorState Clip(AnimatorStateMachine sm, string name, Motion m, Vector3 pos, string speedParam = null)
        {
            var st = sm.AddState(name, pos);
            st.motion = m;
            if (speedParam != null) { st.speedParameter = speedParam; st.speedParameterActive = true; }
            return st;
        }

        /// <summary>
        /// Any State -> state on a trigger (blocked once dead), back to <paramref name="back"/> near the end of the clip,
        /// cross-fading over <paramref name="blendOut"/> seconds (fixed duration, so it does not shrink when the clip is sped up).
        /// </summary>
        private static void OneShot(AnimatorStateMachine sm, AnimatorState st, string trigger, AnimatorState back,
                                    float exit = 0.92f, float blendIn = 0.08f, float blendOut = 0.15f)
        {
            var t = sm.AddAnyStateTransition(st);
            t.AddCondition(AnimatorConditionMode.If, 0f, trigger);
            t.AddCondition(AnimatorConditionMode.IfNot, 0f, "Dead");
            t.hasFixedDuration = true;
            t.duration = blendIn;
            t.canTransitionToSelf = true;
            var r = st.AddTransition(back);
            r.hasExitTime = true;
            r.exitTime = exit;
            r.hasFixedDuration = true;
            r.duration = blendOut;
        }

        private static AnimatorController BuildRobotController()
        {
            const string f = AnimRoot + "/Robot/Clips";
            var idle = CopyClip(MechFbx, "a4IdlePose", f, true);
            var walk = CopyClip(MechFbx, "a5WalkCycle", f, true);
            var run = CopyClip(MechFbx, "a7RunCycle", f, true);
            var back = CopyClip(MechFbx, "a6WalkCycleBack", f, true);
            var jet = CopyClip(MechFbx, "a8JumpJetFlying", f, true);
            var punchR = CopyClip(MechFbx, "c1PunchRight", f, false);
            var punchL = CopyClip(MechFbx, "c1PunchLeft", f, false);
            var kick = CopyClip(MechFbx, "c1KickRight", f, false);
            var hitF = CopyClip(MechFbx, "b1HitFront1", f, false);
            var hitB = CopyClip(MechFbx, "b1HitBack1", f, false);
            var deathFall = CopyClip(MechFbx, "b2DeathFallDown1", f, false);
            var deathPose = CopyClip(MechFbx, "b2DeathPose1", f, true);

            var ac = NewController(RobotControllerPath);
            ac.AddParameter("SignedSpeed", AnimatorControllerParameterType.Float); // m/s, negative = walking backward
            AddFloat(ac, "LocoSpeed", 1f);
            AddFloat(ac, "AttackSpeed", 1f);
            ac.AddParameter("Dash", AnimatorControllerParameterType.Bool);
            ac.AddParameter("Dead", AnimatorControllerParameterType.Bool);
            foreach (var t in new[] { "PunchR", "PunchL", "Kick", "HitFront", "HitBack" }) ac.AddParameter(t, AnimatorControllerParameterType.Trigger);

            var sm = ac.layers[0].stateMachine;
            var loco = ac.CreateBlendTreeInController("Locomotion", out var tree, 0);
            tree.blendType = BlendTreeType.Simple1D;
            tree.blendParameter = "SignedSpeed";
            tree.useAutomaticThresholds = false;
            tree.AddChild(back, -24f);
            tree.AddChild(idle, 0f);
            tree.AddChild(walk, 15f);
            tree.AddChild(run, 30f);
            loco.speedParameter = "LocoSpeed";
            loco.speedParameterActive = true;
            sm.defaultState = loco;

            var dash = Clip(sm, "Dash", jet, new Vector3(300, -80));
            var toDash = sm.AddAnyStateTransition(dash);
            toDash.AddCondition(AnimatorConditionMode.If, 0f, "Dash");
            toDash.AddCondition(AnimatorConditionMode.IfNot, 0f, "Dead");
            toDash.duration = 0.06f;
            toDash.canTransitionToSelf = false;
            var fromDash = dash.AddTransition(loco);
            fromDash.AddCondition(AnimatorConditionMode.IfNot, 0f, "Dash");
            fromDash.duration = 0.15f;

            OneShot(sm, Clip(sm, "PunchR", punchR, new Vector3(300, 0), "AttackSpeed"), "PunchR", loco);
            OneShot(sm, Clip(sm, "PunchL", punchL, new Vector3(300, 60), "AttackSpeed"), "PunchL", loco);
            OneShot(sm, Clip(sm, "Kick", kick, new Vector3(300, 120), "AttackSpeed"), "Kick", loco);
            // Hit clips are 0.4 s: blend in/out softly so they read as a flinch, not a pose snap.
            OneShot(sm, Clip(sm, "HitFront", hitF, new Vector3(300, 180)), "HitFront", loco, 0.75f, 0.1f, 0.2f);
            OneShot(sm, Clip(sm, "HitBack", hitB, new Vector3(300, 240)), "HitBack", loco, 0.75f, 0.1f, 0.2f);

            var fall = Clip(sm, "DeathFall", deathFall, new Vector3(550, 0));
            var pose = Clip(sm, "DeathPose", deathPose, new Vector3(550, 80));
            var toFall = sm.AddAnyStateTransition(fall);
            toFall.AddCondition(AnimatorConditionMode.If, 0f, "Dead");
            toFall.duration = 0.1f;
            toFall.canTransitionToSelf = false;
            var toPose = fall.AddTransition(pose);
            toPose.hasExitTime = true;
            toPose.exitTime = 1f;
            toPose.duration = 0.05f;
            RobotAirAnimatorSetup.AddAirStates(ac); // jump / fall / hover / land (Space)
            EditorUtility.SetDirty(ac);
            return ac;
        }

        private static AnimatorController BuildKaijuController()
        {
            const string f = AnimRoot + "/Kaiju/Clips";
            var idle = CopyClip(LizardAnim + "idle.FBX", "idle", f, true);
            var battle = CopyClip(LizardAnim + "battleidle.FBX", "battleidle", f, true);
            var walk = CopyClip(LizardAnim + "walk.FBX", "walk", f, true);
            var run = CopyClip(LizardAnim + "run.FBX", "run", f, true);
            var attack1 = CopyClip(LizardAnim + "attack1.FBX", "attack1", f, false);
            var attack2 = CopyClip(LizardAnim + "attack2.FBX", "attack2", f, false);
            var hit = CopyClip(LizardAnim + "hit.FBX", "hit", f, false);
            var die = CopyClip(LizardAnim + "die.FBX", "die", f, false);

            var ac = NewController(KaijuControllerPath);
            ac.AddParameter("Speed", AnimatorControllerParameterType.Float); // m/s
            AddFloat(ac, "LocoSpeed", 1f);
            AddFloat(ac, "AttackSpeed", 1f);
            ac.AddParameter("Combat", AnimatorControllerParameterType.Bool); // has a target (battle stance)
            ac.AddParameter("Dead", AnimatorControllerParameterType.Bool);
            foreach (var t in new[] { "Claw", "Tail", "Hit" }) ac.AddParameter(t, AnimatorControllerParameterType.Trigger);

            var sm = ac.layers[0].stateMachine;
            var idleSt = Clip(sm, "Idle", idle, new Vector3(0, -80));
            var loco = ac.CreateBlendTreeInController("Locomotion", out var tree, 0);
            tree.blendType = BlendTreeType.Simple1D;
            tree.blendParameter = "Speed";
            tree.useAutomaticThresholds = false;
            tree.AddChild(battle, 0f);
            tree.AddChild(walk, KaijuWalkSpeed); // KaijuController.walkSpeed
            tree.AddChild(run, KaijuWalkSpeed * LizardRunGround / LizardWalkGround);
            loco.speedParameter = "LocoSpeed";
            loco.speedParameterActive = true;
            sm.defaultState = idleSt;

            var toLoco = idleSt.AddTransition(loco);
            toLoco.AddCondition(AnimatorConditionMode.If, 0f, "Combat");
            toLoco.duration = 0.3f;
            var toIdle = loco.AddTransition(idleSt);
            toIdle.AddCondition(AnimatorConditionMode.IfNot, 0f, "Combat");
            toIdle.duration = 0.5f;

            // A 60 m body: start the follow-through blend earlier and longer so attacks settle back into the stance
            // instead of snapping (the clip's recovery overlaps KaijuController's Recover state).
            OneShot(sm, Clip(sm, "Attack1_Claw", attack1, new Vector3(300, 0), "AttackSpeed"), "Claw", loco, 0.85f, 0.15f, 0.4f);
            OneShot(sm, Clip(sm, "Attack2_TailSpin", attack2, new Vector3(300, 60), "AttackSpeed"), "Tail", loco, 0.9f, 0.2f, 0.4f);
            OneShot(sm, Clip(sm, "Hit", hit, new Vector3(300, 120), "AttackSpeed"), "Hit", loco, 0.85f, 0.1f, 0.3f);

            var dieSt = Clip(sm, "Die", die, new Vector3(550, 0));
            var toDie = sm.AddAnyStateTransition(dieSt);
            toDie.AddCondition(AnimatorConditionMode.If, 0f, "Dead");
            toDie.duration = 0.15f;
            toDie.canTransitionToSelf = false;
            EditorUtility.SetDirty(ac);
            return ac;
        }

        private static void AddFloat(AnimatorController ac, string name, float value)
        {
            ac.AddParameter(new AnimatorControllerParameter { name = name, type = AnimatorControllerParameterType.Float, defaultFloat = value });
        }

        // ================================================================== prefabs

        private static GameObject BuildRobotPrefab(AnimatorController ctrl)
        {
            var root = PlayerRobotFactory.Create(Vector3.zero, Quaternion.identity);
            root.name = "PlayerRobot_MechStriker";
            try
            {
                Object.DestroyImmediate(root.transform.Find("Visual").gameObject); // primitive body (gameplay parts stay)
                var model = AddModel(root.transform, MechPrefab, RobotScale, ctrl, CombatLayers.Player);

                // Muzzle at the front of the right gun-arm (measured on the idle pose), riding on LowerArm_R.
                var muzzle = AttachAt(model, MechPrefab, MechFbx, "a4IdlePose", "LowerArm_R", "Muzzle", new Vector3(3.45f, 10.1f, 3.0f));

                var cc = root.GetComponent<CharacterController>();
                cc.radius = 10f; // mech torso is ~22 m wide at 50 m (arms excluded)

                var rig = root.GetComponent<PlayerRobotRig>();
                rig.visualRoot = model.transform;
                rig.pelvis = rig.torso = rig.head = rig.leftArm = rig.rightArm = rig.leftLeg = rig.rightLeg = rig.cannon = null;
                rig.animator = model.GetComponent<Animator>();
                rig.aimBone = Find(model.transform, "UpperTorso");
                rig.walkGroundSpeed = 12.33f * RobotScale; // a5WalkCycle foot travel per second (measured)
                rig.backGroundSpeed = 7.35f * RobotScale;

                var pc = root.GetComponent<PlayerRobotController>();
                pc.muzzle = muzzle;
                // Punch clips reach their hit frame 0.78 s in (of 1.46 s): a 0.3 s windup plays them at ~2.6x, and the
                // rest of the clip (~0.26 s) matches active + recovery (0.28 s).
                pc.meleeWindup = 0.3f;
                return Save(root, RobotPrefabPath);
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static GameObject BuildKaijuPrefab(AnimatorController ctrl)
        {
            var root = KaijuFactory.Create(Vector3.zero, Quaternion.identity);
            root.name = "Kaiju_Lizard";
            try
            {
                foreach (var n in new[] { "LegL", "LegR", "Body" }) Object.DestroyImmediate(root.transform.Find(n).gameObject); // primitive body
                var model = AddModel(root.transform, LizardPrefab, KaijuScale, ctrl, CombatLayers.Kaiju);
                var m = model.transform;
                string battle = LizardAnim + "battleidle.FBX";

                var rig = root.GetComponent<KaijuRig>();
                rig.animator = model.GetComponent<Animator>();
                rig.body = null;
                rig.torso = Find(m, "Bip01 Spine1");
                rig.neck = Find(m, "Bip01 Neck");
                rig.head = Find(m, "Bip01 Head");
                rig.jaw = Find(m, "Bip01_Lip");
                rig.armL = rig.armR = rig.elbowL = rig.elbowR = rig.legL = rig.legR = rig.kneeL = rig.kneeR = null;
                // Beam origin just in front of the lower lip (battle stance), riding on the head bone.
                rig.mouth = AttachAt(model, LizardPrefab, battle, "battleidle", "Bip01 Head", "Mouth", new Vector3(0f, 2.08f, 1.23f));
                // Real tail bones + a tip marker continuing the last segment (tail_003 -> tail_004) by 90 %: the
                // tail attack hits along the animated tail.
                var t3 = Find(m, "Bip01_tail_003");
                var t4 = Find(m, "Bip01_tail_004");
                var tip = new GameObject("TailTip").transform;
                tip.SetParent(t4, false);
                tip.localPosition = t3.InverseTransformPoint(t4.position) * 0.9f; // children of this chain share the bone axis
                tip.gameObject.layer = model.layer;
                rig.tail = new[] { Find(m, "Bip01_tail_001"), Find(m, "Bip01_tail_002"), t3, t4, tip };
                rig.skinMaterial = model.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial; // cloned at runtime
                rig.spineMaterial = rig.clawMaterial = null;
                rig.walkGroundSpeed = LizardWalkGround * KaijuScale; // walk clip foot travel per second (measured)
                rig.walkBlendSpeed = KaijuWalkSpeed;

                var kc = root.GetComponent<KaijuController>();
                kc.walkSpeed = KaijuWalkSpeed;
                // attack1 hit frame is 1.23 s in: 0.85 s windup -> clip at ~1.45x. attack2 (3.9 s spin) over windup + swing.
                kc.clawWindup = 0.85f;
                kc.tailSwingTime = 1.6f;

                // Collision body matching the Lizard (battle stance: torso + arms ~45 m wide, chest/head leaning ~25 m
                // forward): wider capsule shifted forward so the visible body cannot sink into intact buildings.
                var kcc = root.GetComponent<CharacterController>();
                kcc.radius = 15f;
                kcc.center = new Vector3(0f, 29f, 5f);
                return Save(root, KaijuPrefabPath);
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static GameObject AddModel(Transform root, string prefabPath, float scale, RuntimeAnimatorController ctrl, int layer)
        {
            var model = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath), root);
            model.name = "Model";
            model.transform.localPosition = Vector3.zero;
            model.transform.localRotation = Quaternion.identity;
            model.transform.localScale = Vector3.one * scale;
            PrimitiveBuilder.SetLayerRecursively(model, layer);
            var an = model.GetComponent<Animator>();
            // Re-load from disk: the in-memory controller object can be stale after other assets were rebuilt in between
            // (a stale reference was saved into the robot prefab as null).
            var path = ctrl ? AssetDatabase.GetAssetPath(ctrl) : null;
            var onDisk = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(path);
            an.runtimeAnimatorController = onDisk ? onDisk : ctrl;
            if (!an.runtimeAnimatorController) Debug.LogError($"[CharacterAssetBuilder] {prefabPath}: animator controller is missing");
            an.applyRootMotion = false;
            an.cullingMode = AnimatorCullingMode.AlwaysAnimate; // hit points (tail, muzzle) must move off-screen too
            foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>()) smr.updateWhenOffscreen = true;
            return model;
        }

        /// <summary>
        /// Adds a marker under <paramref name="boneName"/> of the model, placed at <paramref name="modelPoint"/>
        /// (model-space, unscaled) as measured on a pose of the clip. Uses a throwaway instance for sampling so the
        /// model's own bones get no pose overrides. Marker forward = model forward in that pose.
        /// </summary>
        private static Transform AttachAt(GameObject model, string prefabPath, string clipAsset, string clipName, string boneName, string markerName, Vector3 modelPoint)
        {
            var temp = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath));
            temp.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                foreach (var o in AssetDatabase.LoadAllAssetsAtPath(clipAsset))
                    if (o is AnimationClip c && c.name == clipName) { c.SampleAnimation(temp, 0f); break; }
                var tb = Find(temp.transform, boneName);
                var localPos = tb.InverseTransformPoint(temp.transform.TransformPoint(modelPoint));
                var localRot = Quaternion.Inverse(tb.rotation) * temp.transform.rotation;
                var marker = new GameObject(markerName).transform;
                marker.SetParent(Find(model.transform, boneName), false);
                marker.localPosition = localPos;
                marker.localRotation = localRot;
                marker.gameObject.layer = model.layer;
                return marker;
            }
            finally { Object.DestroyImmediate(temp); }
        }

        /// <summary>Runtime-created materials (factory FX) become assets next to the prefab, then the prefab is saved.</summary>
        private static GameObject Save(GameObject root, string path)
        {
            EnsureFolder(PrefabRoot);
            var saved = new Dictionary<Material, Material>();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var mat = mats[i];
                    if (!mat || AssetDatabase.Contains(mat)) continue;
                    if (!saved.TryGetValue(mat, out var asset))
                    {
                        string mp = $"{PrefabRoot}/Materials/{root.name}_{mat.name}.mat";
                        EnsureFolder(PrefabRoot + "/Materials");
                        AssetDatabase.DeleteAsset(mp);
                        AssetDatabase.CreateAsset(mat, mp);
                        asset = mat;
                        saved[mat] = asset;
                    }
                    mats[i] = asset;
                    changed = true;
                }
                if (changed) r.sharedMaterials = mats;
            }
            AssetDatabase.SaveAssets(); // controllers / clips edited in memory are written before the prefab references them
            var savedPrefab = PrefabUtility.SaveAsPrefabAsset(root, path);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<GameObject>(path) ?? savedPrefab;
        }

        // ================================================================== scene

        private static void BuildScene(GameObject robotPrefab, GameObject kaijuPrefab)
        {
            AssetDatabase.DeleteAsset(ScenePath);
            if (!AssetDatabase.CopyAsset(CombatSceneBuilder.ScenePath, ScenePath))
                throw new System.Exception($"Could not copy {CombatSceneBuilder.ScenePath}");
            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

            var oldRobot = Object.FindObjectOfType<PlayerRobotController>();
            var oldKaiju = Object.FindObjectOfType<KaijuController>();
            var parent = oldRobot ? oldRobot.transform.parent : null;
            var robot = Replace(oldRobot ? oldRobot.gameObject : null, robotPrefab, parent, CombatSceneBuilder.RobotSpawn, Vector3.forward);
            var kaiju = Replace(oldKaiju ? oldKaiju.gameObject : null, kaijuPrefab, parent, CombatSceneBuilder.KaijuSpawn, Vector3.back);

            var cam = Camera.main ? Camera.main : Object.FindObjectOfType<Camera>();
            PlayerRobotFactory.SetupCamera(cam, robot.transform);
            var mgr = Object.FindObjectOfType<CombatGameManager>();
            if (mgr)
            {
                mgr.Bind(robot.GetComponent<Health>(), kaiju.GetComponent<Health>(), Object.FindObjectOfType<CityDamageTracker>());
                EditorUtility.SetDirty(mgr);
            }

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            if (!list.Exists(s => s.path == ScenePath)) list.Add(new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = list.ToArray();
        }

        private static GameObject Replace(GameObject old, GameObject prefab, Transform parent, Vector3 fallbackPos, Vector3 fallbackDir)
        {
            var pos = old ? old.transform.position : fallbackPos;
            var rot = old ? old.transform.rotation : Quaternion.LookRotation(fallbackDir);
            if (old) Object.DestroyImmediate(old);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            go.transform.SetPositionAndRotation(pos, rot);
            return go;
        }

        // ================================================================== utils

        private static Transform Find(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform c in t)
            {
                var r = Find(c, name);
                if (r) return r;
            }
            return null;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = System.IO.Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(folder));
        }
    }
}
