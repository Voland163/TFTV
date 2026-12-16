using Base.AI;
using Base.Core;
using HarmonyLib;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using System.Collections.Generic;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla bug: a fleeing AI unit whose run is cut short ends its turn where it stopped.
    ///
    /// The game's Flee (AIActionMoveAndEscape, also behind TFTV's bottle-test Rout) moves the unit towards an exit zone,
    /// leaves the map if it is in one, and otherwise always ends the unit's turn. Any AI move stops on the spot when the
    /// unit spots an enemy it didn't know about (TacticalActor.OnActorVisibilityChanged, StopReason EnemySeen), so a run
    /// that revealed a hidden soldier ended the turn with nearly all its AP: a routing Triton Poacher stopped 0.4 s into
    /// a 17.9 AP run when it spotted a stealthed Liora next to it, ended its turn on the spot and was shot there the next
    /// turn (playtest 2026-11-30).
    ///
    /// Now, when the run stops short of its target and the unit still has AP, its turn doesn't end: the AI decides again
    /// from where it stands, so it normally carries on to the exit. At most <see cref="MaxRedecides"/> times per unit and
    /// turn, so a unit that can't get anywhere still ends its turn. The rest is the stock action.
    /// </summary>
    internal static class FleeTacticalVanillaFixes
    {
        private const int MaxRedecides = 3;

        /// <summary>Below this share of its AP a stopped unit ends its turn as before.</summary>
        private const float MinApRatio = 0.1f;

        private static readonly Dictionary<TacticalActor, KeyValuePair<int, int>> Redecides = new Dictionary<TacticalActor, KeyValuePair<int, int>>();

        [HarmonyPatch(typeof(AIActionMoveAndEscape), nameof(AIActionMoveAndEscape.Execute))]
        internal static class AIActionMoveAndEscape_Execute_RedecideWhenStopped_Patch
        {
            public static bool Prefix(AIScoredTarget aiTarget, ref IEnumerator<NextUpdate> __result)
            {
                if (!(aiTarget?.Actor is TacticalActor) || !(aiTarget.Target is TacAITarget))
                {
                    return true;
                }

                __result = Execute(aiTarget);
                return false;
            }
        }

        /// <summary>The stock action, except that a run stopped short doesn't end the turn.</summary>
        private static IEnumerator<NextUpdate> Execute(AIScoredTarget aiTarget)
        {
            TacticalActor actor = (TacticalActor)aiTarget.Actor;
            TacAITarget target = (TacAITarget)aiTarget.Target;
            TacticalAbility move = target.MoveAbility as TacticalAbility ?? actor.GetAbility<MoveAbility>();

            if (actor.IsOnPosition(target.Pos, 0f))
            {
                move.IncrementUsesThisTurn();
            }
            else
            {
                yield return move.ExecuteAndWait(new TacticalAbilityTarget(target.Pos));

                if (actor.IsDead)
                {
                    Debug.Log(string.Format("{0} can't escape - died while moving to position.", actor));
                    yield break;
                }
            }

            TacticalAbility exit = (TacticalAbility)actor.GetAbility<ExitMissionAbility>() ?? actor.GetAbility<EvacuateMountedActorsAbility>();

            if (exit != null && exit.HasValidTargets)
            {
                yield return exit.ExecuteAndWait(null);
                yield break;
            }

            if (exit == null)
            {
                Debug.LogError(actor.name + " doesn't have " + typeof(ExitMissionAbility).Name + " or " + typeof(EvacuateMountedActorsAbility).Name);
            }

            if (StoppedShortWithAP(actor, target))
            {
                yield break;
            }

            yield return actor.Timing.Call(actor.GetAbility<EndTurnAbility>().Execute(null), null);
        }

        private static bool StoppedShortWithAP(TacticalActor actor, TacAITarget target)
        {
            if (actor.IsOnPosition(target.Pos, 0f))
            {
                return false;
            }

            float apRatio = actor.CharacterStats.ActionPoints.Ratio;
            int turn = actor.TacticalLevel != null ? actor.TacticalLevel.TurnNumber : 0;
            int used = Redecides.TryGetValue(actor, out KeyValuePair<int, int> entry) && entry.Key == turn ? entry.Value : 0;
            string where = $"{actor.DisplayName} stopped at {actor.Pos}, {Vector3.Distance(actor.Pos, target.Pos):0.0}m short of {target.Pos}, " +
                $"{(float)actor.CharacterStats.ActionPoints:0.#} AP";

            if (apRatio < MinApRatio || used >= MaxRedecides)
            {
                TFTVLogger.Always($"[Flee] {where}: {(used >= MaxRedecides ? $"already decided again {used} times" : "too little AP")}; ends its turn");
                return false;
            }

            if (Redecides.Count > 64)
            {
                Redecides.Clear();
            }

            Redecides[actor] = new KeyValuePair<int, int>(turn, used + 1);
            TFTVLogger.Always($"[Flee] {where}: the run was cut short; it decides again instead of ending its turn");
            return true;
        }
    }
}
