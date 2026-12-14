using HarmonyLib;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Geoscape.Core;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Missions;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TFTV
{
    /// <summary>
    /// A colony's own units (the Citadel's Scylla) join only one haven attack at a time.
    ///
    /// Vanilla lists every colony in range of the haven as a source of each haven attack, and
    /// GeoAlienFaction.GetDeploymentForMission adds each source colony's units (GeoAlienBase.GetDeployableUnits)
    /// to the attackers. When an event attacks every haven in a Citadel's range at once, each of those attacks
    /// fielded the same Scylla.
    ///
    /// Now the first attack created while the colony has units gets them, and the colony's units are
    /// left out of every other haven attack for as long as that attack is still open, even if it is
    /// resolved on the Geoscape without being played. Event variable TFTV_COLONY_UNITS_AT_HAVEN_(colony site
    /// id) holds the haven's site id + 1 (0 = none, for attacks made before this change: the first one played
    /// takes the units). The colony's deployment points stay in every attack.
    /// </summary>
    internal static class TFTVColonyUnitsOneAttack
    {
        private const string VariablePrefix = "TFTV_COLONY_UNITS_AT_HAVEN_";

        private static string Variable(GeoSite colony) => VariablePrefix + colony.SiteId;

        private static IEnumerable<GeoSite> Sources(GeoMission mission)
        {
            return mission?.MissionData?.Sources?.OfType<GeoSite>() ?? Enumerable.Empty<GeoSite>();
        }

        private static bool HasUnits(GeoSite site)
        {
            GeoAlienBase colony = site?.GetComponent<GeoAlienBase>();
            return colony != null && colony.GetDeployableUnits()?.Any() == true;
        }

        /// <summary>The haven whose open attack holds the colony's units, or null if none does.</summary>
        private static GeoSite HavenHoldingUnits(GeoLevelController level, GeoSite colony)
        {
            int stored = level.EventSystem.GetVariable(Variable(colony));

            if (stored <= 0)
            {
                return null;
            }

            GeoSite haven = level.Map.AllSites.FirstOrDefault(s => s.SiteId == stored - 1);

            if (haven?.ActiveMission is GeoHavenDefenseMission mission && Sources(mission).Contains(colony))
            {
                return haven;
            }

            return null;
        }

        private static void GiveUnits(GeoLevelController level, GeoSite colony, GeoSite haven)
        {
            level.EventSystem.SetVariable(Variable(colony), haven.SiteId + 1);
        }

        [HarmonyPatch(typeof(GeoSite), "CreateHavenDefenseMission")]
        public static class GeoSite_CreateHavenDefenseMission_ColonyUnitsOneAttack_Patch
        {
            public static void Postfix(GeoSite __instance, HavenAttacker attacker)
            {
                try
                {
                    GeoLevelController level = __instance?.GeoLevel;

                    if (level == null || attacker?.ParticipatingSites == null || !(__instance.ActiveMission is GeoHavenDefenseMission))
                    {
                        return;
                    }

                    foreach (GeoSite colony in attacker.ParticipatingSites.Where(HasUnits).ToList())
                    {
                        GeoSite holder = HavenHoldingUnits(level, colony);

                        if (holder != null && holder != __instance)
                        {
                            TFTVLogger.Always($"[ColonyUnits] {colony.LocalizedSiteName} attacks {__instance.LocalizedSiteName} without its own units: they are in the attack on {holder.LocalizedSiteName}");
                            continue;
                        }

                        GiveUnits(level, colony, __instance);
                        TFTVLogger.Always($"[ColonyUnits] {colony.LocalizedSiteName} sends its own units ({string.Join(", ", colony.GetComponent<GeoAlienBase>().GetDeployableUnits().Select(u => u.ClassTag?.name ?? "?"))}) to {__instance.LocalizedSiteName}");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(GeoAlienFaction), nameof(GeoAlienFaction.GetDeploymentForMission), new Type[] { typeof(GeoMission), typeof(int), typeof(Predicate<ClassTagDef>) })]
        public static class GeoAlienFaction_GetDeploymentForMission_ColonyUnitsOneAttack_Patch
        {
            public static void Postfix(GeoAlienFaction __instance, GeoMission mission, List<IDeployableUnit> __result)
            {
                try
                {
                    if (!(mission is GeoHavenDefenseMission) || __result == null || __result.Count == 0)
                    {
                        return;
                    }

                    GeoLevelController level = __instance.GeoLevel;
                    GeoSite haven = mission.Site;

                    foreach (GeoSite colony in Sources(mission).Where(HasUnits).ToList())
                    {
                        int stored = level.EventSystem.GetVariable(Variable(colony));

                        if (stored == haven.SiteId + 1)
                        {
                            continue;
                        }

                        if (stored <= 0)
                        {
                            // Attack made before this change: the first one played takes the units.
                            GiveUnits(level, colony, haven);
                            TFTVLogger.Always($"[ColonyUnits] {colony.LocalizedSiteName}'s own units go to {haven.LocalizedSiteName} (attack made before units were limited to one attack)");
                            continue;
                        }

                        GeoSite holder = HavenHoldingUnits(level, colony);
                        List<IDeployableUnit> units = colony.GetComponent<GeoAlienBase>().GetDeployableUnits().ToList();
                        int removed = __result.RemoveAll(u => units.Contains(u));

                        if (removed > 0)
                        {
                            TFTVLogger.Always($"[ColonyUnits] {removed} unit(s) of {colony.LocalizedSiteName} left out of the attack on {haven.LocalizedSiteName}: "
                                + (holder != null ? $"they are in the attack on {holder.LocalizedSiteName}" : "they were sent to another haven in the same wave"));
                        }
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
