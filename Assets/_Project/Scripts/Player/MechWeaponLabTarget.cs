using CowMeat.City;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>MechWeaponLab practice target (added at runtime): counts the lab weapons' damage and flashes on a hit.</summary>
    public class MechWeaponLabTarget : MonoBehaviour, IDamageable
    {
        public string label;
        public float hp = 4000f, maxHp = 4000f, taken, flash;
        public Renderer board;
        public Color baseColor;

        public void ApplyDamage(float amount, Vector3 worldPoint)
        {
            taken += amount;
            hp = Mathf.Max(0f, hp - amount);
            flash = 1f;
        }
    }
}
