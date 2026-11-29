using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// A destroyed titan (scene decoration, prologue + battle start area). The object is a scene copy of the robot's
    /// Model (Medium Mech Striker FBX instance, original asset untouched) with its own colour, an optional missing arm
    /// and a pose: Fallen (the death clip played to its end and frozen), Leaning (standing pose tilted against a wall) or
    /// ArmOnly (a torn-off arm lying around). No collider, no Rigidbody: it never blocks the player or costs physics;
    /// the Animator is switched off once posed. Smoke and sparks come from the existing pooled FX (distance-culled).
    /// </summary>
    public class TitanWreck : MonoBehaviour
    {
        public enum Pose { Fallen, Leaning, ArmOnly, Standing }

        public Pose pose = Pose.Fallen;
        public Color tint = new Color(0.7f, 0.25f, 0.2f);
        [Tooltip("Burn / soot darkening 0..1.")]
        [Range(0f, 1f)] public float scorch = 0.35f;
        public bool hideLeftArm, hideRightArm;
        [Tooltip("Lean angle (deg) for Pose.Leaning, about the wreck's forward axis.")]
        public float leanAngle = 16f;
        public bool smoke = true, sparks = true;
        [Tooltip("Smoke / sparks only while the camera is closer than this (m).")]
        public float fxDistance = 420f;

        private float nextSmoke, nextSpark;
        private Vector3 fxLocal = new Vector3(0f, 20f, 0f);
        private bool posed;

        private static readonly int ColorId = Shader.PropertyToID("_Color");

        // Revision16: collisions are off from the very first frame (Awake), on every child - body, arms, legs, loose
        // parts; Start / ApplyPose then destroys them. Rigidbodies are frozen and stop detecting first, so nothing can
        // push, block or catch a round / missile / the robot / the kaiju even for one physics step.
        private void Awake() => DisablePhysics(gameObject);

        /// <summary>Every Collider under <paramref name="root"/> disabled, every Rigidbody kinematic with detection off.</summary>
        public static void DisablePhysics(GameObject root)
        {
            foreach (var col in root.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            foreach (var rb in root.GetComponentsInChildren<Rigidbody>(true)) { rb.isKinematic = true; rb.detectCollisions = false; }
        }

        private void Start() => ApplyPose();

        /// <summary>Colour, missing parts and pose (also usable by the prologue on a live titan: Pose.Standing).</summary>
        public void ApplyPose()
        {
            if (posed) return;
            posed = true;
            var mpb = new MaterialPropertyBlock();
            var c = Color.Lerp(tint, new Color(0.12f, 0.11f, 0.1f), scorch);
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (!(r is SkinnedMeshRenderer || r is MeshRenderer)) continue;
                string n = r.name;
                bool armL = n.Contains("ArmLeft"), armR = n.Contains("ArmRight");
                if (pose == Pose.ArmOnly) r.enabled = armL; // only the torn-off left arm of this copy is shown
                else if ((hideLeftArm && armL) || (hideRightArm && armR)) r.enabled = false;
                r.GetPropertyBlock(mpb);
                mpb.SetColor(ColorId, c);
                r.SetPropertyBlock(mpb);
            }
            DisablePhysics(gameObject);
            foreach (var col in GetComponentsInChildren<Collider>(true)) Destroy(col);
            foreach (var rb in GetComponentsInChildren<Rigidbody>(true)) Destroy(rb);

            var anim = GetComponentInChildren<Animator>();
            if (anim && pose != Pose.Standing)
            {
                anim.applyRootMotion = false;
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                if (pose == Pose.Fallen || pose == Pose.ArmOnly)
                {
                    anim.SetBool("Dead", true);
                    for (int i = 0; i < 80; i++) anim.Update(0.05f); // run the collapse clip to its end
                }
                else anim.Update(0.1f);
                anim.enabled = false; // frozen pose: no animation cost
            }
            if (pose == Pose.Leaning) transform.rotation *= Quaternion.AngleAxis(leanAngle, Vector3.forward);
            fxLocal = pose == Pose.Fallen ? new Vector3(0f, 6f, 0f) : pose == Pose.ArmOnly ? new Vector3(0f, 2f, 0f) : new Vector3(0f, 30f, 0f);
            if (pose != Pose.Standing) ClearBuriedProps();
        }

        private static readonly Collider[] PropBuf = new Collider[64];

        /// <summary>
        /// Revision16: small street furniture standing inside the wreck (lamp posts: 0.5 m BoxColliders on Default) is
        /// hidden by the mesh but still stopped the robot's 10 m CharacterController - it felt like the wreck blocked the
        /// road. Their colliders are switched off; buildings, ground, the robot and the kaiju are never touched.
        /// </summary>
        private void ClearBuriedProps()
        {
            // footprint from the posed skeleton (skinned bounds only refresh when rendered, so at Start they still hold
            // the standing pose); hidden parts (a torn-off arm's absent twin) are skipped
            var b = new Bounds(transform.position, Vector3.zero);
            foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!smr.enabled) continue;
                foreach (var bone in smr.bones) if (bone) b.Encapsulate(bone.position);
            }
            foreach (var mr in GetComponentsInChildren<MeshRenderer>()) if (mr.enabled) b.Encapsulate(mr.bounds);
            b.Expand(new Vector3(6f, 4f, 6f)); // armour around the bones
            var half = new Vector3(b.extents.x, Mathf.Max(2f, b.extents.y), b.extents.z);
            int n = Physics.OverlapBoxNonAlloc(b.center, half, PropBuf, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = PropBuf[i];
                if (!c || !c.enabled) continue;
                int layer = c.gameObject.layer;
                if (layer == CombatLayers.Building || layer == CombatLayers.Ground || layer == CombatLayers.Player || layer == CombatLayers.Kaiju) continue;
                if (c.GetComponentInParent<Health>() || c.GetComponentInParent<CowMeat.City.IDamageable>() != null) continue;
                var s = c.bounds.size;
                if (Mathf.Max(s.x, s.z) > 6f || s.y > 16f) continue; // props only (a lamp post is 0.5 x 10 x 0.5)
                c.enabled = false;
            }
        }

        private void Update()
        {
            var cam = Camera.main;
            if (!cam) return;
            var p = transform.TransformPoint(fxLocal);
            if ((cam.transform.position - p).sqrMagnitude > fxDistance * fxDistance) return;
            float t = Time.time;
            if (smoke && t >= nextSmoke && DebrisManager.Instance)
            {
                nextSmoke = t + Random.Range(0.35f, 0.7f);
                DebrisManager.Instance.EmitCloud(p + Random.insideUnitSphere * 3f, 3f, 1, 2.5f);
            }
            if (sparks && t >= nextSpark)
            {
                nextSpark = t + Random.Range(0.4f, 1.6f);
                var sp = p + Random.insideUnitSphere * 6f;
                CombatFX.Sparks(sp, new Color(1f, 0.75f, 0.35f), Random.Range(6, 14), 22f);
                if (Random.value < 0.4f) CombatFX.Flash(sp, new Color(1f, 0.7f, 0.4f), 3f, 18f, 0.05f);
            }
        }
    }
}
