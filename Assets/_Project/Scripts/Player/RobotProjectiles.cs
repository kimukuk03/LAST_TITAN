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
    /// Look (render only, the hit test is the ray along the travelled segment): a short straight bolt along the flight
    /// direction (LineRenderer, view-aligned = axial billboard, square ends, hard-edged texture, opaque bright core) plus a
    /// small crisp camera-facing diamond at the head, so a round seen head-on from the chase camera is still a sharp
    /// bright point instead of collapsing / turning into a round blur. All heads are one ParticleSystem (SetParticles).
    /// </summary>
    public class RobotProjectiles : MonoBehaviour
    {
        private class Round
        {
            public LineRenderer line;
            public Vector3 pos, vel;
            public float traveled, range, age, damage, buildingDamage, late;
            public bool active;
            public Color color;
        }

        // 24 rounds/s x up to ~5 s of flight: enough rounds that the oldest live one is rarely recycled.
        public const int PoolSize = 160;
        public static float Gravity = 9.81f;
        // Short bolts: at 280 m/s and 12 rounds/s per arm the same-arm spacing is ~23 m, so an 11 m bolt leaves a
        // similar gap: a tight dashed line per arm, never one continuous laser.
        public static float TracerLength = 11f;
        public static float TracerWidth = 1.2f;
        // Far rounds keep a minimum on-screen width (width >= camera distance x this), capped so they never bloat.
        public static float MinScreenWidth = 0.004f;
        public static float MaxWidth = 3f;
        public static float HeadScale = 1.7f;
        private static int fxFrame, fxThisFrame;
        private static float lastKaijuFx, lastWallFlash;
        public static float MaxLifetime = 6f;

        private static RobotProjectiles instance;
        private readonly Round[] rounds = new Round[PoolSize];
        private int next;
        private Material material;
        private ParticleSystem heads;
        private ParticleSystem.Particle[] headBuf;
        private int headCount;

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
            // Plain alpha blend (Sprites/Default: colour x texture, no tint doubling) with a hard-edged texture: an opaque
            // bright core and a 1-2 texel edge. The old soft bump texture + round caps + transparent tail read as a blur.
            var shader = Shader.Find("Sprites/Default");
            material = new Material(shader) { name = "RobotRound", mainTexture = HardBarTexture() };
            BuildHeads(shader);
            for (int i = 0; i < rounds.Length; i++)
            {
                var go = new GameObject("Round" + i) { layer = 2 }; // Ignore Raycast
                go.transform.SetParent(transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.sharedMaterial = material;
                lr.positionCount = 2;
                lr.useWorldSpace = true;
                lr.numCapVertices = 0; // square ends: a bolt, not a capsule / blob
                lr.alignment = LineAlignment.View;
                lr.textureMode = LineTextureMode.Stretch;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.enabled = false;
                rounds[i] = new Round { line = lr };
            }
        }

        /// <summary>4 x 16: opaque across the middle of the width, a one-texel anti-aliased edge; constant along the length.</summary>
        private static Texture2D HardBarTexture()
        {
            var t = new Texture2D(4, 16, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "RoundBar" };
            for (int y = 0; y < 16; y++)
            {
                float a = y == 0 || y == 15 ? 0f : y == 1 || y == 14 ? 0.55f : 1f;
                // brighter white core in the middle rows, saturated edge rows (colour comes from the vertex colour)
                float core = y >= 6 && y <= 9 ? 1f : 0.82f;
                for (int x = 0; x < 4; x++) t.SetPixel(x, y, new Color(core, core, core, a));
            }
            t.Apply();
            return t;
        }

        /// <summary>16 x 16 crisp diamond (head of the round, camera-facing): hard edge, no glow halo.</summary>
        private static Texture2D DiamondTexture()
        {
            const int n = 16;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "RoundHead" };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = Mathf.Abs((x + 0.5f) / n * 2f - 1f), v = Mathf.Abs((y + 0.5f) / n * 2f - 1f);
                    float d = u + v; // diamond
                    float a = Mathf.Clamp01((0.95f - d) / 0.12f);
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            t.Apply();
            return t;
        }

        private void BuildHeads(Shader shader)
        {
            var go = new GameObject("RoundHeads") { layer = 2 };
            go.transform.SetParent(transform, false);
            heads = go.AddComponent<ParticleSystem>();
            heads.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = heads.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = PoolSize;
            main.startLifetime = 1f;
            main.startSpeed = 0f;
            var em = heads.emission;
            em.enabled = false;
            var sh = heads.shape;
            sh.enabled = false;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.sharedMaterial = new Material(shader) { name = "RobotRoundHead", mainTexture = DiamondTexture() };
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.minParticleSize = 0f;
            r.maxParticleSize = 0.5f;
            heads.Play();
            headBuf = new ParticleSystem.Particle[PoolSize];
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        /// <summary>Launches one round from <paramref name="from"/> toward <paramref name="aimPoint"/> (gravity drop compensated).</summary>
        public static void Fire(Vector3 from, Vector3 aimPoint, Vector3 fallbackDir, float speed, float damage, float buildingDamage, float range, Color color,
                                float late = 0f)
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
            r.late = Mathf.Clamp(late, 0f, 0.1f); // first step covers the time it is overdue (frame-rate independent spacing)
            r.line.enabled = true;
            r.line.SetPosition(0, from);
            r.line.SetPosition(1, from);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            headCount = 0;
            for (int i = 0; i < rounds.Length; i++)
            {
                var r = rounds[i];
                if (!r.active) continue;
                float step = dt + r.late;
                r.late = 0f;
                r.age += step;
                var start = r.pos;
                var end = start + r.vel * step + Vector3.down * (0.5f * Gravity * step * step);
                r.vel += Vector3.down * Gravity * step;
                var seg = end - start;
                float len = seg.magnitude;

                // Segment test: everything between the last and the new position (no tunnelling, first hit stops it).
                if (len > 1e-4f && CastRound(start, seg / len, len, out var hit))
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
            if (heads) heads.SetParticles(headBuf, headCount);
        }

        private void Draw(Round r, Vector3 head)
        {
            var back = r.vel.sqrMagnitude > 1e-4f ? r.vel.normalized : Vector3.forward;
            float tail = Mathf.Min(TracerLength, r.traveled + 0.5f);
            r.line.SetPosition(0, head - back * tail);
            r.line.SetPosition(1, head);
            // Constant-width bolt (tail only slightly thinner), opaque and bright almost to its end; only the last bit of
            // the tail fades. Minimum on-screen width at range, capped so it never bloats into a blob.
            float w = TracerWidth;
            var cam = Camera.main;
            if (cam) w = Mathf.Clamp(Vector3.Distance(cam.transform.position, head) * MinScreenWidth, TracerWidth, MaxWidth);
            r.line.startWidth = w * 0.6f;
            r.line.endWidth = w;
            var c = r.color;
            r.line.startColor = new Color(c.r, c.g * 0.75f, c.b * 0.5f, 0.15f);
            r.line.endColor = new Color(1f, Mathf.Lerp(c.g, 1f, 0.55f), Mathf.Lerp(c.b, 1f, 0.35f), 1f); // hot yellow-white head

            if (headCount < headBuf.Length)
            {
                headBuf[headCount++] = new ParticleSystem.Particle
                {
                    position = head, startSize = w * HeadScale, startColor = new Color(1f, 0.95f, 0.7f, 1f),
                    remainingLifetime = 1f, startLifetime = 1f, rotation = 0f,
                };
            }
        }

        /// <summary>
        /// Nearest hit along the segment: solid world / kaiju colliders, or a kaiju weak-point trigger (Kaiju layer
        /// only, so other trigger volumes in the city are still ignored).
        /// </summary>
        private static bool CastRound(Vector3 from, Vector3 dir, float len, out RaycastHit hit)
        {
            bool solid = Physics.Raycast(from, dir, out hit, len, CombatLayers.PlayerAttackMask, QueryTriggerInteraction.Ignore);
            if (Physics.Raycast(from, dir, out var part, solid ? hit.distance : len, CombatLayers.KaijuMask, QueryTriggerInteraction.Collide)
                && (!solid || part.distance < hit.distance))
            {
                hit = part;
                return true;
            }
            return solid;
        }

        private static void Deactivate(Round r)
        {
            r.active = false;
            r.line.enabled = false;
        }

        /// <summary>Kaiju hit: bright flash + small burst + punch sound (CombatFX pools; nothing is instantiated).</summary>
        private static void KaijuHitFx(RaycastHit hit, Color c)
        {
            // Every round sparks; a full hit flash + sound at most ~14 times a second (24 rounds/s would flood lights).
            if (Time.time - lastKaijuFx > 0.07f)
            {
                lastKaijuFx = Time.time;
                CombatFX.Hit(hit.point, Color.Lerp(c, Color.white, 0.3f), 0.4f, CombatFX.Sfx.Punch);
            }
            CombatFX.Sparks(hit.point + hit.normal, c, 5, 30f);
        }

        /// <summary>Impact particles budget: at most 8 impacts per frame emit debris FX (damage is never skipped).</summary>
        private static bool FxBudget()
        {
            if (fxFrame != Time.frameCount) { fxFrame = Time.frameCount; fxThisFrame = 0; }
            return fxThisFrame++ < 8;
        }

        private static void OnHit(Round r, RaycastHit hit)
        {
            var target = hit.collider.GetComponentInParent<IDamageable>();
            if (target is Health h)
            {
                if (h.IsHostileTo(Team.Player))
                {
                    h.ApplyDamage(r.damage, hit.point);
                    CombatGameManager.ReportHit(false, false, false);
                    if (PlayerRobotController.Instance) PlayerRobotController.Instance.GainUltimate(r.damage);
                    KaijuHitFx(hit, r.color);
                }
                return;
            }
            if (target != null && hit.collider.gameObject.layer == CombatLayers.Kaiju)
            {
                target.ApplyDamage(r.damage, hit.point);
                var kp = target as CowMeat.Kaiju.KaijuPart;
                CombatGameManager.ReportHit(false, kp && kp.part != CowMeat.Kaiju.KaijuWeakPoints.Part.Body, false);
                if (PlayerRobotController.Instance) PlayerRobotController.Instance.GainUltimate(r.damage);
                KaijuHitFx(hit, r.color);
                return;
            }

            var dm = DebrisManager.Instance;
            if (target != null) // building section / destructible piece: small local damage
            {
                // Small local blast at the impact: the section there / pieces within 3 m (focused fire breaks a wall piece).
                if (r.buildingDamage > 0f)
                    using (CowMeat.City.Building.Local(3f)) // section buildings: damage accumulates where the rounds land
                        DestructionUtility.Explode(hit.point, 3f, r.buildingDamage, 4f, CombatLayers.WorldMask, null, false, -hit.normal * 6f);
                if (!FxBudget()) return;
                if (Time.time - lastWallFlash > 0.1f)
                {
                    lastWallFlash = Time.time;
                    CombatFX.Flash(hit.point + hit.normal, new Color(1f, 0.8f, 0.5f), 2.5f, 14f, 0.04f);
                }
                CombatFX.Sparks(hit.point, new Color(1f, 0.75f, 0.4f), 3, 18f);
                dm.EmitChips(hit.point, Vector3.one * 1.5f, 4);
                if (Random.value < 0.5f) dm.EmitDust(hit.point + hit.normal * 1.5f, 2f, 2);
            }
            else // ground / static world
            {
                dm.EmitDust(hit.point + hit.normal, 1.2f, 2);
                dm.EmitChips(hit.point, Vector3.one, 2);
            }
        }
    }
}
