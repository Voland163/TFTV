using Base.Cameras;
using Base.Cameras.CameraNodes;
using Base.UI;
using HarmonyLib;
using PhoenixPoint.Tactical.Cameras;
using PhoenixPoint.Tactical.Cameras.CameraNodes;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.UI;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace TFTV.TFTVTacticalTempo
{
    internal static class ConcurrentMovesPatches
    {
        /// <summary>Every order the player confirms passes through here.</summary>
        [HarmonyPatch(typeof(TacticalViewState), "ActivateAbility")]
        internal static class ActivateAbilityPatch
        {
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(
                TacticalViewState __instance,
                TacticalAbility ability,
                TacticalAbilityTarget target,
                StateStackAction stateStackActionToApply,
                Func<TacticalAbility, bool> onAbilityFinishedExecutionHandler)
            {
                try
                {
                    return ConcurrentMoves.OnActivateAbility(__instance, ability, target, stateStackActionToApply, onAbilityFinishedExecutionHandler);
                }
                catch (Exception e)
                {
                    Log.Error("ActivateAbility prefix failed; using vanilla", e);
                    return true;
                }
            }
        }

        /// <summary>Per-frame tick for walkers and the action cam.</summary>
        [HarmonyPatch(typeof(TacticalView), "Update")]
        internal static class TacticalViewUpdatePatch
        {
            private static void Postfix(TacticalView __instance)
            {
                try
                {
                    ConcurrentMoves.Tick(__instance);
                }
                catch (Exception e)
                {
                    Log.Error("walker tick failed", e);
                    ConcurrentMoves.Reset("tick error");
                }

                try
                {
                    IdleFreeze.Tick(__instance);
                }
                catch (Exception e)
                {
                    Log.Error("idle freeze tick failed", e);
                    IdleFreeze.Release("tick error");
                }

                try
                {
                    AIMoves.Tick(__instance);
                }
                catch (Exception e)
                {
                    Log.Error("AI walker tick failed", e);
                }

                try
                {
                    ActionCam.Tick(__instance);
                }
                catch (Exception e)
                {
                    Log.Error("action cam tick failed", e);
                    ActionCam.Stop("tick error");
                }

                try
                {
                    AIThinkBudget.Tick(__instance);
                }
                catch (Exception e)
                {
                    Log.Error("AI think budget tick failed", e);
                }

                try
                {
                    TFTVBashAnimProbe.Tick();
                }
                catch (Exception e)
                {
                    Log.Error("bash probe tick failed", e);
                    TFTVBashAnimProbe.Clear();
                }
            }
        }

        /// <summary>
        /// A walking soldier that is still selected must not open targeting, switch weapons or use the contextual
        /// menu. ActivateAbility refuses its orders too, but these would leave the view in a targeting state first.
        /// </summary>
        [HarmonyPatch]
        internal static class WalkerSelectedGates
        {
            private static readonly MethodInfo SelectedCharacterGetter =
                AccessTools.PropertyGetter(ConcurrentMoves.CharacterSelectedType, "SelectedCharacter");

            private static IEnumerable<MethodBase> TargetMethods()
            {
                // ShowContextualMenuForMove/ForActor: the MOVE (or attack) menu a click opens over a tile or a unit.
                foreach (string name in new[] { "OnAbilitySelected", "ActivateAttackAbilityState", "OnEquipmentSelected", "OnContextualItemSelected",
                    "ShowContextualMenuForMove", "ShowContextualMenuForActor" })
                {
                    MethodInfo method = AccessTools.Method(ConcurrentMoves.CharacterSelectedType, name);
                    if (method != null)
                    {
                        yield return method;
                    }
                    else
                    {
                        Log.Info("UIStateCharacterSelected." + name + " not found; that gate is off");
                    }
                }
            }

            private static bool Prefix(TacticalViewState __instance, MethodBase __originalMethod)
            {
                if (!ConcurrentMoves.AnyWalking)
                {
                    return true;
                }

                TacticalActor selected = SelectedCharacterGetter?.Invoke(__instance, null) as TacticalActor;
                if (!ConcurrentMoves.IsWalking(selected))
                {
                    return true;
                }

                Log.Debug("ignored " + __originalMethod.Name + " for " + ConcurrentMoves.Name(selected) + ": still walking");
                return false;
            }
        }

        /// <summary>The inventory, the options menu (and its save button) and quick save wait for every walker.</summary>
        [HarmonyPatch]
        internal static class WholeSquadGates
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (string name in new[] { "ToInventoryViewState", "ToOptionsNewViewState", "QuickSaveGame" })
                {
                    MethodInfo method = AccessTools.Method(typeof(TacticalView), name);
                    if (method != null)
                    {
                        yield return method;
                    }
                    else
                    {
                        Log.Info("TacticalView." + name + " not found; that gate is off");
                    }
                }
            }

            private static bool Prefix(MethodBase __originalMethod)
            {
                if (!ConcurrentMoves.AnyWalking)
                {
                    return true;
                }

                Log.Debug("ignored " + __originalMethod.Name + ": soldiers are still walking");
                return false;
            }
        }

        /// <summary>
        /// The move area of a walking soldier would be drawn around where it started. Draw nothing for it until
        /// it arrives; the view is refreshed then.
        /// </summary>
        [HarmonyPatch(typeof(MoveAbilitySceneViewElement), "DrawTargetMarkers")]
        internal static class MoveAreaGate
        {
            private static bool Prefix(MoveAbilitySceneViewElement __instance, ref bool __result)
            {
                if (!ConcurrentMoves.IsWalkerElement(__instance))
                {
                    return true;
                }

                __result = false;
                return false;
            }
        }

        /// <summary>
        /// The camera director chases a moving soldier (MovementChasingPlanarCamDef). For a simultaneous walker that
        /// drags the view away while the player is picking the next soldier, so the chase is dropped; a null chase
        /// is what vanilla returns for soldiers the player can't see. Moves shown with the follow camera go the
        /// vanilla way and are not walkers, so they keep it.
        /// </summary>
        [HarmonyPatch]
        internal static class WalkerChaseGate
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(PlanarCamDef), "GetChaseParams");
                yield return AccessTools.Method(typeof(MovementChasingPlanarCamDef), "GetChaseParams");
            }

            private static void Postfix(PlanarCamDef __instance, MethodBase __originalMethod, CameraDirectorParams __0, ref CameraChaseParams __result)
            {
                try
                {
                    // MovementChasingPlanarCamDef calls the base method and then writes to its result: leave the
                    // base call alone and decide in the derived postfix.
                    if (__result == null || !(ConcurrentMoves.AnyWalkingOrStarting || AIMoves.AnyWalking)
                        || (__originalMethod.DeclaringType == typeof(PlanarCamDef) && __instance is MovementChasingPlanarCamDef))
                    {
                        return;
                    }

                    TacticalActorBase chased = (__0 as TacCamDirectorParams)?.Actor;
                    if (chased == null && __result.ChaseTransform != null)
                    {
                        chased = __result.ChaseTransform.GetComponentInParent<TacticalActorBase>();
                    }

                    if (ConcurrentMoves.IsWalkingOrStarting(chased))
                    {
                        Log.Debug("camera chase dropped for walker " + ConcurrentMoves.Name(chased));
                        __result = null;
                    }
                    else if (AIMoves.ShouldDropChase(chased))
                    {
                        Log.Debug("camera chase dropped for AI walker " + ConcurrentMoves.Name(chased) + ": following another");
                        __result = null;
                    }
                }
                catch (Exception e)
                {
                    Log.Error("walker chase gate failed", e);
                }
            }
        }

        /// <summary>
        /// While a soldier walks, the view keeps asking its move ability for targets (hover, the squad's AP refresh).
        /// The game logs "GetTargetsData() shouldn't be called while X is executing abilities. This will invalidate the
        /// situation cache at wrong time" and caches the move area mid-walk: after arriving, the soldier's remaining AP
        /// only reached tiles around where it started, so it could step back but not on (playtest 2026-11-25). A walker
        /// has no move targets until it arrives; the area is worked out afresh from where it stands.
        /// </summary>
        [HarmonyPatch(typeof(MoveAbility), nameof(MoveAbility.GetTargetsData))]
        internal static class WalkerMoveTargetsGate
        {
            private static bool Prefix(MoveAbility __instance, ref IEnumerable<MoveAbilityTargetData> __result)
            {
                if (!ConcurrentMoves.AnyWalking || !ConcurrentMoves.IsWalking(__instance?.TacticalActor))
                {
                    return true;
                }

                __result = new List<MoveAbilityTargetData>();
                return false;
            }
        }

        [HarmonyPatch(typeof(MoveAbilitySceneViewElement), "DrawHoverMarker")]
        internal static class MoveHoverGate
        {
            private static bool Prefix(MoveAbilitySceneViewElement __instance, ref bool __result)
            {
                if (!ConcurrentMoves.IsWalkerElement(__instance))
                {
                    return true;
                }

                __result = false;
                return false;
            }
        }
    }
}
