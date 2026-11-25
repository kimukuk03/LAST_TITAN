using System.Collections.Generic;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>Pooled fading tracer line + impact flash for hitscan shots (runtime only).</summary>
    public class ShotTracer : MonoBehaviour
    {
        private static readonly Stack<ShotTracer> Pool = new Stack<ShotTracer>();
        private static Material lineMaterial;
        private static Transform poolRoot;

        private LineRenderer line;
        private Transform flash;
        private Material flashMaterial;
        private float life, t, width, flashSize;
        private Color color;

        public static void Spawn(Vector3 from, Vector3 to, Color color, float width = 1.6f, float life = 0.12f, float impactSize = 7f)
        {
            ShotTracer tr = null;
            while (Pool.Count > 0 && !tr) tr = Pool.Pop();
            if (!tr) tr = CreateInstance();
            tr.Begin(from, to, color, width, life, impactSize);
        }

        private static ShotTracer CreateInstance()
        {
            if (!lineMaterial)
            {
                var shader = Shader.Find("Sprites/Default");
                lineMaterial = new Material(shader) { name = "ShotTracerLine" };
            }
            if (!poolRoot) poolRoot = new GameObject("ShotTracers").transform;

            var go = new GameObject("Tracer");
            go.layer = 2; // Ignore Raycast
            go.transform.SetParent(poolRoot, false);
            var tr = go.AddComponent<ShotTracer>();

            tr.line = go.AddComponent<LineRenderer>();
            tr.line.sharedMaterial = lineMaterial;
            tr.line.positionCount = 2;
            tr.line.useWorldSpace = true;
            tr.line.numCapVertices = 2;
            tr.line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            tr.line.receiveShadows = false;

            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(sphere.GetComponent<Collider>());
            sphere.name = "Impact";
            sphere.layer = 2;
            sphere.transform.SetParent(go.transform, false);
            var r = sphere.GetComponent<MeshRenderer>();
            tr.flashMaterial = new Material(lineMaterial) { name = "ShotImpact" };
            r.sharedMaterial = tr.flashMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            tr.flash = sphere.transform;
            return tr;
        }

        private void Begin(Vector3 from, Vector3 to, Color c, float w, float l, float impactSize)
        {
            gameObject.SetActive(true);
            line.SetPosition(0, from);
            line.SetPosition(1, to);
            color = c;
            width = w;
            life = Mathf.Max(0.02f, l);
            t = 0f;
            flashSize = impactSize;
            flash.gameObject.SetActive(impactSize > 0f);
            flash.position = to;
            Apply(1f);
        }

        private void Update()
        {
            t += Time.deltaTime;
            float k = 1f - t / life;
            if (k <= 0f)
            {
                gameObject.SetActive(false);
                Pool.Push(this);
                return;
            }
            Apply(k);
        }

        private void Apply(float k)
        {
            var head = new Color(1f, 1f, 1f, k);
            var tail = new Color(color.r, color.g, color.b, k * 0.6f);
            line.startColor = tail;
            line.endColor = head;
            line.startWidth = width * 0.5f * k;
            line.endWidth = width * k;
            if (flash.gameObject.activeSelf)
            {
                flash.localScale = Vector3.one * (flashSize * (0.4f + 0.6f * (1f - k * k)));
                flashMaterial.color = new Color(color.r, color.g, color.b, k);
            }
        }
    }
}
