using CowMeat.City;
using UnityEngine;

namespace CowMeat.Destruction
{
    /// <summary>
    /// Placeholder target (stands in for the robot in cover tests). Only records the damage it receives;
    /// every IDamageable call counts as one hit, so a duplicate hit from one attack is visible in HitCount.
    /// </summary>
    public class BeamTargetDummy : MonoBehaviour, IDamageable
    {
        public float TotalDamage { get; private set; }
        public int HitCount { get; private set; }

        public void ApplyDamage(float amount, Vector3 worldPoint)
        {
            TotalDamage += amount;
            HitCount++;
        }
    }
}
