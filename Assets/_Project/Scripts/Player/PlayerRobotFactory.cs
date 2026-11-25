using CowMeat.City;
using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Builds the player-controlled 50 m robot from primitives. Safe to call in Edit mode (no Awake/Start needed).
    ///
    /// Usage from an editor scene builder:
    ///   var robot = PlayerRobotFactory.Create(new Vector3(0, 0, -40), Quaternion.identity);
    ///   PlayerRobotFactory.SetupCamera(Camera.main, robot.transform);   // adds/configures ThirdPersonCamera
    ///
    /// Result: root "PlayerRobot" (pivot at the feet, layer 11 on every child) with CharacterController
    /// (height 48, radius 7), Health (Team.Player, 1000), PlayerRobotRig (procedural animation) and
    /// PlayerRobotController (input / movement / combat). Visual parts have no colliders; the CharacterController
    /// is the robot's hitbox, so kaiju attacks resolve Health via GetComponentInParent.
    /// HUD: PlayerRobotController.Instance (Health, DashCooldown01, IsDashing, ...).
    /// </summary>
    public static class PlayerRobotFactory
    {
        public const float Height = 50f;

        public static GameObject Create(Vector3 position, Quaternion rotation)
        {
            var root = new GameObject("PlayerRobot");
            root.transform.SetPositionAndRotation(position, rotation);

            var armor = MakeMat("RobotArmor", new Color(0.78f, 0.80f, 0.84f), 0.45f, 0.55f);
            var frame = MakeMat("RobotFrame", new Color(0.20f, 0.22f, 0.26f), 0.35f, 0.7f);
            var accent = MakeMat("RobotAccent", new Color(0.12f, 0.36f, 0.85f), 0.5f, 0.4f);
            var glow = MakeMat("RobotGlow", new Color(0.3f, 0.9f, 1f), 0.8f, 0f, new Color(0.3f, 0.9f, 1f) * 2.5f);

            var visual = Node("Visual", root.transform, Vector3.zero);

            // --- Pelvis (hip height 22) ---
            var pelvis = Node("Pelvis", visual, new Vector3(0f, 22f, 0f));
            PrimitiveBuilder.Box("PelvisBlock", pelvis, Vector3.zero, new Vector3(14f, 5f, 8f), frame);
            PrimitiveBuilder.Box("Crotch", pelvis, new Vector3(0f, -1.5f, 1f), new Vector3(5f, 5f, 6f), armor);

            // --- Legs (pivot at hip, hang down to y = 0) ---
            var leftLeg = BuildLeg("LeftLeg", visual, new Vector3(-4.5f, 22f, 0f), armor, frame, accent);
            var rightLeg = BuildLeg("RightLeg", visual, new Vector3(4.5f, 22f, 0f), armor, frame, accent);

            // --- Torso (pivot at waist y = 24) ---
            var torso = Node("Torso", visual, new Vector3(0f, 24f, 0f));
            PrimitiveBuilder.Box("Abdomen", torso, new Vector3(0f, 3f, 0f), new Vector3(11f, 6f, 7f), frame);
            PrimitiveBuilder.Box("Chest", torso, new Vector3(0f, 12f, 0f), new Vector3(20f, 12f, 11f), armor);
            PrimitiveBuilder.Box("ChestPlate", torso, new Vector3(0f, 11f, 5.3f), new Vector3(14f, 8f, 1.5f), accent);
            PrimitiveBuilder.Box("Core", torso, new Vector3(0f, 12f, 6.2f), new Vector3(5f, 3f, 0.8f), glow);
            PrimitiveBuilder.Box("Backpack", torso, new Vector3(0f, 12f, -7f), new Vector3(12f, 10f, 4f), frame);
            PrimitiveBuilder.Cylinder("ThrusterL", torso, new Vector3(-3.5f, 7f, -8f), 1.6f, 4f, accent);
            PrimitiveBuilder.Cylinder("ThrusterR", torso, new Vector3(3.5f, 7f, -8f), 1.6f, 4f, accent);
            PrimitiveBuilder.Box("ThrusterGlowL", torso, new Vector3(-3.5f, 4.9f, -8f), new Vector3(2f, 0.4f, 2f), glow);
            PrimitiveBuilder.Box("ThrusterGlowR", torso, new Vector3(3.5f, 4.9f, -8f), new Vector3(2f, 0.4f, 2f), glow);

            // --- Head (neck at y = 42, top ~48, antenna to ~51) ---
            var head = Node("Head", torso, new Vector3(0f, 18f, 0f));
            PrimitiveBuilder.Box("Neck", head, new Vector3(0f, 0.5f, 0f), new Vector3(4f, 2f, 4f), frame);
            PrimitiveBuilder.Box("HeadBlock", head, new Vector3(0f, 3.5f, 0f), new Vector3(7f, 5f, 7f), armor);
            PrimitiveBuilder.Box("Visor", head, new Vector3(0f, 4f, 3.6f), new Vector3(5.5f, 1.4f, 0.6f), glow);
            PrimitiveBuilder.Box("Crest", head, new Vector3(0f, 6.5f, 1f), new Vector3(1f, 1.5f, 5f), accent);
            PrimitiveBuilder.Box("Antenna", head, new Vector3(2.8f, 8f, -1f), new Vector3(0.5f, 5f, 0.5f), frame);

            // --- Arms (pivot at shoulder y = 40, hang down; Euler(-90,0,0) points them forward) ---
            var leftArm = BuildArm("LeftArm", torso, new Vector3(-13f, 16f, 0f), armor, frame, accent);
            var rightArm = BuildArm("RightArm", torso, new Vector3(13f, 16f, 0f), armor, frame, accent);

            // --- Right shoulder cannon (on torso so punches don't move it) ---
            var cannon = Node("ShoulderCannon", torso, new Vector3(9.5f, 21f, -1f));
            PrimitiveBuilder.Box("CannonMount", cannon, new Vector3(0f, -1.5f, 0f), new Vector3(3f, 3f, 3f), frame);
            PrimitiveBuilder.Box("CannonHousing", cannon, new Vector3(0f, 0.5f, 1f), new Vector3(4.5f, 4f, 9f), accent);
            var barrel = PrimitiveBuilder.Cylinder("CannonBarrel", cannon, new Vector3(0f, 0.5f, 10f), 1.1f, 12f, frame);
            barrel.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            PrimitiveBuilder.Box("CannonTip", cannon, new Vector3(0f, 0.5f, 16f), new Vector3(1.6f, 1.6f, 0.4f), glow);
            var muzzle = Node("Muzzle", cannon, new Vector3(0f, 0.5f, 16.5f));

            PrimitiveBuilder.SetLayerRecursively(root, CombatLayers.Player);

            // --- Components ---
            var cc = root.AddComponent<CharacterController>();
            cc.height = 48f;
            cc.radius = 7f;
            cc.skinWidth = 0.5f;
            cc.center = new Vector3(0f, 24f + cc.skinWidth, 0f); // capsule + skin rests with the feet at y = 0
            cc.stepOffset = 2f;
            cc.slopeLimit = 50f;
            cc.minMoveDistance = 0f;

            var health = root.AddComponent<Health>();
            health.Configure(Team.Player, 1000f);

            var rig = root.AddComponent<PlayerRobotRig>();
            rig.visualRoot = visual;
            rig.pelvis = pelvis;
            rig.torso = torso;
            rig.head = head;
            rig.leftArm = leftArm;
            rig.rightArm = rightArm;
            rig.leftLeg = leftLeg;
            rig.rightLeg = rightLeg;
            rig.cannon = cannon;

            var ctrl = root.AddComponent<PlayerRobotController>();
            ctrl.rig = rig;
            ctrl.muzzle = muzzle;

            return root;
        }

        /// <summary>Adds (or reuses) a ThirdPersonCamera on <paramref name="cam"/>, targets the robot and snaps it behind.</summary>
        public static ThirdPersonCamera SetupCamera(Camera cam, Transform target)
        {
            if (!cam) return null;
            var tpc = cam.GetComponent<ThirdPersonCamera>();
            if (!tpc) tpc = cam.gameObject.AddComponent<ThirdPersonCamera>();
            tpc.target = target;
            cam.farClipPlane = tpc.farClip;
            cam.nearClipPlane = 0.5f;
            cam.fieldOfView = 60f;
            tpc.SnapToTarget();
            return tpc;
        }

        private static Transform BuildLeg(string name, Transform parent, Vector3 hip, Material armor, Material frame, Material accent)
        {
            var leg = Node(name, parent, hip);
            PrimitiveBuilder.Box("HipJoint", leg, Vector3.zero, new Vector3(4f, 4f, 4f), frame);
            PrimitiveBuilder.Box("Thigh", leg, new Vector3(0f, -5.5f, 0f), new Vector3(5f, 10f, 6f), armor);
            PrimitiveBuilder.Box("Knee", leg, new Vector3(0f, -11f, 1.2f), new Vector3(4.5f, 3f, 5f), accent);
            PrimitiveBuilder.Box("Shin", leg, new Vector3(0f, -15.5f, 0f), new Vector3(5.5f, 9f, 7f), armor);
            PrimitiveBuilder.Box("Ankle", leg, new Vector3(0f, -19.5f, 0f), new Vector3(3.5f, 2f, 3.5f), frame);
            PrimitiveBuilder.Box("Foot", leg, new Vector3(0f, -21f, 1.5f), new Vector3(7f, 2f, 11f), frame);
            return leg;
        }

        private static Transform BuildArm(string name, Transform parent, Vector3 shoulder, Material armor, Material frame, Material accent)
        {
            var arm = Node(name, parent, shoulder);
            float side = Mathf.Sign(shoulder.x);
            PrimitiveBuilder.Box("ShoulderPad", arm, new Vector3(side * 0.5f, 1f, 0f), new Vector3(8f, 6f, 9f), accent);
            PrimitiveBuilder.Box("UpperArm", arm, new Vector3(0f, -6f, 0f), new Vector3(5f, 9f, 5f), frame);
            PrimitiveBuilder.Box("Forearm", arm, new Vector3(0f, -14.5f, 0f), new Vector3(6.5f, 9f, 6.5f), armor);
            PrimitiveBuilder.Box("Fist", arm, new Vector3(0f, -21.5f, 0f), new Vector3(7f, 6f, 7f), frame);
            return arm;
        }

        private static Transform Node(string name, Transform parent, Vector3 localPos)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = localPos;
            return t;
        }

        private static Material MakeMat(string name, Color color, float smoothness, float metallic, Color? emission = null)
        {
            var shader = Shader.Find("Standard");
            if (!shader) shader = Shader.Find("Diffuse");
            var m = new Material(shader) { name = name, color = color };
            m.SetFloat("_Glossiness", smoothness);
            m.SetFloat("_Metallic", metallic);
            if (emission.HasValue)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emission.Value);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            }
            return m;
        }
    }
}
