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

        /// <summary>Spots a walking AI unit is heading for are taken out of other units' move candidates.</summary>
        [HarmonyPatch(typeof(AIFaction), nameof(AIFaction.EvaluateTargets))]
        internal static class EvaluateTargetsPatch
        {
            private static void Prefix(AIAction action, IAIActor actor, IList<AIScoredTarget> actionTargets)
            {
                try
                {
                    AIMoves.FilterReservedTargets(action, actor, actionTargets);
                }
                catch (Exception e)
                {
                    Log.Error("could not filter reserved AI spots", e);
                }
            }
        }
    }
}
