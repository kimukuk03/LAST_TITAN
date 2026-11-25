using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Combat;
using UnityEngine;
using UnityEngine.Rendering;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// Builds the ~60 m bipedal reptilian kaiju from primitives (works in Edit mode, no Awake needed).
    /// Faces +Z, root pivot at the feet. Visuals have no colliders; the root CharacterController (layer Kaiju)
    /// is the hit volume, so attacks resolve Health with GetComponentInParent.
    /// </summary>
    public static class KaijuFactory
    {
        private static readonly Color SpineGlow = new Color(0.45f, 0.35f, 1f);
        private static readonly Color BeamColor = new Color(0.55f, 0.45f, 1f);

        public static GameObject Create(Vector3 position, Quaternion rotation)
        {
            var root = new GameObject("Kaiju");
            root.transform.SetPositionAndRotation(position, rotation);

            var skin = StandardMat("Kaiju_Skin", new Color(0.11f, 0.15f, 0.12f), 0.25f, Color.black, true);
            var belly = StandardMat("Kaiju_Belly", new Color(0.22f, 0.24f, 0.19f), 0.15f, Color.black, false);
            var spine = StandardMat("Kaiju_Spines", new Color(0.72f, 0.76f, 0.85f), 0.5f, SpineGlow * 0.35f, true);
            var claw = StandardMat("Kaiju_Claws", new Color(0.78f, 0.74f, 0.62f), 0.4f, Color.black, true);
            var eye = StandardMat("Kaiju_Eyes", new Color(1f, 0.55f, 0.1f), 0.8f, new Color(1f, 0.45f, 0.05f) * 2.5f, true);
            var mouthDark = StandardMat("Kaiju_Mouth", new Color(0.25f, 0.05f, 0.05f), 0.1f, Color.black, false);

            var rig = root.AddComponent<KaijuRig>();
            rig.skinMaterial = skin;
            rig.spineMaterial = spine;
            rig.clawMaterial = claw;
            rig.spineGlowColor = SpineGlow;

            var r = root.transform;

            // ---------------- legs (children of root so feet stay planted)
            for (int side = -1; side <= 1; side += 2)
            {
                var leg = Pivot(side < 0 ? "LegL" : "LegR", r, new Vector3(side * 7.5f, 24f, 0f), Vector3.zero);
                Part("Thigh", PrimitiveType.Sphere, leg, new Vector3(0f, -6f, 0.5f), new Vector3(10.5f, 16f, 11.5f), Vector3.zero, skin);
                var knee = Pivot("Knee", leg, new Vector3(0f, -12f, 1f), Vector3.zero);
                Part("Shin", PrimitiveType.Cylinder, knee, new Vector3(0f, -5f, -0.5f), new Vector3(7f, 5.5f, 7f), new Vector3(-4f, 0f, 0f), skin);
                Part("Foot", PrimitiveType.Cube, knee, new Vector3(0f, -10.5f, 2.5f), new Vector3(8.5f, 3f, 13f), Vector3.zero, skin);
                for (int toe = -1; toe <= 1; toe++)
                    Part("Toe", PrimitiveType.Cube, knee, new Vector3(toe * 2.8f, -11f, 9.6f), new Vector3(1.2f, 1.4f, 3f), new Vector3(15f, toe * 12f, 0f), claw);
                if (side < 0) { rig.legL = leg; rig.kneeL = knee; }
                else { rig.legR = leg; rig.kneeR = knee; }
            }

            // ---------------- body (hip) + pelvis
            var body = Pivot("Body", r, new Vector3(0f, 24f, 0f), Vector3.zero);
            rig.body = body;
            Part("Pelvis", PrimitiveType.Sphere, body, new Vector3(0f, 0f, -1f), new Vector3(19f, 14f, 17f), Vector3.zero, skin);

            // ---------------- torso (leaning forward)
            var torso = Pivot("Torso", body, new Vector3(0f, 2f, 0f), new Vector3(18f, 0f, 0f));
            rig.torso = torso;
            const float chestH = 28f, chestCenter = 12.5f, chestDepth = 16f;
            Part("Chest", PrimitiveType.Sphere, torso, new Vector3(0f, chestCenter, 0f), new Vector3(18f, chestH, chestDepth), Vector3.zero, skin);
            Part("Belly", PrimitiveType.Sphere, torso, new Vector3(0f, 11f, 5.2f), new Vector3(12.5f, 23f, 6.5f), Vector3.zero, belly);
            // Dorsal plates: big center row + smaller side rows following the back curvature.
            float[] plateSizes = { 3.5f, 5f, 6.5f, 7.5f, 7.5f, 6.5f, 5f };
            for (int i = 0; i < plateSizes.Length; i++)
            {
                float y = 3f + i * 3.7f;
                float rel = Mathf.Clamp((y - chestCenter) / (chestH * 0.5f), -0.95f, 0.95f);
                float backZ = -(chestDepth * 0.5f) * Mathf.Sqrt(1f - rel * rel);
                float s = plateSizes[i];
                Plate(torso, new Vector3(0f, y, backZ - s * 0.12f), s, 0f, spine);
                Plate(torso, new Vector3(-2.4f, y + 1f, backZ + 0.4f), s * 0.6f, -14f, spine);
                Plate(torso, new Vector3(2.4f, y + 1f, backZ + 0.4f), s * 0.6f, 14f, spine);
            }

            // ---------------- arms (small, clawed)
            for (int side = -1; side <= 1; side += 2)
            {
                var arm = Pivot(side < 0 ? "ArmL" : "ArmR", torso, new Vector3(side * 8.2f, 20.5f, 4.5f), new Vector3(-25f, 0f, side * 12f));
                Part("UpperArm", PrimitiveType.Cylinder, arm, new Vector3(0f, -3.5f, 0f), new Vector3(3.6f, 3.6f, 3.6f), Vector3.zero, skin);
                var elbow = Pivot("Elbow", arm, new Vector3(0f, -7f, 0f), new Vector3(-50f, 0f, 0f));
                Part("Forearm", PrimitiveType.Cylinder, elbow, new Vector3(0f, -3f, 0f), new Vector3(3f, 3f, 3f), Vector3.zero, skin);
                Part("Hand", PrimitiveType.Sphere, elbow, new Vector3(0f, -6.3f, 0f), new Vector3(3.4f, 2.6f, 3f), Vector3.zero, skin);
                for (int c = -1; c <= 1; c++)
                    Part("Claw", PrimitiveType.Cube, elbow, new Vector3(c * 1f, -8.2f, 0.8f), new Vector3(0.6f, 3.4f, 0.7f), new Vector3(-25f, 0f, c * 12f), claw);
                if (side < 0) { rig.armL = arm; rig.elbowL = elbow; }
                else { rig.armR = arm; rig.elbowR = elbow; }
            }

            // ---------------- neck + head + jaw
            var neck = Pivot("Neck", torso, new Vector3(0f, 25.5f, 1.5f), new Vector3(-8f, 0f, 0f));
            rig.neck = neck;
            Part("NeckBase", PrimitiveType.Cylinder, neck, new Vector3(0f, 3.5f, 0.5f), new Vector3(9.5f, 4.2f, 9.5f), Vector3.zero, skin);
            Plate(neck, new Vector3(0f, 3.5f, -4.4f), 4.5f, 0f, spine);
            Plate(neck, new Vector3(0f, 7f, -3.8f), 3.2f, 0f, spine);

            var head = Pivot("Head", neck, new Vector3(0f, 7.5f, 1f), new Vector3(-10f, 0f, 0f));
            rig.head = head;
            Part("Skull", PrimitiveType.Cube, head, new Vector3(0f, 2f, 1.5f), new Vector3(9f, 7f, 10f), Vector3.zero, skin);
            Part("Snout", PrimitiveType.Cube, head, new Vector3(0f, 1.6f, 9f), new Vector3(7f, 4.4f, 8f), new Vector3(4f, 0f, 0f), skin);
            Part("Brow", PrimitiveType.Cube, head, new Vector3(0f, 5.2f, 5.2f), new Vector3(9.6f, 1.6f, 3f), new Vector3(-12f, 0f, 0f), skin);
            Part("UpperTeeth", PrimitiveType.Cube, head, new Vector3(0f, -0.7f, 9f), new Vector3(6.2f, 0.9f, 7f), Vector3.zero, claw);
            Part("Palate", PrimitiveType.Cube, head, new Vector3(0f, -0.3f, 6f), new Vector3(5.6f, 0.6f, 8f), Vector3.zero, mouthDark);
            for (int side = -1; side <= 1; side += 2)
            {
                Part("Eye", PrimitiveType.Sphere, head, new Vector3(side * 3.6f, 3.9f, 6f), new Vector3(1.4f, 1.1f, 1.6f), Vector3.zero, eye);
                Part("Cheek", PrimitiveType.Sphere, head, new Vector3(side * 3.8f, 0.5f, 2f), new Vector3(3f, 5f, 6f), Vector3.zero, skin);
            }
            var jaw = Pivot("Jaw", head, new Vector3(0f, -1.2f, 0f), Vector3.zero);
            rig.jaw = jaw;
            Part("JawBone", PrimitiveType.Cube, jaw, new Vector3(0f, -1.2f, 6f), new Vector3(6.6f, 2.4f, 12.5f), Vector3.zero, skin);
            Part("LowerTeeth", PrimitiveType.Cube, jaw, new Vector3(0f, 0.3f, 8.5f), new Vector3(6f, 0.8f, 6.5f), Vector3.zero, claw);
            Part("Tongue", PrimitiveType.Cube, jaw, new Vector3(0f, 0.05f, 5f), new Vector3(4.5f, 0.4f, 6f), Vector3.zero, mouthDark);
            var mouth = new GameObject("Mouth").transform;
            mouth.SetParent(head, false);
            mouth.localPosition = new Vector3(0f, -0.6f, 13.5f);
            rig.mouth = mouth;

            // ---------------- tail (segmented chain, drooping toward the ground)
            float[] lengths = { 7f, 7f, 6.5f, 6f, 5.5f, 5f, 4.5f, 4f, 3.5f };
            float[] widths = { 11f, 9.5f, 8.2f, 7f, 5.8f, 4.7f, 3.7f, 2.8f, 2f };
            var tail = new List<Transform>();
            Transform parent = body;
            var at = new Vector3(0f, 0f, -6f);
            for (int i = 0; i < lengths.Length; i++)
            {
                var seg = Pivot("Tail" + i, parent, at, new Vector3(i == 0 ? -14f : -3.2f, 0f, 0f));
                float len = lengths[i], w = widths[i];
                Part("Segment", PrimitiveType.Sphere, seg, new Vector3(0f, 0f, -len * 0.5f), new Vector3(w, w * 0.82f, len * 1.45f), Vector3.zero, skin);
                Plate(seg, new Vector3(0f, w * 0.38f, -len * 0.5f), Mathf.Max(1.2f, w * 0.42f), 0f, spine);
                tail.Add(seg);
                parent = seg;
                at = new Vector3(0f, 0f, -len);
            }
            rig.tail = tail.ToArray();

            // ---------------- beam visuals
            var beamGo = new GameObject("Beam");
            beamGo.transform.SetParent(r, false);
            var beam = beamGo.AddComponent<KaijuBeam>();
            beam.beamColor = BeamColor;
            var additive = AdditiveMat("Kaiju_BeamAdditive");
            beam.aimLine = Line("AimLine", beamGo.transform, additive, 0.5f);
            beam.glowLine = Line("BeamGlow", beamGo.transform, additive, 13f);
            beam.coreLine = Line("BeamCore", beamGo.transform, additive, 5f);
            var impact = Part("Impact", PrimitiveType.Sphere, beamGo.transform, Vector3.zero, Vector3.one * 16f, Vector3.zero, additive);
            impact.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
            impact.SetActive(false);
            beam.impact = impact.transform;
            beam.impactLight = PointLight("ImpactLight", beamGo.transform, 70f);
            beam.mouthLight = PointLight("MouthLight", beamGo.transform, 35f);

            // ---------------- physics + gameplay components
            PrimitiveBuilder.SetLayerRecursively(root, CombatLayers.Kaiju);

            var cc = root.AddComponent<CharacterController>();
            cc.height = 58f;
            cc.radius = 10f;
            cc.center = new Vector3(0f, 29f, 0f);
            cc.slopeLimit = 50f;
            cc.stepOffset = 3f;
            cc.skinWidth = 0.6f;
            cc.minMoveDistance = 0f;

            var health = root.AddComponent<Health>();
            health.Configure(Team.Kaiju, 3000f);

            var ctrl = root.AddComponent<KaijuController>();
            ctrl.rig = rig;
            ctrl.beam = beam;
            return root;
        }

        // ------------------------------------------------------------------ helpers

        private static Transform Pivot(string name, Transform parent, Vector3 localPos, Vector3 localEuler)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = localPos;
            t.localRotation = Quaternion.Euler(localEuler);
            return t;
        }

        private static GameObject Part(string name, PrimitiveType type, Transform parent, Vector3 localPos, Vector3 localScale, Vector3 localEuler, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            var col = go.GetComponent<Collider>();
            if (col) Object.DestroyImmediate(col);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.Euler(localEuler);
            go.transform.localScale = localScale;
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        /// <summary>Diamond-shaped dorsal plate (cube rotated 45 deg about X), optionally splayed sideways.</summary>
        private static void Plate(Transform parent, Vector3 localPos, float size, float splay, Material mat)
        {
            Part("Plate", PrimitiveType.Cube, parent, localPos, new Vector3(0.9f, size, size), new Vector3(45f, 0f, splay), mat);
        }

        private static Material StandardMat(string name, Color color, float smoothness, Color emission, bool emissive)
        {
            var m = new Material(Shader.Find("Standard")) { name = name, color = color };
            m.SetFloat("_Glossiness", smoothness);
            if (emissive)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emission);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            return m;
        }

        private static Material AdditiveMat(string name)
        {
            var shader = Shader.Find("Legacy Shaders/Particles/Additive");
            if (!shader) shader = Shader.Find("Particles/Additive");
            if (!shader) shader = Shader.Find("Sprites/Default");
            var m = new Material(shader) { name = name };
            if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
            return m;
        }

        private static LineRenderer Line(string name, Transform parent, Material mat, float width)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = 2;
            lr.sharedMaterial = mat;
            lr.startWidth = width;
            lr.endWidth = width;
            lr.numCapVertices = 4;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.enabled = false;
            return lr;
        }

        private static Light PointLight(string name, Transform parent, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.range = range;
            l.color = BeamColor;
            l.intensity = 0f;
            l.shadows = LightShadows.None;
            l.enabled = false;
            return l;
        }
    }
}
