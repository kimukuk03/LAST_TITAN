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
        [Tooltip("Revision11 large chunk: held under the hand (grip on its top), big red / white warning marker, bigger impact.")]
        public bool large;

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
        public static KaijuThrownDebris FromRubble(Vector3 searchCenter, float searchRadius, float minSize, float maxSize) =>
            FromRubble(searchCenter, searchRadius, minSize, maxSize, float.MaxValue);

        /// <summary>As above; a copy larger than <paramref name="maxCarry"/> (largest side, m) is scaled down to it.</summary>
        public static KaijuThrownDebris FromRubble(Vector3 searchCenter, float searchRadius, float minSize, float maxSize, float maxCarry)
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
            float biggest = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            float k = biggest > maxCarry ? maxCarry / biggest : 1f; // too big to hold: the copy is scaled about its centre
            if (k < 1f) go.transform.localScale = Vector3.one * k;
            d.size = bounds.size * k;
            d.radius = Mathf.Clamp(bounds.extents.magnitude * k * 0.6f, 3f, 8f);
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

        private static Material steelMat;

        /// <summary>
        /// Revision11 spare chunk when no big rubble lies around: a broken slab of floor / wall (several concrete blocks
        /// fused at odd angles) with steel beams and rebar sticking out of the torn edges, torn up out of the street.
        /// <paramref name="edge"/> = its overall size (m).
        /// </summary>
        public static KaijuThrownDebris LargeFallback(Vector3 ground, float edge)
        {
            if (!fallbackMat)
            {
                fallbackMat = new Material(Shader.Find("Standard")) { name = "ThrownConcrete", color = new Color(0.55f, 0.53f, 0.5f) };
                fallbackMat.SetFloat("_Glossiness", 0.1f);
            }
            if (!steelMat)
            {
                steelMat = new Material(Shader.Find("Standard")) { name = "ThrownSteel", color = new Color(0.32f, 0.27f, 0.24f) };
                steelMat.SetFloat("_Metallic", 0.75f);
                steelMat.SetFloat("_Glossiness", 0.35f);
            }
            var go = new GameObject("ThrownLargeChunk");
            var rnd = new System.Random(Random.Range(0, 1 << 20));
            float R(float a, float b) => a + (float)rnd.NextDouble() * (b - a);
            void Block(Vector3 pos, Vector3 scale, Vector3 euler, Material m)
            {
                var b = GameObject.CreatePrimitive(PrimitiveType.Cube);
                b.name = m == steelMat ? "Steel" : "Concrete";
                Object.Destroy(b.GetComponent<Collider>());
                b.GetComponent<Renderer>().sharedMaterial = m;
                b.transform.SetParent(go.transform, false);
                b.transform.localPosition = pos;
                b.transform.localRotation = Quaternion.Euler(euler);
                b.transform.localScale = scale;
            }
            // main slab + broken blocks fused on it (irregular silhouette)
            Block(Vector3.zero, new Vector3(edge, edge * 0.42f, edge * 0.82f), new Vector3(R(-4f, 4f), 0f, R(-4f, 4f)), fallbackMat);
            Block(new Vector3(edge * 0.28f, edge * 0.24f, edge * 0.1f), new Vector3(edge * 0.55f, edge * 0.34f, edge * 0.6f), new Vector3(R(-14f, 14f), R(-20f, 20f), R(8f, 20f)), fallbackMat);
            Block(new Vector3(-edge * 0.32f, -edge * 0.12f, -edge * 0.18f), new Vector3(edge * 0.5f, edge * 0.36f, edge * 0.55f), new Vector3(R(-18f, 18f), R(-30f, 30f), R(-16f, -6f)), fallbackMat);
            Block(new Vector3(edge * 0.05f, -edge * 0.2f, edge * 0.3f), new Vector3(edge * 0.4f, edge * 0.28f, edge * 0.36f), new Vector3(R(-25f, 25f), R(0f, 90f), R(-10f, 10f)), fallbackMat);
            // I-beams (flange + web) and rebar out of the torn edges
            for (int i = 0; i < 3; i++)
            {
                float side = i == 1 ? -1f : 1f;
                var at = new Vector3(side * edge * R(0.25f, 0.45f), R(-0.05f, 0.15f) * edge, R(-0.3f, 0.3f) * edge);
                var eul = new Vector3(R(-20f, 20f), R(0f, 180f), R(-25f, 25f));
                float len = edge * R(0.9f, 1.35f);
                Block(at, new Vector3(edge * 0.09f, edge * 0.02f, len), eul, steelMat);
                Block(at, new Vector3(edge * 0.02f, edge * 0.09f, len), eul, steelMat);
            }
            for (int i = 0; i < 7; i++)
            {
                var at = new Vector3(R(-0.5f, 0.5f) * edge, R(-0.1f, 0.2f) * edge, R(-0.45f, 0.45f) * edge);
                Block(at, new Vector3(edge * 0.012f, edge * 0.012f, edge * R(0.5f, 0.9f)), new Vector3(R(-60f, 60f), R(0f, 360f), R(-60f, 60f)), steelMat);
            }
            var s = new Vector3(edge * 1.1f, edge * 0.7f, edge);
            go.transform.SetPositionAndRotation(ground + Vector3.up * s.y * 0.5f, Quaternion.Euler(R(-8f, 8f), R(0f, 360f), R(-8f, 8f)));
            var dm = DebrisManager.Instance;
            dm.EmitDust(ground + Vector3.up, s.x, 16);
            dm.EmitChips(ground, s * 0.5f, 20);
            dm.EmitCloud(ground + Vector3.up * 2f, s.x * 0.6f, 5, 8f);
            var d = go.AddComponent<KaijuThrownDebris>();
            d.size = s;
            d.radius = Mathf.Clamp(s.magnitude * 0.3f, 6f, 14f);
            d.large = true;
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
            if (KaijuAttackFX.Enhanced)
            {
                // launch: dust puff off the hand, then a dusty streak with a hot core behind the slab
                float s0 = size.magnitude;
                DebrisManager.Instance.EmitCloud(transform.position, s0 * 0.6f, 6, 10f);
                KaijuAttackFX.Burst(transform.position, new Color(1f, 0.7f, 0.4f), s0 * 2f, 0.18f);
                var tr = KaijuAttackFX.Trail(transform, "Streak", Vector3.zero, s0 * 0.7f, 0.45f, new Color(1f, 0.85f, 0.6f), new Color(0.6f, 0.5f, 0.4f));
                KaijuAttackFX.SetEmitting(tr, true);
                if (tr) tr.transform.SetParent(null, true); // keeps the streak while the slab spins
                streak = tr;
            }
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
                    if (large && owner) handPos = hand.position + Vector3.down * (size.y * 0.32f) + owner.transform.forward * (size.z * 0.2f);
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
            if (streak) streak.transform.position = transform.position;
            if (Time.frameCount % 3 == 0) DebrisManager.Instance.EmitDust(transform.position, size.magnitude * 0.25f, 1);
            if (flightTime > 6f || transform.position.y < -20f) Destroy(gameObject);
        }

        private TrailRenderer streak;

        /// <summary>
        /// Revision09 warning marker: from the moment the kaiju picks the slab up until it lands, a red warning triangle
        /// rides just above the real slab (screen-space, sized by distance). Off screen: a smaller one at the screen edge,
        /// kept inside the centre area so it never sits on the hit-direction HUD at the very edges.
        /// </summary>
        private void OnGUI()
        {
            if (phase != Phase.Hold && phase != Phase.Flight) return;
            var k = KaijuController.Instance;
            if (!k || !k.r9Combat || CombatGameManager.BattleOver) return;
            var cam = Camera.main;
            if (!cam) return;
            if (large) { DrawLargeMarker(cam); return; }
            var world = transform.position + Vector3.up * (size.y * 0.6f + 4f);
            var sp = cam.WorldToScreenPoint(world);
            float dist = Vector3.Distance(cam.transform.position, world);
            float scale = Screen.height / 1080f;
            float px = Mathf.Clamp(2600f / Mathf.Max(1f, dist), 46f, 90f) * scale;
            bool behind = sp.z < 0f;
            var p = new Vector2(sp.x, Screen.height - sp.y);
            if (behind) p = new Vector2(Screen.width - p.x, Screen.height - p.y);
            var inner = new Rect(Screen.width * 0.12f, Screen.height * 0.12f, Screen.width * 0.76f, Screen.height * 0.76f);
            bool off = behind || p.x < 0f || p.x > Screen.width || p.y < 0f || p.y > Screen.height;
            if (off)
            {
                // direction from the screen centre, clamped to the inner rect
                var c = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                var d = p - c;
                if (d.sqrMagnitude < 1f) d = Vector2.down;
                float tx = d.x != 0f ? (inner.width * 0.5f) / Mathf.Abs(d.x) : float.MaxValue;
                float ty = d.y != 0f ? (inner.height * 0.5f) / Mathf.Abs(d.y) : float.MaxValue;
                p = c + d * Mathf.Min(tx, ty);
                px *= 0.6f;
            }
            float pulse = phase == Phase.Flight ? 1f + 0.12f * Mathf.Sin(Time.unscaledTime * 18f) : 1f;
            px *= pulse;
            var old = GUI.color;
            GUI.color = off ? new Color(1f, 1f, 1f, 0.85f) : Color.white;
            GUI.DrawTexture(new Rect(p.x - px * 0.5f, p.y - px * 0.5f, px, px), KaijuAttackFX.WarningIcon);
            GUI.color = old;
        }

        /// <summary>
        /// Revision11 marker (Revision15: HUD-style translucent triangle, amber '!', no white field) right above the chunk, following it in
        /// the hand and in flight. Its size comes from the chunk's projected size, clamped (never tiny far away, never
        /// covering the fighters up close). Off screen: at the screen edge (inner band) with a red arrow toward it.
        /// Gone the moment the throw can no longer hit (impact / harmless drop).
        /// </summary>
        private void DrawLargeMarker(Camera cam)
        {
            if (damage <= 0f && phase == Phase.Flight) return; // dropped (no throw): nothing to warn about
            var world = transform.position + Vector3.up * (size.y * 0.5f + 6f);
            var sp = cam.WorldToScreenPoint(world);
            float dist = Mathf.Max(1f, Vector3.Distance(cam.transform.position, world));
            float scale = Screen.height / 1080f;
            // projected chunk size (px at 1080p) -> marker 1.1x of it, clamped 130..200
            float proj = size.magnitude / (2f * dist * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)) * 1080f;
            float px = Mathf.Clamp(proj * 1.1f, 130f, 200f) * scale;
            bool behind = sp.z < 0f;
            var p = new Vector2(sp.x, Screen.height - sp.y);
            if (behind) p = new Vector2(Screen.width - p.x, Screen.height - p.y);
            var inner = new Rect(Screen.width * 0.1f, Screen.height * 0.12f, Screen.width * 0.8f, Screen.height * 0.76f);
            bool off = behind || p.x < px * 0.3f || p.x > Screen.width - px * 0.3f || p.y < px * 0.3f || p.y > Screen.height - px * 0.3f;
            var c = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            Vector2 d = p - c;
            if (off)
            {
                if (d.sqrMagnitude < 1f) d = Vector2.down;
                float tx = d.x != 0f ? (inner.width * 0.5f) / Mathf.Abs(d.x) : float.MaxValue;
                float ty = d.y != 0f ? (inner.height * 0.5f) / Mathf.Abs(d.y) : float.MaxValue;
                p = c + d * Mathf.Min(tx, ty);
                px *= 0.7f;
            }
            float pulse = phase == Phase.Flight ? 1f + 0.1f * Mathf.Sin(Time.unscaledTime * 16f) : 1f + 0.04f * Mathf.Sin(Time.unscaledTime * 8f);
            px *= pulse;
            var old = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(p.x - px * 0.5f, p.y - px * 0.5f, px, px), KaijuAttackFX.WarningIconR11);
            if (off)
            {
                // HUD chevron just outside the triangle, pointing at the chunk
                float ang = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
                var dir = d.normalized;
                var ap = p + dir * (px * 0.72f);
                float a = px * 0.42f;
                var m = GUI.matrix;
                GUIUtility.RotateAroundPivot(ang + 90f, ap);
                GUI.DrawTexture(new Rect(ap.x - a * 0.5f, ap.y - a * 0.5f, a, a), KaijuAttackFX.WarningArrow);
                GUI.matrix = m;
            }
            GUI.color = old;
        }

        private void OnDestroy()
        {
            if (streak) { streak.emitting = false; Destroy(streak.gameObject, streak.time + 0.1f); }
        }

        private void Impact(Collider c, Vector3 point)
        {
            phase = Phase.Done;
            if (KaijuAttackFX.Enhanced)
            {
                var n = -velocity.normalized;
                if (c && c.gameObject.layer == CombatLayers.Player) KaijuAttackFX.RobotImpact(point, new Color(1f, 0.55f, 0.25f), 1.4f);
                else KaijuAttackFX.BuildingImpact(point, n, size.magnitude / 12f + 0.6f);
                KaijuAttackFX.Ring(new Vector3(point.x, 0f, point.z), 4f, 45f, 100f, new Color(0.9f, 0.8f, 0.65f, 0.9f), 3f, 1.5f, true);
            }
            var dm = DebrisManager.Instance;
            bool robot = c && c.gameObject.layer == CombatLayers.Player;
            if (robot)
            {
                var h = c.GetComponentInParent<Health>();
                h.ApplyDamage(damage, point);
                if (owner) owner.ReportContact(point);
                var pc = h.GetComponent<CowMeat.Player.PlayerRobotController>();
                if (pc && knockback > 0f)
                {
                    var dir = new Vector3(velocity.x, 0f, velocity.z);
                    dir = dir.sqrMagnitude > 1e-3f ? dir.normalized : Vector3.forward;
                    pc.ApplyKnockback(dir * knockback + Vector3.up * 8f, stun);
                    if (owner) owner.NotifyRobotKnockback();
                }
                CombatFX.Hit(point, new Color(1f, 0.55f, 0.3f), 2f, CombatFX.Sfx.Heavy);
                if (!KaijuAttackFX.Enhanced) CombatFX.HitStop(0.06f); // Revision08: no freeze on the robot's hit frame
            }
            else if (buildingDamage > 0f)
            {
                // City or street: one blast at the impact (each building / piece once).
                DestructionUtility.Explode(point, buildingRadius, buildingDamage, 10f, CombatLayers.WorldMask);
            }
            if (large)
            {
                // Revision11: a building-sized slab landing - dust wall, slabs thrown out, heavy thud
                dm.EmitCloud(point + Vector3.up * 4f, size.magnitude * 0.7f, 10, 14f);
                dm.EmitChunks(new Bounds(point, size * 1.2f), Vector3.up * 12f + velocity * 0.12f, 14f, 18);
                CombatFX.Play(CombatFX.Sfx.Heavy, point, 1f, 0.7f);
                CowMeat.Player.ThirdPersonCamera.Shake(1.6f, 0.35f);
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
