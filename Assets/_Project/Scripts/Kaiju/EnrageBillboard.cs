using UnityEngine;
namespace CowMeat.Kaiju
{
    /// <summary>Keeps a glow quad facing the active camera (enrage eyes).</summary>
    public class EnrageBillboard : MonoBehaviour
    {
        private void LateUpdate()
        {
            var c = Camera.main;
            if (c) transform.rotation = Quaternion.LookRotation(transform.position - c.transform.position, c.transform.up);
        }
    }
}
