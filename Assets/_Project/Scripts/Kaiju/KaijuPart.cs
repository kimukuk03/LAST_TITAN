using System.Collections.Generic;
using CowMeat.City;
using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// One weak-point hit volume (trigger capsule on a Lizard bone, Kaiju layer, follows the animation). As an IDamageable
    /// it is found before the kaiju's Health by GetComponentInParent, and forwards the hit ONCE: whole-body HP (Health)
    /// plus this part's durability (KaijuWeakPoints). Attacks that can overlap several kaiju colliders pick a single target
    /// per kaiju with <see cref="PickPerKaiju"/>, so a body + part overlap never damages twice.
    /// </summary>
    public class KaijuPart : MonoBehaviour, IDamageable
    {
        public KaijuWeakPoints.Part part;
        [System.NonSerialized] public KaijuWeakPoints owner;

        public void ApplyDamage(float amount, Vector3 worldPoint)
        {
            if (owner) owner.HitPart(part, amount, worldPoint);
        }

        private static readonly Dictionary<Health, (IDamageable target, Collider col, float dist)> Best =
            new Dictionary<Health, (IDamageable, Collider, float)>();

        /// <summary>
        /// From overlap results: one target per hostile Health (kaiju), preferring a weak-point part over the body, nearest
        /// to <paramref name="center"/> first. Non-Health damageables are passed through unchanged (deduplicated).
        /// </summary>
        public static void PickPerKaiju(Collider[] cols, int n, Vector3 center, Team attacker, List<(IDamageable target, Collider col)> result)
        {
            result.Clear();
            Best.Clear();
            for (int i = 0; i < n; i++)
            {
                var c = cols[i];
                if (!c) continue;
                var owner = c.GetComponentInParent<Health>();
                if (!owner || !owner.IsHostileTo(attacker)) continue;
                var part = c.GetComponent<KaijuPart>();
                float d = Vector3.Distance(c.ClosestPoint(center), center) - (part ? 1000f : 0f); // parts win
                if (Best.TryGetValue(owner, out var cur) && cur.dist <= d) continue;
                Best[owner] = (part ? (IDamageable)part : owner, c, d);
            }
            foreach (var kv in Best) result.Add((kv.Value.target, kv.Value.col));
        }
    }
}
