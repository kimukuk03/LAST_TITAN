using System.Collections.Generic;
using UnityEngine;

namespace CowMeat.Destruction
{
    /// <summary>
    /// A falling chunk of a building as ONE rigidbody (compound collider of its pieces).
    /// It fractures only on a HARD impact against something heavy (ground, a building, another block):
    /// the velocity change of that impact (impulse / mass) must exceed DebrisManager.blockShatterDeltaV.
    /// Light debris touching it does nothing. Fracturing breaks off the pieces near the impact and splits the
    /// rest into smaller blocks (see DebrisManager.FractureBlock). Fractures are queued and executed within a
    /// per-frame budget to spread spikes.
    ///
    /// Settling: once the block slows down, its contacts are evaluated every frame. It only becomes static rubble
    /// when it rests STABLY: its centre of mass lies inside the polygon of its upward-facing (bearing) contacts and
    /// that polygon is not a thin edge or a point. A block perched on an edge, wedged between walls or leaning on
    /// something is unstable: it turns slippery, gets pushed off its perch, crushes intact pieces it weighs on, and
    /// if it is still stuck after a while it cracks (gentle fracture) and falls on in smaller chunks.
    /// </summary>
    public class CollapseBlock : MonoBehaviour
    {
        private DebrisManager manager;
        private List<DestructiblePiece> pieces;
        private Rigidbody rb;
        private float spawnTime;
        private float slowSince = -1f;
        private bool done;

        // Impact data copied out of the (reused) Collision for a deferred fracture.
        private Vector3 hitPoint;
        private float hitDeltaV, hitRelSpeed;
        private bool gentleFracture;
        private readonly List<Vector3> crushPoints = new List<Vector3>(4);

        // Settling evaluation (contacts of the latest physics step).
        private bool evaluating;
        private float contactStamp = -1f;
        private readonly List<Vector2> supportPts = new List<Vector2>(128);
        private Vector3 sideSum;
        private int sideCount;
        private readonly HashSet<DestructiblePiece> intactSupports = new HashSet<DestructiblePiece>();
        private float unstableTime, stableSince = -1f, nextLoadTick;
        private bool slippery;
        private Vector3 pushDir;
        private Collider[] colliders;

        public int PieceCount => pieces?.Count ?? 0;
        public int Generation { get; private set; }
        /// <summary>Last settle verdict (for debugging / tests).</summary>
        public string LastVerdict { get; private set; } = "-";

        internal void Init(DebrisManager owner, List<DestructiblePiece> blockPieces, Rigidbody body, int generation)
        {
            manager = owner;
            pieces = blockPieces;
            rb = body;
            Generation = generation;
            spawnTime = Time.time;
            done = false;
            armed = true;
            slowSince = stableSince = -1f;
            unstableTime = 0f;
            evaluating = false;
            radius = -1f;
            colliders = GetComponentsInChildren<Collider>();
            SetSlippery(false);
        }

        /// <summary>Pieces still belonging to this block (not pulverized, hidden or re-parented).</summary>
        internal List<DestructiblePiece> AlivePieces()
        {
            var alive = new List<DestructiblePiece>(pieces?.Count ?? 0);
            if (pieces != null)
                foreach (var p in pieces)
                    if (p && p.gameObject.activeSelf && p.transform.parent == transform) alive.Add(p);
            return alive;
        }

        private void OnCollisionEnter(Collision c)
        {
            CheckImpact(c);
            if (evaluating) CollectContacts(c);
        }

        // Stay is reported per collider pair (a block has dozens), so it returns immediately unless the block is
        // moving fast enough to be able to break or is settling. (The handler must exist from creation: Unity sets a
        // body's contact-report flags when it is created, so a Stay handler added later would never be called.)
        private void OnCollisionStay(Collision c)
        {
            if (armed) CheckImpact(c);
            if (evaluating) CollectContacts(c);
        }

        private bool armed = true;
        private float maxSeenDeltaV;
        private string maxSeenWith = "-";
        private float radius = -1f;

        private void UpdateArmed()
        {
            if (radius < 0f)
            {
                var b = new Bounds(transform.position, Vector3.zero);
                foreach (var col in colliders) if (col) b.Encapsulate(col.bounds);
                radius = b.extents.magnitude;
            }
            // Fastest point of the block (linear + rotation at its extremity).
            float pointSpeed = rb.velocity.magnitude + rb.angularVelocity.magnitude * radius;
            armed = pointSpeed > manager.blockShatterDeltaV * 0.6f;
        }

        private void CheckImpact(Collision c)
        {
            if (done || !rb || Time.time - spawnTime < manager.blockGraceTime) return;
            var other = c.rigidbody;
            if (other && other.mass < rb.mass * 0.25f) return; // small debris never breaks a big block

            float deltaV = c.impulse.magnitude / rb.mass;
            if (deltaV > maxSeenDeltaV) { maxSeenDeltaV = deltaV; maxSeenWith = c.collider ? c.collider.name : "?"; }
            if (deltaV < manager.blockShatterDeltaV) return;

            Vector3 point = Vector3.zero;
            int n = Mathf.Min(c.contactCount, 8);
            for (int i = 0; i < n; i++) point += c.GetContact(i).point;
            hitPoint = n > 0 ? point / n : transform.position;
            hitDeltaV = deltaV;
            hitRelSpeed = c.relativeVelocity.magnitude;
            gentleFracture = false;
            DebrisManager.CollectCrushPoints(c, crushPoints);

            done = true;
            manager.EnqueueFracture(this);
        }

        /// <summary>Records the contacts of the current physics step (bearing = normal pointing up into this block).</summary>
        private void CollectContacts(Collision c)
        {
            float stamp = Time.fixedTime;
            if (stamp != contactStamp)
            {
                contactStamp = stamp;
                supportPts.Clear();
                intactSupports.Clear();
                sideSum = Vector3.zero;
                sideCount = 0;
            }
            var other = c.rigidbody;
            if (other && other.velocity.sqrMagnitude > 4f) return; // something still flying is no support

            DestructiblePiece intact = null;
            if (!other)
            {
                var piece = c.collider.GetComponent<DestructiblePiece>();
                if (piece && piece.IsIntact) intact = piece;
            }
            int n = Mathf.Min(c.contactCount, 4);
            for (int i = 0; i < n; i++)
            {
                var cp = c.GetContact(i);
                if (cp.normal.y > 0.5f)
                {
                    if (supportPts.Count < 128) supportPts.Add(new Vector2(cp.point.x, cp.point.z));
                    if (intact) intactSupports.Add(intact);
                }
                else
                {
                    sideSum += cp.point;
                    sideCount++;
                }
            }
        }

        /// <summary>Called by DebrisManager within its per-frame fracture budget.</summary>
        internal void ExecuteFracture()
        {
            if (!rb) return;
            manager.FractureBlock(this, pieces, rb, Generation, hitPoint, hitDeltaV, crushPoints, hitRelSpeed, gentleFracture);
            Destroy(gameObject);
        }

        private void Update()
        {
            if (done || !rb) return;
            float now = Time.time, age = now - spawnTime;
            if (transform.position.y < -60f)
            {
                done = true;
                manager.DiscardBlock(this);
                return;
            }

            UpdateArmed();
            float v2 = rb.velocity.sqrMagnitude, w2 = rb.angularVelocity.sqrMagnitude;
            bool slow = v2 < 0.3f && w2 < 0.03f;
            if (!slow) slowSince = -1f;
            else if (slowSince < 0f) slowSince = now;

            // Settling evaluation starts once the block has mostly stopped (sliding / tipping slowly still counts).
            bool settling = age > 1f && v2 < (slippery ? 4f : 2.5f) && w2 < 0.3f;
            if (!settling)
            {
                evaluating = false;
                stableSince = -1f;
                // Once it is moving again it has left its perch: normal friction, so it does not skate away.
                if (slippery) SetSlippery(false);
                return;
            }
            rb.WakeUp(); // a sleeping body reports no contacts; it must not doze off before it is judged
            if (!evaluating) { evaluating = true; contactStamp = -1f; return; } // contacts arrive with the next step

            bool haveContacts = Mathf.Abs(contactStamp - Time.fixedTime) < 1e-4f;
            string verdict = "no contact";
            bool stable = haveContacts && EvaluateSupport(out verdict);
            LastVerdict = verdict;

            if (intactSupports.Count > 0 && haveContacts && now >= nextLoadTick) LoadSupports(stable);

            if (stable)
            {
                if (slippery) SetSlippery(false);
                if (stableSince < 0f) stableSince = now;
                // Resting on intact structure: wait longer so the load can crush a weak support first.
                float hold = intactSupports.Count > 0 ? 2.5f : 0.75f;
                if ((age > 1.5f && slow && slowSince >= 0f && now - slowSince > 0.75f && now - stableSince > hold) || age > manager.blockMaxLifetime)
                {
                    done = true;
                    evaluating = false;
                    if (manager.debugLogBlocks)
                        Debug.Log($"[Block] freeze {name} age {age:0.00}s pos {transform.position:F1} maxDv {maxSeenDeltaV:0.0} (vs {maxSeenWith}) {LastVerdict}");
                    manager.FreezeBlock(this, pieces, rb); // stays as a big static rubble chunk
                }
                return;
            }

            // Unstable: slide / tip off the perch; if that does not work, crack and fall on.
            stableSince = -1f;
            unstableTime += Time.deltaTime;
            if (!slippery) SetSlippery(true);
            rb.AddForce(pushDir * manager.tipAssistAccel + Vector3.down * manager.tipAssistDown, ForceMode.Acceleration);

            if (unstableTime > manager.unstableRefractureTime || age > manager.blockMaxLifetime)
            {
                if (manager.debugLogBlocks)
                    Debug.Log($"[Block] settle-fracture {name} age {age:0.00}s pos {transform.position:F1} {LastVerdict}");
                hitPoint = LowestSupportPoint();
                hitDeltaV = manager.blockShatterDeltaV;
                hitRelSpeed = 0f;
                crushPoints.Clear();
                gentleFracture = true;
                done = true;
                evaluating = false;
                manager.EnqueueFracture(this);
            }
        }

        /// <summary>
        /// True if the centre of mass lies inside the convex hull of the bearing contacts (with a margin) and the
        /// hull has a real area. Also sets pushDir: where the block should tip/slide when it is not stable.
        /// </summary>
        private bool EvaluateSupport(out string verdict)
        {
            var com3 = rb.worldCenterOfMass;
            var com = new Vector2(com3.x, com3.z);
            var b = new Bounds(com3, Vector3.zero);
            foreach (var col in colliders) if (col) b.Encapsulate(col.bounds);
            float footprint = Mathf.Max(1f, b.size.x * b.size.z);
            float margin = Mathf.Max(0.4f, manager.supportMargin * Mathf.Sqrt(footprint));

            if (supportPts.Count < 3)
            {
                // Nothing (or a single point / edge) underneath: wedged sideways or perched on a corner.
                Vector3 away = sideCount > 0 ? com3 - sideSum / sideCount : Vector3.zero;
                if (supportPts.Count > 0) away = com3 - new Vector3(supportPts[0].x, com3.y, supportPts[0].y);
                pushDir = Horizontal(away);
                verdict = $"unstable: {supportPts.Count} bearing contacts, {sideCount} side";
                return false;
            }

            var hull = ConvexHull(supportPts);
            if (hull.Count < 3) // all bearing contacts on one line: balanced on an edge
            {
                Vector2 m = Vector2.zero;
                foreach (var p in supportPts) m += p;
                m /= supportPts.Count;
                pushDir = Horizontal(new Vector3(com.x - m.x, 0f, com.y - m.y));
                verdict = "unstable: bearing contacts on a single edge";
                return false;
            }
            float area = Area(hull);
            Vector2 centroid = Vector2.zero;
            foreach (var p in hull) centroid += p;
            centroid /= hull.Count;
            float inside = SignedDistanceInside(hull, com, out Vector2 nearest);

            bool thin = area < manager.minSupportAreaRatio * footprint;
            bool stable = !thin && inside >= margin;
            if (!stable)
            {
                // Tip toward the side where the mass overhangs (beyond the nearest support edge).
                Vector2 d = inside < 0f ? com - nearest : com - centroid;
                pushDir = Horizontal(new Vector3(d.x, 0f, d.y));
            }
            verdict = $"{(stable ? "stable" : "unstable")}: support area {area:0.0}/{footprint:0} m2, com inside {inside:0.0} m (margin {margin:0.0})" +
                      (intactSupports.Count > 0 ? $", on {intactSupports.Count} intact piece(s)" : "");
            return stable;
        }

        private Vector3 Horizontal(Vector3 v)
        {
            v.y = 0f;
            if (v.sqrMagnitude > 1e-4f) return v.normalized;
            if (pushDir.sqrMagnitude > 1e-4f) return pushDir;
            var r = Random.insideUnitCircle.normalized;
            return new Vector3(r.x, 0f, r.y);
        }

        /// <summary>The block's weight crushes intact structure pieces it rests on (heavy chunks break weak stubs).</summary>
        private void LoadSupports(bool stable)
        {
            const float tick = 0.25f;
            nextLoadTick = Time.time + tick;
            float total = rb.mass * manager.blockLoadDamage * tick * (stable ? 1f : 1.5f);
            float each = total / intactSupports.Count;
            foreach (var p in intactSupports)
                if (p && p.IsIntact) p.ApplyDamage(each, p.transform.position);
        }

        private Vector3 LowestSupportPoint()
        {
            var b = new Bounds(transform.position, Vector3.zero);
            foreach (var col in colliders) if (col) b.Encapsulate(col.bounds);
            if (supportPts.Count == 0) return new Vector3(b.center.x, b.min.y, b.center.z);
            Vector2 s = Vector2.zero;
            foreach (var p in supportPts) s += p;
            s /= supportPts.Count;
            return new Vector3(s.x, b.min.y, s.y);
        }

        private void SetSlippery(bool slip)
        {
            slippery = slip;
            if (!manager || colliders == null) return;
            var mat = manager.DebrisPhysic(slip);
            foreach (var c in colliders) if (c) c.sharedMaterial = mat;
        }

        // ------------------------------------------------------------------ 2D geometry helpers

        private static readonly List<Vector2> HullBuffer = new List<Vector2>(128);
        private static readonly List<Vector2> SortBuffer = new List<Vector2>(128);

        /// <summary>Andrew's monotone chain (counter-clockwise). Returns a shared buffer.</summary>
        private static List<Vector2> ConvexHull(List<Vector2> pts)
        {
            SortBuffer.Clear();
            SortBuffer.AddRange(pts);
            SortBuffer.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            var h = HullBuffer;
            h.Clear();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = h.Count;
                for (int k = 0; k < SortBuffer.Count; k++)
                {
                    var p = pass == 0 ? SortBuffer[k] : SortBuffer[SortBuffer.Count - 1 - k];
                    while (h.Count >= start + 2 && Cross(h[h.Count - 2], h[h.Count - 1], p) <= 0f) h.RemoveAt(h.Count - 1);
                    h.Add(p);
                }
                h.RemoveAt(h.Count - 1);
            }
            return h;
        }

        private static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

        private static float Area(List<Vector2> hull)
        {
            float a = 0f;
            for (int i = 0; i < hull.Count; i++)
            {
                var p = hull[i];
                var q = hull[(i + 1) % hull.Count];
                a += p.x * q.y - q.x * p.y;
            }
            return Mathf.Abs(a) * 0.5f;
        }

        /// <summary>Distance from p to the hull boundary: positive inside, negative outside. nearest = closest boundary point.</summary>
        private static float SignedDistanceInside(List<Vector2> hull, Vector2 p, out Vector2 nearest)
        {
            nearest = hull.Count > 0 ? hull[0] : p;
            if (hull.Count < 3) return -(p - nearest).magnitude;
            bool inside = true;
            float best = float.MaxValue;
            for (int i = 0; i < hull.Count; i++)
            {
                var a = hull[i];
                var b = hull[(i + 1) % hull.Count];
                if (Cross(a, b, p) < 0f) inside = false; // CCW hull: p right of an edge => outside
                var ab = b - a;
                float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                var q = a + ab * t;
                float d = (p - q).sqrMagnitude;
                if (d < best) { best = d; nearest = q; }
            }
            float dist = Mathf.Sqrt(best);
            return inside ? dist : -dist;
        }
    }
}
