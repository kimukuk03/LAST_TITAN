using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Back thruster flames for the boost dash (imported mech only; added at runtime by PlayerRobotRig).
    /// Two nozzles ride on the UpperTorso bone. Strong burst when the dash starts, sustained flame + smoke while
    /// dashing, weaker while sliding out, then it fades. Up to 3 afterimage ghosts per dash (baked skinned meshes).
    /// </summary>
    public class RobotBoosterFX : MonoBehaviour
    {
        // Measured on the unscaled MediumMechStriker (model space, idle pose): back plate z -2.9..-3.4, y 10.5..13.6.
        public static readonly Vector3[] NozzleModelPoints = { new Vector3(-1.2f, 10.6f, -3.1f), new Vector3(1.2f, 10.6f, -3.1f) };
        public Color coreColor = new Color(0.55f, 0.8f, 1f);
        public Color flameColor = new Color(1f, 0.5f, 0.15f);
        public float flameSpeed = 55f;

        private PlayerRobotController ctrl;
        private Transform model;
        private Transform[] nozzles;
        private ParticleSystem core, flame;
        private Light glow;
        private float intensity, nextSmoke, nextGhost;
        private bool wasDashing;
        private int ghostsThisDash;

        private SkinnedMeshRenderer[] skins;
        private const int GhostSets = 3;
        private Ghost[,] ghosts;
        private int nextSet;

        private class Ghost
        {
            public GameObject go;
            public Mesh mesh;
            public Material mat;
            public float t;
        }

        public void Init(Transform modelRoot, Transform upperTorso)
        {
            model = modelRoot;
            nozzles = new Transform[NozzleModelPoints.Length];
            var back = model.TransformDirection(new Vector3(0f, -0.45f, -1f).normalized);
            for (int i = 0; i < nozzles.Length; i++)
            {
                var n = new GameObject("BoosterNozzle" + i).transform;
                n.SetPositionAndRotation(model.TransformPoint(NozzleModelPoints[i]), Quaternion.LookRotation(back, model.up));
                n.SetParent(upperTorso ? upperTorso : model, true);
                nozzles[i] = n;
            }
            var mat = AdditiveMaterial();
            core = MakeSystem("BoosterCore", mat, 400, 0.12f);
            flame = MakeSystem("BoosterFlame", mat, 600, 0.28f);
            glow = new GameObject("BoosterLight").AddComponent<Light>();
            glow.transform.SetParent(transform, false);
            glow.type = LightType.Point;
            glow.range = 45f;
            glow.color = Color.Lerp(coreColor, flameColor, 0.4f);
            glow.shadows = LightShadows.None;
            glow.enabled = false;
            ghostShader = mat.shader;
            BuildGhosts();
        }

        private Shader ghostShader;

        /// <summary>
        /// Pooled afterimage objects. Also called lazily: the Ghost[,] pool is not serializable, so after a domain reload
        /// the array is gone while the old objects remain -> those are removed and the pool is rebuilt.
        /// </summary>
        private void BuildGhosts()
        {
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
                if (t && t != transform && t.name.StartsWith("Afterimage")) Destroy(t.gameObject);
            skins = model.GetComponentsInChildren<SkinnedMeshRenderer>();
            ghosts = new Ghost[GhostSets, skins.Length];
            var shader = ghostShader ? ghostShader : Shader.Find("Legacy Shaders/Particles/Additive");
            for (int s = 0; s < GhostSets; s++)
                for (int k = 0; k < skins.Length; k++)
                {
                    var go = new GameObject($"Afterimage{s}_{k}") { layer = 2 };
                    go.transform.SetParent(transform, false);
                    var mesh = new Mesh { name = "Afterimage" };
                    mesh.MarkDynamic();
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var r = go.AddComponent<MeshRenderer>();
                    var gm = new Material(shader) { name = "AfterimageMat" }; // untextured additive tint
                    r.sharedMaterial = gm;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    r.receiveShadows = false;
                    go.SetActive(false);
                    ghosts[s, k] = new Ghost { go = go, mesh = mesh, mat = gm, t = 1f };
                }
        }

        private void Start() => ctrl = GetComponent<PlayerRobotController>();

        private void LateUpdate()
        {
            if (nozzles == null || !ctrl) return;
            if (ghosts == null && model) BuildGhosts();
            float dt = Time.deltaTime;
            bool dashing = ctrl.IsDashing && !ctrl.IsDead;
            float target = dashing ? 1f : ctrl.IsSliding ? 0.35f : 0f;

            if (dashing && !wasDashing) // ignition burst
            {
                intensity = 1.4f;
                Emit(24, 1.6f);
                ghostsThisDash = 0;
                nextGhost = 0f;
                CowMeat.Combat.CombatFX.Play(CowMeat.Combat.CombatFX.Sfx.Shot, transform.position + Vector3.up * 35f, 0.6f, 0.55f);
            }
            wasDashing = dashing;
            intensity = Mathf.MoveTowards(intensity, target, dt * (target > intensity ? 8f : 3f));

            if (intensity > 0.02f)
            {
                Emit(Mathf.CeilToInt(3f * intensity), intensity);
                if (Time.time >= nextSmoke)
                {
                    nextSmoke = Time.time + 0.06f;
                    foreach (var n in nozzles) DebrisManager.Instance.EmitDust(n.position + n.forward * 6f, 1.5f, 1);
                }
                glow.enabled = true;
                glow.transform.position = (nozzles[0].position + nozzles[1].position) * 0.5f + nozzles[0].forward * 4f;
                glow.intensity = 4f * intensity * Random.Range(0.85f, 1.15f);
            }
            else glow.enabled = false;

            if (dashing && ghostsThisDash < GhostSets && Time.time >= nextGhost)
            {
                SpawnGhost();
                ghostsThisDash++;
                nextGhost = Time.time + 0.09f;
            }
            UpdateGhosts(dt);
        }

        private void Emit(int perNozzle, float power)
        {
            foreach (var n in nozzles)
            {
                for (int i = 0; i < perNozzle; i++)
                {
                    var dir = (n.forward + Random.insideUnitSphere * 0.12f).normalized;
                    core.Emit(new ParticleSystem.EmitParams
                    {
                        position = n.position, velocity = dir * flameSpeed * Random.Range(0.8f, 1.2f) * power,
                        startColor = Color.Lerp(coreColor, Color.white, 0.4f), startSize = Random.Range(2f, 3.2f) * Mathf.Clamp(power, 0.5f, 1.4f),
                        startLifetime = Random.Range(0.08f, 0.14f),
                    }, 1);
                    flame.Emit(new ParticleSystem.EmitParams
                    {
                        position = n.position + dir * 2f, velocity = dir * flameSpeed * 0.7f * Random.Range(0.8f, 1.2f) * power,
                        startColor = flameColor, startSize = Random.Range(3.5f, 5.5f) * Mathf.Clamp(power, 0.5f, 1.4f),
                        startLifetime = Random.Range(0.18f, 0.3f),
                    }, 1);
                }
            }
        }

        private void SpawnGhost()
        {
            int s = nextSet;
            nextSet = (nextSet + 1) % GhostSets;
            for (int k = 0; k < skins.Length; k++)
            {
                var smr = skins[k];
                var g = ghosts[s, k];
                if (!smr) continue;
                smr.BakeMesh(g.mesh); // vertices already include the model scale (unscaled renderer space)
                g.go.transform.SetPositionAndRotation(smr.transform.position, smr.transform.rotation);
                g.go.transform.localScale = Vector3.one;
                g.go.SetActive(true);
                g.t = 0f;
            }
        }

        private void UpdateGhosts(float dt)
        {
            for (int s = 0; s < GhostSets; s++)
                for (int k = 0; k < skins.Length; k++)
                {
                    var g = ghosts[s, k];
                    if (!g.go.activeSelf) continue;
                    g.t += dt / 0.25f;
                    if (g.t >= 1f) { g.go.SetActive(false); continue; }
                    float a = (1f - g.t) * 0.35f;
                    var c = new Color(coreColor.r * 0.5f, coreColor.g * 0.5f, coreColor.b * 0.5f, a);
                    if (g.mat.HasProperty("_TintColor")) g.mat.SetColor("_TintColor", c);
                    else g.mat.color = c;
                }
        }

        private ParticleSystem MakeSystem(string name, Material mat, int max, float maxLife)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = max;
            main.startLifetime = maxLife;
            var em = ps.emission;
            em.enabled = false;
            var sh = ps.shape;
            sh.enabled = false;
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(1f, 0.6f, 0.4f), 1f) },
                      new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.7f, 0.5f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var sz = ps.sizeOverLifetime;
            sz.enabled = true;
            sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 1.8f));
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = mat;
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Play();
            return ps;
        }

        private static Material AdditiveMaterial()
        {
            var shader = Shader.Find("Legacy Shaders/Particles/Additive");
            if (!shader) shader = Shader.Find("Sprites/Default");
            var m = new Material(shader) { name = "BoosterAdditive" };
            m.mainTexture = DebrisManager.CreateSoftTexture(32);
            if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
            return m;
        }
    }
}
