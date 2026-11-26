using System.Collections.Generic;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.City
{
    /// <summary>
    /// Concrete / facade chunks of section buildings (wall panels knocked out, collapsing sections).
    /// Big chunks are real Rigidbodies (Debris layer) that fall, collide and damage what they hit through the existing
    /// DebrisManager impact rules. Budget: at most <see cref="maxDynamic"/> moving bodies; a body that comes to rest,
    /// outlives <see cref="dynamicLifetime"/> or is pushed out by the budget is frozen in place as static rubble (it
    /// never just vanishes). Static rubble is capped too: past <see cref="maxStatic"/> the oldest piece slowly sinks into
    /// the street and is recycled.
    /// </summary>
    public class RubbleSystem : MonoBehaviour
    {
        public int maxDynamic = 40;
        public int maxStatic = 420;
        public float dynamicLifetime = 7f;
        public float sinkTime = 2.5f;

        private class Chunk
        {
            public GameObject go;
            public Rigidbody rb;
            public BoxCollider col;
            public MeshRenderer mr;
            public float spawn, lastHit = -10f, sinkStart = -1f;
            public Building source;
            public bool dynamic;
        }

        private static RubbleSystem instance;
        private readonly List<Chunk> dynamicList = new List<Chunk>();
        private readonly Queue<Chunk> staticQueue = new Queue<Chunk>();
        private readonly List<Chunk> sinking = new List<Chunk>();
        private readonly Stack<Chunk> free = new Stack<Chunk>();
        private Mesh cube;
        private Material concrete;
        private PhysicMaterial friction;

        public static RubbleSystem Instance
        {
            get
            {
                if (instance) return instance;
                instance = new GameObject("RubbleSystem").AddComponent<RubbleSystem>();
                return instance;
            }
        }

        public int DynamicCount => dynamicList.Count;
        public int StaticCount => staticQueue.Count;

        private void Awake()
        {
            instance = this;
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube = tmp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmp);
            concrete = new Material(Shader.Find("Standard")) { name = "RubbleConcrete", color = new Color(0.42f, 0.41f, 0.40f) };
            concrete.SetFloat("_Glossiness", 0.08f);
            friction = new PhysicMaterial("Rubble") { staticFriction = 0.8f, dynamicFriction = 0.7f, bounciness = 0.02f };
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        /// <summary>
        /// One chunk: <paramref name="size"/> in metres, launched with <paramref name="velocity"/>. <paramref name="facade"/>
        /// (optional) gives it the building's own look; <paramref name="ignore"/> (optional) never collides with it
        /// (e.g. the robot breaking through, so its own debris does not stop it).
        /// </summary>
        public void Spawn(Vector3 pos, Vector3 size, Quaternion rot, Vector3 velocity, Material facade = null, Collider ignore = null, Building source = null)
        {
            // Budget: the oldest moving chunk settles where it is (becomes static rubble).
            while (dynamicList.Count >= maxDynamic) Freeze(dynamicList[0]);

            var c = free.Count > 0 ? free.Pop() : Create();
            c.go.SetActive(true);
            c.go.transform.SetPositionAndRotation(pos, rot);
            c.go.transform.localScale = size;
            c.mr.sharedMaterial = facade ? facade : concrete;
            c.rb.isKinematic = false;
            c.rb.mass = Mathf.Clamp(size.x * size.y * size.z * 0.35f, 5f, 400f);
            c.rb.velocity = velocity;
            c.rb.angularVelocity = Random.insideUnitSphere * 1.5f;
            c.col.enabled = true;
            if (ignore) Physics.IgnoreCollision(c.col, ignore, true);
            c.spawn = Time.time;
            c.lastHit = -10f;
            c.sinkStart = -1f;
            c.source = source; // its own building is never damaged by it (it fell out of that wall)
            c.dynamic = true;
            dynamicList.Add(c);
        }

        /// <summary>A heap of flattened static slabs on the ground footprint <paramref name="area"/> (collapse remains).</summary>
        public void Heap(Bounds area, float groundY, int count, Material facade = null)
        {
            for (int i = 0; i < count; i++)
            {
                var c = free.Count > 0 ? free.Pop() : Create();
                c.go.SetActive(true);
                float sx = Random.Range(5f, 11f), sz = Random.Range(5f, 11f), sy = Random.Range(1.5f, 4f);
                var p = new Vector3(Random.Range(area.min.x, area.max.x), groundY + sy * 0.4f + Random.Range(0f, 3f), Random.Range(area.min.z, area.max.z));
                c.go.transform.SetPositionAndRotation(p, Quaternion.Euler(Random.Range(-14f, 14f), Random.Range(0f, 360f), Random.Range(-14f, 14f)));
                c.go.transform.localScale = new Vector3(sx, sy, sz);
                c.mr.sharedMaterial = i % 3 == 0 && facade ? facade : concrete;
                c.col.enabled = true;
                c.rb.isKinematic = true;
                c.dynamic = false;
                c.sinkStart = -1f;
                AddStatic(c);
            }
        }

        private Chunk Create()
        {
            var go = new GameObject("Rubble") { layer = CombatLayers.Debris };
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = cube;
            var mr = go.AddComponent<MeshRenderer>();
            var col = go.AddComponent<BoxCollider>();
            col.sharedMaterial = friction;
            var rb = go.AddComponent<Rigidbody>();
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var c = new Chunk { go = go, rb = rb, col = col, mr = mr };
            go.AddComponent<RubbleChunk>().Init(this, c);
            return c;
        }

        private static readonly RaycastHit[] DownHits = new RaycastHit[8];
        private int checkCursor;
        private float nextSupportCheck;

        /// <summary>
        /// Is there something solid right under the chunk (street, a building wall / roof, another resting chunk)?
        /// Checked at the chunk's centre and four bottom corners, so a slab balanced on an edge still counts.
        /// </summary>
        private bool Supported(Chunk c, float gap = 1.2f)
        {
            var t = c.go.transform;
            var e = t.localScale * 0.5f;
            float down = Mathf.Max(e.x, Mathf.Max(e.y, e.z)) + gap;
            for (int k = 0; k < 5; k++)
            {
                var off = k == 0 ? Vector3.zero : t.rotation * new Vector3((k & 1) == 0 ? -e.x : e.x, 0f, (k & 2) == 0 ? -e.z : e.z) * 0.8f;
                int n = Physics.RaycastNonAlloc(t.position + off, Vector3.down, DownHits, down, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    var col = DownHits[i].collider;
                    if (!col || col == c.col || !col.enabled) continue;
                    var rb = col.attachedRigidbody;
                    if (rb && !rb.isKinematic) continue; // a moving body is no support
                    return true;
                }
            }
            return false;
        }

        /// <summary>Drops the chunk straight down onto whatever is below (budget overflow: settles, never hangs).</summary>
        private void SnapDown(Chunk c)
        {
            var t = c.go.transform;
            c.col.enabled = false;
            if (Physics.Raycast(t.position, Vector3.down, out var hit, 500f, ~0, QueryTriggerInteraction.Ignore))
                t.position = hit.point + Vector3.up * Mathf.Min(t.localScale.y, Mathf.Min(t.localScale.x, t.localScale.z)) * 0.5f;
            c.col.enabled = true;
        }

        /// <summary>Resting (static) chunks inside <paramref name="area"/> lost what was under them: they fall again.</summary>
        public void ReleaseResting(Bounds area)
        {
            foreach (var c in staticQueue)
            {
                if (c.sinkStart >= 0f || !c.go.activeSelf || !area.Contains(c.go.transform.position)) continue;
                Revive(c);
            }
        }

        private void Revive(Chunk c)
        {
            if (c.dynamic) return;
            if (dynamicList.Count >= maxDynamic) { SnapDown(c); return; }
            c.rb.isKinematic = false;
            c.rb.WakeUp();
            c.dynamic = true;
            c.spawn = Time.time;
            dynamicList.Add(c);
        }

        private void Freeze(Chunk c)
        {
            // Only settle on real support; a chunk forced out of the budget in mid-air is dropped onto the ground first.
            if (!Supported(c)) SnapDown(c);
            dynamicList.Remove(c);
            c.dynamic = false;
            c.rb.velocity = Vector3.zero;
            c.rb.angularVelocity = Vector3.zero;
            c.rb.isKinematic = true;
            AddStatic(c);
        }

        private void AddStatic(Chunk c)
        {
            if (!staticQueue.Contains(c)) staticQueue.Enqueue(c);
            while (staticQueue.Count > maxStatic)
            {
                var old = staticQueue.Dequeue();
                if (old.dynamic) continue; // revived: it is in the dynamic list now
                old.sinkStart = Time.time;
                old.col.enabled = false;
                sinking.Add(old);
            }
        }

        private void Update()
        {
            float now = Time.time;
            for (int i = dynamicList.Count - 1; i >= 0; i--)
            {
                var c = dynamicList[i];
                bool resting = now - c.spawn > 1.2f && c.rb.velocity.sqrMagnitude < 0.3f && c.rb.angularVelocity.sqrMagnitude < 0.3f;
                // A slow chunk at the top of its arc is not resting: it must have something under it.
                if (resting && !Supported(c)) resting = false;
                if (resting || now - c.spawn > dynamicLifetime || c.go.transform.position.y < -20f) Freeze(c);
            }

            // Round-robin support check of resting chunks (a few per tick): the floor under one may have been destroyed.
            if (now >= nextSupportCheck && staticQueue.Count > 0)
            {
                nextSupportCheck = now + 0.25f;
                int i = 0, n = Mathf.Min(10, staticQueue.Count);
                foreach (var c in staticQueue)
                {
                    if (i++ < checkCursor) continue;
                    if (i > checkCursor + n) break;
                    if (!c.dynamic && c.sinkStart < 0f && c.go.activeSelf && !Supported(c, 1.5f)) Revive(c);
                }
                checkCursor = checkCursor + n >= staticQueue.Count ? 0 : checkCursor + n;
            }
            for (int i = sinking.Count - 1; i >= 0; i--)
            {
                var c = sinking[i];
                float u = (now - c.sinkStart) / sinkTime;
                c.go.transform.position += Vector3.down * (c.go.transform.localScale.y * 1.5f / sinkTime) * Time.deltaTime;
                if (u < 1f) continue;
                sinking.RemoveAt(i);
                c.go.SetActive(false);
                free.Push(c);
            }
        }

        /// <summary>Heavy chunk hitting a building / piece: damage through the shared debris impact rule + dust.</summary>
        private void OnChunkCollision(Collision col, Chunk c)
        {
            if (!c.dynamic || !DebrisManager.Instance) return;
            if (c.source && col.collider.GetComponentInParent<Building>() == c.source) return;
            if (DebrisManager.Instance.TryImpact(col, c.rb, c.spawn, ref c.lastHit))
            {
                var p = col.contactCount > 0 ? col.GetContact(0).point : c.go.transform.position;
                DebrisManager.Instance.EmitDust(p, 3f, 4);
            }
        }

        private class RubbleChunk : MonoBehaviour
        {
            private RubbleSystem owner;
            private Chunk chunk;

            public void Init(RubbleSystem o, Chunk c)
            {
                owner = o;
                chunk = c;
            }

            private void OnCollisionEnter(Collision c)
            {
                if (owner) owner.OnChunkCollision(c, chunk);
            }
        }
    }
}
