using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// Weak points of the Lizard kaiju (added at runtime by KaijuController; model, Animator and SkinnedMeshRenderer
    /// untouched). Trigger capsules are parented to the real bones, so they follow every clip:
    ///   Head (Head -> Mouth), arms (UpperArm -> Forearm -> Hand), legs (Thigh -> Calf -> HorseLink). The tail has none.
    /// Every part hit damages the whole-body Health once (KaijuPart forwards it) and, separately:
    ///   Head: stagger gauge; full -> HEAD STAGGER (beam cancelled + beam locked for a while), then a cooldown.
    ///   Arm:  durability; 0 -> ARM DISABLED for good: limp arm pose (KaijuRig), that arm cannot attack.
    ///   Leg:  durability; 0 -> slower, limping; both legs -> KAIJU DOWN (kneels, long groggy), then slow for good.
    ///   Body: stagger gauge (torso Spine -> Neck); full -> short BODY STAGGER (flinch + brief stun), then a cooldown.
    /// Disabled parts keep taking whole-body damage. Part death is independent of the kaiju's death.
    /// </summary>
    public class KaijuWeakPoints : MonoBehaviour
    {
        public enum Part { Head, ArmL, ArmR, LegL, LegR, Body }

        [Header("Head")]
        [Tooltip("Head damage that fills the stagger gauge.")]
        public float headStaggerGauge = 350f;
        public float headStaggerTime = 1.8f;
        [Tooltip("After a head stagger the gauge does not fill for this long (no stun-lock).")]
        public float headStaggerCooldown = 10f;
        [Tooltip("No beam for this long after a head stagger.")]
        public float headBeamLockout = 8f;

        [Header("Body (torso)")]
        [Tooltip("Torso damage that fills the body stagger gauge (short stun).")]
        public float bodyStaggerGauge = 900f;
        public float bodyStaggerTime = 0.7f;
        public float bodyStaggerCooldown = 9f;
        public float bodyRadius = 11f;

        [Header("Arms / legs (durability, lower than the 3000 body HP)")]
        public float armDurability = 650f;
        public float legDurability = 750f;
        [Tooltip("Walk speed factor with one / both legs disabled.")]
        public float oneLegSpeed = 0.55f;
        public float bothLegsSpeed = 0.35f;
        [Tooltip("Down time when the second leg gives in.")]
        public float downTime = 3.2f;

        [Header("Hit volumes (world metres)")]
        public float headRadius = 8f;
        public float upperArmRadius = 5f, forearmRadius = 4.5f;
        public float thighRadius = 7f, calfRadius = 5f;

        public static string LastNotice { get; private set; } = "";
        public static float LastNoticeTime { get; private set; } = -99f;

        private KaijuController ctrl;
        private KaijuRig rig;
        private Health health;
        private readonly float[] hp = new float[6];
        private readonly bool[] disabled = new bool[6];
        private readonly float[] lastFx = new float[6];
        private readonly System.Collections.Generic.List<Collider>[] partColliders = new System.Collections.Generic.List<Collider>[6];
        private float headGauge, headReadyAt, bodyGauge, bodyReadyAt;
        private Transform head, mouth;
        private static readonly Color Bio = new Color(0.55f, 0.45f, 1f); // spine-glow energy colour

        public bool ArmDisabled(bool left) => disabled[left ? (int)Part.ArmL : (int)Part.ArmR];
        public bool BothArmsDisabled => disabled[(int)Part.ArmL] && disabled[(int)Part.ArmR];
        public bool AnyArmDisabled => disabled[(int)Part.ArmL] || disabled[(int)Part.ArmR];
        public int LegsDisabled => (disabled[(int)Part.LegL] ? 1 : 0) + (disabled[(int)Part.LegR] ? 1 : 0);
        public float MoveFactor => LegsDisabled == 0 ? 1f : LegsDisabled == 1 ? oneLegSpeed : bothLegsSpeed;
        public float Durability01(Part p) => p == Part.Head ? 1f - headGauge / headStaggerGauge
                                           : p == Part.Body ? 1f - bodyGauge / bodyStaggerGauge
                                           : hp[(int)p] / (p == Part.ArmL || p == Part.ArmR ? armDurability : legDurability);
        /// <summary>Head / body: stagger used up, gauge resting (marker dimmed).</summary>
        public bool OnCooldown(Part p) => p == Part.Head ? Time.time < headReadyAt : p == Part.Body && Time.time < bodyReadyAt;
        /// <summary>The trigger capsules of a part (markers, missile lock-on).</summary>
        public System.Collections.Generic.IReadOnlyList<Collider> PartColliders(Part p) =>
            partColliders[(int)p] ?? (System.Collections.Generic.IReadOnlyList<Collider>)System.Array.Empty<Collider>();
        public bool IsDisabled(Part p) => disabled[(int)p];
        /// <summary>Time (Time.time) this part was last hit (HUD flash). Read-only bookkeeping, no gameplay effect.</summary>
        public float LastHitTime(Part p) => lastHit[(int)p];
        /// <summary>Head / body: stagger cooldown left as 0..1 (1 = just staggered, 0 = gauge filling again).</summary>
        public float Cooldown01(Part p) => p == Part.Head ? Mathf.Clamp01((headReadyAt - Time.time) / Mathf.Max(0.01f, headStaggerCooldown))
                                         : p == Part.Body ? Mathf.Clamp01((bodyReadyAt - Time.time) / Mathf.Max(0.01f, bodyStaggerCooldown)) : 0f;
        private readonly float[] lastHit = { -99f, -99f, -99f, -99f, -99f, -99f };

        private void Awake()
        {
            ctrl = GetComponent<KaijuController>();
            rig = GetComponent<KaijuRig>();
            health = GetComponent<Health>();
            hp[(int)Part.ArmL] = hp[(int)Part.ArmR] = armDurability;
            hp[(int)Part.LegL] = hp[(int)Part.LegR] = legDurability;
            head = Find("Bip01 Head");
            mouth = rig && rig.mouth ? rig.mouth : null;
            if (head) Volume(Part.Head, head.position, mouth ? mouth.position : head.position + transform.forward * 10f, headRadius, head);
            foreach (var s in new[] { "L", "R" })
            {
                var arm = s == "L" ? Part.ArmL : Part.ArmR;
                var leg = s == "L" ? Part.LegL : Part.LegR;
                Transform ua = Find($"Bip01 {s} UpperArm"), fa = Find($"Bip01 {s} Forearm"), hand = Find($"Bip01 {s} Hand");
                Transform th = Find($"Bip01 {s} Thigh"), ca = Find($"Bip01 {s} Calf"), hl = Find($"Bip01 {s} HorseLink");
                if (ua && fa) Volume(arm, ua.position, fa.position, upperArmRadius, ua);
                if (fa && hand) Volume(arm, fa.position, hand.position, forearmRadius, fa);
                if (th && ca) Volume(leg, th.position, ca.position, thighRadius, th);
                if (ca && hl) Volume(leg, ca.position, hl.position, calfRadius, ca);
            }
            Transform spine = Find("Bip01 Spine") ?? Find("Bip01 Spine1"), neck = Find("Bip01 Neck");
            if (spine && neck) Volume(Part.Body, spine.position, neck.position, bodyRadius, spine);
            if (!GetComponent<KaijuWeakPointMarkers>()) gameObject.AddComponent<KaijuWeakPointMarkers>();
        }

        private Transform Find(string n) => FindDeep(transform, n);

        /// <summary>Trigger capsule between two points, parented to the bone the segment starts on (rigidly follows it).</summary>
        private void Volume(Part part, Vector3 a, Vector3 b, float radius, Transform bone)
        {
            var go = new GameObject("WeakPoint_" + part) { layer = CombatLayers.Kaiju };
            go.transform.SetParent(bone, true);
            var dir = b - a;
            float len = dir.magnitude;
            go.transform.position = (a + b) * 0.5f;
            go.transform.rotation = Quaternion.FromToRotation(Vector3.up, len > 1e-3f ? dir / len : Vector3.up);
            float s = Mathf.Max(1e-4f, go.transform.lossyScale.x);
            var cap = go.AddComponent<CapsuleCollider>();
            cap.isTrigger = true; // never pushes the robot; hit queries include kaiju triggers
            cap.direction = 1;
            cap.radius = radius / s;
            cap.height = (len + 2f * radius) / s;
            (partColliders[(int)part] ??= new System.Collections.Generic.List<Collider>()).Add(cap);
            var kp = go.AddComponent<KaijuPart>();
            kp.part = part;
            kp.owner = this;
        }

        /// <summary>A part was hit: whole-body damage once, then the part's own gauge / durability.</summary>
        public void HitPart(Part part, float amount, Vector3 point)
        {
            if (!health || health.IsDead || health.Invulnerable || amount <= 0f) return;
            health.ApplyDamage(amount, point);
            if (health.IsDead || (ctrl && ctrl.IsDead)) return;
            int i = (int)part;
            lastHit[i] = Time.time;

            if (part == Part.Head)
            {
                if (Time.time < headReadyAt) return;
                headGauge += amount;
                SmallFx(i, point);
                if (headGauge >= headStaggerGauge)
                {
                    headGauge = 0f;
                    headReadyAt = Time.time + headStaggerCooldown;
                    BigFx(point, 2.2f);
                    Notice("HEAD STAGGER");
                    if (ctrl) ctrl.HeadStagger(headStaggerTime, headBeamLockout);
                }
                return;
            }

            if (part == Part.Body)
            {
                if (Time.time < bodyReadyAt) return;
                bodyGauge += amount;
                SmallFx(i, point);
                if (bodyGauge >= bodyStaggerGauge)
                {
                    bodyGauge = 0f;
                    bodyReadyAt = Time.time + bodyStaggerCooldown;
                    BigFx(point, 1.8f);
                    Notice("BODY STAGGER");
                    if (ctrl) ctrl.Stun(bodyStaggerTime, -transform.forward, 8f);
                }
                return;
            }

            if (disabled[i]) return; // keeps taking body damage only
            hp[i] -= amount;
            SmallFx(i, point);
            if (hp[i] > 0f) return;
            hp[i] = 0f;
            disabled[i] = true;
            BigFx(point, 2.6f);
            bool left = part == Part.ArmL || part == Part.LegL;
            if (part == Part.ArmL || part == Part.ArmR)
            {
                Notice(left ? "LEFT ARM DISABLED" : "RIGHT ARM DISABLED");
                if (rig) rig.SetArmLimp(left);
                if (ctrl) ctrl.OnArmDisabled(left);
            }
            else
            {
                if (LegsDisabled >= 2)
                {
                    Notice("KAIJU DOWN");
                    if (ctrl) ctrl.OnBothLegsDisabled(downTime);
                }
                else Notice(left ? "LEFT LEG DISABLED" : "RIGHT LEG DISABLED");
                if (rig) rig.SetLegLimp(left, LegsDisabled);
            }
        }

        private void SmallFx(int i, Vector3 p)
        {
            if (Time.time - lastFx[i] < 0.12f) return; // minigun: 24 hits/s -> ~8 effects/s per part
            lastFx[i] = Time.time;
            CombatFX.Sparks(p, Bio, 6, 28f);
            CombatFX.Sparks(p, new Color(1f, 0.6f, 0.3f), 3, 20f);
        }

        private static void BigFx(Vector3 p, float size)
        {
            CombatFX.Hit(p, Bio, size, CombatFX.Sfx.Heavy);
            CombatFX.Sparks(p, Bio, 40, 55f);
            CombatFX.Flash(p, Bio, 10f, 70f, 0.18f);
            CombatFX.Play(CombatFX.Sfx.Crash, p, 0.9f, 1.3f);
            DebrisManager.Instance.EmitDust(p, 6f, 8);
            KaijuShockwave.ShakeAt(p, 2f, 0.35f);
        }

        private static void Notice(string text)
        {
            LastNotice = text;
            LastNoticeTime = Time.unscaledTime;
        }

        private static Transform FindDeep(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform c in t)
            {
                var r = FindDeep(c, name);
                if (r) return r;
            }
            return null;
        }
    }
}
