using System;
using System.Collections.Generic;
using CowMeat.City;
using UnityEngine;

namespace CowMeat.Combat
{
    public enum Team { Player, Kaiju }

    /// <summary>
    /// Shared combat health (robot / kaiju). Lives on the character ROOT; hit colliders are children, so any
    /// attack resolves the target with collider.GetComponentInParent&lt;IDamageable&gt;() (same as DestructionUtility).
    /// Contract: attackers skip targets of their own Team (no self/friendly damage).
    /// </summary>
    [DisallowMultipleComponent]
    public class Health : MonoBehaviour, IDamageable
    {
        [SerializeField] private Team team = Team.Player;
        [SerializeField] private float maxHealth = 1000f;
        [SerializeField] private float currentHealth = 1000f;

        private static readonly List<Health> All = new List<Health>();

        public Team Team => team;
        public float MaxHealth => maxHealth;
        public float CurrentHealth => currentHealth;
        public float Ratio => maxHealth > 0f ? currentHealth / maxHealth : 0f;
        public bool IsDead => currentHealth <= 0f;

        /// <summary>True while damage is ignored (e.g. dash i-frames). Set by the owner.</summary>
        public bool Invulnerable { get; set; }

        /// <summary>(amount actually applied, world hit point). Fired after health changed.</summary>
        public event Action<float, Vector3> Damaged;
        public event Action<Health> Died;

        public void Configure(Team t, float max)
        {
            team = t;
            maxHealth = Mathf.Max(1f, max);
            currentHealth = maxHealth;
        }

        /// <summary>
        /// Test labs only (VFXLab HP slider): sets the current HP directly, clamped to 1..max - no events, never kills
        /// (a 0 % look is previewed by the effects themselves). Battles never call this.
        /// </summary>
        public void SetHealthForTesting(float value)
        {
            currentHealth = Mathf.Clamp(value, 1f, maxHealth);
        }

        /// <summary>Optional owner hook that scales incoming damage (e.g. the robot's guard). Null = unchanged.</summary>
        public Func<float, Vector3, float> DamageModifier;

        public void ApplyDamage(float amount, Vector3 worldPoint)
        {
            if (IsDead || Invulnerable || amount <= 0f) return;
            if (DamageModifier != null)
            {
                amount = DamageModifier(amount, worldPoint);
                if (amount <= 0f) return;
            }
            currentHealth = Mathf.Max(0f, currentHealth - amount);
            Damaged?.Invoke(amount, worldPoint);
            if (IsDead) Died?.Invoke(this);
        }

        /// <summary>True if this health is a valid hostile target for an attacker of team <paramref name="attacker"/>.</summary>
        public bool IsHostileTo(Team attacker) => team != attacker && !IsDead;

        /// <summary>First living Health of the given team (e.g. kaiju AI finds the player).</summary>
        public static Health Find(Team t)
        {
            foreach (var h in All) if (h && h.team == t && !h.IsDead) return h;
            return null;
        }

        private void OnEnable() { if (!All.Contains(this)) All.Add(this); }
        private void OnDisable() => All.Remove(this);
    }
}
