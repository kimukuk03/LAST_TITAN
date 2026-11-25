using CowMeat.City;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Pooled machine-gun rounds: visible tracer rounds that fly (speed + slight gravity drop) and are tested against the
    /// world every frame along the segment they travelled (no tunnelling, stopped by the first thing they hit).
    /// Never hits the player (CombatLayers.PlayerAttackMask). Fixed pool: the oldest live round is recycled.
    /// </summary>
    public class RobotProjectiles : MonoBehaviour
    {
        private class Round
        {
            public LineRenderer line;
            public Vector3 pos, vel;
            public float traveled, range, age, damage, buildingDamage;
            public bool active;
            public Color color;
        }

        public const int PoolSize = 48;
        public static float Gravity = 9.81f;
        public static float TracerLength = 16f;
        public static float TracerWidth = 1.1f;
        public static float MaxLifetime = 6f;

        private static RobotProjectiles instance;
        private readonly Round[] rounds = new Round[PoolSize];
        private int next;
        private Material material;

        private static RobotProjectiles Instance
        {
            get
            {
                if (instance) return instance;
                instance = new GameObject("RobotProjectiles").AddComponent<RobotProjectiles>();
                return instance;
            }
        }

        private void Awake()
        {
            instance = this;
            var shader = Shader.Find("Legacy Shaders/Particles/Additive");
            if (!shader) shader = Shader.Find("Sprites/Default");
            material = new Material(shader) { name = "RobotRound" };
            material.mainTexture = DebrisManager.CreateSoftTexture(32);
            if (material.HasProperty("_TintColor")) material.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
            for (int i = 0; i < rounds.Length; i++)
            {
                var go = new GameObject("Round" + i) { layer = 2 }; // Ignore Raycast
                go.transform.SetParent(transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.sharedMaterial = material;
                lr.positionCount = 2;
                lr.useWorldSpace = true;
                lr.numCapVertices = 2;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.enabled = false;
                rounds[i] = new Round { line = lr };
            }
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        /// <summary>Launches one round from <paramref name="from"/> toward <paramref name="aimPoint"/> (gravity drop compensated).</summary>
        public static void Fire(Vector3 from, Vector3 aimPoint, Vector3 fallbackDir, float speed, float damage, float buildingDamage, float range, Color color)
        {
            var dir = aimPoint - from;
            float dist = dir.magnitude;
            if (dist < 1f) dir = fallbackDir;
            else
            {
                // Aim slightly high so the round drops onto the aim point.
                float t = dist / Mathf.Max(1f, speed);
                dir = aimPoint + Vector3.up * (0.5f * Gravity * t * t) - from;
            }
            dir.Normalize();

            var inst = Instance;
            var r = inst.rounds[inst.next];
            inst.next = (inst.next + 1) % inst.rounds.Length; // recycles the oldest when all are flying
            r.active = true;
            r.pos = from;
            r.vel = dir * speed;
            r.traveled = 0f;
            r.age = 0f;
            r.range = range;
            r.damage = damage;
            r.buildingDamage = buildingDamage;
            r.color = color;
            r.line.enabled = true;
            r.line.SetPosition(0, from);
            r.line.SetPosition(1, from);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            for (int i = 0; i < rounds.Length; i++)
            {
                var r = rounds[i];
                if (!r.active) continue;
                r.age += dt;
                var start = r.pos;
                var end = start + r.vel * dt + Vector3.down * (0.5f * Gravity * dt * dt);
                r.vel += Vector3.down * Gravity * dt;
                var seg = end - start;
                float len = seg.magnitude;

                // Segment test: everything between the last and the new position (no tunnelling, first hit stops it).
                if (len > 1e-4f && Physics.Raycast(start, seg / len, out var hit, len, CombatLayers.PlayerAttackMask, QueryTriggerInteraction.Ignore))
                {
                    Draw(r, hit.point);
                    OnHit(r, hit);
                    Deactivate(r);
                    continue;
                }

                r.pos = end;
                r.traveled += len;
                if (r.traveled >= r.range || r.age >= MaxLifetime) { Deactivate(r); continue; }
                Draw(r, end);
            }
        }

        private static void Draw(Round r, Vector3 head)
        {
            var back = r.vel.sqrMagnitude > 1e-4f ? r.vel.normalized : Vector3.forward;
            float tail = Mathf.Min(TracerLength, r.traveled + 0.5f);
            r.line.SetPosition(0, head - back * tail);
            r.line.SetPosition(1, head);
            r.line.startWidth = TracerWidth * 0.35f;
            r.line.endWidth = TracerWidth;
            var c = r.color;
            r.line.startColor = new Color(c.r, c.g, c.b, 0.15f);
            r.line.endColor = Color.Lerp(c, Color.white, 0.6f);
        }

        private static void Deactivate(Round r)
        {
            r.active = false;
            r.line.enabled = false;
        }

        private static void OnHit(Round r, RaycastHit hit)
        {
            var target = hit.collider.GetComponentInParent<IDamageable>();
            if (target is Health h)
            {
                if (h.IsHostileTo(Team.Player))
                {
                    h.ApplyDamage(r.damage, hit.point);
                    CombatFX.Sparks(hit.point, r.color, 7, 20f);
                }
                return;
            }
            if (target != null && hit.collider.gameObject.layer == CombatLayers.Kaiju)
            {
                target.ApplyDamage(r.damage, hit.point);
                CombatFX.Sparks(hit.point, r.color, 7, 20f);
                return;
            }

            var dm = DebrisManager.Instance;
            if (target != null) // building section / destructible piece: small local damage
            {
                if (r.buildingDamage > 0f) DestructionUtility.Explode(hit.point, 3f, r.buildingDamage, 4f, CombatLayers.WorldMask);
                CombatFX.Sparks(hit.point, new Color(1f, 0.7f, 0.35f), 4, 14f);
                dm.EmitChips(hit.point, Vector3.one * 1.2f, 4);
                dm.EmitDust(hit.point + hit.normal * 1.5f, 1.5f, 2);
            }
            else // ground / static world
            {
                dm.EmitDust(hit.point + hit.normal, 1.2f, 2);
                dm.EmitChips(hit.point, Vector3.one, 2);
            }
        }
    }
}
