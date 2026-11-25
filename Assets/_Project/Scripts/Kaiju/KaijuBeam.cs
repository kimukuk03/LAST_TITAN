using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>Beam visuals only: telegraph aim laser, beam core/glow lines, impact flash + lights. World-space lines.</summary>
    public class KaijuBeam : MonoBehaviour
    {
        public LineRenderer aimLine;
        public LineRenderer coreLine;
        public LineRenderer glowLine;
        public Transform impact;
        public Light impactLight;
        public Light mouthLight;

        public Color beamColor = new Color(0.55f, 0.45f, 1f);
        public Color aimColor = new Color(1f, 0.15f, 0.1f);
        public Color lockColor = new Color(1f, 0.9f, 0.3f);
        public float coreWidth = 5f;
        public float glowWidth = 13f;
        public float impactSize = 16f;

        private AudioSource loop;
        private float nextImpactFx;
        private Transform orb;
        private Material orbMat;
        private static readonly int TintId = Shader.PropertyToID("_TintColor");

        private void Awake()
        {
            // Charge orb: a copy of the impact sphere (same additive material, own instance for its colour).
            if (impact)
            {
                var go = Instantiate(impact.gameObject, transform);
                go.name = "ChargeOrb";
                orb = go.transform;
                var r = go.GetComponent<Renderer>();
                if (r) { orbMat = new Material(r.sharedMaterial); r.sharedMaterial = orbMat; }
            }
            HideAll();
        }

        /// <summary>
        /// Energy orb in front of the mouth (charge telegraph, then the root of the beam). size in metres,
        /// fill 0..1 = brightness, pulse 0..1 = throb; final = last moments of the charge (white flicker).
        /// </summary>
        public void ShowOrb(Vector3 position, float size, float fill, float pulse, bool final)
        {
            if (!orb) return;
            orb.gameObject.SetActive(true);
            orb.position = position;
            orb.localScale = Vector3.one * size;
            var c = Color.Lerp(beamColor, Color.white, 0.25f + 0.35f * pulse + (final && Mathf.Repeat(Time.time * 18f, 1f) < 0.5f ? 0.35f : 0f));
            float a = Mathf.Lerp(0.25f, 0.95f, fill);
            if (orbMat)
            {
                if (orbMat.HasProperty(TintId)) orbMat.SetColor(TintId, new Color(c.r * 0.5f, c.g * 0.5f, c.b * 0.5f, a * 0.5f));
                else orbMat.color = new Color(c.r, c.g, c.b, a);
            }
        }

        public void HideOrb()
        {
            if (orb) orb.gameObject.SetActive(false);
        }

        /// <summary>Charge start: rising charge sound.</summary>
        public void BeginCharge(Vector3 mouth) => CowMeat.Combat.CombatFX.Play(CowMeat.Combat.CombatFX.Sfx.Charge, mouth, 0.9f);

        /// <summary>During the charge (u 0..1): energy particles converge on the mouth, denser as it fills.</summary>
        public void ChargeFx(Vector3 mouth, float u) =>
            CowMeat.Combat.CombatFX.Charge(mouth, Color.Lerp(beamColor, Color.white, 0.35f), u);

        /// <summary>Beam start: muzzle flash, light camera kick, looping beam sound (stopped by HideBeam).</summary>
        public void BeginFire(Vector3 mouth)
        {
            CowMeat.Combat.CombatFX.Flash(mouth, beamColor, 12f, 120f, 0.3f);
            CowMeat.Player.ThirdPersonCamera.Shake(1.2f, 0.3f);
            loop = CowMeat.Combat.CombatFX.StartLoop(CowMeat.Combat.CombatFX.Sfx.BeamLoop, transform, 0.5f);
        }

        public void ShowAim(Vector3 from, Vector3 to, bool locked)
        {
            if (!aimLine) return;
            aimLine.enabled = true;
            aimLine.SetPosition(0, from);
            aimLine.SetPosition(1, to);
            bool blink = locked && Mathf.Repeat(Time.time * 16f, 1f) < 0.5f;
            var col = locked ? (blink ? Color.white : lockColor) : aimColor;
            aimLine.startColor = col;
            aimLine.endColor = col;
            float wdt = locked ? 1.2f : 0.5f;
            aimLine.startWidth = wdt;
            aimLine.endWidth = wdt;
        }

        public void HideAim()
        {
            if (aimLine) aimLine.enabled = false;
        }

        /// <summary>Charge glow at the mouth (0..1).</summary>
        public void SetMouthGlow(Vector3 mouthPos, float amount)
        {
            if (!mouthLight) return;
            mouthLight.enabled = amount > 0.01f;
            mouthLight.transform.position = mouthPos;
            mouthLight.intensity = amount * 8f;
            mouthLight.color = beamColor;
        }

        public void ShowBeam(Vector3 from, Vector3 to, bool impactVisible)
        {
            float flicker = Random.Range(0.85f, 1.15f);
            foreach (var lr in new[] { coreLine, glowLine })
            {
                if (!lr) continue;
                lr.enabled = true;
                lr.SetPosition(0, from);
                lr.SetPosition(1, to);
            }
            if (coreLine)
            {
                coreLine.startWidth = coreWidth * 0.7f * flicker;
                coreLine.endWidth = coreWidth * flicker;
                coreLine.startColor = Color.Lerp(beamColor, Color.white, 0.6f);
                coreLine.endColor = coreLine.startColor;
            }
            if (glowLine)
            {
                glowLine.startWidth = glowWidth * 0.6f * flicker;
                glowLine.endWidth = glowWidth * flicker;
                var g = beamColor;
                g.a = 0.45f;
                glowLine.startColor = g;
                glowLine.endColor = g;
            }
            if (impactVisible && Time.time >= nextImpactFx)
            {
                nextImpactFx = Time.time + 0.08f;
                CowMeat.Combat.CombatFX.Sparks(to, Color.Lerp(beamColor, Color.white, 0.3f), 8, 35f);
                CowMeat.Destruction.DebrisManager.Instance.EmitDust(to, 5f, 3);
            }
            if (impact)
            {
                impact.gameObject.SetActive(impactVisible);
                impact.position = to;
                impact.localScale = Vector3.one * impactSize * Random.Range(0.75f, 1.25f);
            }
            if (impactLight)
            {
                impactLight.enabled = true;
                impactLight.transform.position = to - (to - from).normalized * 3f;
                impactLight.intensity = Random.Range(5f, 8f);
                impactLight.color = beamColor;
            }
            SetMouthGlow(from, 1f);
        }

        public void HideBeam()
        {
            if (coreLine) coreLine.enabled = false;
            if (glowLine) glowLine.enabled = false;
            if (impact) impact.gameObject.SetActive(false);
            if (impactLight) impactLight.enabled = false;
            if (mouthLight) mouthLight.enabled = false;
            if (loop) loop.Stop();
            HideOrb();
        }

        public void HideAll()
        {
            HideAim();
            HideBeam();
        }
    }
}
