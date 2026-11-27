using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision09 melee exchange ("2-hit trade") between the titan and the kaiju. Only real melee hits count (robot jabs /
    /// finisher / charge punch; kaiju claw / tail) - guns, missiles, beam, Q and X do not.
    ///
    ///   Whoever lands the first melee hit owns the exchange:
    ///     hit 1  the defender is staggered for firstHitStun (kaiju: its attack is interrupted; robot: no new attack /
    ///            dash for that long) - enough to connect a second blow, not a guarantee (a dash still dodges it).
    ///     hit 2  a clear reaction, then the turn passes: the attacker recovers for attackerRecovery (robot: no new punch
    ///            combo; kaiju: no new attack) and the defender gets counterWindow of priority (robot: its hits always
    ///            interrupt the kaiju; kaiju: super armour against normal punches, may attack at once).
    ///     hit 3+ (the combo's finisher) damages but never staggers: no infinite lock.
    ///   The exchange resets when the two are further apart than resetDistance or nobody landed a melee hit for resetTime,
    ///   and on knockback / grab / death / battle end. Priority is a chance to act first, never invulnerability.
    /// Lives on the CombatGameManager (battle) or the attack lab object; without it every hit works as before.
    /// </summary>
    public class MeleeExchange : MonoBehaviour
    {
        public static MeleeExchange Instance { get; private set; }

        [Tooltip("Stagger of the defender after the first melee hit (s).")]
        public float firstHitStun = 0.35f;
        [Tooltip("After landing the second hit the attacker cannot start a new attack for this long (s).")]
        public float attackerRecovery = 0.45f;
        [Tooltip("The defender's counter priority after the second hit (s).")]
        public float counterWindow = 0.6f;
        [Tooltip("No melee hit for this long resets the exchange (s).")]
        public float resetTime = 2.2f;
        [Tooltip("Further apart than this (m, centre to centre) resets the exchange.")]
        public float resetDistance = 95f;

        public enum Side { None, Player, Kaiju }
        public Side Attacker { get; private set; } = Side.None;
        public int Hits { get; private set; }
        private float lastHit = -99f;
        private float playerRecoverUntil, kaijuRecoverUntil, playerCounterUntil, kaijuCounterUntil;

        /// <summary>Result of a melee hit for the one who was hit.</summary>
        public enum Reaction { Stagger, Heavy, Armored }

        private void OnEnable() => Instance = this;
        private void OnDisable() { if (Instance == this) Instance = null; }

        public float PlayerCounterLeft => Mathf.Max(0f, playerCounterUntil - Time.time);
        public float KaijuCounterLeft => Mathf.Max(0f, kaijuCounterUntil - Time.time);
        public float PlayerRecoverLeft => Mathf.Max(0f, playerRecoverUntil - Time.time);
        public float KaijuRecoverLeft => Mathf.Max(0f, kaijuRecoverUntil - Time.time);

        /// <summary>The robot may start a new punch combo (not in its post-exchange recovery).</summary>
        public static bool PlayerMayStartCombo => !Instance || Time.time >= Instance.playerRecoverUntil;
        /// <summary>The kaiju may start a new attack (not recovering, not during the robot's counter window).</summary>
        public static bool KaijuMayAttack => !Instance || (Time.time >= Instance.kaijuRecoverUntil && Time.time >= Instance.playerCounterUntil);

        public void ResetExchange()
        {
            Attacker = Side.None;
            Hits = 0;
        }

        private void Update()
        {
            if (Attacker == Side.None) return;
            if (Time.time - lastHit > resetTime || CombatGameManager.BattleOver) { ResetExchange(); return; }
            var r = CowMeat.Player.PlayerRobotController.Instance;
            var k = CowMeat.Kaiju.KaijuController.Instance;
            if (!r || !k || r.IsDead || k.IsDead || r.IsGrabbed || r.IsKnockedBack) { ResetExchange(); return; }
            var d = r.transform.position - k.transform.position;
            d.y = 0f;
            if (d.magnitude > resetDistance) ResetExchange();
        }

        private void Count(Side s)
        {
            if (Attacker != s) { Attacker = s; Hits = 0; }
            Hits++;
            lastHit = Time.time;
        }

        /// <summary>The robot's punch / kick / charge punch landed on the kaiju. Returns how the kaiju reacts.</summary>
        public Reaction PlayerMeleeHit()
        {
            float now = Time.time;
            // the kaiju earned the counter: normal punches do not stop it (it still shows the hit)
            if (now < kaijuCounterUntil) { lastHit = now; return Reaction.Armored; }
            Count(Side.Player);
            if (Hits == 1) return Reaction.Stagger;
            if (Hits == 2)
            {
                playerRecoverUntil = now + attackerRecovery;
                kaijuCounterUntil = now + counterWindow;
                playerCounterUntil = 0f;
                ResetExchange();
                lastHit = now;
                return Reaction.Heavy;
            }
            return Reaction.Armored;
        }

        /// <summary>A kaiju claw / tail landed on the robot. Returns how the robot reacts.</summary>
        public Reaction KaijuMeleeHit()
        {
            float now = Time.time;
            Count(Side.Kaiju);
            if (Hits == 1) return Reaction.Stagger;
            if (Hits == 2)
            {
                kaijuRecoverUntil = now + attackerRecovery;
                playerCounterUntil = now + counterWindow;
                kaijuCounterUntil = 0f;
                ResetExchange();
                lastHit = now;
                return Reaction.Heavy;
            }
            return Reaction.Armored;
        }

        /// <summary>The robot's counter window is running: its hits always interrupt the kaiju.</summary>
        public static bool PlayerHasCounter => Instance && Time.time < Instance.playerCounterUntil;

        /// <summary>Readout for the attack lab / HUD debugging.</summary>
        public string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(Attacker == Side.None ? "exchange: free" : $"exchange: {Attacker.ToString().ToUpper()} {Hits}/2");
            if (KaijuCounterLeft > 0f) sb.Append($"   KAIJU COUNTER {KaijuCounterLeft:0.00}s");
            if (PlayerCounterLeft > 0f) sb.Append($"   TITAN COUNTER {PlayerCounterLeft:0.00}s");
            if (PlayerRecoverLeft > 0f) sb.Append($"   titan recovering {PlayerRecoverLeft:0.00}s");
            if (KaijuRecoverLeft > 0f) sb.Append($"   kaiju recovering {KaijuRecoverLeft:0.00}s");
            return sb.ToString();
        }
    }
}
