using Base.Core;
using HarmonyLib;
using PhoenixPoint.Geoscape.View.ViewStates;

namespace TFTV.TFTVVanillaFixes.Geoscape
{
    /// <summary>
    /// Loading a save straight from the Geoscape (quick load) with an aircraft selected: as the Geoscape closes, every aircraft leaves
    /// the map, and the aircraft view answers by opening itself once more over a level that is already gone. Whatever reads the level then
    /// throws, the exception ends the load, and the game is left on an empty screen (seen 2026-12-29). Loading from the pause menu
    /// is safe, because that closes the aircraft view first. The view now ignores aircraft that leave a closing Geoscape.
    /// </summary>
    [HarmonyPatch(typeof(UIStateVehicleSelected), "OnVehichleChanged")]
    internal static class ClosingGeoscapeVanillaFixes
    {
        private static bool Prefix() => GameUtl.CurrentLevel() != null;
    }
}
