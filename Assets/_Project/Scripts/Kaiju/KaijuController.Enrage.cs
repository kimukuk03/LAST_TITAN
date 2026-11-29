using System.Collections;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// Revision13 phase 2 (enrage). The first time the kaiju's HP falls to enrageHealthRatio (50 %), whatever it is doing
    /// ends safely (same clean-up as a cancelled attack), it plants, rears its head and roars (a cinematic roar: no damage,
    /// no knockback), red glow / heat start and the battle music switches; then it fights on with the same tactical AI:
    /// shorter rests, faster chase, ~10 % faster melee (claw / tail timings scale, the clips follow them - hit frames stay
    /// in sync). Beam charge, damage, HP and weak-point durability are untouched. Once per battle (a scene reload resets
    /// it). Stuns arriving during the roar are applied right after it (leg / head disables keep their effect); death ends
    /// it at once (the victory flow takes over).
    /// </summary>
    public partial class KaijuController
    {
        [Header("Phase 2: enrage (Revision13)")]
        public bool enrageEnabled = false;
        [Range(0.1f, 0.9f)] public float enrageHealthRatio = 0.5f;
        [Tooltip("Rest after an attack x this (0.8 = 20 % shorter).")]
        public float enrageRestScale = 0.8f;
        [Tooltip("Walk / chase speed x this.")]
        public float enrageMoveScale = 1.15f;
        [Tooltip("Claw / tail wind-up and strike timings / this (1.1 = ~10 % faster; the clips speed up with them).")]
        public float enrageMeleeSpeed = 1.1f;
        [Tooltip("Cinematic roar: plant, head up + roar, settle back into the stance (s).")]
        public float enrageHalt = 0.35f, enrageRoar = 1.6f, enrageSettle = 0.55f;

        /// <summary>Phase 2 reached (stays true for the rest of the battle).</summary>
        public bool IsEnraged { get; private set; }
        /// <summary>The enrage roar is playing right now.</summary>
        public bool IsEnraging => State == KaijuState.Enrage;
        /// <summary>Raised once when the enrage roar starts (battle music, HUD).</summary>
        public static event System.Action<KaijuController> EnrageStarted;

        private bool enragePending;
        private bool hasPendingStun;
        private float pStunSeconds, pStunSpeed, pStunHead;
        private Vector3 pStunDir;
        private bool pStunKnock;
        // phase-1 values (restored by ResetEnrage, used by the VFX lab to replay it)
        private float baseWalk = -1f, baseClawW, baseClawA, baseClawLW, baseClawLA, baseClawGap, baseTailW, baseTailS;

        private float RestScale => IsEnraged ? enrageRestScale : 1f;

        /// <summary>HP check after every hit (OnDamaged).</summary>
        private void CheckEnrage()
        {
            if (!enrageEnabled || IsEnraged || enragePending || State == KaijuState.Dead || CombatGameManager.BattleOver) return;
            if (Health == null || Health.IsDead || Health.Ratio > enrageHealthRatio) return;
            enragePending = true; // starts as soon as the kaiju is free (now, or when a stun it is in ends)
            TryBeginEnrage();
        }

        private void TryBeginEnrage()
        {
            if (!enragePending || State == KaijuState.Dead || cinematic || CombatGameManager.BattleOver) return;
            if (State == KaijuState.Stagger) return; // a stun / knock-down finishes first (Update retries)
            enragePending = false;
            BeginEnrage();
        }

        /// <summary>Lab / VFX tools: start the phase-2 transition now (ignores the HP threshold).</summary>
        public void ForceEnrage()
        {
            if (State == KaijuState.Dead) return;
            if (IsEnraged) ResetEnrage();
            enragePending = false;
            BeginEnrage();
        }

        /// <summary>Lab / VFX tools: back to phase 1 (timings, visuals).</summary>
        public void ResetEnrage()
        {
            if (State == KaijuState.Enrage) LabCancel();
            if (baseWalk >= 0f)
            {
                walkSpeed = baseWalk;
                clawWindup = baseClawW; clawActive = baseClawA; clawLeftWindup = baseClawLW; clawLeftActive = baseClawLA;
                clawComboGap = baseClawGap; tailWindup = baseTailW; tailSwingTime = baseTailS;
            }
            IsEnraged = false;
            enragePending = false;
            hasPendingStun = false;
            if (rig) rig.enrage = 0f;
        }

        private void BeginEnrage()
        {
            // end whatever was going on, safely (same as a cancelled attack: held robot / chunk dropped, beam off)
            StopAllCoroutines();
            extraMove = Vector3.zero;
            pushVel = Vector3.zero;
            RamSpeedNow = 0f;
            if (IsBeamActive || (beam && State == KaijuState.BeamFire)) nextBeamTime = Time.time + beamCooldown;
            if (beam) beam.HideAll();
            if (heldChunk) { heldChunk.Drop(); heldChunk = null; }
            DropHeldRobot();
            ClawTrails(false);
            if (rig)
            {
                rig.armRaise = rig.armStrike = rig.tailLift = rig.tailCoil = rig.redFlash = rig.jawOpen = rig.spineGlow = 0f;
                rig.beamRear = 0f;
                rig.aimWeight = 0f;
                rig.ramCrouch = 0f;
                rig.swipeT = -1f;
            }
            StartCoroutine(EnrageRoutine());
        }

        private void ApplyEnrageStats()
        {
            if (baseWalk < 0f)
            {
                baseWalk = walkSpeed;
                baseClawW = clawWindup; baseClawA = clawActive; baseClawLW = clawLeftWindup; baseClawLA = clawLeftActive;
                baseClawGap = clawComboGap; baseTailW = tailWindup; baseTailS = tailSwingTime;
            }
            float m = Mathf.Max(0.1f, enrageMeleeSpeed);
            walkSpeed = baseWalk * enrageMoveScale;
            clawWindup = baseClawW / m; clawActive = baseClawA / m;
            clawLeftWindup = baseClawLW / m; clawLeftActive = baseClawLA / m;
            clawComboGap = baseClawGap / m;
            tailWindup = baseTailW / m; tailSwingTime = baseTailS / m;
            IsEnraged = true;
        }

        private IEnumerator EnrageRoutine()
        {
            State = KaijuState.Enrage;
            ApplyEnrageStats();
            EnrageStarted?.Invoke(this);

            // 1) plant: the body stops, squares up to the robot
            float t = 0f;
            while (t < enrageHalt)
            {
                t += Time.deltaTime;
                extraMove = Vector3.zero;
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed, Time.deltaTime);
                if (rig) rig.beamRear = 0.25f * (t / enrageHalt);
                yield return null;
            }

            // 2) head up, jaws wide, the roar: red light floods in, dust + an energy wave roll out (visual only)
            CombatFX.Play(CombatFX.Sfx.Roar, Mouth.position, 1f, 0.75f);
            CombatFX.Play(CombatFX.Sfx.Heavy, Mouth.position, 0.9f, 0.5f);
            var ground = GroundPoint(transform.position);
            float mh = Mouth.position.y - ground.y;
            KaijuAttackFX.Ring(ground, 10f, 140f, 110f, new Color(1f, 0.25f, 0.12f, 1f), 6f, mh * 0.75f, false);
            KaijuAttackFX.Ring(ground, 8f, 120f, 85f, new Color(1f, 0.55f, 0.35f, 0.9f), 5f, mh * 0.35f, false);
            KaijuAttackFX.Ring(ground, 6f, 110f, 70f, new Color(0.85f, 0.75f, 0.6f, 0.9f), 8f, 2f, true);
            KaijuAttackFX.Burst(Mouth.position + transform.forward * 5f, new Color(1f, 0.3f, 0.15f), 26f, 0.25f);
            DebrisManager.Instance.EmitCloud(ground + Vector3.up * 3f, 28f, 14, 18f);
            KaijuShockwave.ShakeAt(Mouth.position, 2.2f, 0.8f);
            t = 0f;
            float nextFx = 0f;
            while (t < enrageRoar)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / enrageRoar);
                extraMove = Vector3.zero;
                if (rig)
                {
                    // head thrown up (rear), jaw wide, a shudder through the body; the red glow ramps in
                    rig.beamRear = Mathf.Lerp(0.25f, 1f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u * 3f))) - 0.15f * Mathf.Clamp01((u - 0.8f) * 5f);
                    rig.jawOpen = Mathf.Clamp01(u * 4f) * (1f - 0.3f * Mathf.Clamp01((u - 0.85f) * 6f));
                    rig.enrage = Mathf.Max(rig.enrage, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u * 1.6f)));
                    rig.HitFrom(transform.right * (Mathf.Sin(t * 41f) > 0f ? 1f : -1f), 0.12f); // shudder
                }
                if (t >= nextFx)
                {
                    nextFx = t + 0.18f;
                    var m = Mouth.position;
                    CombatFX.Sparks(m + transform.forward * 3f, new Color(1f, 0.35f, 0.2f), 10, 35f);
                    if (u < 0.7f) DebrisManager.Instance.EmitDust(ground + Random.insideUnitSphere * 25f + Vector3.up * 2f, 10f, 2);
                }
                yield return null;
            }

            // 3) back down into a lower, more aggressive stance and back to the fight
            t = 0f;
            while (t < enrageSettle)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / enrageSettle);
                if (rig) { rig.beamRear = Mathf.Lerp(0.85f, 0f, u); rig.jawOpen = Mathf.Lerp(0.7f, 0f, u); rig.enrage = 1f; }
                if (HasTarget()) TurnToward(Flat(Target.transform.position - transform.position), turnSpeed, Time.deltaTime);
                yield return null;
            }
            if (rig) { rig.beamRear = 0f; rig.jawOpen = 0f; }
            State = KaijuState.Chase;
            if (hasPendingStun)
            {
                // a disable / head hit that landed during the roar takes effect now (nothing is lost)
                hasPendingStun = false;
                Stun(pStunSeconds, pStunDir, pStunSpeed, pStunHead, pStunKnock);
            }
        }

        /// <summary>Stun requested during the roar: kept and applied when the roar ends. True = deferred.</summary>
        private bool DeferStunDuringEnrage(float seconds, Vector3 pushDir, float pushSpeed, float headDown, bool knockDown)
        {
            if (State != KaijuState.Enrage) return false;
            if (!hasPendingStun) { pStunSeconds = 0f; pStunKnock = false; }
            hasPendingStun = true;
            if (seconds >= pStunSeconds || knockDown)
            {
                pStunDir = pushDir; pStunSpeed = pushSpeed; pStunHead = headDown;
            }
            pStunSeconds = Mathf.Max(pStunSeconds, seconds);
            pStunKnock = pStunKnock || knockDown; // a leg knock-down is never lost
            return true;
        }
    }
}
