using Base.Core;
using HarmonyLib;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.View.ViewModules;
using System;
using System.Collections.Generic;
using System.Reflection;
using TFTV.TFTVIncidents;
using TFTV.TFTVVoidOmensExpansion;

namespace TFTV.TFTVVanillaFixes.Geoscape
{
    /// <summary>
    /// GeoSite.ExplorationTime is an auto-property, and Mono inlines its getter into the game's callers, so a Harmony
    /// postfix on the getter never runs there. Both TFTV effects on exploration time (Void Omen 31: +50% in the Mist;
    /// the Exploration affinity: hours off) were such postfixes and did nothing. Instead, the two game methods that use
    /// the length of an exploration (starting one, and the time shown in the site menu) are rewritten to ask Of(site).
    /// The other callers only test the time for zero, which these effects never change.
    /// </summary>
    internal static class ExplorationTimeCalls
    {
        private static readonly MethodInfo Getter = AccessTools.PropertyGetter(typeof(GeoSite), nameof(GeoSite.ExplorationTime));
        private static readonly MethodInfo Adjusted = AccessTools.Method(typeof(ExplorationTimeCalls), nameof(Of));

        /// <summary>The site's exploration time with TFTV's effects applied; 0 stays 0 (explored at once).</summary>
        internal static TimeUnit Of(GeoSite site)
        {
            TimeUnit time = site.ExplorationTime;

            try
            {
                double hours = time.TimeSpan.TotalHours;
                if (hours <= 0d)
                {
                    return time;
                }

                double adjusted = WorldOmens.ApplyVO31ExplorationTime(site, hours);
                adjusted = AffinityGeoscapeEffects.ExplorationGeoscapeBenefits.ApplyExplorationAffinity(site, adjusted);

                return adjusted == hours ? time : TimeUnit.FromHours((float)adjusted);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return time;
            }
        }

        private static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int replaced = 0;

            foreach (CodeInstruction instruction in instructions)
            {
                if ((instruction.opcode == System.Reflection.Emit.OpCodes.Callvirt || instruction.opcode == System.Reflection.Emit.OpCodes.Call)
                    && instruction.operand is MethodInfo method && method == Getter)
                {
                    instruction.opcode = System.Reflection.Emit.OpCodes.Call;
                    instruction.operand = Adjusted;
                    replaced++;
                }

                yield return instruction;
            }

            if (replaced == 0)
            {
                TFTVLogger.Always($"[ExplorationTime] no exploration time read found in {original.DeclaringType?.Name}.{original.Name}; TFTV's exploration time effects won't apply there");
            }
        }

        [HarmonyPatch(typeof(GeoVehicle), "StartExploringCurrentSite")]
        internal static class GeoVehicle_StartExploringCurrentSite_ExplorationTime_Patch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                return Redirect(instructions, original);
            }

            private static void Postfix(GeoVehicle __instance)
            {
                try
                {
                    GeoSite site = __instance?.CurrentSite;
                    if (site != null && __instance.IsExploringSite)
                    {
                        TFTVLogger.Always($"[ExplorationTime] {__instance.Name} explores {site.LocalizedSiteName}: {site.ExplorationTime.TimeSpan.TotalHours:0.#} h base, {__instance.ExplorationTimeRemaining.TimeSpan.TotalHours:0.#} h set" +
                            $" (type {site.Type}, mist {site.IsInMist},Void Omen 31 {TFTVVoidOmens.VoidOmensCheck[31]})");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(UIModuleSiteContextualMenu), "SetMenuItems")]
        internal static class UIModuleSiteContextualMenu_SetMenuItems_ExplorationTime_Patch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                return Redirect(instructions, original);
            }
        }
    }
}
