using System.Collections.Generic;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// Expanding ground ring (Ground Slam / Roar visuals). Damage is NOT applied to the whole area at once: the robot is
    /// hit only when the ring's band (swept this frame, so no tunnelling) crosses it AND its feet are lower than
    /// <see cref="Settings.hitHeight"/> above the ring (a jump or hover clears it). Dash i-frames also let it pass.
    /// Buildings close to the centre take light structural damage where the ring passes (each building / piece once).
    /// Runs on its own object, so a kaiju stagger or death does not freeze it mid-way.
    /// </summary>
    public class KaijuShockwave : MonoBehaviour
    {
        public struct Settings
        {
            public float startRadius, maxRadius, speed, width, hitHeight;
            public float damage, stun, push;          // 0 damage = visual only
            public float buildingDamage, buildingRange;
            public Color color;
            public float lineWidth, lineHeight;
            public bool dust;
            /// <summary>Revision08: extra additive glow line this many times wider (0 = none).</summary>
            public float glow;
        }

        private Settings s;
        private KaijuController owner;
        private Vector3 center;
        private float radius, prevRadius, nextCity, nextDust;
        private bool playerDone;
        private LineRenderer line, glowLine;
        private readonly HashSet<CowMeat.City.IDamageable> cityHits = new HashSet<CowMeat.City.IDamageable>();
        private const int Segments = 72;
        private static Material lineMat;

        public static KaijuShockwave Spawn(KaijuController owner, Vector3 center, Settings settings)
        {
            var go = new GameObject("KaijuShockwave");
            var w = go.AddComponent<KaijuShockwave>();
            w.owner = owner;
            w.center = center;
            w.s = settings;
            w.radius = w.prevRadius = settings.startRadius;
            w.BuildLine();
            return w;
        }

        private void BuildLine()
        {
            if (!lineMat) lineMat = new Material(Shader.Find("Sprites/Default")) { name = "ShockwaveLine" };
            line = gameObject.AddComponent<LineRenderer>();
            line.sharedMaterial = lineMat;
            line.loop = true;
            line.useWorldSpace = true;
            line.positionCount = Segments;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.numCornerVertices = 2;
            if (s.glow > 0f)
            {
                var g = new GameObject("Glow");
                g.transform.SetParent(transform, false);
                glowLine = g.AddComponent<LineRenderer>();
                glowLine.sharedMaterial = KaijuAttackFX.Additive;
                glowLine.loop = true;
                glowLine.useWorldSpace = true;
                glowLine.positionCount = Segments;
                glowLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                glowLine.receiveShadows = false;
            }
            UpdateLine(0f);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            prevRadius = radius;
            radius += s.speed * dt;
            float life = Mathf.Clamp01((radius - s.startRadius) / Mathf.Max(1f, s.maxRadius - s.startRadius));
            UpdateLine(life);

            if (s.damage > 0f && !playerDone) TryHitPlayer();
            if (s.buildingDamage > 0f && radius <= s.buildingRange && Time.time >= nextCity) { nextCity = Time.time + 0.08f; DamageCity(); }
            if (s.dust && Time.time >= nextDust && life < 0.85f) { nextDust = Time.time + 0.07f; Dust(); }

            if (radius >= s.maxRadius) Destroy(gameObject);
        }

        private void UpdateLine(float life)
        {
            var c = s.color;
            c.a *= 1f - life * life;
            line.startColor = line.endColor = c;
            line.widthMultiplier = Mathf.Lerp(s.lineWidth, s.lineWidth * 0.35f, life);
            for (int i = 0; i < Segments; i++)
            {
                float a = i * Mathf.PI * 2f / Segments;
                line.SetPosition(i, center + new Vector3(Mathf.Cos(a) * radius, s.lineHeight, Mathf.Sin(a) * radius));
            }
            if (glowLine)
            {
                // bright additive halo around the ring (readable over the city at any distance)
                var g = Color.Lerp(s.color, Color.white, 0.25f) * (1f - life);
                g.a = 1f - life;
                glowLine.startColor = glowLine.endColor = g;
                glowLine.widthMultiplier = line.widthMultiplier * s.glow;
                for (int i = 0; i < Segments; i++) glowLine.SetPosition(i, line.GetPosition(i));
            }
        }

        private void TryHitPlayer()
        {
            var target = owner ? owner.Target : Health.Find(Team.Player);
            if (!target || target.IsDead || target.Invulnerable) return; // i-frames: the ring passes through
            var p = target.transform.position;
            var cc = target.GetComponent<CharacterController>();
            float rr = cc ? cc.radius : 7f;
            float d = new Vector2(p.x - center.x, p.z - center.z).magnitude;
            float half = s.width * 0.5f;
            // Band swept this frame [prevRadius - half, radius + half] overlaps the robot's footprint?
            if (d + rr < prevRadius - half || d - rr > radius + half) return;
            if (p.y - center.y > s.hitHeight) return; // jumped / hovering over the ring

            playerDone = true;
            var outDir = new Vector3(p.x - center.x, 0f, p.z - center.z);
            outDir = outDir.sqrMagnitude > 1e-3f ? outDir.normalized : Vector3.forward;
            var point = p + Vector3.up * 3f;
            target.ApplyDamage(s.damage, point);
            if (owner) owner.ReportContact(point);
            CombatFX.Hit(point, new Color(1f, 0.6f, 0.25f), 1.4f, CombatFX.Sfx.Heavy);
            var robot = target.GetComponent<CowMeat.Player.PlayerRobotController>();
            if (robot && s.stun > 0f)
            {
                robot.ApplyKnockback(outDir * s.push + Vector3.up * 4f, s.stun);
                if (owner) owner.NotifyRobotKnockback();
            }
        }

        private void DamageCity()
        {
            int n = Mathf.Clamp(Mathf.RoundToInt(radius / 6f), 8, 24);
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.PI * 2f / n;
                var p = center + new Vector3(Mathf.Cos(a) * radius, 4f, Mathf.Sin(a) * radius);
                DestructionUtility.Explode(p, 7f, s.buildingDamage, 6f, CombatLayers.WorldMask, cityHits);
            }
        }

        private void Dust()
        {
            var dm = DebrisManager.Instance;
            int n = Mathf.Clamp(Mathf.RoundToInt(radius / 8f), 6, 16);
            float off = Random.value * Mathf.PI * 2f;
            for (int i = 0; i < n; i++)
            {
                float a = off + i * Mathf.PI * 2f / n;
                dm.EmitDust(center + new Vector3(Mathf.Cos(a) * radius, 1.5f, Mathf.Sin(a) * radius), 4f, 1);
            }
        }

        /// <summary>Camera shake scaled by the camera's distance to a point (same falloff as the city destruction shake).</summary>
        public static void ShakeAt(Vector3 p, float amplitude, float duration)
        {
            var cam = Camera.main;
            float d = cam ? Vector3.Distance(cam.transform.position, p) : 0f;
            float k = Mathf.Clamp01(1f - d / 450f);
            if (k > 0.05f) CowMeat.Player.ThirdPersonCamera.Shake(amplitude * k, duration);
        }
    }
}
