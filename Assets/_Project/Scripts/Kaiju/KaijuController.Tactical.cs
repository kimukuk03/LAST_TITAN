using System.Collections.Generic;
using CowMeat.Combat;
using CowMeat.Destruction;
using UnityEngine;

namespace CowMeat.Kaiju
{
    /// <summary>
    /// Revision08 tactical attack choice (tacticalAI on). Every candidate attack that is physically possible right now
    /// (cooldown ready, limbs it needs working, range / angle) gets a utility score from the situation:
    ///   near (closeRange)  melee first - claw in front, tail to the side / behind, grab when the robot lingers in front,
    ///                      ground slam when it keeps hitting from close; roar as a pressure / counter breaker.
    ///   mid (midRange)     ram (through buildings, BuildingBreach - ramBreakWalls) and the chase walk; the beam is
    ///                      down-weighted here so the kaiju does not stand still and shoot.
    ///   far / fleeing      beam first (the robot moving away for fleeTime, or shooting from range), throw second.
    ///   robot in the air   ground-only attacks (slam, ram, grab) drop out, beam / throw weigh airWeight more; the throw
    ///                      aims part-way toward where it comes down. The repeat penalty keeps it from beam-spamming.
    /// Disabled limbs remove the attacks that need them (claw / grab / throw need an arm, ram needs both legs, slam one);
    /// the head stagger's beam lockout stays (nextBeamTime). Scores are multiplied by repeatPenalty per use among the
    /// last three attacks (third time in a row impossible); the pick is a weighted draw over the squared scores, so the
    /// best fit usually wins but not always. Leads on a moving robot are partial (leadFactor, clamped to maxLead).
    /// Decisions are only taken from the chase (never while an attack runs), at the attacks' normal cooldowns.
    /// </summary>
    public partial class KaijuController
    {
        // ------------------------------------------------------------------ Revision21 tempo
        // Measured before (56 s, robot placed front / flank / behind / mid / far / fleeing): 24 % of the time in the
        // post-attack rest (0.9-1.6 s, standing still) and long walks when far. Telegraphs, windups, damage and attack
        // cooldowns are unchanged; only the dead time between attacks shrinks and the choice reads the situation better.
        [Header("Revision21 tempo (less standing around)")]
        public bool r21Tempo = true;
        [Tooltip("Normal post-attack rest x this. Deliberate openings (whiffed ram / grab, rests of 1.7 s or more) keep their length.")]
        public float r21RecoverScale = 0.65f;
        [Tooltip("Rest x this again when the attack connected - the kaiju keeps the pressure on.")]
        public float r21HitRecoverScale = 0.75f;
        [Tooltip("Turn speed x this while the robot is more than 60 deg off to the side / behind.")]
        public float r21TurnBoost = 1.6f;
        [Tooltip("Walk speed x this while the robot is beyond midRange or running away (pursuit stride).")]
        public float r21PursuitScale = 1.4f;
        [Tooltip("After a melee attack that connected: claw / tail / grab scores x this for r21FollowUpWindow s (combo).")]
        public float r21FollowUpBoost = 1.5f, r21FollowUpWindow = 2.5f;
        private float followUpUntil = -1f;

        private static bool IsMelee(KaijuState s) =>
            s == KaijuState.ClawWindup || s == KaijuState.TailWindup || s == KaijuState.GrabWindup || s == KaijuState.SlamWindup;

        /// <summary>Rest multiplier for Recover(min, max): shorter normal rests, shorter still after a hit (+ follow-up window).</summary>
        private float R21RestFactor(float max)
        {
            if (!r21Tempo || max >= 1.7f) return 1f;
            float k = r21RecoverScale;
            bool connected = FirstContactTime >= 0f && FirstContactTime >= AttackStartTime;
            if (connected)
            {
                k *= r21HitRecoverScale;
                if (IsMelee(lastAttack)) followUpUntil = Time.time + r21FollowUpWindow;
            }
            return k;
        }

        /// <summary>During a rest the body stays alive: it turns to the robot and edges in (no attack starts here).</summary>
        private Vector3 RecoverDrift(float dt)
        {
            if (!HasTarget()) return Vector3.zero;
            var to = Flat(Target.transform.position - transform.position);
            TurnToward(to, turnSpeed * 0.8f, dt);
            float dist = to.magnitude, angle = Vector3.Angle(transform.forward, to);
            if (dist <= stopDistance + 6f || angle > 50f) return Vector3.zero;
            return transform.forward * walkSpeed * MoveFactor * 0.35f;
        }

        private readonly KaijuState[] recent = { KaijuState.Idle, KaijuState.Idle, KaijuState.Idle };
        private int recentIndex;
        private Vector3 robotVel, lastRobotPos;
        private bool robotSeen;
        private float radialSpeed, fleeTimer, robotAttackTimer, robotRangedTimer;
        private readonly List<(KaijuState state, float score)> scored = new List<(KaijuState, float)>();

        /// <summary>Robot behaviour from what it does (not its inputs): velocity, closing / fleeing, attacking, shooting.</summary>
        private void ObserveRobot(float dt)
        {
            if (!HasTarget() || dt <= 0f) { robotSeen = false; return; }
            var p = Target.transform.position;
            if (!robotSeen) { lastRobotPos = p; robotSeen = true; }
            var v = (p - lastRobotPos) / dt;
            lastRobotPos = p;
            if (v.magnitude > 300f) v = robotVel; // teleport / reset
            robotVel = Vector3.Lerp(robotVel, v, 1f - Mathf.Exp(-6f * dt));
            // the robot's own motion along the kaiju -> robot line (+ = moving away); the kaiju's walk does not count
            var away = Flat(p - transform.position);
            float radial = away.sqrMagnitude > 1f ? Vector3.Dot(Flat(robotVel), away.normalized) : 0f;
            radialSpeed = Mathf.Lerp(radialSpeed, radial, 1f - Mathf.Exp(-4f * dt));
            fleeTimer = radialSpeed > fleeSpeed ? fleeTimer + dt : Mathf.Max(0f, fleeTimer - dt * 2f);
            var r = Robot;
            bool attacking = r && (r.IsAttacking || r.IsCharging || r.IsBoostPunching);
            robotAttackTimer = attacking ? 1.5f : Mathf.Max(0f, robotAttackTimer - dt);
            bool shooting = r && (r.IsAiming || r.IsMissileAiming);
            robotRangedTimer = shooting ? 2f : Mathf.Max(0f, robotRangedTimer - dt);
        }

        /// <summary>The robot's position plus a partial lead for something arriving at <paramref name="speed"/> m/s.</summary>
        private Vector3 AimPointWithLead(float speed)
        {
            if (!HasTarget()) return transform.position + transform.forward * 10f;
            var p = Target.transform.position;
            if (!tacticalAI) return p;
            float tt = FlatDistance() / Mathf.Max(10f, speed);
            return p + Vector3.ClampMagnitude(Flat(robotVel) * tt * leadFactor, maxLead);
        }

        private static readonly Collider[] BreachBuf = new Collider[256];
        private static readonly HashSet<CowMeat.City.Building> BreachBuildings = new HashSet<CowMeat.City.Building>();

        /// <summary>
        /// Opens the building in front of the charging body (same breach system as the robot's Q): wall / roof panels and
        /// destructible pieces in a box the size of the kaiju's capsule just ahead are knocked out. Returns pieces broken.
        /// Whatever is left still blocks the controller.
        /// </summary>
        private int BreachAhead(Vector3 dir)
        {
            float r = cc.radius, h = cc.height;
            var center = transform.position + Vector3.up * (h * 0.5f) + dir * (r + 6f);
            var half = new Vector3(r + 3f, h * 0.5f + 4f, 8f);
            var rot = Quaternion.LookRotation(dir);
            const int Solid = CombatLayers.WorldMask & ~(1 << CombatLayers.Ground);
            int n = Physics.OverlapBoxNonAlloc(center, half, BreachBuf, rot, Solid, QueryTriggerInteraction.Ignore);
            if (n == 0) return 0;
            var region = new Bounds(center, Vector3.zero);
            for (int i = 0; i < 8; i++)
                region.Encapsulate(center + rot * new Vector3((i & 1) == 0 ? -half.x : half.x, (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z));
            BreachBuildings.Clear();
            int broken = 0;
            for (int i = 0; i < n; i++)
            {
                var c = BreachBuf[i];
                if (!c) continue;
                var piece = c.GetComponent<DestructiblePiece>();
                if (piece)
                {
                    if (piece.IsIntact && piece.Structure.DamagePiece(piece, piece.Health + 1f, dir * 20f + Vector3.up * 4f, true)) broken++;
                    continue;
                }
                var b = c.GetComponentInParent<CowMeat.City.Building>();
                if (b) BreachBuildings.Add(b);
            }
            CowMeat.City.BuildingBreach.IgnoreForRubble = cc;
            foreach (var b in BreachBuildings) broken += CowMeat.City.BuildingBreach.For(b).Breach(region, dir);
            CowMeat.City.BuildingBreach.IgnoreForRubble = null;
            return broken;
        }

        private float RecentUses(KaijuState s)
        {
            int n = 0;
            foreach (var r in recent) if (r == s) n++;
            return n;
        }

        private void Score(KaijuState s, float score)
        {
            if (score <= 0f) return;
            float uses = RecentUses(s);
            if (s == lastAttack && repeatCount >= 1) return; // never three times in a row
            score *= Mathf.Pow(repeatPenalty, uses);
            if (score >= minAttackScore) scored.Add((s, score)); // a poor fit: better to keep closing in / repositioning
        }

        private bool ChooseAttackTactical(float dist, float angle, bool start = true)
        {
            float now = Time.time;
            var robot = Robot;
            bool air = robotAirTime > airborneAvoidGround * 0.5f;
            bool locked = now < knockLockUntil || (robot && robot.IsKnockedBack);
            bool near = dist < closeRange, mid = !near && dist < midRange, far = dist >= midRange;
            bool fleeing = fleeTimer >= fleeTime;
            bool closing = radialSpeed < -fleeSpeed;
            bool pressured = robotAttackTimer > 0f || recentDamage > roarCounterDamage * 0.6f;
            bool ranged = robotRangedTimer > 0f && !near;
            bool los = HasLineOfSight();
            bool front = angle < 40f, flank = angle > 65f;
            bool arm = !BothArmsOut;
            float armK = AnyArmOut ? 0.6f : 1f;
            // Revision21: a melee hit just landed -> keep attacking up close (combo); see R21RestFactor
            float follow = r21Tempo && now < followUpUntil ? r21FollowUpBoost : 1f;
            scored.Clear();

            // --- near: melee by where the robot is relative to the body
            // the kaiju's counter after the robot's two hits: answer in melee at once
            bool counter = CowMeat.Combat.MeleeExchange.Instance && CowMeat.Combat.MeleeExchange.Instance.KaijuCounterLeft > 0f;
            if (arm && dist < clawRange && angle < 45f)
                Score(KaijuState.ClawWindup, 3f * meleeWeight * (front ? 1.4f : 0.7f) * armK * (air ? 0.35f : 1f) * (counter ? 1.8f : 1f) * follow);
            if (now >= nextTailTime && dist < tailRange)
                Score(KaijuState.TailWindup, 3f * meleeWeight * (flank ? 2.2f : angle > 40f ? 1f : 0.3f) * (AnyArmOut ? 1.4f : 1f) * (air ? 0.5f : 1f) * follow);
            if (arm && now >= nextGrabTime && !locked && !air && dist < grabRange && angle < 35f && robot && robot.CanBeGrabbed)
                Score(KaijuState.GrabWindup, 3f * meleeWeight * (0.35f + Mathf.Clamp01(closeTime / 2f) * 1.4f) * (AnyArmOut ? 0.5f : 1f) * follow);
            if (!r9Combat && now >= nextSlamTime && !locked && !air && LegsOut < 2 && dist < clawRange * 1.25f)
                Score(KaijuState.SlamWindup, 3f * meleeWeight * (0.45f + (pressured ? 1.2f : 0f) + (closeTime > 2f ? 0.4f : 0f)));
            if (!r9Combat && now >= nextRoarTime && !locked && dist < roarRange * 0.85f && (closeTime > roarPressureTime || recentDamage > roarCounterDamage))
                Score(KaijuState.RoarWindup, 3f * meleeWeight * (Health.Ratio <= 0.5f ? 1.8f : 1f) * (pressured ? 1.3f : 1f));

            // --- mid: charge in (through buildings when ramBreakWalls > 0)
            if (now >= nextRamTime && !locked && !air && LegsOut == 0 && dist > ramMinRange && dist < ramMaxRange * 1.4f && angle < 25f)
            {
                bool clear = RamPathClear();
                if (clear || ramBreakWalls > 0)
                    Score(KaijuState.RamWindup, 3f * ramWeight * (mid ? 1.5f : 0.6f) * (fleeing ? 1.3f : 1f) * (closing ? 0.45f : 1f) * (clear ? 1f : 0.8f)
                                                * (r21Tempo && !los ? 1.25f : 1f)); // R21: buildings in the way -> go through them
            }

            // --- far / fleeing / shooting from range / airborne: beam, throw
            if (now >= nextBeamTime && angle < 50f && (dist > beamMinRange || (dist > beamLosMinRange && los)))
            {
                // mid range: close the distance (walk / ram) unless the robot runs, shoots from range or flies
                bool midChase = mid && !fleeing && !ranged && !air;
                // R21: up close the beam only answers a robot in the air / shooting from range - otherwise step in and claw
                float k = near ? (r21Tempo ? (air || ranged ? 0.5f : 0f) : 0.25f) : midChase ? 0.18f : mid ? 0.6f : 1.4f;
                if (fleeing) k *= 2.4f;
                if (ranged) k *= 1.6f;
                if (air) k *= airWeight;
                if (LegsOut > 0) k *= 1.4f; // slow on its legs: keep the robot at bay from here
                if (r21Tempo)
                {
                    if (!los && !near) k *= 0.45f;          // R21: a building blocks the line - the beam would hit the wall
                    if (closing && !fleeing && !air) k *= 0.5f; // R21: it is coming in anyway - get ready for melee instead
                }
                Score(KaijuState.BeamCharge, 3f * beamWeight * k);
            }
            if (arm && now >= nextThrowTime && !locked && dist > throwMinRange && dist < throwMaxRange && angle < 60f && los)
                Score(KaijuState.ThrowPickup, 2f * (far ? 1f : mid ? (fleeing || ranged || air ? 1f : 0.25f) : 0.3f) * (air ? airWeight * 0.8f : 1f) * (fleeing ? 1.2f : 1f) * (LegsOut > 0 ? 1.3f : 1f)
                                                * (r21Tempo && closing ? 0.5f : 1f)); // R21: no wind-up throw at a robot that is closing in

            if (scored.Count == 0) { LastDecision = (mid ? "MID: chase" : near ? "NEAR: reposition" : "FAR: chase") + " (no attack fits)"; return false; }
            float total = 0f;
            foreach (var o in scored) total += o.score * o.score;
            float pick = Random.value * total;
            var choice = scored[scored.Count - 1].state;
            foreach (var o in scored)
            {
                pick -= o.score * o.score;
                if (pick <= 0f) { choice = o.state; break; }
            }
            var sb = new System.Text.StringBuilder();
            sb.Append(near ? "NEAR" : mid ? "MID" : "FAR").Append(fleeing ? " flee" : closing ? " closing" : "").Append(air ? " air" : "")
              .Append(pressured ? " pressed" : "").Append(ranged ? " ranged" : "").Append(los ? "" : " noLOS").Append(follow > 1f ? " combo" : "").Append(" | ");
            foreach (var o in scored) sb.Append(Short(o.state)).Append(' ').Append(o.score.ToString("0.0")).Append("  ");
            sb.Append("-> ").Append(Short(choice));
            LastDecision = sb.ToString();
            if (!start) return true;

            switch (choice)
            {
                case KaijuState.ClawWindup: StartAttack(ClawSequence(), choice); break;
                case KaijuState.TailWindup: StartAttack(TailRoutine(), choice); break;
                case KaijuState.SlamWindup: StartAttack(SlamRoutine(), choice); break;
                case KaijuState.RoarWindup: StartAttack(RoarRoutine(), choice); break;
                case KaijuState.BeamCharge: StartAttack(BeamRoutine(), choice); break;
                case KaijuState.RamWindup: StartAttack(RamRoutine(), choice); break;
                case KaijuState.ThrowPickup: StartAttack(ThrowRoutine(), choice); break;
                case KaijuState.GrabWindup: StartAttack(GrabRoutine(), choice); break;
            }
            return true;
        }

        private static string Short(KaijuState s)
        {
            switch (s)
            {
                case KaijuState.ClawWindup: return "Claw";
                case KaijuState.TailWindup: return "Tail";
                case KaijuState.GrabWindup: return "Grab";
                case KaijuState.SlamWindup: return "Slam";
                case KaijuState.RoarWindup: return "Roar";
                case KaijuState.RamWindup: return "Ram";
                case KaijuState.BeamCharge: return "Beam";
                case KaijuState.ThrowPickup: return "Throw";
            }
            return s.ToString();
        }

        /// <summary>Test seam: the scores / pick for the current situation at this distance / angle, nothing is started.</summary>
        public string DebugScores(float dist, float angle)
        {
            var saved = LastDecision;
            ChooseAttackTactical(dist, angle, false);
            var result = LastDecision;
            LastDecision = saved;
            return result;
        }
    }
}
