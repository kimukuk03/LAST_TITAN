using System;
using System.Collections.Generic;
using CowMeat.City;
using UnityEngine;

namespace CowMeat.Destruction
{
    /// <summary>
    /// Piece-based destructible building with simple structural rules:
    ///  1) Level integrity — if the intact load-bearing ratio (walls + columns) of a level drops below
    ///     supportThreshold, that level is crushed (pulverized).
    ///  2) Connectivity — intact pieces no longer connected to the ground through intact neighbours fall:
    ///     big groups as one rigid CollapseBlock, small groups as individual debris.
    /// Every piece that leaves the structure reports its max health as damage to the Building (→ CityDamageTracker).
    /// </summary>
    [DisallowMultipleComponent]
    public class DestructibleStructure : MonoBehaviour
    {
        [SerializeField] private DestructiblePiece[] pieces = Array.Empty<DestructiblePiece>();
        [SerializeField] private int levelCount = 1;
        [Tooltip("A level collapses when the ratio of intact load-bearing pieces drops below this.")]
        [SerializeField, Range(0f, 1f)] private float supportThreshold = 0.45f;
        [Tooltip("Damage beyond health x this factor turns the piece into dust instead of a falling chunk.")]
        [SerializeField] private float pulverizeOverkill = 2.5f;
        [Tooltip("Unsupported groups with at least this many pieces fall as one rigid block.")]
        [SerializeField] private int minBlockSize = 6;
        [SerializeField] private Building building;

        [Header("Progressive collapse (re-evaluated for a while after every loss)")]
        [Tooltip("After a piece is lost, the structure keeps re-checking its load paths for this long (s).")]
        [SerializeField] private float settleDuration = 10f;
        [SerializeField] private float settleInterval = 0.4f;
        [Tooltip("Below this intact load-bearing ratio a level is overloaded: its remaining supports fail progressively.")]
        [SerializeField, Range(0f, 1f)] private float overloadRatio = 0.7f;
        [Tooltip("Offset of the load above from the centroid of the remaining supports (fraction of half footprint) tolerated before it acts as extra stress.")]
        [SerializeField] private float eccentricityDeadZone = 0.15f;
        [SerializeField] private float eccentricityWeight = 1.5f;
        [Tooltip("Fraction of a support's max HP lost per second at stress 1 with the whole building above it.")]
        [SerializeField] private float creepRate = 0.5f;

        private int[] bearingTotal;
        private bool dirty;
        private float damageScale = 1f;
        private float settleUntil = -1f, nextSettleTick;
        private Vector3[] localPos;
        private float[] volume;
        private float totalVolume, halfSize = 1f;
        private Vector3 pendingTopple;

        public int CreepFailures { get; private set; }

        /// <summary>Total building damage reported by this structure (for duplicate-count validation).</summary>
        public float ReportedLoss { get; private set; }

        public event Action<DestructibleStructure> Changed;

        public IReadOnlyList<DestructiblePiece> Pieces => pieces;
        public Building Building => building;
        public int LevelCount => levelCount;

        public int CountState(PieceState s)
        {
            int n = 0;
            foreach (var p in pieces) if (p && p.State == s) n++;
            return n;
        }

        public void Setup(DestructiblePiece[] builtPieces, int levels, Building owner)
        {
            pieces = builtPieces ?? Array.Empty<DestructiblePiece>();
            levelCount = Mathf.Max(1, levels);
            building = owner;
        }

        private void Awake()
        {
            bearingTotal = new int[levelCount];
            foreach (var p in pieces)
                if (p && p.IsBearing && p.Level >= 0 && p.Level < levelCount) bearingTotal[p.Level]++;

            // Building HP may differ from the sum of piece HP (city buildings use a volume-based HP);
            // losses are scaled so destroying every piece removes exactly the building's max health.
            float total = 0f;
            foreach (var p in pieces) if (p) total += p.MaxHealth;
            damageScale = building && total > 0f ? building.MaxHealth / total : 1f;

            // Load model: intact pieces never move, so their local positions and volumes are cached once.
            localPos = new Vector3[pieces.Length];
            volume = new float[pieces.Length];
            for (int i = 0; i < pieces.Length; i++)
            {
                var p = pieces[i];
                if (!p) continue;
                localPos[i] = transform.InverseTransformPoint(p.transform.position);
                var s = p.transform.lossyScale;
                volume[i] = Mathf.Abs(s.x * s.y * s.z);
                totalVolume += volume[i];
                halfSize = Mathf.Max(halfSize, Mathf.Abs(localPos[i].x), Mathf.Abs(localPos[i].z));
            }
        }

        /// <summary>Damages one piece. Returns true if the piece was destroyed (detached or pulverized).</summary>
        /// <param name="allowDust">False: the piece always breaks off as debris, however big the overkill (player hits:
        /// a punched / shot wall visibly breaks apart instead of vanishing into dust).</param>
        public bool DamagePiece(DestructiblePiece piece, float amount, Vector3 velocity, bool pulverize, bool allowDust = true)
        {
            if (!Application.isPlaying || !piece || !piece.IsIntact || piece.Structure != this || amount <= 0f) return false;
            float remaining = piece.TakeDamage(amount);
            if (remaining > 0f) return false;

            bool dust = pulverize || (allowDust && -remaining >= piece.MaxHealth * (pulverizeOverkill - 1f));
            if (dust) Pulverize(piece);
            else Detach(piece, velocity);
            return true;
        }

        private void Detach(DestructiblePiece p, Vector3 velocity)
        {
            var b = p.Collider.bounds;
            p.SetState(PieceState.Detached);
            ReportLoss(p);
            DebrisManager.Instance.SpawnDebris(p, velocity);
            OnPieceLost(b);
        }

        private void Pulverize(DestructiblePiece p)
        {
            var b = p.Collider.bounds;
            p.SetState(PieceState.Pulverized);
            ReportLoss(p);
            DebrisManager.Instance.Pulverize(p);
            OnPieceLost(b);
        }

        private void OnPieceLost(Bounds b)
        {
            dirty = true;
            settleUntil = Time.time + settleDuration;
            DebrisManager.Instance.ReleaseRestingOn(b); // rubble lying on it must not float on the hole
        }

        private void ReportLoss(DestructiblePiece p)
        {
            float amount = p.MaxHealth * damageScale;
            ReportedLoss += amount;
            if (building) building.ApplyDamage(amount, (BuildingSection)null);
        }

        // Structural checks are batched once per frame, after all hits of that frame.
        private void LateUpdate()
        {
            // Progressive collapse: for a while after any loss, overloaded supports keep failing one by one.
            if (!dirty && Time.time < settleUntil && Time.time >= nextSettleTick)
            {
                nextSettleTick = Time.time + settleInterval;
                ApplyOverload();
            }
            if (!dirty) return;
            // Budgeted across all buildings: simultaneous collapses resolve on consecutive frames instead of one spike.
            if (!DebrisManager.Instance.TryReserveResolve()) return;
            dirty = false;
            Resolve();
            Changed?.Invoke(this);
        }

        private void Resolve()
        {
            CheckLevelIntegrity();
            CheckConnectivity();
        }

        private void CheckLevelIntegrity()
        {
            for (int level = 0; level < levelCount; level++)
            {
                if (bearingTotal[level] == 0) continue;
                int intactBearing = 0;
                bool anyAbove = false;
                foreach (var p in pieces)
                {
                    if (!p || !p.IsIntact) continue;
                    if (p.Level == level && p.IsBearing) intactBearing++;
                    else if (p.Level > level) anyAbove = true;
                }
                if (!anyAbove) return; // nothing left to hold up

                if ((float)intactBearing / bearingTotal[level] < supportThreshold)
                {
                    // The part above tips toward the side that lost its supports.
                    pendingTopple = Eccentricity(level, out _);
                    // The level gives way: its remaining pieces are crushed into dust.
                    bool hasBounds = false;
                    var lb = new Bounds();
                    foreach (var p in pieces)
                    {
                        if (!p || !p.IsIntact || p.Level != level) continue;
                        if (!hasBounds) { lb = p.Collider.bounds; hasBounds = true; }
                        else lb.Encapsulate(p.Collider.bounds);
                        Pulverize(p);
                    }
                    if (hasBounds) DebrisManager.Instance.EmitCollapseCloud(new Vector3(lb.center.x, lb.min.y, lb.center.z), lb.extents);
                    return;
                }
            }
        }

        private void CheckConnectivity()
        {
            int n = pieces.Length;
            var visited = new bool[n];
            var queue = new Queue<int>();
            for (int i = 0; i < n; i++)
            {
                if (pieces[i] && pieces[i].IsIntact && pieces[i].Grounded)
                {
                    visited[i] = true;
                    queue.Enqueue(i);
                }
            }
            Flood(queue, visited, null);

            for (int i = 0; i < n; i++)
            {
                if (visited[i] || !pieces[i] || !pieces[i].IsIntact) continue;
                var group = new List<DestructiblePiece>();
                visited[i] = true;
                queue.Enqueue(i);
                Flood(queue, visited, group);

                if (group.Count >= minBlockSize)
                {
                    foreach (var p in group)
                    {
                        p.SetState(PieceState.Detached);
                        ReportLoss(p);
                    }
                    DebrisManager.Instance.SpawnBlock(group, pendingTopple);
                }
                else
                {
                    foreach (var p in group) Detach(p, Vector3.zero);
                }
            }
            pendingTopple = Vector3.zero;
        }

        // ------------------------------------------------------------------ progressive collapse

        /// <summary>
        /// Per level: stress = overload (too few intact supports left) + eccentricity (the load above sits off the
        /// centroid of the remaining supports, i.e. a cantilever). Stressed levels lose HP on their remaining supports,
        /// most on the overhanging side and with randomness, so they fail one after another rather than all at once;
        /// each failure feeds back into the next evaluation until the level gives way or the stress is gone.
        /// </summary>
        private void ApplyOverload()
        {
            float dt = settleInterval;
            float aboveVolume = 0f; // levels are evaluated from the top down, accumulating the load
            for (int level = levelCount - 1; level >= 0; level--)
            {
                if (aboveVolume > 0f && bearingTotal[level] > 0)
                {
                    var dir = Eccentricity(level, out float stress, out int intactBearing, out Vector2 centroid);
                    float ratio = (float)intactBearing / bearingTotal[level];
                    stress += Mathf.Max(0f, (overloadRatio - ratio) / overloadRatio);
                    if (intactBearing > 0 && stress > 0.02f)
                    {
                        float load = Mathf.Sqrt(aboveVolume / Mathf.Max(1f, totalVolume));
                        for (int i = 0; i < pieces.Length; i++)
                        {
                            var p = pieces[i];
                            if (!p || !p.IsIntact || p.Level != level || !p.IsBearing) continue;
                            float side = 1f;
                            if (dir != Vector3.zero) // supports under the overhang carry most of it
                            {
                                var rel = new Vector2(localPos[i].x - centroid.x, localPos[i].z - centroid.y);
                                var d = transform.InverseTransformDirection(dir);
                                side = Mathf.Lerp(0.5f, 1.6f, Mathf.Clamp01(0.5f + Vector2.Dot(rel, new Vector2(d.x, d.z)) / (2f * halfSize)));
                            }
                            float dmg = p.MaxHealth * creepRate * dt * stress * load * side * UnityEngine.Random.Range(0.5f, 1.5f);
                            if (dmg <= 0f) continue;
                            if (dmg >= p.Health) { CreepFailures++; pendingTopple = dir; }
                            DamagePiece(p, Mathf.Min(dmg, p.Health + 0.01f), Vector3.zero, false); // fails = breaks off, no dust
                        }
                    }
                }
                for (int i = 0; i < pieces.Length; i++)
                    if (pieces[i] && pieces[i].IsIntact && pieces[i].Level == level) aboveVolume += volume[i];
            }
        }

        private Vector3 Eccentricity(int level, out float stress) => Eccentricity(level, out stress, out _, out _);

        /// <summary>
        /// World horizontal direction from the remaining supports of a level toward the centre of the load above it
        /// (zero when centred), and the resulting stress beyond the dead zone.
        /// </summary>
        private Vector3 Eccentricity(int level, out float stress, out int intactBearing, out Vector2 centroid)
        {
            stress = 0f;
            intactBearing = 0;
            centroid = Vector2.zero;
            Vector2 com = Vector2.zero;
            float mass = 0f;
            for (int i = 0; i < pieces.Length; i++)
            {
                var p = pieces[i];
                if (!p || !p.IsIntact) continue;
                if (p.Level == level && p.IsBearing) { centroid += new Vector2(localPos[i].x, localPos[i].z); intactBearing++; }
                else if (p.Level > level) { com += new Vector2(localPos[i].x, localPos[i].z) * volume[i]; mass += volume[i]; }
            }
            if (intactBearing == 0 || mass <= 0f) return Vector3.zero;
            centroid /= intactBearing;
            com /= mass;
            var off = com - centroid;
            float e = off.magnitude / halfSize;
            stress = Mathf.Max(0f, e - eccentricityDeadZone) * eccentricityWeight;
            if (e < eccentricityDeadZone * 0.5f) return Vector3.zero;
            return transform.TransformDirection(new Vector3(off.x, 0f, off.y)).normalized;
        }

        // ------------------------------------------------------------------ validation

        /// <summary>
        /// Expected loss = scaled max HP of every non-intact piece. It must equal ReportedLoss and the building's lost HP
        /// when nothing is counted twice.
        /// </summary>
        public string ValidateDamage(out bool ok)
        {
            float expected = 0f;
            foreach (var p in pieces) if (p && !p.IsIntact) expected += p.MaxHealth * damageScale;
            float buildingLoss = building ? building.MaxHealth - building.CurrentHealth : ReportedLoss;
            float tol = Mathf.Max(0.5f, expected * 0.001f);
            ok = Mathf.Abs(expected - ReportedLoss) <= tol && Mathf.Abs(buildingLoss - ReportedLoss) <= tol;
            return $"expected {expected:0} / reported {ReportedLoss:0} / building lost {buildingLoss:0}";
        }

        /// <summary>Counts visible pieces whose collider bounds differ from their renderer bounds (should be 0).</summary>
        public int CountColliderMismatches(float tolerance = 0.05f)
        {
            int n = 0;
            foreach (var p in pieces)
            {
                if (!p || !p.gameObject.activeInHierarchy || !p.Collider || !p.Renderer) continue;
                Bounds a = p.Collider.bounds, b = p.Renderer.bounds;
                if ((a.center - b.center).sqrMagnitude > tolerance * tolerance || (a.size - b.size).sqrMagnitude > tolerance * tolerance) n++;
            }
            return n;
        }

        private void Flood(Queue<int> queue, bool[] visited, List<DestructiblePiece> collect)
        {
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                collect?.Add(pieces[i]);
                foreach (int nb in pieces[i].Neighbors)
                {
                    if (nb < 0 || nb >= pieces.Length || visited[nb]) continue;
                    var p = pieces[nb];
                    if (!p || !p.IsIntact) continue;
                    visited[nb] = true;
                    queue.Enqueue(nb);
                }
            }
        }
    }
}
