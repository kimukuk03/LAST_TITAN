using CowMeat.Kaiju;
using CowMeat.Player;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CowMeat.Combat.EditorTools
{
    /// <summary>
    /// Revision11 scenes, built from copies (the Revision10 / R9 originals are never modified):
    ///  CombatCity_Revision11  = CombatCity_Revision10 + Revision11 kaiju attacks + Q ignition charge
    ///  KaijuAttackLab_R11     = KaijuAttackLab_R9 + the same flags + R11 lab readouts
    ///  MechWeaponLab          = KaijuAttackLab_R9's city / robot / kaiju with the weapon lab instead of the attack lab
    /// Re-running a step overwrites only that Revision11 scene.
    /// </summary>
    public static class Revision11SceneBuilder
    {
        // Scene layout since the scene clean-up: the Revision11 results now live as Main/CombatCity, Test/KaijuAttackLab
        // and Test/MechWeaponLab (moved, same GUIDs). This builder only ever writes regenerated copies into Archive, so
        // running it again can never overwrite the main / test scenes.
        private const string Dir = "Assets/_Project/Scenes/Archive/";
        private const string R10 = Dir + "CombatCity_Revision10.unity";
        private const string R11 = Dir + "CombatCity_Revision11_Rebuilt.unity";
        private const string LabR9 = Dir + "KaijuAttackLab_R9.unity";
        private const string LabR11 = Dir + "KaijuAttackLab_R11_Rebuilt.unity";
        private const string WeaponLab = Dir + "MechWeaponLab_Rebuilt.unity";
        private const string Weapons = "Assets/MediumMechStriker/Prefabs/ScifiMechStandardWeapons/";
        private const string Ammo = "Assets/MediumMechStriker/Prefabs/ScifiMechAmmunition/";

        [MenuItem("Tools/Revision11/Build All Revision11 Scenes", priority = 1)]
        public static void BuildAll()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            BuildCombat();
            BuildAttackLab();
            BuildWeaponLab();
            Debug.Log("[Revision11] scenes built: " + R11 + ", " + LabR11 + ", " + WeaponLab);
        }

        [MenuItem("Tools/Revision11/Build CombatCity_Revision11", priority = 20)]
        public static void BuildCombat()
        {
            if (!Copy(R10, R11)) return;
            var scene = EditorSceneManager.OpenScene(R11, OpenSceneMode.Single);
            ApplyR11(true);
            EditorSceneManager.SaveScene(scene);
        }

        [MenuItem("Tools/Revision11/Build KaijuAttackLab_R11", priority = 21)]
        public static void BuildAttackLab()
        {
            if (!Copy(LabR9, LabR11)) return;
            var scene = EditorSceneManager.OpenScene(LabR11, OpenSceneMode.Single);
            ApplyR11(true);
            var lab = Object.FindObjectOfType<KaijuAttackLab>();
            if (lab)
            {
                lab.r8Features = true;
                lab.r9Features = true;
                lab.r11Features = true;
                Record(lab);
            }
            EditorSceneManager.SaveScene(scene);
        }

        [MenuItem("Tools/Revision11/Build MechWeaponLab", priority = 22)]
        public static void BuildWeaponLab()
        {
            if (!Copy(LabR9, WeaponLab)) return;
            var scene = EditorSceneManager.OpenScene(WeaponLab, OpenSceneMode.Single);
            var attackLab = Object.FindObjectOfType<KaijuAttackLab>();
            GameObject host;
            if (attackLab)
            {
                host = attackLab.gameObject;
                Object.DestroyImmediate(attackLab);
            }
            else host = new GameObject("MechWeaponLab");
            host.name = "MechWeaponLab";
            var lab = host.GetComponent<MechWeaponLab>();
            if (!lab) lab = host.AddComponent<MechWeaponLab>();
            lab.mgBarrel = Load(Weapons + "MG/ScifiMechMGBarrel.prefab");
            lab.mediumLaser = Load(Weapons + "EnergyWeapons/ScifiMechMediumStandardLaser.prefab");
            lab.cannonBarrel = Load(Weapons + "BallisticWeapons/ScifiMech20cmCanonBarrel.prefab");
            lab.srmRackX2 = Load(Weapons + "SRMRacks/ScifiMechSRMRackX2.prefab");
            lab.lrmRackX5 = Load(Weapons + "LRMRacks/ScifiMechLRMRackX5.prefab");
            lab.lrmRackX5Half = Load(Weapons + "LRMRacks/ScifiMechLRMRackX5Half.prefab");
            lab.heavyCannonProjectile = Load(Ammo + "ScifiMechHeavyCanonProjectile.prefab");
            lab.heavyCannonShell = Load(Ammo + "ScifiMechHeavyCanonShell.prefab");
            lab.srmMissile = Load(Ammo + "ScifiMechStandardSRM.prefab");
            lab.lrmMissile = Load(Ammo + "ScifiMechStandardLRM.prefab");
            EditorUtility.SetDirty(lab);
            // the weapon lab's own robot keeps the Revision11 Q (the weapons never touch it); the kaiju is a still target
            var robot = Object.FindObjectOfType<PlayerRobotController>();
            if (robot) { robot.qIgnition = true; Record(robot); }
            EditorSceneManager.SaveScene(scene);
        }

        private static GameObject Load(string path)
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!go) Debug.LogWarning("[Revision11] missing weapon model: " + path);
            return go;
        }

        /// <summary>Revision11 flags on the scene's kaiju / robot (prefab-instance overrides, the prefabs stay as they are).</summary>
        private static void ApplyR11(bool attacks)
        {
            var k = Object.FindObjectOfType<KaijuController>();
            if (k)
            {
                k.r9Combat = true;
                k.r11Attacks = attacks;
                // Fast Body Slam: 111 -> 150 m/s (+35 %); a slightly shorter charge keeps the distance (~120 m) the same
                k.ramSpeed = 150f;
                k.ramDuration = 1.0f;
                Record(k);
            }
            var robot = Object.FindObjectOfType<PlayerRobotController>();
            if (robot)
            {
                robot.qIgnition = true;
                robot.qIgnitionTime = 0.5f;
                Record(robot);
            }
        }

        private static void Record(Object o)
        {
            EditorUtility.SetDirty(o);
            if (PrefabUtility.IsPartOfPrefabInstance(o)) PrefabUtility.RecordPrefabInstancePropertyModifications(o);
        }

        private static bool Copy(string from, string to)
        {
            if (!System.IO.File.Exists(from)) { Debug.LogError("[Revision11] source scene missing: " + from); return false; }
            if (System.IO.File.Exists(to)) AssetDatabase.DeleteAsset(to); // only ever a Revision11 scene
            return AssetDatabase.CopyAsset(from, to);
        }
    }
}
