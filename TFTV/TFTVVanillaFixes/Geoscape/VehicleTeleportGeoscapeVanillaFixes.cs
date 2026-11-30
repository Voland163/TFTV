using Base.Core;
using HarmonyLib;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.View.ViewServices;
using System;
using System.Reflection;

namespace TFTV.TFTVVanillaFixes.Geoscape
{
    /// <summary>
    /// Vanilla GeoVehicle.TeleportToSite (the tpv console command, geoscape events, interception results) cancels the
    /// flight and clears the destination list but leaves the private _traveling flag on. The aircraft then counts as
    /// travelling with no final destination, and VehicleActionsViewService.GetCurrentActionTime throws building its
    /// travel-time cache key. The agenda tracker asks that for every aircraft whenever an aircraft is selected, so the
    /// throw broke whatever raised the selection: on 2026-11-29 the exploration-complete chain (a site event selects
    /// the aircraft), after a tpv. The teleport now ends the travel; the time query treats the leftover state as idle.
    /// </summary>
    internal static class VehicleTeleportGeoscapeVanillaFixes
    {
        private static readonly FieldInfo TravelingField = AccessTools.Field(typeof(GeoVehicle), "_traveling");

        [HarmonyPatch(typeof(GeoVehicle), nameof(GeoVehicle.TeleportToSite))]
        internal static class GeoVehicle_TeleportToSite_EndTravel_Patch
        {
            private static void Postfix(GeoVehicle __instance)
            {
                try
                {
                    if (__instance != null && __instance.Travelling && __instance.FinalDestination == null)
                    {
                        TravelingField?.SetValue(__instance, false);
                        TFTVLogger.Always($"[VehicleTeleport] {__instance.Name} teleported to {__instance.CurrentSite?.LocalizedSiteName}; travel flag cleared");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(VehicleActionsViewService), nameof(VehicleActionsViewService.GetCurrentActionTime))]
        internal static class VehicleActionsViewService_GetCurrentActionTime_NoDestination_Patch
        {
            private static bool Prefix(GeoVehicle __0, ref TimeUnit __result)
            {
                try
                {
                    if (__0 != null && !__0.IsExploringSite && __0.Travelling && __0.FinalDestination == null)
                    {
                        __result = TimeUnit.Zero;
                        return false;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                return true;
            }
        }
    }
}
