using System.Collections.Generic;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// A concrete chunk the kaiju picks up and throws (Debris Throw). Visual only: no Rigidbody, no DestructiblePiece,
    /// no DebrisBody, so DebrisManager never applies its own impact damage to it and nothing is counted twice; the
    /// only damage is the single impact applied here.
    ///  Hold: rises from where it lay into the hand (blend), then follows the hand bone (LateUpdate, after animation).
    ///  Flight: hand-simulated ballistic arc, swept with a sphere cast every frame (no tunnelling).
    ///  Impact: robot -> damage + knockback (dash i-frames: it flies through); city / street -> one radial blast + FX.
    /// </summary>
    public class KaijuThrownDebris : MonoBehaviour
    {
        private enum Phase { Hold, Flight, Done }

        public float radius = 5f;
        public float damage = 130f, knockback = 40f, stun = 0.6f;
        public float buildingDamage = 600f, buildingRadius = 12f;
        public float gravity = 35f;

        private Phase phase = Phase.Hold;
        private KaijuController owner;
        private Transform hand;
        private Vector3 holdFrom, holdOffset;
        private float holdBlendTime, holdT;
        private Vector3 velocity, spin;
        private float flightTime;
        private Vector3 size = Vector3.one * 8f;

        private static readonly RaycastHit[] Hits = new RaycastHit[16];
        private static Material fallbackMat;

        public bool InFlight => phase == Phase.Flight;

        // ------------------------------------------------------------------ creation

        /// <summary>
        /// Copy of a settled rubble piece (the original is hidden, like DebrisManager trims old rubble, so the city
        /// tally is unchanged: that piece was already counted when it broke off). Null if none is usable.
        /// </summary>
        public static KaijuThrownDebris FromRubble(Vector3 searchCenter, float searchRadius, float minSize, float maxSize)
        {
            // Candidates: a settled single piece (static rubble), or a whole frozen collapse block (static, no Rigidbody).
            int n = Physics.OverlapSphereNonAlloc(searchCenter, searchRadius, Buf, 1 << CombatLayers.Debris, QueryTriggerInteraction.Ignore);
            GameObject best = null;
            Bounds bestBounds = default;
            float bestVol = 0f;
            BlockSeen.Clear();
            for (int i = 0; i < n; i++)
            {
                var c = Buf[i];
                if (!c || c.attachedRigidbody || !c.gameObject.activeInHierarchy) continue; // only settled, static rubble
                var p = c.GetComponent<DestructiblePiece>();
                if (!p || p.State != PieceState.Detached || !p.Renderer) continue;
                var block = c.transform.parent ? c.transform.parent.GetComponent<CollapseBlock>() : null;
                GameObject cand;
                Bounds b;
                if (block)
                {
                    if (!BlockSeen.Add(block) || block.GetComponent<Rigidbody>()) continue; // still falling
                    cand = block.gameObject;
                    b = c.bounds;
                    foreach (var bc in block.GetComponentsInChildren<Collider>()) b.Encapsulate(bc.bounds);
                }
                else
                {
                    cand = c.gameObject;
                    b = c.bounds;
                }
                float big = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                if (big < minSize || big > maxSize) continue;
                float vol = b.size.x * b.size.y * b.size.z;
                if (vol > bestVol) { bestVol = vol; best = cand; bestBounds = b; }
            }
            if (!best) return null;

            // Visual copy (renderers only), pivot at the bounds centre so it tumbles around its middle.
            var go = new GameObject("ThrownRubble");
            go.transform.position = bestBounds.center;
            int copied = 0;
            foreach (var src in best.GetComponentsInChildren<MeshRenderer>())
            {
                var mf = src.GetComponent<MeshFilter>();
                if (!mf || !mf.sharedMesh) continue;
                var part = new GameObject("Part");
                part.transform.SetPositionAndRotation(src.transform.position, src.transform.rotation);
                part.transform.localScale = src.transform.lossyScale;
                part.transform.SetParent(go.transform, true);
                part.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                var r = part.AddComponent<MeshRenderer>();
                r.sharedMaterials = src.sharedMaterials;
                var mpb = new MaterialPropertyBlock();
                src.GetPropertyBlock(mpb); // keeps the facade look (original object-space matrix)
                r.SetPropertyBlock(mpb);
                copied++;
            }
            if (copied == 0) { Destroy(go); return null; }

            // Hidden like DebrisManager hides trimmed rubble: it was already counted when it broke off.
            best.SetActive(false);
            DebrisManager.Instance.ReleaseRestingOn(bestBounds); // whatever lay on it falls
            var bounds = bestBounds;
            var d = go.AddComponent<KaijuThrownDebris>();
            d.size = bounds.size;
            d.radius = Mathf.Clamp(bounds.extents.magnitude * 0.6f, 3f, 8f);
            return d;
        }

        /// <summary>Fallback when no rubble lies around: a slab of street concrete torn up at <paramref name="ground"/>.</summary>
        public static KaijuThrownDebris Fallback(Vector3 ground, float edge)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "ThrownConcrete";
            Object.Destroy(go.GetComponent<Collider>());
            if (!fallbackMat)
            {
                fallbackMat = new Material(Shader.Find("Standard")) { name = "ThrownConcrete", color = new Color(0.55f, 0.53f, 0.5f) };
                fallbackMat.SetFloat("_Glossiness", 0.1f);
            }
            go.GetComponent<Renderer>().sharedMaterial = fallbackMat;
            var s = new Vector3(edge * Random.Range(0.9f, 1.2f), edge * Random.Range(0.55f, 0.75f), edge * Random.Range(0.8f, 1.1f));
            go.transform.localScale = s;
            go.transform.SetPositionAndRotation(ground + Vector3.up * s.y * 0.5f, Quaternion.Euler(Random.Range(-8f, 8f), Random.Range(0f, 360f), Random.Range(-8f, 8f)));
            var dm = DebrisManager.Instance;
            dm.EmitDust(ground + Vector3.up, s.x, 10);
            dm.EmitChips(ground, s * 0.5f, 10);
            var d = go.AddComponent<KaijuThrownDebris>();
            d.size = s;
            d.radius = Mathf.Clamp(s.magnitude * 0.35f, 3f, 8f);
            return d;
        }

        private static readonly Collider[] Buf = new Collider[128];
        private static readonly HashSet<CollapseBlock> BlockSeen = new HashSet<CollapseBlock>();

        // ------------------------------------------------------------------ hold / launch

        public void Hold(KaijuController by, Transform handBone, float blendTime, Vector3 offset)
        {
            owner = by;
            hand = handBone;
            holdFrom = transform.position;
            holdBlendTime = Mathf.Max(0.05f, blendTime);
            holdOffset = offset;
            holdT = 0f;
            phase = Phase.Hold;
        }

        /// <summary>Ballistic launch reaching <paramref name="target"/> after <paramref name="time"/> seconds (no lead).</summary>
        public void Launch(Vector3 target, float time)
        {
            time = Mathf.Max(0.3f, time);
            var g = Vector3.down * gravity;
            velocity = (target - transform.position - 0.5f * g * time * time) / time;
            spin = Random.onUnitSphere * Random.Range(90f, 200f);
            phase = Phase.Flight;
            flightTime = 0f;
            CombatFX.Play(CombatFX.Sfx.Heavy, transform.position, 0.6f, 1.2f);
        }

        /// <summary>The kaiju died / was interrupted while holding it: it just falls (no throw damage).</summary>
        public void Drop()
        {
            if (phase != Phase.Hold) return;
            damage = 0f;
            knockback = 0f;
            buildingDamage *= 0.3f;
            velocity = Vector3.zero;
            spin = Random.onUnitSphere * 60f;
            phase = Phase.Flight;
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            switch (phase)
            {
                case Phase.Hold:
                    if (!hand) { Drop(); return; }
                    holdT += dt;
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(holdT / holdBlendTime));
                    var handPos = hand.position + holdOffset;
                    transform.position = Vector3.Lerp(holdFrom, handPos, u);
                    transform.Rotate(Vector3.up, 40f * dt, Space.World);
                    break;
                case Phase.Flight:
                    Fly(dt);
                    break;
            }
        }

        private void Fly(float dt)
        {
            flightTime += dt;
            var from = transform.position;
            velocity += Vector3.down * gravity * dt;
            var step = velocity * dt;
            float len = step.magnitude;
            if (len > 1e-4f)
            {
                int n = Physics.SphereCastNonAlloc(from, radius, step / len, Hits, len, CombatLayers.KaijuAttackMask, QueryTriggerInteraction.Ignore);
                int best = -1;
                float bestDist = float.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    var c = Hits[i].collider;
                    if (!c || Hits[i].distance >= bestDist) continue;
                    if (c.gameObject.layer == CombatLayers.Player)
                    {
                        var h = c.GetComponentInParent<Health>();
                        if (h == null || h.Invulnerable || h.IsDead || damage <= 0f) continue; // dash i-frames: flies through
                    }
                    bestDist = Hits[i].distance;
                    best = i;
                }
                if (best >= 0)
                {
                    var hit = Hits[best];
                    var point = hit.distance > 0f ? hit.point : from;
                    transform.position = from + step / len * hit.distance;
                    Impact(hit.collider, point);
                    return;
                }
            }
            transform.position = from + step;
            transform.Rotate(spin * dt, Space.World);
            if (Time.frameCount % 3 == 0) DebrisManager.Instance.EmitDust(transform.position, size.magnitude * 0.25f, 1);
            if (flightTime > 6f || transform.position.y < -20f) Destroy(gameObject);
        }

        private void Impact(Collider c, Vector3 point)
        {
            phase = Phase.Done;
            var dm = DebrisManager.Instance;
            bool robot = c && c.gameObject.layer == CombatLayers.Player;
            if (robot)
            {
                var h = c.GetComponentInParent<Health>();
                h.ApplyDamage(damage, point);
                var pc = h.GetComponent<CowMeat.Player.PlayerRobotController>();
                if (pc && knockback > 0f)
                {
                    var dir = new Vector3(velocity.x, 0f, velocity.z);
                    dir = dir.sqrMagnitude > 1e-3f ? dir.normalized : Vector3.forward;
                    pc.ApplyKnockback(dir * knockback + Vector3.up * 8f, stun);
                    if (owner) owner.NotifyRobotKnockback();
                }
                CombatFX.Hit(point, new Color(1f, 0.55f, 0.3f), 2f, CombatFX.Sfx.Heavy);
                CombatFX.HitStop(0.06f);
            }
            else if (buildingDamage > 0f)
            {
                // City or street: one blast at the impact (each building / piece once).
                DestructionUtility.Explode(point, buildingRadius, buildingDamage, 10f, CombatLayers.WorldMask);
            }
            dm.EmitCloud(point + Vector3.up * 2f, size.magnitude * 0.4f, 4, 6f);
            dm.EmitDust(point, size.magnitude * 0.5f, 10);
            dm.EmitChunks(new Bounds(point, size), Vector3.up * 8f + velocity * 0.1f, 10f, 10);
            dm.EmitChips(point, size * 0.5f, 12);
            CombatFX.Play(CombatFX.Sfx.Crumble, point, 1f, Random.Range(0.85f, 1f));
            CombatFX.Play(CombatFX.Sfx.Crash, point, 0.7f, Random.Range(0.9f, 1.05f));
            KaijuShockwave.ShakeAt(point, 1.4f, 0.3f);
            Destroy(gameObject);
        }
    }
}
