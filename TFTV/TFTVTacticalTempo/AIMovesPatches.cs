using Base.AI;
using Base.Core;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;

namespace TFTV.TFTVTacticalTempo
{
    internal static class AIMovesPatches
    {
        /// <summary>The AI faction's turn loop: swapped for AIMoves.AIUpdate when simultaneous AI moves are on.</summary>
        [HarmonyPatch(typeof(TacticalFaction), "AIUpdateCrt")]
        internal static class AIUpdateCrtPatch
        {
            private static bool Prefix(TacticalFaction __instance, ref IEnumerator<NextUpdate> __result)
            {
                try
                {
                    if (!TacticalTempoMain.Settings.AISimultaneousMoves || !AIMoves.Available)
                    {
                        return true;
                    }

                    __result = AIMoves.AIUpdate(__instance);
                    return false;
                }
                catch (Exception e)
                {
                    Log.Error("could not start the simultaneous AI loop; using vanilla", e);
                    return true;
                }
            }
        }

        /// <summary>Walking AI units don't hold up the settle check the AI loop makes before its next decision.</summary>
        [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.ShouldViewWaitForMe))]
        internal static class ShouldViewWaitForMePatch
        {
            private static bool Prefix(TacticalActor __instance, ref bool __result)
            {
                if (AIMoves.IgnoringWalkers && AIMoves.IsWalker(__instance))
                {
                    __result = false;
                    return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Spots a walking AI unit is heading for are taken out of other units' move candidates.
        ///
        /// AIFaction.EvaluateTargets builds one action's candidates, scores them, and hands the whole scored list to
        /// FilterTargets, which keeps the best few for SelectTarget. The filter runs on that list. It used to run as an
        /// EvaluateTargets prefix, on the list EvaluateTargets *adds its result to* - empty, or holding other actions'
        /// picks - so the unit's own candidates were never filtered: two Arthrons that decided a second apart both
        /// walked to (-8.5, 0, -0.5) and shared that tile for the rest of the mission (tester log 2026-12-06), and
        /// two Mindfraggers did the same.
        /// </summary>
        [HarmonyPatch(typeof(AIFaction), "FilterTargets")]
        internal static class FilterTargetsPatch
        {
            private static void Prefix(IList<AIScoredTarget> __0)
            {
                try
                {
                    if (__0 == null || __0.Count == 0)
                    {
                        return;
                    }

                    AIScoredTarget first = null;
                    foreach (AIScoredTarget scored in __0)
                    {
                        if (scored?.Action != null)
                        {
                            first = scored;
                            break;
                        }
                    }

                    if (first != null)
                    {
                        AIMoves.FilterReservedTargets(first.Action, first.Actor, __0);
                    }
                }
                catch (Exception e)
                {
                    Log.Error("could not filter reserved AI spots", e);
                }
            }
        }
    }
}
