using System.Collections.Generic;
using System.IO;
using CowMeat.City;
using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CowMeat.Combat.EditorTools
{
    /// <summary>
    /// Builds Assets/_Project/Scenes/Archive/CombatTest.unity: a copy of CityMapLarge (city untouched) + robot, kaiju,
    /// third-person camera and the combat manager/HUD. Safe to re-run (re-copies the city scene).
    /// </summary>
    public static class CombatSceneBuilder
    {
        public const string SourceScene = "Assets/_Project/Scenes/Archive/CityMapLarge.unity";
        public const string ScenePath = "Assets/_Project/Scenes/Archive/CombatTest.unity";

        public static readonly Vector3 RobotSpawn = new Vector3(0f, 0f, -70f);
        public static readonly Vector3 KaijuSpawn = new Vector3(0f, 0f, 90f);

        [MenuItem("Tools/Combat/Create Combat Test Scene", priority = 40)]
        public static void Create()
        {
            if (EditorSceneManager.GetActiveScene().isDirty && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            EnsureLayer(CombatLayers.Player, "Player");
            EnsureLayer(CombatLayers.Kaiju, "Kaiju");

            if (File.Exists(ScenePath)) AssetDatabase.DeleteAsset(ScenePath);
            if (!AssetDatabase.CopyAsset(SourceScene, ScenePath))
            {
                Debug.LogError($"[CombatSceneBuilder] Could not copy {SourceScene}");
                return;
            }
            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

            // Remove debug / test drivers that would fight the combat input (city fly cams, testers).
            foreach (var t in Object.FindObjectsOfType<MonoBehaviour>(true))
            {
                if (!t) continue;
                var n = t.GetType().Name;
                if (n.Contains("Tester") || n.Contains("FlyCamera") || n.Contains("FreeCamera") || n.Contains("CameraController")
                    || n.Contains("BenchRecorder"))
                    Object.DestroyImmediate(t);
            }

            var root = new GameObject("CombatRoot");
            var robot = PlayerRobotFactory.Create(RobotSpawn, Quaternion.LookRotation(Vector3.forward));
            robot.transform.SetParent(root.transform, true);
            var kaiju = KaijuFactory.Create(KaijuSpawn, Quaternion.LookRotation(Vector3.back));
            kaiju.transform.SetParent(root.transform, true);

            var cam = Camera.main ? Camera.main : Object.FindObjectOfType<Camera>();
            if (!cam)
            {
                var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
                cam = camGo.AddComponent<Camera>();
                camGo.AddComponent<AudioListener>();
            }
            cam.farClipPlane = Mathf.Max(cam.farClipPlane, 3000f);
            cam.nearClipPlane = 0.5f;
            SetupCamera(cam, robot);

            var mgr = new GameObject("CombatGameManager").AddComponent<CombatGameManager>();
            mgr.transform.SetParent(root.transform, false);
            mgr.Bind(robot.GetComponent<Health>(), kaiju.GetComponent<Health>(), Object.FindObjectOfType<CityDamageTracker>());

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AddToBuildSettings(ScenePath);
            Debug.Log($"[CombatSceneBuilder] Saved {ScenePath}");
        }

        private static void SetupCamera(Camera cam, GameObject robot)
        {
            PlayerRobotFactory.SetupCamera(cam, robot.transform);
        }

        private static void AddToBuildSettings(string path)
        {
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            if (list.Exists(s => s.path == path)) return;
            list.Add(new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = list.ToArray();
        }

        private static void EnsureLayer(int index, string name)
        {
            var so = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layers = so.FindProperty("layers");
            var p = layers.GetArrayElementAtIndex(index);
            if (p.stringValue == name) return;
            if (!string.IsNullOrEmpty(p.stringValue))
                Debug.LogWarning($"[CombatSceneBuilder] Layer {index} '{p.stringValue}' renamed to '{name}'.");
            p.stringValue = name;
            so.ApplyModifiedProperties();
        }
    }
}
