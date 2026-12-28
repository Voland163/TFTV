using Base.AI;
using Base.Core;
using HarmonyLib;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.PathProcessors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// An AI unit firing several shots from behind cover steps out and back in for every one of them
    /// (TacticalLevelController.FireWeaponAtTargetCrt: STEPPING_OUT to the shot's ShootFromPos, the shot, STEPPING_IN
    /// back). A Forsaken berserker with the poison spike arm spent about 2.1 s of every 3.5 s shot shuffling
    /// (playtest 2026-12-14).
    ///
    /// During the Tactical Tempo AI turn loop (AIMoves.AIUpdate), the step back after a shot is skipped when the
    /// unit can fire the same ability again. The loop evaluates the same unit straight after, and before running
    /// its next action calls ReturnIfPending: another attack without moving is fired from where the unit stands
    /// (no new step-out); anything else (a move, Overwatch, a heal, ending its turn) first walks it back to the
    /// spot it stepped out from, the way vanilla's step-in does. The loop also walks back every unit still out
    /// when a unit is finished and at the end of the turn, so no unit ends its turn stepped out.
    /// </summary>
    internal static class StaySteppedOut
    {
        internal static bool Enabled = true;

        private const string StepOutStarted = "FireWeaponAtTargetCrt() started [STEPPING_OUT]";
        private const string StepInStarted = "FireWeaponAtTargetCrt() started [STEPPING_IN]";
        private const string StepInFinished = "FireWeaponAtTargetCrt() finished [STEPPING_IN]";

        private class Shot
        {
            internal ShootAbility Ability;
            internal TacticalAbilityTarget Target;
            internal Weapon Weapon;
            internal Vector3 StepOutFrom;
        }

        private class Out
        {
            internal Vector3 Back;
            internal TacticalAbilityTarget Target;
            internal Weapon Weapon;
            internal int Shots;
        }

        private static TacticalFaction _loopFaction;
        private static TacticalNavigationComponent _skipNext;
        private static readonly Dictionary<TacticalActor, Shot> Shots = new Dictionary<TacticalActor, Shot>();
        private static readonly Dictionary<TacticalActor, Out> SteppedOut = new Dictionary<TacticalActor, Out>();

        // ------------------------------------------------------------------ called by the AI turn loop

        internal static void TurnStarted(TacticalFaction faction)
        {
            _loopFaction = faction;
            _skipNext = null;
            Shots.Clear();
            SteppedOut.Clear();
        }

        internal static void TurnEnded()
        {
            _loopFaction = null;
            _skipNext = null;
            Shots.Clear();
            SteppedOut.Clear();
        }

        internal static bool AnyOut => SteppedOut.Count > 0;

        /// <summary>
        /// Where the unit will stand once it does anything but attack from here: the spot it stepped out from while it is
        /// still out, otherwise where it is.
        /// </summary>
        internal static Vector3 SpotAfterSteppingBack(TacticalActor actor)
        {
            return SteppedOut.TryGetValue(actor, out Out stepped) ? stepped.Back : actor.Pos;
        }

        internal static IEnumerable<TacticalActor> OutActors => SteppedOut.Keys.ToList();

        /// <summary>
        /// Before the unit's next action (null: the unit is done): another attack from where it stands keeps it out;
        /// anything else walks it back first.
        /// </summary>
        internal static IEnumerator<NextUpdate> ReturnIfPending(Timing timing, TacticalActor actor, AIScoredTarget next)
        {
            if (actor == null || !SteppedOut.TryGetValue(actor, out Out stepped))
            {
                yield break;
            }

            if (next != null && AttacksFromHere(actor, next))
            {
                yield break;
            }

            if (next != null && AttacksFromCoverSpot(actor, next, stepped))
            {
                yield break;
            }

            SteppedOut.Remove(actor);

            if (!actor.IsAlive || actor.TacticalNav == null || (actor.Pos - stepped.Back).sqrMagnitude < 0.01f)
            {
                yield break;
            }

            TFTVLogger.Always($"[StaySteppedOut] {Name(actor)} steps back after {stepped.Shots} shot(s) without stepping in" +
                $" (next: {next?.Action?.ActionDef?.name ?? "done"})");

            // A plain walk back. Vanilla's step-in (StepBackPathProcessor, clip HL_StepIn) only starts straight out of
            // the shot: a second later, from the held HL_Shoot_Loop, the berserker waited 5 s for HL_StepIn and timed
            // out (playtest 2026-12-14). A plain move right after a shot starts fine.
            NavigationSettings settings = new NavigationSettings
            {
                CostsAPToActor = false,
                UpdateNavigationPerceptionRange = false,
                TriggerOverwatch = true,
                TeleportOnInvalidPath = true,
            };

            float started = Time.realtimeSinceStartup;
            yield return timing.Call(actor.TacticalNav.NavigateAndWaitUntilFinished(stepped.Back, settings), null);

            try
            {
                actor.StepOutInProgress = false;

                if (actor.Animator != null)
                {
                    PathProcessorUtils.SetNullNavParams(actor.Animator);
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            TFTVLogger.Always($"[StaySteppedOut] {Name(actor)} back behind cover in {Time.realtimeSinceStartup - started:0.00} s" +
                $" ({Vector3.Distance(actor.Pos, stepped.Back):0.00} m off the spot)");
        }

        /// <summary>An attack action whose spot is where the unit already stands.</summary>
        private static bool AttacksFromHere(TacticalActor actor, AIScoredTarget next)
        {
            if (!(next.Action is AIActionMoveAndAttack))
            {
                return false;
            }

            return !(next.Target is TacAITarget target) || !target.IsPosValid || (target.Pos - actor.Pos).sqrMagnitude < 0.25f;
        }

        /// <summary>
        /// The AI plans its next shot from a covered spot next to where the unit stands: shots score better from cover,
        /// and the step-out happens by itself when the shot runs. Walking back and stepping out again took 2.2 s a shot,
        /// and with two covered spots either side of the firing tile the berserker shuffled between them, stepping out
        /// to the same tile every time (playtest 2026-12-14). When the target is in its sights from where it stands, the
        /// move is dropped and the shot is fired from here.
        /// </summary>
        private static bool AttacksFromCoverSpot(TacticalActor actor, AIScoredTarget next, Out stepped)
        {
            try
            {
                if (!(next.Action is AIActionMoveAndAttack) || !(next.Target is TacAITarget target) || !target.IsPosValid
                    || !NextTo(actor.Pos, target.Pos) || !(target.Equipment is Weapon weapon) || target.Actor == null)
                {
                    return false;
                }

                if (!TFTVAICombatAbilities.Stances.ShotTargetsFromHere(actor, weapon).Contains(target.Actor))
                {
                    return false;
                }

                target.Pos = actor.Pos;
                TFTVLogger.Always($"[StaySteppedOut] {Name(actor)} fires at {target.Actor.DisplayName} from where it stands" +
                    $" instead of stepping back in and out again");
                return true;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

        /// <summary>The same tile or one next to it, diagonals included, on the same level.</summary>
        private static bool NextTo(Vector3 here, Vector3 there)
        {
            Vector3 flat = there - here;
            float height = flat.y;
            flat.y = 0f;
            return Mathf.Abs(height) < 1f && flat.magnitude <= TacticalMap.HalfTileSize * 3f + 0.01f;
        }

        // ------------------------------------------------------------------ the shot

        [HarmonyPatch(typeof(TacticalLevelController), nameof(TacticalLevelController.FireWeaponAtTargetCrt))]
        internal static class TacticalLevelController_FireWeaponAtTargetCrt_StaySteppedOut_Patch
        {
            private static void Prefix(Weapon weapon, TacticalAbilityTarget abilityTarget, ShootAbility shootAbility)
            {
                try
                {
                    if (!Enabled || _loopFaction == null || !(shootAbility?.TacticalActor is TacticalActor actor) || actor.TacticalFaction != _loopFaction)
                    {
                        return;
                    }

                    Shots[actor] = new Shot { Ability = shootAbility, Target = abilityTarget, Weapon = weapon, StepOutFrom = actor.Pos };
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(TacticalActorBase), nameof(TacticalActorBase.SetDebugInfoState))]
        internal static class TacticalActorBase_SetDebugInfoState_StaySteppedOut_Patch
        {
            private static void Postfix(TacticalActorBase __instance, string __0)
            {
                try
                {
                    if (!Enabled || _loopFaction == null || __0 == null || !(__instance is TacticalActor actor)
                        || !Shots.TryGetValue(actor, out Shot shot))
                    {
                        return;
                    }

                    if (__0 == StepOutStarted)
                    {
                        shot.StepOutFrom = actor.Pos;
                    }
                    else if (__0 == StepInStarted)
                    {
                        if (CanShootAgain(actor, shot))
                        {
                            _skipNext = actor.TacticalNav;

                            if (!SteppedOut.TryGetValue(actor, out Out stepped))
                            {
                                stepped = new Out { Back = shot.StepOutFrom };
                                SteppedOut[actor] = stepped;
                            }

                            stepped.Target = shot.Target;
                            stepped.Weapon = shot.Weapon;
                            stepped.Shots++;
                        }
                    }
                    else if (__0 == StepInFinished)
                    {
                        _skipNext = null;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static bool CanShootAgain(TacticalActor actor, Shot shot)
        {
            return actor.IsAlive && actor.IsControlledByAI && shot.Ability != null
                && shot.Ability.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsFilter);
        }

        /// <summary>The skipped step-in: its walk ends at once, where the unit stands.</summary>
        [HarmonyPatch(typeof(TacticalNavigationComponent), nameof(TacticalNavigationComponent.NavigateAndWaitUntilFinished))]
        internal static class TacticalNavigationComponent_NavigateAndWaitUntilFinished_StaySteppedOut_Patch
        {
            private static bool Prefix(TacticalNavigationComponent __instance, ref IEnumerator<NextUpdate> __result)
            {
                if (_skipNext == null || __instance != _skipNext)
                {
                    return true;
                }

                _skipNext = null;
                __result = Nothing();
                return false;
            }
        }

        private static IEnumerator<NextUpdate> Nothing()
        {
            yield break;
        }

        private static string Name(TacticalActorBase actor)
        {
            try
            {
                return actor.DisplayName;
            }
            catch
            {
                return actor.name;
            }
        }
    }
}
