using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Revision13 titan damage look, purely visual, driven by the REAL HP ratio (Health.Ratio - not the HUD's
    /// silhouette rounding):
    ///   100-70 %  intact: only hit sparks at the impact.
    ///    70-40 %  light: thin grey smoke from a shoulder / the back, an occasional small spark from a panel seam.
    ///    40-10 %  heavy: thicker grey-black smoke from both shoulders and the chest, electric arcs, more sparks.
    ///    10- 0 %  critical: dense smoke from every point, strong irregular arcs, now and then a small blast + flash.
    /// Emitters ride on the Medium Mech Striker bones (shoulders, chest, back near the boosters, elbows) so they follow
    /// every animation; smoke is simulated in world space, so it trails behind a moving / boosting robot and never
    /// cuts out. Arcs are short jagged LineRenderers (mint / white) with a global rate cap (no strobing). Healing lowers
    /// the level at once; a reload (Restart) starts clean. During the defeat cinematic only a little smoke remains (the
    /// cinematic has its own sparks). No gameplay effect at all.
    /// </summary>
    [DisallowMultipleComponent]
    public class RobotDamageFX : MonoBehaviour
    {
        [Header("Thresholds (HP ratio)")]
        public float lightBelow = 0.7f, heavyBelow = 0.4f, criticalBelow = 0.1f;

        [Header("Smoke")]
        [Tooltip("Particles per second per active emitter at light / heavy / critical damage.")]
        public float smokeRateLight = 7f, smokeRateHeavy = 11f, smokeRateCritical = 18f;
        [Tooltip("Smoke puff size (m) at light / critical damage.")]
        public float smokeSizeLight = 8f, smokeSizeCritical = 15f;
        public float smokeRise = 7f;
        [Tooltip("Smoke opacity at light / critical damage (kept moderate so the camera is never blinded).")]
        [Range(0f, 1f)] public float smokeAlphaLight = 0.55f, smokeAlphaCritical = 0.85f;

        [Header("Sparks / arcs")]
        [Tooltip("Mean seconds between electric bursts at light / heavy / critical damage.")]
        public float sparkIntervalLight = 2.6f, sparkIntervalHeavy = 0.9f, sparkIntervalCritical = 0.35f;
        [Tooltip("Never two arc flashes closer than this (s): no strobing.")]
        public float minFlashGap = 0.12f;
        public Color arcColor = new Color(0.75f, 1f, 0.95f);
        [Tooltip("Mean seconds between small blasts at critical damage.")]
        public float blastInterval = 2.8f;

        /// <summary>Labs: show this HP ratio instead of the real one (e.g. 0 % without killing the robot). Null = real HP.</summary>
        [System.NonSerialized] public float? previewRatio;

        /// <summary>Damage level now: 0 intact, 1 light, 2 heavy, 3 critical.</summary>
        public int Level { get; private set; }
        /// <summary>Ratio the effects are showing.</summary>
        public float ShownRatio { get; private set; } = 1f;

        private Health health;
        private PlayerRobotController ctrl;
        private class Emitter
        {
            public Transform t;
            public ParticleSystem smoke;
            public int minLevel; // smokes from this level up
        }
        private Emitter[] emitters;
        private LineRenderer[] arcs;
        private float[] arcLife;
        private float nextSpark, nextBlast, lastFlash;
        private static Material smokeMat, arcMat;

        private void Start()
        {
            health = GetComponent<Health>();
            ctrl = GetComponent<PlayerRobotController>();
            if (health) health.Damaged += OnDamaged;
        }

        /// <summary>Emitters / arcs are built the first time the robot is damaged enough (the prologue clones the robot
        /// model for its wrecks at start, so nothing is attached to the bones before it is needed).</summary>
        private void Build()
        {
            var rig = GetComponent<PlayerRobotRig>();
            var model = rig && rig.animator ? rig.animator.transform : transform;
            var upper = Find(model, "UpperTorso");
            var shL = Find(model, "Shoulder_L");
            var shR = Find(model, "Shoulder_R");
            var elL = Find(model, "LowerArm_L");
            var elR = Find(model, "LowerArm_R");
            var f = transform.forward;
            var up = transform.up;
            var right = transform.right;
            // emitter points in world space on the current pose, then parented to their bones (they follow the clips)
            emitters = new[]
            {
                // measured on the blue titan: shoulder pods top ~9 m above the shoulder bones, the backpack plate ~11 m
                // behind / 12 m above the UpperTorso pivot, the chest plate ~8 m in front - emitters sit just outside
                Make("DmgShoulderR", shR ? shR : upper, (shR ? shR.position : transform.position) + up * 9f - f * 2f + right * 2f, 1),
                Make("DmgBack", upper, (upper ? upper.position : transform.position) + up * 12f - f * 11f, 1),
                Make("DmgShoulderL", shL ? shL : upper, (shL ? shL.position : transform.position) + up * 9f - f * 2f - right * 2f, 2),
                Make("DmgChest", upper, (upper ? upper.position : transform.position) + up * 10f + f * 8f, 2),
                Make("DmgElbowR", elR ? elR : upper, elR ? elR.position + right * 1.5f : transform.position, 3),
                Make("DmgElbowL", elL ? elL : upper, elL ? elL.position - right * 1.5f : transform.position, 3),
            };
            arcs = new LineRenderer[3];
            arcLife = new float[arcs.Length];
            for (int i = 0; i < arcs.Length; i++) arcs[i] = MakeArc(i);
        }

        private void OnDestroy()
        {
            if (health) health.Damaged -= OnDamaged;
        }

        private static Transform Find(Transform t, string n)
        {
            if (t.name == n) return t;
            foreach (Transform c in t)
            {
                var r = Find(c, n);
                if (r) return r;
            }
            return null;
        }

        private Emitter Make(string name, Transform bone, Vector3 world, int minLevel)
        {
            var go = new GameObject(name);
            go.transform.position = world;
            go.transform.SetParent(bone ? bone : transform, true);
            var e = new Emitter { t = go.transform, minLevel = minLevel, smoke = MakeSmoke(go) };
            return e;
        }

        private ParticleSystem MakeSmoke(GameObject go)
        {
            if (!smokeMat)
            {
                var sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
                if (!sh) sh = Shader.Find("Sprites/Default");
                smokeMat = new Material(sh) { name = "RobotDamageSmoke" };
                smokeMat.mainTexture = DebrisManager.CreateSoftTexture(64);
                if (smokeMat.HasProperty("_TintColor")) smokeMat.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
            }
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World; // trails behind a moving / boosting robot
            main.maxParticles = 160;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.8f, 3.2f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1f, 3f);
            main.gravityModifier = 0f;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy; // parented (world-kept) to scaled bones: localScale is tiny
            var em = ps.emission;
            em.rateOverTime = 0f;
            var shp = ps.shape;
            shp.shapeType = ParticleSystemShapeType.Sphere;
            shp.radius = 1.5f;
            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(-1f, 1f);
            vel.y = new ParticleSystem.MinMaxCurve(smokeRise * 0.7f, smokeRise * 1.3f);
            vel.z = new ParticleSystem.MinMaxCurve(-1f, 1f);
            var sz = ps.sizeOverLifetime;
            sz.enabled = true;
            sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.45f, 1f, 1.6f));
            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.z = new ParticleSystem.MinMaxCurve(-0.6f, 0.6f);
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                      new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.12f), new GradientAlphaKey(0.6f, 0.6f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = smokeMat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.maxParticleSize = 0.35f; // screen fraction: a puff near the camera never fills the view
            ps.Play();
            return ps;
        }

        private LineRenderer MakeArc(int i)
        {
            if (!arcMat)
            {
                var sh = Shader.Find("Legacy Shaders/Particles/Additive");
                if (!sh) sh = Shader.Find("Sprites/Default");
                arcMat = new Material(sh) { name = "RobotDamageArc" };
                if (arcMat.HasProperty("_TintColor")) arcMat.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
            }
            var go = new GameObject("DmgArc" + i);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = 7;
            lr.sharedMaterial = arcMat;
            lr.numCapVertices = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.enabled = false;
            return lr;
        }

        private float Ratio()
        {
            if (previewRatio.HasValue) return Mathf.Clamp01(previewRatio.Value);
            return health ? health.Ratio : 1f;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            float ratio = Ratio();
            if (emitters == null)
            {
                if (ratio > lightBelow) { ShownRatio = ratio; Level = 0; return; }
                Build();
            }
            ShownRatio = ratio;
            Level = ratio > lightBelow ? 0 : ratio > heavyBelow ? 1 : ratio > criticalBelow ? 2 : 3;
            bool cinematic = DefeatCinematic.Running;
            bool dead = ctrl && ctrl.IsDead && !previewRatio.HasValue;
            // severity 0..1 inside the damaged range (smooth between the levels)
            float sev = Level == 0 ? 0f : Mathf.Clamp01(Mathf.InverseLerp(lightBelow, 0f, ratio));

            float rate = Level == 1 ? smokeRateLight : Level == 2 ? smokeRateHeavy : Level == 3 ? smokeRateCritical : 0f;
            if (cinematic || dead) rate *= 0.35f; // the defeat cinematic has its own smoke / sparks
            var grey = Color.Lerp(new Color(0.42f, 0.42f, 0.43f), new Color(0.12f, 0.11f, 0.11f), Mathf.Clamp01((sev - 0.3f) / 0.6f));
            float alpha = Mathf.Lerp(smokeAlphaLight, smokeAlphaCritical, sev);
            float size = Mathf.Lerp(smokeSizeLight, smokeSizeCritical, sev);
            foreach (var e in emitters)
            {
                if (!e.smoke) continue;
                var em = e.smoke.emission;
                em.rateOverTime = Level >= e.minLevel ? rate : 0f;
                var main = e.smoke.main;
                main.startColor = new ParticleSystem.MinMaxGradient(new Color(grey.r, grey.g, grey.b, alpha), new Color(grey.r * 0.8f, grey.g * 0.8f, grey.b * 0.8f, alpha * 0.85f));
                main.startSize = new ParticleSystem.MinMaxCurve(size * 0.6f, size);
            }

            // arcs fade out
            for (int i = 0; i < arcs.Length; i++)
            {
                if (!arcs[i].enabled) continue;
                arcLife[i] -= dt;
                if (arcLife[i] <= 0f) arcs[i].enabled = false;
                else
                {
                    var c = new Color(arcColor.r, arcColor.g, arcColor.b, Mathf.Clamp01(arcLife[i] / 0.09f));
                    arcs[i].startColor = arcs[i].endColor = c;
                }
            }
            if (Level == 0 || cinematic || dead) return;

            float interval = Level == 1 ? sparkIntervalLight : Level == 2 ? sparkIntervalHeavy : sparkIntervalCritical;
            if (Time.time >= nextSpark)
            {
                nextSpark = Time.time + interval * Random.Range(0.5f, 1.5f);
                ElectricBurst(Level);
            }
            if (Level == 3 && Time.time >= nextBlast)
            {
                nextBlast = Time.time + blastInterval * Random.Range(0.6f, 1.4f);
                SmallBlast();
            }
        }

        /// <summary>Labs (VFXLab): one electric burst at the given level (1..3) now, whatever the HP.</summary>
        public void LabBurst(int level)
        {
            if (emitters == null) Build();
            ElectricBurst(Mathf.Clamp(level, 1, 3));
        }

        /// <summary>Sparks at a panel seam of an active emitter; from heavy damage on also a jagged arc + short flash.</summary>
        private void ElectricBurst(int level)
        {
            var e = emitters[Random.Range(0, emitters.Length)];
            if (level < e.minLevel) e = emitters[Random.Range(0, 2)];
            var p = e.t.position + Random.insideUnitSphere * 2f;
            CombatFX.Sparks(p, Color.Lerp(arcColor, Color.white, 0.4f), level == 1 ? 6 : level == 2 ? 12 : 20, 28f + 12f * level);
            if (Time.time - lastFlash < minFlashGap) return;
            lastFlash = Time.time;
            CombatFX.Flash(p, arcColor, level == 1 ? 2.5f : 5f + 2f * level, 18f + 8f * level, 0.05f);
            if (level < 2) return;
            // a jagged arc across the armour gap (one or two at critical)
            int count = level == 3 && Random.value < 0.5f ? 2 : 1;
            for (int n = 0; n < count; n++) Arc(p, 3f + 2.5f * level);
        }

        private void Arc(Vector3 from, float length)
        {
            int slot = -1;
            for (int i = 0; i < arcs.Length; i++) if (!arcs[i].enabled) { slot = i; break; }
            if (slot < 0) return;
            var lr = arcs[slot];
            var to = from + Random.onUnitSphere * length;
            int k = lr.positionCount;
            for (int i = 0; i < k; i++)
            {
                float u = i / (float)(k - 1);
                var p = Vector3.Lerp(from, to, u);
                if (i > 0 && i < k - 1) p += Random.insideUnitSphere * length * 0.18f;
                lr.SetPosition(i, p);
            }
            lr.startWidth = 1.8f;
            lr.endWidth = 0.7f;
            lr.startColor = lr.endColor = arcColor;
            lr.enabled = true;
            arcLife[slot] = Random.Range(0.06f, 0.11f);
        }

        /// <summary>Critical: a small internal blast at one emitter (flash, sparks, a puff of black smoke). Visual only.</summary>
        private void SmallBlast()
        {
            var e = emitters[Random.Range(0, emitters.Length)];
            var p = e.t.position;
            CombatFX.Hit(p, new Color(1f, 0.6f, 0.25f), 1.2f, CombatFX.Sfx.Thump);
            CombatFX.Flash(p, new Color(1f, 0.65f, 0.3f), 8f, 35f, 0.08f);
            CombatFX.Sparks(p, new Color(1f, 0.75f, 0.4f), 24, 45f);
            DebrisManager.Instance.EmitDust(p, 4f, 3);
            if (e.smoke) e.smoke.Emit(4);
        }

        /// <summary>Any hit (all levels): a small spark burst at the impact point.</summary>
        private void OnDamaged(float amount, Vector3 point)
        {
            if (amount < 2f) return;
            CombatFX.Sparks(point, Color.Lerp(arcColor, new Color(1f, 0.8f, 0.5f), 0.5f), Mathf.Clamp(Mathf.RoundToInt(amount * 0.12f), 4, 18), 30f);
        }
    }
}
