using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Gun-arm muzzle flash: one reusable object under the Muzzle (created once, never per shot). Three additive quads
    /// (two crossed along the barrel = flame tongue, one facing out = star burst) shown for ~0.05 s per round with a
    /// random size / roll so sustained fire flickers. The light flash and sparks come from CombatFX (also pooled).
    /// </summary>
    public class RobotMuzzleFlash : MonoBehaviour
    {
        // Long enough to reach past the robot's own silhouette, so the flash reads from the chase camera behind it.
        public float length = 14f;
        public float width = 5.5f;
        public float showTime = 0.05f;
        public Color color = new Color(1f, 0.72f, 0.32f, 1f);

        private Transform root;
        private Renderer[] quads;
        private float hideAt;
        private Material mat;

        public static RobotMuzzleFlash Attach(Transform muzzle)
        {
            var f = muzzle.GetComponentInChildren<RobotMuzzleFlash>();
            if (f) return f;
            var go = new GameObject("MuzzleFlash") { layer = 2 };
            go.transform.SetParent(muzzle, false);
            f = go.AddComponent<RobotMuzzleFlash>();
            f.Build();
            return f;
        }

        private void Build()
        {
            var shader = Shader.Find("Legacy Shaders/Particles/Additive");
            if (!shader) shader = Shader.Find("Sprites/Default");
            mat = new Material(shader) { name = "MuzzleFlash", mainTexture = DebrisManager.CreateSoftTexture(32) };
            if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", color * 0.6f);
            else mat.color = color;

            root = transform;
            var mesh = QuadMesh();
            quads = new Renderer[3];
            for (int i = 0; i < 3; i++)
            {
                var q = new GameObject("Q" + i) { layer = 2 };
                q.transform.SetParent(root, false);
                q.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = q.AddComponent<MeshRenderer>();
                r.sharedMaterial = mat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                quads[i] = r;
            }
            // 0 / 1: flame tongue along +Z (crossed), 2: star facing +Z.
            quads[0].transform.localRotation = Quaternion.Euler(0f, 90f, 0f);
            quads[1].transform.localRotation = Quaternion.AngleAxis(90f, Vector3.forward) * Quaternion.Euler(0f, 90f, 0f);
            quads[2].transform.localRotation = Quaternion.identity;
            root.gameObject.SetActive(false);
        }

        /// <summary>Unit quad in XY centred on the origin.</summary>
        private static Mesh QuadMesh()
        {
            var m = new Mesh { name = "MuzzleQuad" };
            m.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f) };
            m.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
            m.triangles = new[] { 0, 2, 1, 0, 3, 2, 0, 1, 2, 0, 2, 3 }; // double-sided
            m.RecalculateBounds();
            return m;
        }

        public void Show(Vector3 worldDir)
        {
            if (!root) return;
            root.gameObject.SetActive(true);
            root.rotation = Quaternion.LookRotation(worldDir) * Quaternion.Euler(0f, 0f, Random.Range(0f, 360f));
            float k = Random.Range(0.75f, 1.25f);
            // Tongues: long along the barrel, starting at the muzzle.
            for (int i = 0; i < 2; i++)
            {
                quads[i].transform.localScale = new Vector3(length * k, width * k * Random.Range(0.8f, 1.1f), 1f);
                quads[i].transform.localPosition = new Vector3(0f, 0f, length * k * 0.5f);
            }
            float star = width * 1.6f * Random.Range(0.8f, 1.2f);
            quads[2].transform.localScale = new Vector3(star, star, 1f);
            quads[2].transform.localPosition = new Vector3(0f, 0f, 0.6f);
            hideAt = Time.time + showTime;
        }

        private void LateUpdate()
        {
            if (root && root.gameObject.activeSelf && Time.time >= hideAt) root.gameObject.SetActive(false);
        }
    }
}
