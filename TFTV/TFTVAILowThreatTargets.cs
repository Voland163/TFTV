using Base.AI;
using HarmonyLib;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections.Generic;
using TFTV.TFTVUI.Tactical;

namespace TFTV
{
    /// <summary>
    /// Enemies who will barely act on their next turn are a lower priority for the AI.
    ///
    /// Vanilla scores an attack by expected damage, visible parts and a threat weight built from past fighting; no
    /// status counts. A soldier frozen by paralysis stands in the open with every part showing, so he was the best
    /// target on the board even for chip damage, and a stunned soldier (1 Action Point left next turn) scored like
    /// a healthy one. User decision 2026-12-05: stun, and paralysis at 50% or more, make a target less of a
    /// priority. Such a target's attack score is halved unless the attack is expected to kill: a sure kill is
    /// still worth taking. TFTV's squad planner applies the same discount to the health a focus pass would take
    /// off (TFTVAISquadFocus).
    ///
    /// Fully paralysed Pandorans are left out of target lists altogether for every non-Pandoran faction, and every
    /// fully paralysed enemy for Phoenix and its friends (TFTVArtOfCrab ParalysedCaptureTargets); this covers the
    /// rest, for every faction.
    /// </summary>
    internal static class TFTVAILowThreatTargets
    {
        internal const float ScoreFactor = 0.5f;

        /// <summary>Paralysis takes Action Points in quarter steps; from here on it takes half or more.</summary>
        private const float ParalysisShare = 0.5f;

        /// <summary>A stun this strong or stronger (TFTV's stun takes 75%) leaves about 1 Action Point.</summary>
        private const float StunShare = 0.5f;

        private static readonly HashSet<TacticalActorBase> LoggedThisTurn = new HashSet<TacticalActorBase>();
        private static int _scaledThisTurn;

        internal static void ClearTurn()
        {
            if (_scaledThisTurn > 0)
            {
                TFTVLogger.Always($"[LowThreat] {_scaledThisTurn} attack scores at stunned/paralysed targets halved last turn");
            }

            _scaledThisTurn = 0;
            LoggedThisTurn.Clear();
        }

        /// <summary>Stunned, or paralysed to half their Action Points or more: little to fear next turn.</summary>
        internal static bool IsLowThreat(TacticalActorBase target, out string why)
        {
            why = null;

            if (!(target is TacticalActor actor) || !actor.IsAlive || actor.Status == null)
            {
                return false;
            }

            if (actor.Status.HasStatus<ParalysedStatus>())
            {
                why = "paralysed";
                return true;
            }

            ParalysisDamageOverTimeStatus paralysis = actor.Status.GetStatus<ParalysisDamageOverTimeStatus>();
            if (paralysis != null)
            {
                float threshold = StatusForecast.GetParalysisThreshold(paralysis);
                if (threshold > 0f && paralysis.FullDamageValue / threshold >= ParalysisShare)
                {
                    why = $"paralysis {paralysis.FullDamageValue:0}/{threshold:0}";
                    return true;
                }
            }

            foreach (StunStatus stun in actor.Status.GetStatuses<StunStatus>())
            {
                if (stun?.StunStatusDef != null && stun.StunStatusDef.ActionPointsReduction >= StunShare)
                {
                    why = "stunned";
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether <paramref name="weapon"/> is expected to kill <paramref name="target"/> outright.</summary>
        private static bool ExpectsKill(Weapon weapon, TacticalActorBase target)
        {
            if (weapon == null || target == null)
            {
                return false;
            }

            float health = target.Health;
            if (health <= 0f)
            {
                return false;
            }

            // Vanilla's own estimate: it returns the target's max health when the damage would kill.
            return weapon.GetDamagePayload()?.GetPayloadAiDamageScore(target) >= health;
        }

        [HarmonyPatch(typeof(AIAttackPositionConsideration), nameof(AIAttackPositionConsideration.Evaluate))]
        internal static class AIAttackPositionConsideration_Evaluate_LowThreat_patch
        {
            public static void Postfix(IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    if (__result <= 0f || !(target is TacAITarget tacAITarget) || tacAITarget.Actor == null)
                    {
                        return;
                    }

                    if (!IsLowThreat(tacAITarget.Actor, out string why))
                    {
                        return;
                    }

                    Weapon weapon = tacAITarget.Equipment as Weapon;
                    if (ExpectsKill(weapon, tacAITarget.Actor))
                    {
                        return;
                    }

                    __result *= ScoreFactor;
                    _scaledThisTurn++;

                    if (LoggedThisTurn.Add(tacAITarget.Actor))
                    {
                        string attacker = actor is TacticalActor tacActor ? tacActor.DisplayName : "?";
                        TFTVLogger.Always($"[LowThreat] attacks at {tacAITarget.Actor.DisplayName} ({why}) score x{ScoreFactor} unless they kill (first: {attacker} with {weapon?.DisplayName ?? "no weapon"})");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
