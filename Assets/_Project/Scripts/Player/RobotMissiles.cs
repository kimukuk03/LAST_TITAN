using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Pooled homing missiles (robot skill F). Each missile is a real projectile: launched up / out from the shoulder,
    /// then it turns toward the kaiju's body at a limited rate (smooth arc, no snapping) while accelerating. It is swept
    /// with a sphere cast every frame against the world + kaiju (never the robot), explodes on the first hit:
    /// kaiju -> damage once; city -> one radial blast at the impact. Smoke trail + flame; fixed pool, max lifetime.
    /// </summary>
    public class RobotMissiles : MonoBehaviour
    {
        private class Missile
        {
            public GameObject go;
            public Transform body;
            public TrailRenderer trail;
            public Light light;
            public Transform flame;
            public Vector3 pos, dir;
            public float speed, maxSpeed, turnRate, age, life, damage, buildingDamage, delay;
            public Transform target;
            public Vector3 aim;
            public Collider[] targetColliders;
            public Collider[] partColliders; // weak point chosen by the missile aim (null = whole body)
            public bool active;
        }

        public const int PoolSize = 28; // a 12-missile salvo (+ one still flying) without recycling live missiles
        private const float FuseRadius = 4f;
        private const float Radius = 1.4f;
        private const float BlastRadius = 9f;
        private static RobotMissiles instance;
        private readonly Missile[] pool = new Missile[PoolSize];
        private int next;
        private static readonly RaycastHit[] Hits = new RaycastHit[16];

        private static RobotMissiles Instance
        {
            get
            {
                if (instance) return instance;
                instance = new GameObject("RobotMissiles").AddComponent<RobotMissiles>();
                return instance;
            }
        }

        private void Awake()
        {
            instance = this;
            var bodyMat = new Material(Shader.Find("Standard")) { name = "Missile", color = new Color(0.75f, 0.77f, 0.8f) };
            var flameMat = new Material(Shader.Find("Sprites/Default")) { name = "MissileFlame", color = new Color(1f, 0.7f, 0.3f) };
            var smokeMat = new Material(Shader.Find("Sprites/Default")) { name = "MissileSmoke" };
            for (int i = 0; i < pool.Length; i++)
            {
                var go = new GameObject("Missile" + i) { layer = 2 };
                go.transform.SetParent(transform, false);
                var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                Destroy(body.GetComponent<Collider>());
                body.layer = 2;
                body.transform.SetParent(go.transform, false);
                body.transform.localRotation = Quaternion.Euler(90f, 0f, 0f); // capsule axis (Y) along the flight (Z)
                body.transform.localScale = new Vector3(1.3f, 2.2f, 1.3f);
                body.GetComponent<Renderer>().sharedMaterial = bodyMat;
                var flame = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(flame.GetComponent<Collider>());
                flame.layer = 2;
                flame.transform.SetParent(go.transform, false);
                flame.transform.localPosition = new Vector3(0f, 0f, -2.6f);
                flame.transform.localScale = new Vector3(1.4f, 1.4f, 2.6f);
                var fr = flame.GetComponent<Renderer>();
                fr.sharedMaterial = flameMat;
                fr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

                var trail = go.AddComponent<TrailRenderer>();
                trail.sharedMaterial = smokeMat;
                trail.time = 1.1f;
                trail.minVertexDistance = 1.5f;
                trail.widthCurve = new AnimationCurve(new Keyframe(0f, 1.6f), new Keyframe(1f, 5f));
                var g = new Gradient();
                g.SetKeys(new[] { new GradientColorKey(new Color(1f, 0.8f, 0.5f), 0f), new GradientColorKey(new Color(0.55f, 0.55f, 0.55f), 0.15f),
                                  new GradientColorKey(new Color(0.45f, 0.45f, 0.45f), 1f) },
                          new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0.45f, 0.3f), new GradientAlphaKey(0f, 1f) });
                trail.colorGradient = g;
                trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                trail.emitting = false;

                var light = new GameObject("Light").AddComponent<Light>();
                light.transform.SetParent(go.transform, false);
                light.transform.localPosition = new Vector3(0f, 0f, -3f);
                light.type = LightType.Point;
                light.range = 18f;
                light.intensity = 2.5f;
                light.color = new Color(1f, 0.65f, 0.3f);
                light.shadows = LightShadows.None;

                go.SetActive(false);
                pool[i] = new Missile { go = go, body = go.transform, trail = trail, light = light, flame = flame.transform };
            }
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        // ---- white launch smoke (missile pods): one pooled world-space particle system
        private ParticleSystem smoke;

        /// <summary>White smoke puffs at <paramref name="pos"/> (pre-launch venting, launch cloud).</summary>
        public static void Smoke(Vector3 pos, int count, float size, Vector3 drift)
        {
            var ps = Instance.SmokeSystem();
            var ep = new ParticleSystem.EmitParams();
            for (int i = 0; i < count; i++)
            {
                ep.position = pos + Random.insideUnitSphere * size * 0.4f;
                ep.velocity = drift + Random.insideUnitSphere * size * 0.6f + Vector3.up * Random.Range(1f, 3f);
                ep.startSize = size * Random.Range(0.7f, 1.3f);
                ep.startLifetime = Random.Range(1.2f, 2.2f);
                ep.startColor = new Color(0.95f, 0.95f, 0.95f, Random.Range(0.45f, 0.75f));
                ep.rotation = Random.Range(0f, 360f);
                ps.Emit(ep, 1);
            }
        }

        private ParticleSystem SmokeSystem()
        {
            if (smoke) return smoke;
            var go = new GameObject("MissileSmoke");
            go.transform.SetParent(transform, false);
            smoke = go.AddComponent<ParticleSystem>();
            smoke.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = smoke.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.playOnAwake = false;
            main.maxParticles = 1500; // R21b: 600 filled up under cannon + boost smoke and silently dropped new puffs
            main.loop = false;
            var em = smoke.emission;
            em.enabled = false;
            var shape = smoke.shape;
            shape.enabled = false;
            var size = smoke.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.5f), new Keyframe(1f, 2.2f)));
            var col = smoke.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(0.85f, 0.85f, 0.85f), 1f) },
                      new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.6f, 0.3f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var vel = smoke.limitVelocityOverLifetime;
            vel.enabled = true;
            vel.dampen = 0.15f;
            vel.limit = 2f;
            var r = go.GetComponent<ParticleSystemRenderer>();
            var mat = new Material(Shader.Find("Legacy Shaders/Particles/Alpha Blended") ?? Shader.Find("Sprites/Default")) { name = "MissileSmokePuff" };
            mat.mainTexture = SoftDisc();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            smoke.Play();
            return smoke;
        }

        // ---- Revision21b launch burst: its own two pooled systems (fire: additive, smoke: alpha), so the launch effect is
        // never starved by the shared smoke pool (cannon shots / boosters / damage smoke) and reads at combat-camera distance.
        private ParticleSystem launchFire, launchSmoke;

        /// <summary>
        /// Ejection effect for one missile leaving its pod: a white-hot core flash, flame tongues blown back out of the
        /// nozzle, and a short, dense puff of smoke kicked back along the rack (fades in ~0.6-1 s so a 12-round stream does
        /// not curtain the screen). <paramref name="strength"/> scales it (1 = one stream missile).
        /// </summary>
        public static void LaunchBurst(Vector3 pos, Vector3 dir, float strength = 1f)
        {
            var self = Instance;
            self.EnsureLaunchSystems();
            dir = dir.sqrMagnitude > 1e-4f ? dir.normalized : Vector3.up;
            var ep = new ParticleSystem.EmitParams();
            // core flash at the pod mouth
            ep.position = pos + dir * 1.5f;
            ep.velocity = dir * 6f;
            ep.startSize = 9f * strength;
            ep.startLifetime = 0.09f;
            ep.startColor = new Color(1f, 0.92f, 0.7f, 1f);
            ep.rotation = Random.Range(0f, 360f);
            self.launchFire.Emit(ep, 1);
            // flame tongues blown back out of the nozzle
            for (int i = 0; i < 4; i++)
            {
                ep.position = pos - dir * Random.Range(0.5f, 2f) + Random.insideUnitSphere * 0.6f;
                ep.velocity = -dir * Random.Range(24f, 42f) + Random.insideUnitSphere * 6f;
                ep.startSize = Random.Range(3.5f, 6f) * strength;
                ep.startLifetime = Random.Range(0.1f, 0.18f);
                ep.startColor = Color.Lerp(new Color(1f, 0.55f, 0.15f, 1f), new Color(1f, 0.85f, 0.45f, 1f), Random.value);
                ep.rotation = Random.Range(0f, 360f);
                self.launchFire.Emit(ep, 1);
            }
            // ejection smoke: kicked back and out, grows fast, gone within a second
            // R21b verify pass: bigger and a little greyer - the first values read as a faint wisp against the bright sky
            for (int i = 0; i < 7; i++)
            {
                ep.position = pos - dir * Random.Range(1f, 3f) + Random.insideUnitSphere * 1.5f;
                ep.velocity = -dir * Random.Range(8f, 15f) + Random.insideUnitSphere * 7f + Vector3.up * Random.Range(1f, 3f);
                ep.startSize = Random.Range(7f, 11f) * strength;
                ep.startLifetime = Random.Range(0.6f, 1.0f);
                float g = Random.Range(0.7f, 0.86f);
                ep.startColor = new Color(g, g, g * 1.02f, Random.Range(0.7f, 0.9f));
                ep.rotation = Random.Range(0f, 360f);
                self.launchSmoke.Emit(ep, 1);
            }
        }

        private void EnsureLaunchSystems()
        {
            if (launchFire && launchSmoke) return;
            launchFire = MakeBurstSystem("MissileLaunchFire", 300, true);
            launchSmoke = MakeBurstSystem("MissileLaunchSmoke", 500, false);
        }

        private ParticleSystem MakeBurstSystem(string name, int max, bool additive)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.playOnAwake = false;
            main.maxParticles = max;
            main.loop = false;
            var em = ps.emission;
            em.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = additive
                ? new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.8f), new Keyframe(0.3f, 1.15f), new Keyframe(1f, 0.4f)))
                : new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.75f), new Keyframe(0.3f, 1.4f), new Keyframe(1f, 2.0f)));
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            if (additive)
                g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(1f, 0.6f, 0.25f), 0.6f), new GradientColorKey(new Color(0.8f, 0.25f, 0.05f), 1f) },
                          new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.8f, 0.5f), new GradientAlphaKey(0f, 1f) });
            else
                g.SetKeys(new[] { new GradientColorKey(new Color(1f, 0.85f, 0.65f), 0f), new GradientColorKey(Color.white, 0.15f), new GradientColorKey(new Color(0.8f, 0.8f, 0.8f), 1f) },
                          new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.75f, 0.35f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var vel = ps.limitVelocityOverLifetime;
            vel.enabled = true;
            vel.dampen = additive ? 0.1f : 0.22f;
            vel.limit = additive ? 8f : 3f;
            var r = go.GetComponent<ParticleSystemRenderer>();
            var sh = additive ? Shader.Find("Legacy Shaders/Particles/Additive") : Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            var mat = new Material(sh ? sh : Shader.Find("Sprites/Default")) { name = name };
            mat.mainTexture = SoftDisc();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.sortingFudge = additive ? -10f : 0f; // the fire draws over its own smoke
            ps.Play();
            return ps;
        }

        private static Texture2D SoftDisc()
        {
            const int N = 64;
            var t = new Texture2D(N, N, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    float d = new Vector2(x - N * 0.5f + 0.5f, y - N * 0.5f + 0.5f).magnitude / (N * 0.5f);
                    float a = Mathf.Clamp01(1f - d);
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a * a * (3f - 2f * a)));
                }
            t.Apply();
            return t;
        }

        /// <summary>
        /// Launches one missile. <paramref name="target"/> = homing target (its colliders' centre); null = fly to
        /// <paramref name="aim"/>. <paramref name="delay"/> staggers a salvo slightly.
        /// </summary>
        /// <param name="partColliders">Optional weak-point capsules to home on and fuse against (missile part aim).</param>
        public static void Launch(Vector3 from, Vector3 launchDir, Transform target, Vector3 aim, float speed, float turnRate,
                                  float lifetime, float damage, float buildingDamage, float delay = 0f, Collider[] partColliders = null)
        {
            var self = Instance;
            var m = self.pool[self.next];
            self.next = (self.next + 1) % PoolSize;
            if (m.active) Explode(m, m.pos, null); // pool full: the oldest goes off where it is
            m.pos = from;
            m.dir = launchDir.normalized;
            m.speed = speed * 0.3f;
            m.maxSpeed = speed;
            m.turnRate = turnRate;
            m.age = 0f;
            m.life = lifetime;
            m.damage = damage;
            m.buildingDamage = buildingDamage;
            m.delay = delay;
            m.target = target;
            m.aim = aim;
            m.partColliders = partColliders != null && partColliders.Length > 0 ? partColliders : null;
            m.targetColliders = m.partColliders ?? (target ? target.GetComponentsInChildren<Collider>() : null);
            m.active = true;
            m.go.transform.SetPositionAndRotation(from, Quaternion.LookRotation(m.dir));
            m.go.SetActive(delay <= 0f);
            m.trail.Clear();
            m.trail.emitting = delay <= 0f;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            foreach (var m in pool)
            {
                if (!m.active) continue;
                if (m.delay > 0f)
                {
                    m.delay -= dt;
                    if (m.delay > 0f) continue;
                    m.go.SetActive(true);
                    m.trail.Clear();
                    m.trail.emitting = true;
                    CombatFX.Play(CombatFX.Sfx.Missile, m.pos, 0.55f, Random.Range(0.95f, 1.15f));
                    // Ignition at the pod: flame flash + a puff of white smoke for every missile of the salvo.
                    CombatFX.Flash(m.pos, new Color(1f, 0.7f, 0.35f), 5f, 25f, 0.06f);
                    LaunchBurst(m.pos, m.dir); // R21b: visible fire + ejection smoke (the light flash alone barely showed)
                }
                Step(m, dt);
            }
        }

        private static void Step(Missile m, float dt)
        {
            m.age += dt;
            if (m.age >= m.life) { Explode(m, m.pos, null); return; }

            // Homing after a short boost phase: limited turn rate (rises a little with age so it does not orbit).
            // Close to a homing target the boost phase shortens and the turn rate rises (up to x5 within ~20 m), so a
            // missile fired at point-blank range curves in instead of overshooting; far away the arc is unchanged.
            var want = TargetPoint(m) - m.pos;
            float near = m.target ? Mathf.Clamp01(1f - (want.magnitude - 20f) / 100f) : 0f;
            float boostPhase = Mathf.Lerp(0.2f, 0.04f, near);
            if (m.age > boostPhase && want.sqrMagnitude > 1f)
            {
                float rate = m.turnRate * Mathf.Lerp(1f, 2f, Mathf.Clamp01((m.age - boostPhase) / 2f)) * Mathf.Lerp(1f, 5f, near);
                m.dir = Vector3.RotateTowards(m.dir, want.normalized, rate * Mathf.Deg2Rad * dt, 0f).normalized;
            }
            m.speed = Mathf.MoveTowards(m.speed, m.maxSpeed, m.maxSpeed * 1.5f * dt);

            var step = m.dir * m.speed * dt;
            float len = step.magnitude;
            // Kaiju weak-point triggers count too (Kaiju layer only; other trigger volumes are ignored).
            int n = Physics.SphereCastNonAlloc(m.pos, Radius, m.dir, Hits, len, CombatLayers.PlayerAttackMask, QueryTriggerInteraction.Collide);
            int best = -1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var c = Hits[i].collider;
                if (!c || (c.isTrigger && c.gameObject.layer != CombatLayers.Kaiju)) continue;
                // Locked on a weak point: other weak-point volumes on the way do not catch it (solid body / city still do).
                if (m.partColliders != null && c.isTrigger && System.Array.IndexOf(m.partColliders, c) < 0) continue;
                if (Hits[i].distance < bestDist) { bestDist = Hits[i].distance; best = i; }
            }
            if (best >= 0)
            {
                var hit = Hits[best];
                Explode(m, hit.distance > 0f ? hit.point : m.pos, hit.collider);
                return;
            }
            // Proximity fuse on the target's own volumes (body / weak points): a missile skimming past the model, or
            // spawned already inside a volume (casts ignore those), still hits. Never through a building (line check).
            if (m.targetColliders != null && m.age > 0.03f)
            {
                var next = m.pos + step;
                const int Solid = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
                foreach (var c in m.targetColliders)
                {
                    if (!c || !c.enabled || c is CharacterController || c.gameObject.layer != CombatLayers.Kaiju) continue;
                    var cp = c.ClosestPoint(next);
                    if ((cp - next).sqrMagnitude > FuseRadius * FuseRadius) continue;
                    if (Physics.Linecast(m.pos, cp, Solid, QueryTriggerInteraction.Ignore)) continue;
                    Explode(m, cp, c);
                    return;
                }
            }
            m.pos += step;
            m.go.transform.SetPositionAndRotation(m.pos, Quaternion.LookRotation(m.dir));
            if (m.light) m.light.intensity = 2f + Random.value;
            // R21b: booster ignition - the exhaust flame starts long and bright and settles to cruise in ~0.3 s
            if (m.flame)
            {
                float ign = Mathf.Clamp01(1f - m.age / 0.3f);
                float flick = 0.9f + 0.2f * Random.value;
                // verify pass: a slimmer stretch (x1.15 wide / x1.7 long) - the first x1.5 / x2.3 read as flat orange discs up close
                m.flame.localScale = new Vector3(1.4f * (1f + 0.15f * ign), 1.4f * (1f + 0.15f * ign), 2.6f * (1f + 0.7f * ign) * flick);
                m.flame.localPosition = new Vector3(0f, 0f, -2.6f - 0.9f * ign);
            }
        }

        private static Vector3 TargetPoint(Missile m)
        {
            if (m.partColliders != null)
            {
                // The chosen weak point (bone-parented capsules): follows the part through every animation.
                var sum = Vector3.zero;
                int n = 0;
                foreach (var c in m.partColliders) if (c && c.enabled) { sum += c.bounds.center; n++; }
                if (n > 0) return sum / n;
            }
            if (!m.target) return m.aim;
            bool any = false;
            var b = new Bounds();
            if (m.targetColliders != null)
                foreach (var c in m.targetColliders)
                {
                    if (!c || !c.enabled || c.isTrigger) continue;
                    if (!any) { b = c.bounds; any = true; }
                    else b.Encapsulate(c.bounds);
                }
            return any ? b.center + Vector3.up * b.extents.y * 0.2f : m.target.position + Vector3.up * 30f;
        }

        /// <summary>Kaiju hit -> damage once; city / street -> one radial blast; timeout -> air burst (FX only).</summary>
        private static void Explode(Missile m, Vector3 point, Collider hit)
        {
            m.active = false;
            m.trail.emitting = false;
            m.go.SetActive(false);
            if (hit)
            {
                var h = hit.GetComponentInParent<Health>();
                // Weak-point part (forwards body + part damage once) or the body itself.
                if (h != null && h.IsHostileTo(Team.Player))
                {
                    var kp = hit.GetComponent<CowMeat.Kaiju.KaijuPart>();
                    bool wasOut = kp && kp.owner && kp.owner.IsDisabled(kp.part);
                    (hit.GetComponentInParent<CowMeat.City.IDamageable>() ?? h).ApplyDamage(m.damage, point);
                    bool broke = kp && kp.owner && !wasOut && kp.owner.IsDisabled(kp.part);
                    CombatGameManager.ReportHit(true, kp && kp.part != CowMeat.Kaiju.KaijuWeakPoints.Part.Body, broke);
                    if (m.partColliders != null && System.Array.IndexOf(m.partColliders, hit) >= 0)
                    {
                        // The locked weak point itself: emphasised hit (bigger flash, blue-white burst, heavy sound).
                        CombatFX.Hit(point, new Color(0.6f, 0.95f, 1f), 3f, CombatFX.Sfx.Heavy, 1.2f); // final build: light 7.2 / 54 m (was 18 / 135 m per hit)
                        // final build: 14 / 80 m x 12 hits of one salvo inside ~0.3 s filled the flash-light pool and washed the
                        // street + kaiju out to white; the sparks / burst carry the hit, the light only tints it
                        CombatFX.Flash(point, new Color(0.7f, 0.95f, 1f), 6f, 50f, 0.15f);
                        CombatFX.Sparks(point, Color.white, 30, 55f);
                    }
                }
                else
                {
                    using (CowMeat.City.Building.Local(6f)) // section buildings: a local breach, not the whole section
                        DestructionUtility.Explode(point, BlastRadius, m.buildingDamage, 10f, CombatLayers.WorldMask);
                }
            }
            CombatFX.Flash(point, new Color(1f, 0.6f, 0.25f), 5f, 40f, 0.12f); // final build: was 8 / 45 m (salvo white-out)
            CombatFX.Sparks(point, new Color(1f, 0.75f, 0.35f), 16, 35f);
            var dm = DebrisManager.Instance;
            dm.EmitCloud(point, 4f, 2, 5f);
            dm.EmitDust(point, 5f, 8);
            CombatFX.Play(CombatFX.Sfx.Boom, point, 0.8f, Random.Range(1.1f, 1.3f));
            float d = Camera.main ? Vector3.Distance(Camera.main.transform.position, point) : 0f;
            float k = Mathf.Clamp01(1f - d / 400f);
            if (k > 0.05f) ThirdPersonCamera.Shake(0.9f * k, 0.2f);
        }
    }
}
