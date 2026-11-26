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
