using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision18 recorded sound bank (Resources/Audio/SfxBank). Each entry gives one CombatFX.Sfx key 1..n recorded
    /// variants (picked at random, never the same one twice in a row), a gain trim, a pitch jitter, how much of the
    /// caller's pitch it follows (the call sites were tuned for the synthesized clips - a recording pitched to 0.5 sounds
    /// like slow motion), an optional layer (e.g. a low boom under a metal crack) and its 3D distance curve. Keys without
    /// an entry keep the Revision13 synthesized clip, so every existing call site keeps working.
    /// Sources and licences of every clip: Assets/_Project/Audio/AUDIO_CREDITS.md.
    /// </summary>
    [CreateAssetMenu(menuName = "CowMeat/Sfx Bank", fileName = "SfxBank")]
    public class SfxBank : ScriptableObject
    {
        [System.Serializable]
        public class Entry
        {
            public CombatFX.Sfx key;
            public AudioClip[] variants;
            [Range(0f, 2f)] public float gain = 1f;
            [Tooltip("Random pitch range around 1 (each play).")]
            public Vector2 pitchJitter = new Vector2(0.95f, 1.05f);
            [Tooltip("How much of the caller's pitch argument is applied (0 = ignore, 1 = as for the synth clips).")]
            [Range(0f, 1f)] public float pitchFollow = 0.35f;
            [Tooltip("Optional layer played with it (another voice, same position).")]
            public AudioClip[] layer;
            [Range(0f, 2f)] public float layerGain = 0.7f;
            [Header("3D")]
            [Range(0f, 1f)] public float spatialBlend = 0.75f;
            public float minDistance = 120f, maxDistance = 1500f;
        }

        public Entry[] entries;

        private Entry[] byKey;

        public Entry Get(CombatFX.Sfx s)
        {
            if (byKey == null)
            {
                int n = 0;
                foreach (CombatFX.Sfx k in System.Enum.GetValues(typeof(CombatFX.Sfx))) n = Mathf.Max(n, (int)k + 1);
                byKey = new Entry[n];
                if (entries != null)
                    foreach (var e in entries)
                        if (e != null && e.variants != null && e.variants.Length > 0 && (int)e.key < n) byKey[(int)e.key] = e;
            }
            int id = (int)s;
            return id >= 0 && id < byKey.Length ? byKey[id] : null;
        }

        private void OnValidate() => byKey = null;
    }
}
