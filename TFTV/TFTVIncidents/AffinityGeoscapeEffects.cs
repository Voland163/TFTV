using Base.Core;
using Epic.OnlineServices;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Geoscape.Core;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Abilities;
using PhoenixPoint.Geoscape.Entities.Missions;
using PhoenixPoint.Geoscape.Entities.Missions.Outcomes;
using PhoenixPoint.Geoscape.Events;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.View.ViewControllers;
using PhoenixPoint.Geoscape.View.ViewModules;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Remoting.Contexts;
using TFTV.TFTVBaseRework;
using UnityEngine;

namespace TFTV.TFTVIncidents
{
    internal static class AffinityGeoscapeEffects
    {
        private const string DiagTag = "[Incidents][AffinityEffects]";
        private const string BiotechHavenAttitudeRankSiteTagPrefix = "TFTV_AFFINITY_BIOTECH_HAVEN_ATTITUDE_RANK_";

        private static readonly MissionTagDef HavenDefenseTag = TFTVMain.Main.DefCache.GetDef<MissionTagDef>("MissionTypeHavenDefense_MissionTagDef");

        internal class PsychoSociologyGeoscapeBenefits


        {


            [HarmonyPatch(typeof(ResourceMissionOutcomeDef), nameof(ResourceMissionOutcomeDef.ApplyOutcome))]
            private static class ResourceMissionOutcomeDef_ApplyOutcome_AffinityHavenDefenseReward_Patch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private static void Postfix(GeoMission mission, ref MissionRewardDescription rewardDescription)
                {
                    try
                    {
                        if (!TFTVBaseRework.BaseReworkCheck.BaseReworkEnabled)
                        {
                            return;
                        }


                        GeoLevelController level = mission?.Level;
                        if (level == null)
                        {
                            return;
                        }

                        if (mission?.MissionDef?.Tags == null || HavenDefenseTag == null || !mission.MissionDef.Tags.Contains(HavenDefenseTag))
                        {
                            return;
                        }

                        int rank = GetActiveGeoscapeRank(level, mission.Squad.Soldiers.ToList(), LeaderSelection.AffinityApproach.PsychoSociology, requiredOption: 1);
                        if (rank <= 0 || rewardDescription.Resources == null || rewardDescription.Resources.Count == 0)
                        {
                            return;
                        }

                        float multiplier = 1f + (0.15f * rank);
                        ResourcePack boosted = new ResourcePack(rewardDescription.Resources);

                        for (int i = 0; i < boosted.Count; i++)
                        {
                            ResourceUnit resource = boosted[i];
                            boosted[i] = new ResourceUnit(resource.Type, resource.Value * multiplier);
                        }

                        rewardDescription.Resources.Clear();
                        rewardDescription.Resources.AddRange(boosted);

                        TFTVLogger.Always($"{DiagTag} Haven defense rewards boosted by {Math.Round((multiplier - 1f) * 100f)}% (rank {rank}).");
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }
        }

        internal class ExplorationGeoscapeBenefits
        {

            private static GeoSite _pendingExplorationSite;
            private static int _pendingExplorationRank;

            [HarmonyPatch(typeof(UIModuleSiteContextualMenu))]
            internal static class UIModuleSiteContextualMenu_ExploreSiteTimePatch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private const string TimeSeparator = " ~ ";
                private const string TimeFormat = "{0}H";
                private const string ExplorationTimeKey = "KEY_TFTV_INCIDENT_EXPLORATION_TIME";

                [HarmonyPatch("SetMenuItems")]
                [HarmonyPostfix]
                private static void SetMenuItems_Postfix(UIModuleSiteContextualMenu __instance)
                {
                    try
                    {
                        if (!TFTVBaseRework.BaseReworkCheck.BaseReworkEnabled)
                        {
                            return;
                        }

                        if (__instance == null || __instance.ButtonsHolder == null)
                        {
                            return;
                        }

                        foreach (object obj in __instance.ButtonsHolder.transform)
                        {
                            SiteContextualMenuItem siteContextualMenuItem = ((Transform)obj).GetComponent<SiteContextualMenuItem>();
                            if (siteContextualMenuItem == null || !siteContextualMenuItem.gameObject.activeSelf)
                            {
                                continue;
                            }
                            GeoAbility ability = siteContextualMenuItem.Ability;
                            if (!(ability is ExploreSiteAbility))
                            {
                                continue;
                            }
                            if (!TryGetAdjustedExplorationHours(ability, __instance.SelectedSite, out int hours))
                            {
                                continue;
                            }
                            string text = ability.View.ViewElementDef.DisplayName1.Localize(null).ToUpperInvariant();
                            siteContextualMenuItem.ItemText.text = text + TimeSeparator + string.Format(TimeFormat, hours);
                        }
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }

                [HarmonyPatch("OnAbilityHover")]
                [HarmonyPostfix]
                private static void OnAbilityHover_Postfix(UIModuleSiteContextualMenu __instance, bool isHovered, SiteContextualMenuItem menuItem)
                {
                    try
                    {
                        if (!TFTVBaseRework.BaseReworkCheck.BaseReworkEnabled)
                        {
                            return;
                        }

                        if (!isHovered || __instance?.DescriptionBox == null || menuItem == null || !(menuItem.Ability is ExploreSiteAbility))
                        {
                            return;
                        }
                        if (!TryGetAdjustedExplorationHours(menuItem.Ability, __instance.SelectedSite, out int hours))
                        {
                            return;
                        }
                        string text = __instance.DescriptionBox.DescriptionText.text;
                        if (string.IsNullOrEmpty(text))
                        {
                            return;
                        }
                        string trimmedSeparator = TimeSeparator.Trim();
                        if (text.Contains(trimmedSeparator))
                        {
                            return;
                        }
                        __instance.DescriptionBox.DescriptionText.text = TFTVCommonMethods.FormatKey(ExplorationTimeKey, text, string.Format(TimeFormat, hours));
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }

                /// <summary>
                /// Returns the exploration hours for the site, reduced by the Exploration affinity rank
                /// of the highest-ranked qualifying operative aboard the vehicle (option 1 = time reduction).
                /// </summary>
                private static bool TryGetAdjustedExplorationHours(GeoAbility ability, GeoSite selectedSite, out int hours)
                {
                    hours = 0;
                    GeoVehicle geoVehicle = ability?.GeoActor as GeoVehicle;
                    GeoSite geoSite = geoVehicle?.CurrentSite ?? selectedSite;
                    if (geoSite == null)
                    {
                        return false;
                    }
                    double totalHours = TFTVVanillaFixes.Geoscape.ExplorationTimeCalls.Of(geoSite).TimeSpan.TotalHours;
                    if (totalHours <= 0.0)
                    {
                        return false;
                    }

                    // Apply Exploration affinity time reduction (mirrors the formula in GeoSite_get_ExplorationTime patch)
                    if (geoVehicle != null)
                    {
                        List<GeoCharacter> soldiers = geoVehicle.Soldiers != null
                            ? geoVehicle.Soldiers.ToList()
                            : new List<GeoCharacter>();

                        int rank = GetActiveGeoscapeRank(
                            geoVehicle.GeoLevel,
                            soldiers,
                            LeaderSelection.AffinityApproach.Exploration,
                            requiredOption: 1);

                        if (rank > 0)
                        {
                            totalHours = Math.Max(1d, totalHours - rank);
                        }
                    }

                    hours = Mathf.CeilToInt((float)totalHours);
                    return true;
                }
            }

            [HarmonyPatch(typeof(GeoVehicle), "StartExploringCurrentSite")]
            private static class GeoVehicle_StartExploringCurrentSite_AffinityExplorationBonus_Patch
            {
                static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
                private static void Prefix(GeoVehicle __instance)
                {
                    try
                    {

                        BeginExplorationAdjustment(__instance);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }

                private static void Postfix(GeoVehicle __instance)
                {
                    try
                    {

                        EndExplorationAdjustment();
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

            /// <summary>
            /// Exploration hours with the Exploration affinity reduction applied, while a vehicle is starting to explore.
            /// Called through TFTVVanillaFixes.Geoscape.ExplorationTimeCalls: a postfix on GeoSite.get_ExplorationTime
            /// never ran, because the game's callers inline that getter.
            /// </summary>
            internal static double ApplyExplorationAffinity(GeoSite site, double hours)
            {
                if (!TFTVAircraftReworkMain.AircraftReworkOn || !ShouldApplyExplorationAdjustment(site))
                {
                    return hours;
                }

                return Math.Min(hours, Math.Max(1d, hours - _pendingExplorationRank));
            }

            private static void BeginExplorationAdjustment(GeoVehicle vehicle)
            {
                _pendingExplorationSite = null;
                _pendingExplorationRank = 0;

                if (!TFTVBaseRework.BaseReworkCheck.BaseReworkEnabled)
                {

                    return;
                }

                if (vehicle == null)
                {

                    return;
                }

                if (vehicle.CurrentSite == null)
                {

                    return;
                }

                List<GeoCharacter> soldiers = vehicle.Soldiers != null
                    ? vehicle.Soldiers.ToList()
                    : new List<GeoCharacter>();

                int chosenOption = Affinities.AffinityBenefitsChoices.GetGeoscapeBenefitChoice(
                    vehicle.GeoLevel,
                    LeaderSelection.AffinityApproach.Exploration);



                int rank = GetActiveGeoscapeRank(
                    vehicle.GeoLevel,
                    soldiers,
                    LeaderSelection.AffinityApproach.Exploration,
                    requiredOption: 1);


                if (rank <= 0)
                {

                    return;
                }

                _pendingExplorationSite = vehicle.CurrentSite;
                _pendingExplorationRank = rank;

            }

            private static void EndExplorationAdjustment()
            {


                _pendingExplorationSite = null;
                _pendingExplorationRank = 0;
            }

            private static bool ShouldApplyExplorationAdjustment(GeoSite site)
            {
                if (!TFTVBaseRework.BaseReworkCheck.BaseReworkEnabled)
                {

                    return false;
                }

                if (site == null)
                {

                    return false;
                }

                if (_pendingExplorationSite == null)
                {

                    return false;
                }

                if (_pendingExplorationRank <= 0)
                {

                    return false;
                }

                if (!ReferenceEquals(site, _pendingExplorationSite))
                {

                    return false;
                }

                return true;
            }


            public static void ApplyExplorationBenefitOption1IncreasedReward(GeoscapeEventContext context, string eventID, ref GeoFactionReward reward)
            {
                try
                {
                    // COMMENTED OUT — still balancing the resource reward bonus for Exploration option 1.
                    // Option 1 is now: Exploration is 1 hour faster (time reduction, handled in GeoSite_get_ExplorationTime and UI patches).
                    // The resource reward increase below is kept for reference during balancing.

                    /*
                    if (!BaseReworkCheck.BaseReworkEnabled) return;

                    if (!eventID.StartsWith("EX"))
                    {
                        TFTVLogger.Always($"{DiagTag} Skipping reward adjustment for event {eventID} because it does not start with 'EX'.");
                        return;
                    }

                    if (reward == null || reward.Resources == null || reward.Resources.IsEmpty)
                    {
                        return;
                    }

                    if (context?.Site == null || context.Site.Type != GeoSiteType.Exploration)
                    {
                        return;
                    }

                    GeoVehicle vehicle = context.Vehicle;

                    if (vehicle == null)
                    {
                        return;
                    }

                    List<GeoCharacter> soldiers = vehicle.Soldiers != null
                   ? vehicle.Soldiers.ToList()
                   : new List<GeoCharacter>();

                    int chosenOption = Affinities.AffinityBenefitsChoices.GetGeoscapeBenefitChoice(
                        vehicle.GeoLevel,
                        LeaderSelection.AffinityApproach.Exploration);

                    if (chosenOption != 1)
                    {
                        return;
                    }

                    int rank = GetActiveGeoscapeRank(
                        vehicle.GeoLevel,
                        soldiers,
                        LeaderSelection.AffinityApproach.Exploration,
                        requiredOption: 1);

                    ResourcePack increasedResouces = new ResourcePack() { };

                    foreach (ResourceUnit resource in reward.Resources)
                    {
                        if (resource.Type == ResourceType.Materials || resource.Type == ResourceType.Supplies || resource.Type == ResourceType.Tech)
                        {
                            float increasedValue = resource.Value * (1f + 0.1f * rank);
                            increasedResouces.Add(new ResourceUnit(resource.Type, increasedValue));
                            TFTVLogger.Always($"{DiagTag} Exploration event reward {resource.Type} increased to {increasedValue} from {resource.Value}).");
                        }
                        else
                        {
                            increasedResouces.Add(resource);
                        }
                    }
                    reward.Resources = increasedResouces;
                    */
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

           
        }

        /// <summary>
        /// Returns the best-ranked operative (by name) with Exploration option 2 affinity,
        /// along with their rank. Returns null if none.
        /// </summary>
        internal static bool TryGetExplorationColonyDetectionOperative(
            GeoLevelController level,
            out string operativeName,
            out int rank)
        {
            operativeName = null;
            rank = 0;
            try
            {
                if (level?.PhoenixFaction?.Soldiers == null)
                    return false;

                int chosenOption = Affinities.AffinityBenefitsChoices.GetGeoscapeBenefitChoice(
                    level, LeaderSelection.AffinityApproach.Exploration);

                if (chosenOption != 2)
                    return false;

                GeoCharacter bestChar = null;
                int bestRank = 0;
                foreach (GeoCharacter soldier in level.PhoenixFaction.Soldiers)
                {
                    int r = GetAffinityRankForApproach(soldier, LeaderSelection.AffinityApproach.Exploration);
                    if (r > bestRank)
                    {
                        bestRank = r;
                        bestChar = soldier;
                    }
                }

                if (bestChar == null || bestRank <= 0)
                    return false;

                operativeName = bestChar.DisplayName;
                rank = bestRank;
                return true;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

        internal static int GetOccultAttackWarningLeadHours(GeoLevelController level)
        {
            try
            {
                if (level?.PhoenixFaction?.Soldiers == null)
                {
                    return 0;
                }

                int rank = GetActiveGeoscapeRank(level, level.PhoenixFaction.Soldiers.ToList(), LeaderSelection.AffinityApproach.Occult, requiredOption: 1);
                return rank <= 0 ? 0 : 24 * rank;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return 0;
            }
        }

        internal static float GetAircraftSpeedMultiplier(GeoVehicle geoVehicle)
        {
            int rank = GetActiveGeoscapeRank(geoVehicle.GeoLevel, geoVehicle.Soldiers.ToList(), LeaderSelection.AffinityApproach.Compute, requiredOption: 1);
            return rank <= 0 ? 1f : 1f + (0.10f * rank);
        }


        internal static int GetComputeHavenAttackWarningLeadHours(GeoLevelController level)
        {
            try
            {

                if (Affinities.AffinityBenefitsChoices.GetGeoscapeBenefitChoice(
                    level, LeaderSelection.AffinityApproach.Compute) != 2)
                {
                    return 0;
                }

                List<GeoCharacter> soldiers = level.PhoenixFaction.Soldiers.ToList();
                List<string> rankedOperatives = new List<string>();
                int bestRosterRank = 0;

                foreach (GeoCharacter soldier in soldiers)
                {
                    int rank = GetAffinityRankForApproach(soldier, LeaderSelection.AffinityApproach.Compute);
                    if (rank <= 0)
                    {
                        continue;
                    }

                    if (rank > bestRosterRank)
                    {
                        bestRosterRank = rank;
                    }
                }

                int leadHours = bestRosterRank * 12;


                return leadHours;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return 0;
            }
        }

        internal static float GetMistPenaltyMultiplier(GeoVehicle geoVehicle)
        {
            int rank = GetActiveGeoscapeRank(geoVehicle.GeoLevel, geoVehicle.Soldiers.ToList(), LeaderSelection.AffinityApproach.Occult, requiredOption: 2);
            return rank <= 0 ? 1f : Mathf.Max(0f, 1f - (0.15f * rank));
        }

        internal static float GetMistBuffMultiplier(GeoVehicle geoVehicle)
        {
            int rank = GetActiveGeoscapeRank(geoVehicle.GeoLevel, geoVehicle.Soldiers.ToList(), LeaderSelection.AffinityApproach.Occult, requiredOption: 2);
            return rank <= 0 ? 1f : 1f + (0.15f * rank);
        }

        internal static float GetAircraftMaintenanceLossMultiplier(GeoVehicle geoVehicle)
        {
            int rank = GetActiveGeoscapeRank(geoVehicle.GeoLevel, geoVehicle.Soldiers.ToList(), LeaderSelection.AffinityApproach.Machinery, requiredOption: 2);
            return rank <= 0 ? 1f : Mathf.Max(0f, 1f - (0.25f * rank));
        }

        /// <summary>
        /// Stamina each operative got from PsychoSociology after the last mission, by character id. The broken-limb rule
        /// (TFTVStamina.CheckBrokenLimbs) sets Stamina to zero later in the same Geoscape load (ApplyMissionResults runs first),
        /// which wiped the recovery; it gives this back after zeroing (Blathergut report, 2026-12-17).
        /// </summary>
        internal static readonly Dictionary<int, float> PsychoSociologyStaminaGiven = new Dictionary<int, float>();

        internal static void ApplyPostMissionRecovery(GeoMission mission, TacMissionResult result, GeoSquad squad)
        {
            try
            {
                GeoLevelController level = mission.Level;

                TFTVLogger.Always($"{DiagTag} Checking for post-mission recovery benefits... " +
                    $"level null? {level == null}, squad null: {squad == null}, phoenix won? {DidPhoenixWin(result, level)}");

                if (level == null || squad == null || !DidPhoenixWin(result, level))
                {
                    return;
                }

                List<GeoCharacter> squadSoldiers = squad.Soldiers?.ToList() ?? new List<GeoCharacter>();

                // PsychoSociology option 1: handled via ResourceMissionOutcomeDef_ApplyOutcome_AffinityHavenDefenseReward_Patch

                // PsychoSociology option 2: all operatives in the aircraft recover Stamina after a mission
                int psychoSociologyRank = GetActiveGeoscapeRank(level, squadSoldiers, LeaderSelection.AffinityApproach.PsychoSociology, requiredOption: 2);

                TFTVLogger.Always($"{DiagTag} PsychoSociology post-mission stamina recovery rank: {psychoSociologyRank}.");

                if (psychoSociologyRank > 0 && squad.Soldiers != null)
                {
                    float staminaAmount = Affinities.AffinityBenefitsChoices.PsychoSociologyStaminaPerRank * psychoSociologyRank;
                    PsychoSociologyStaminaGiven.Clear();

                    foreach (GeoCharacter soldier in squad.Soldiers)
                    {
                        if (soldier?.Fatigue?.Stamina == null)
                        {
                            continue;
                        }

                        soldier.Fatigue.Stamina.AddRestrictedToMax(staminaAmount);
                        PsychoSociologyStaminaGiven[soldier.Id] = staminaAmount;
                    }
                }

                int biotechRank = GetActiveGeoscapeRank(level, squadSoldiers, LeaderSelection.AffinityApproach.Biotech, requiredOption: 1);

                TFTVLogger.Always($"{DiagTag} Biotech post-mission recovery rank: {biotechRank}.");

                if (biotechRank > 0 && squad.Soldiers != null)
                {
                    float healAmount = 30f * biotechRank;
                    foreach (GeoCharacter soldier in squad.Soldiers)
                    {
                        TFTVLogger.Always($"{DiagTag} Healing {soldier.DisplayName} for {healAmount} due to Biotech affinity.");
                        soldier.Heal(healAmount);
                    }
                }

                // Exploration option 2 (post-mission stamina) removed; now: +15% Pandoran Colony detection after attack (see AircraftReworkGeoscape.Scanning.cs)

                int machineryRank = GetActiveGeoscapeRank(level, squadSoldiers, LeaderSelection.AffinityApproach.Machinery, requiredOption: 1);

                TFTVLogger.Always($"{DiagTag} Machinery post-mission recovery rank: {machineryRank}.");

                if (machineryRank > 0 && squad.Vehicles != null)
                {
                    int repairAmount = 150 * machineryRank;
                    foreach (GeoCharacter vehicle in squad.Vehicles)
                    {
                        vehicle.Heal(repairAmount);
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static bool DidPhoenixWin(TacMissionResult result, GeoLevelController level)
        {
            if (result?.FactionResults == null || level?.PhoenixFaction?.FactionDef == null)
            {
                return false;
            }

            FactionResult phoenixResult = result.FactionResults.FirstOrDefault(r => r?.FactionDef == level.PhoenixFaction.PPFactionDef);
            return phoenixResult != null && phoenixResult.State == TacFactionState.Won;
        }

        private static int GetActiveGeoscapeRank(
            GeoLevelController level,
            List<GeoCharacter> operativesInvolved,
            LeaderSelection.AffinityApproach approach,
            int requiredOption)
        {
            try
            {
                int chosenOption = Affinities.AffinityBenefitsChoices.GetGeoscapeBenefitChoice(level, approach);

                if (chosenOption != requiredOption)
                {
                    return 0;
                }

                int bestRank = 0;
                foreach (GeoCharacter soldier in operativesInvolved)
                {
                    int rank = GetAffinityRankForApproach(soldier, approach);
                    if (rank > bestRank)
                    {
                        bestRank = rank;
                    }
                }

                return bestRank;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return 0;
            }
        }

        private static int GetAffinityRankForApproach(GeoCharacter character, LeaderSelection.AffinityApproach approach)
        {
            if (character?.Progression?.Abilities == null)
            {
                return 0;
            }

            PassiveModifierAbilityDef[] abilities = GetApproachAbilities(approach);
            if (abilities == null || abilities.Length < 3)
            {
                return 0;
            }

            if (character.Progression.Abilities.Contains(abilities[2]))
            {
                return 3;
            }

            if (character.Progression.Abilities.Contains(abilities[1]))
            {
                return 2;
            }

            if (character.Progression.Abilities.Contains(abilities[0]))
            {
                return 1;
            }

            return 0;
        }

        private static PassiveModifierAbilityDef[] GetApproachAbilities(LeaderSelection.AffinityApproach approach)
        {
            switch (approach)
            {
                case LeaderSelection.AffinityApproach.PsychoSociology:
                    return Affinities.PsychoSociology;
                case LeaderSelection.AffinityApproach.Exploration:
                    return Affinities.Exploration;
                case LeaderSelection.AffinityApproach.Occult:
                    return Affinities.Occult;
                case LeaderSelection.AffinityApproach.Biotech:
                    return Affinities.Biotech;
                case LeaderSelection.AffinityApproach.Machinery:
                    return Affinities.Machinery;
                case LeaderSelection.AffinityApproach.Compute:
                    return Affinities.Compute;
                default:
                    return null;
            }
        }

        internal static void ApplyVisitedSiteBenefits(PhoenixPoint.Geoscape.Levels.Factions.GeoPhoenixFaction phoenixFaction, GeoVehicle vehicle)
        {
            try
            {
                if (!TFTVBaseRework.BaseReworkCheck.BaseReworkEnabled || phoenixFaction == null || vehicle?.CurrentSite == null)
                {
                    return;
                }

                GeoSite site = vehicle.CurrentSite;
                if (site.Type != GeoSiteType.Haven)
                {
                    return;
                }

                ApplyBiotechHavenVisitAttitudeBonus(phoenixFaction, vehicle, site);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static void ApplyBiotechHavenVisitAttitudeBonus(
            PhoenixPoint.Geoscape.Levels.Factions.GeoPhoenixFaction phoenixFaction,
            GeoVehicle vehicle,
            GeoSite site)
        {
            try
            {
                if (phoenixFaction == null || vehicle?.Soldiers == null || site == null)
                {
                    return;
                }

                GeoHaven haven = site.GetComponent<GeoHaven>();
                if (haven?.Leader == null)
                {
                    return;
                }

                int visitingRank = GetActiveGeoscapeRank(site.GeoLevel, vehicle.Soldiers.ToList(), LeaderSelection.AffinityApproach.Biotech, requiredOption: 2);
                if (visitingRank <= 0)
                {
                    return;
                }

                int storedRank = GetStoredBiotechHavenAttitudeRank(site);
                if (visitingRank <= storedRank)
                {
                    return;
                }

                int deltaRank = visitingRank - storedRank;
                int attitudeIncrease = 15 * deltaRank;

                if (!TryIncreaseLeaderAttitudeToPhoenix(haven, phoenixFaction, attitudeIncrease))
                {
                    TFTVLogger.Always($"{DiagTag} Failed to apply Biotech haven leader attitude bonus at {site.LocalizedSiteName}.");
                    return;
                }

                SetStoredBiotechHavenAttitudeRank(site, visitingRank);

                // TODO: Show the stored Biotech haven attitude bonus rank in Haven info next to leader attitude.
                TFTVLogger.Always($"{DiagTag} Biotech haven leader attitude at {site.LocalizedSiteName} increased by {attitudeIncrease} (rank {storedRank} -> {visitingRank}).");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static int GetStoredBiotechHavenAttitudeRank(GeoSite site)
        {
            try
            {
                if (site?.SiteTags == null)
                {
                    return 0;
                }

                for (int rank = 3; rank >= 1; rank--)
                {
                    if (site.SiteTags.Contains(GetBiotechHavenAttitudeRankSiteTag(rank)))
                    {
                        return rank;
                    }
                }

                return 0;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return 0;
            }
        }

        private static void SetStoredBiotechHavenAttitudeRank(GeoSite site, int rank)
        {
            try
            {
                if (site?.SiteTags == null)
                {
                    return;
                }

                for (int existingRank = 1; existingRank <= 3; existingRank++)
                {
                    string tag = GetBiotechHavenAttitudeRankSiteTag(existingRank);
                    if (site.SiteTags.Contains(tag))
                    {
                        site.SiteTags.Remove(tag);
                    }
                }

                if (rank >= 1 && rank <= 3)
                {
                    string newTag = GetBiotechHavenAttitudeRankSiteTag(rank);
                    if (!site.SiteTags.Contains(newTag))
                    {
                        site.SiteTags.Add(newTag);
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static string GetBiotechHavenAttitudeRankSiteTag(int rank)
        {
            return $"{BiotechHavenAttitudeRankSiteTagPrefix}{rank}";
        }

        private static bool TryIncreaseLeaderAttitudeToPhoenix(
    GeoHaven haven,
    PhoenixPoint.Geoscape.Levels.Factions.GeoPhoenixFaction phoenixFaction,
    int delta)
        {
            try
            {
                if (haven?.Leader?.Diplomacy == null || phoenixFaction == null || delta <= 0)
                {
                    return false;
                }

                object diplomacy = haven.Leader.Diplomacy;
                int currentValue = haven.Leader.Diplomacy.GetDiplomacy(phoenixFaction);
                int targetValue = Math.Min(currentValue + delta, 100);

                if (TryInvokeDiplomacyMethod(diplomacy, "SetDiplomacy", phoenixFaction, targetValue))
                {
                    return true;
                }

                if (TryInvokeDiplomacyMethod(diplomacy, "ChangeDiplomacy", phoenixFaction, delta))
                {
                    return true;
                }

                if (TryInvokeDiplomacyMethod(diplomacy, "ModifyDiplomacy", phoenixFaction, delta))
                {
                    return true;
                }

                return false;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

        private static bool TryInvokeDiplomacyMethod(
            object target,
            string methodName,
            GeoFaction faction,
            int value)
        {
            try
            {
                if (target == null || faction == null || string.IsNullOrEmpty(methodName))
                {
                    return false;
                }

                IEnumerable<System.Reflection.MethodInfo> methods =
                    AccessTools.GetDeclaredMethods(target.GetType())
                    .Concat(target.GetType().GetMethods())
                    .Where(m => m.Name == methodName)
                    .Distinct();

                foreach (System.Reflection.MethodInfo method in methods)
                {
                    System.Reflection.ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != 2)
                    {
                        continue;
                    }

                    if (!parameters[0].ParameterType.IsInstanceOfType(faction))
                    {
                        continue;
                    }

                    object convertedValue;
                    Type secondParameterType = parameters[1].ParameterType;

                    if (secondParameterType == typeof(int))
                    {
                        convertedValue = value;
                    }
                    else if (secondParameterType == typeof(float))
                    {
                        convertedValue = (float)value;
                    }
                    else if (secondParameterType == typeof(double))
                    {
                        convertedValue = (double)value;
                    }
                    else
                    {
                        continue;
                    }

                    method.Invoke(target, new object[] { faction, convertedValue });
                    return true;
                }

                return false;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

        internal static int GetPsychoSociologyDeliriumRecoveryBonusPercent(
    GeoLevelController level,
    List<GeoCharacter> operativesInvolved)
        {
            // PsychoSociology option 2 is now: all operatives recover Stamina after a mission (handled in ApplyPostMissionRecovery).
            // Delirium recovery bonus has been removed. Returning 0 to neutralise the call in TFTVDelirium.RemoveDeliriumPerks.
            return 0;

            /*
            try
            {
                int rank = GetActiveGeoscapeRank(
                    level,
                    operativesInvolved,
                    LeaderSelection.AffinityApproach.PsychoSociology,
                    requiredOption: 2);

                return rank <= 0 ? 0 : 15 * rank;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return 0;
            }
            */
        }
    }
}
