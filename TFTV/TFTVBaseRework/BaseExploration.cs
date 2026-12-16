using Base.Core;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Common.View.ViewControllers;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Abilities;
using PhoenixPoint.Geoscape.Entities.Missions;
using PhoenixPoint.Geoscape.Entities.Sites;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using PhoenixPoint.Geoscape.View;
using PhoenixPoint.Geoscape.View.DataObjects;
using PhoenixPoint.Geoscape.View.ViewControllers.Modal;
using PhoenixPoint.Geoscape.View.ViewModules;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.Android;

namespace TFTV.TFTVBaseRework
{
    internal static class PhoenixBaseExplorationConfig
    {

        public const int InfestationChancePercent = 10;

        /// <summary>
        /// Sites currently completing exploration.
        ///
        /// GeoFaction.OnVehicleSiteExplored() calls GeoFaction.UpdateVehicleSite().
        /// We block UpdateVehicleSite() for unexplored Phoenix bases on normal arrival,
        /// but allow it during real exploration completion.
        /// </summary>
        public static readonly HashSet<GeoSite> ExplorationCompletionInProgress = new HashSet<GeoSite>();

        public static bool IsTargetPhoenixBase(GeoSite site)
        {
            return site != null
                && site.Type == GeoSiteType.PhoenixBase
                && site.State == GeoSiteState.Abandoned
                && site.Owner != null
                && site.Owner.IsEnvironmentFaction;
        }

        public static bool IsPhoenixFaction(GeoFaction faction)
        {
            return faction is GeoPhoenixFaction;
        }

        public static bool IsKnownButUnexploredPhoenixBase(GeoSite site, GeoFaction faction)
        {
            return IsTargetPhoenixBase(site)
                && IsPhoenixFaction(faction)
                && site.GetVisible(faction)
                && site.GetInspected(faction)
                && !site.GetVisited(faction);
        }
    }



    /// <summary>
    /// Prevent normal aircraft arrival from marking inspected Phoenix bases as visited.
    ///
    /// Vanilla UpdateVehicleSite() marks any inspected site visited immediately on arrival.
    /// For this mod, abandoned Phoenix bases should only become visited after the
    /// explicit Explore Site action completes.
    /// </summary>
    [HarmonyPatch(typeof(GeoFaction), "UpdateVehicleSite")]
    internal static class GeoFaction_UpdateVehicleSite_BlockAutoVisit_Patch
    {
        static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
        private static bool Prefix(GeoFaction __instance, GeoVehicle vehicle, GeoSite site)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return true;
            }

            if (!PhoenixBaseExplorationConfig.IsKnownButUnexploredPhoenixBase(site, __instance))
            {
                return true;
            }

            // Let vanilla UpdateVehicleSite run only while OnVehicleSiteExplored is executing.
            // This allows real exploration completion to mark the site visited.
            if (PhoenixBaseExplorationConfig.ExplorationCompletionInProgress.Contains(site))
            {
                return true;
            }

            // Normal arrival: do not mark visited, do not fire VehicleVisitedSite.
            return false;
        }
    }

    /// <summary>
    /// Allow Explore Site on inspected-but-unvisited abandoned Phoenix bases.
    ///
    /// Vanilla ExploreSiteAbility rejects inspected targets, so we override only this
    /// specific Phoenix-base case.
    /// </summary>
    [HarmonyPatch(typeof(ExploreSiteAbility), "GetTargetDisabledStateInternal")]
    internal static class ExploreSiteAbility_GetTargetDisabledStateInternal_Patch
    {
        static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
        private static bool Prefix(
            ExploreSiteAbility __instance,
            GeoAbilityTarget target,
            ref GeoAbilityTargetDisabledState __result)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return true;
            }

            GeoSite site = target.Actor as GeoSite;
            GeoVehicle vehicle = __instance.GeoActor as GeoVehicle;
            GeoFaction viewer = __instance.Viewer;

            if (!PhoenixBaseExplorationConfig.IsKnownButUnexploredPhoenixBase(site, viewer))
            {
                return true;
            }

            if (vehicle == null || vehicle.CurrentSite != site)
            {
                __result = GeoAbilityTargetDisabledState.TargetRequirementsNotMet;
                return false;
            }

            if (site.ExplorationTime == 0f)
            {
                __result = GeoAbilityTargetDisabledState.TargetRequirementsNotMet;
                return false;
            }

            if (!site.GetVisible(viewer))
            {
                __result = GeoAbilityTargetDisabledState.TargetRequirementsNotMet;
                return false;
            }

            __result = GeoAbilityTargetDisabledState.NotDisabled;
            return false;
        }
    }



    /// <summary>
    /// Roll the infestation chance when explicit exploration completes.
    ///
    /// If the roll passes, CreatePhoenixBaseInfestationMission() is called immediately.
    /// Vanilla then marks the site visited and the UI's normal VehicleVisitedSite flow
    /// can notice the active mission.
    /// </summary>
    [HarmonyPatch(typeof(GeoFaction), "OnVehicleSiteExplored")]
    internal static class GeoFaction_OnVehicleSiteExplored_PhoenixBaseInfestation_Patch
    {
        static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
        private static void Prefix(GeoFaction __instance, GeoVehicle vehicle)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return;
            }

            GeoSite site = vehicle?.CurrentSite;

            if (!PhoenixBaseExplorationConfig.IsKnownButUnexploredPhoenixBase(site, __instance))
            {
                return;
            }

            PhoenixBaseExplorationConfig.ExplorationCompletionInProgress.Add(site);

            if (site.ActiveMission != null)
            {
                return;
            }

            int roll = UnityEngine.Random.Range(0, 100);

            int chance = PhoenixBaseExplorationConfig.InfestationChancePercent;

            if (site.IsInMist)
            {
                chance *= 2;
            }

            if (roll < chance)
            {
                site.CreatePhoenixBaseInfestationMission();

                TFTVLogger.Always(
                    $"[OnVehicleSiteExplored] Phoenix base exploration infestation triggered at '{site}'. " +
                    $"Roll={roll}, Chance={chance}%"
                );
            }
            else
            {
                TFTVLogger.Always(
                    $"[OnVehicleSiteExplored] Phoenix base exploration infestation did not trigger at '{site}'. " +
                    $"Roll={roll}, Chance={chance}%"
                );
            }
        }

        private static void Postfix(GeoFaction __instance, GeoVehicle vehicle)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return;
            }

            GeoSite site = vehicle?.CurrentSite;

            if (site != null)
            {
                PhoenixBaseExplorationConfig.ExplorationCompletionInProgress.Remove(site);
            }

            // If no mission was triggered by the infestation roll, open the base activation UI
            // so the player can immediately choose to ransack, set up an outpost, or activate.
            if (site == null || site.ActiveMission != null)
            {
                return;
            }

            if (!(__instance is GeoPhoenixFaction faction))
            {
                return;
            }

            ActivateBaseAbility activateAbility = site.GetAbilities<GeoAbility>()
                .OfType<ActivateBaseAbility>()
                .FirstOrDefault();

            if (activateAbility == null)
            {
                return;
            }

            GeoAbilityTarget target = new GeoAbilityTarget(site) { Faction = faction };
            if (!activateAbility.CanActivate(target))
            {
                return;
            }

            if (activateAbility.View != null && activateAbility.View.HasActivationUI)
            {
               // TFTVLogger.Always($"[GeoFaction_OnVehicleSiteExplored] Opening base activation UI for '{site}' after exploration.");
                activateAbility.View.ShowActivationUI(target);
            }
        }
    }

    /// <summary>
    /// Disable vanilla activation-time infestation.
    ///
    /// Vanilla BaseInfestationCheck uses campaign day, mist, and base infestation
    /// counter. This mod wants the only infestation roll to be the exploration
    /// completion roll above.
    /// </summary>
    [HarmonyPatch(typeof(GeoPhoenixBase), nameof(GeoPhoenixBase.BaseInfestationCheck))]
    internal static class GeoPhoenixBase_BaseInfestationCheck_DisableVanilla_Patch
    {
        static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
        private static bool Prefix(GeoPhoenixBase __instance, ref bool __result)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return true;
            }

            GeoSite site = __instance.Site;

            if (!PhoenixBaseExplorationConfig.IsTargetPhoenixBase(site))
            {
                return true;
            }

            __result = false;
            return false;
        }
    }

    /// <summary>
    /// The ambush briefing (GeoAmbushBrief, see GeoscapeView_BaseInfestationCheck_DisableVanilla_Patch) shown for an
    /// abandoned base's infestation mission. Vanilla AmbushDataBind.ModalShowHandler casts the modal's data to
    /// GeoAmbushMission and threw InvalidCastException on it every time, before filling in the mission details and
    /// playing the sound (tester logs since 2026-11-28). For any other mission this does what vanilla does, without
    /// the cast.
    /// </summary>
    [HarmonyPatch(typeof(AmbushDataBind), "ModalShowHandler")]
    internal static class AmbushDataBind_ModalShowHandler_NotAnAmbush_Patch
    {
        private static void HookHide(AmbushDataBind bind, UIModal modal)
        {
            System.Reflection.EventInfo hide = typeof(UIModal).GetEvent("OnModalHide");
            Delegate handler = Delegate.CreateDelegate(hide.EventHandlerType, bind, "ModalHideHandler");
            hide.AddEventHandler(modal, handler);
        }

        private static bool Prefix(AmbushDataBind __instance, UIModal modal, ref bool ____shown, ref UIModal ____modal)
        {
            try
            {
                if (modal == null || modal.Data is GeoAmbushMission || !(modal.Data is GeoMission mission))
                {
                    return true;
                }

                if (____shown)
                {
                    return false;
                }

                ____shown = true;

                if (____modal == null)
                {
                    ____modal = modal;
                    HookHide(__instance, modal);
                }

                if (__instance.BackgroundImages != null && __instance.BackgroundImages.Length > 0 && __instance.Background != null)
                {
                    UnityEngine.Sprite sprite = __instance.BackgroundImages[UnityEngine.Random.Range(0, __instance.BackgroundImages.Length)];

                    if (sprite != null)
                    {
                        __instance.Background.sprite = sprite;
                    }
                }

                __instance.CommonMissionData?.SetData(__instance.CommonResources, mission);

                if (__instance.ShowSound != null && __instance.ShowSound.IsValid())
                {
                    __instance.ShowSound.Post(__instance.gameObject);
                }

                TFTVLogger.Always($"[AmbushBrief] ambush briefing shown for {mission.GetType().Name} {mission.MissionDef?.name}");
                return false;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }
    }

    [HarmonyPatch(typeof(MissionModalDataBind), nameof(MissionModalDataBind.ModalShowHandler))]
    internal static class MissionModalDataBind_ModalShowHandler_Patch
    {
        static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;

        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;
        private static void Postfix(MissionModalDataBind __instance, UIModal modal)
        {
            //  TFTVLogger.Always($"[MissionModalDataBind_ModalShowHandler_Patch] Checking for base infestation mission to modify briefing.");
            try
            {
                if (__instance == null || modal == null || modal.Data == null)
                {
                    return;
                }

                if (!BaseReworkCheck.BaseReworkEnabled)
                {
                    return;
                }

                //   TFTVLogger.Always($"[MissionModalDataBind_ModalShowHandler_Patch] got here 0");

                GeoMission geoMission = modal.Data as GeoMission;
                
                if(geoMission == null)
                {
                    return;
                }

               // TFTVLogger.Always($"[MissionModalDataBind_ModalShowHandler_Patch] got here 1");

                if (geoMission.IsCompleted) return;

                if(geoMission.MissionDef == null) return;

                if (geoMission.MissionDef.MissionTags == null) return;

                // TFTVLogger.Always($"[MissionModalDataBind_ModalShowHandler_Patch] got here 2");

                MissionTypeTagDef baseInfestationtTag = DefCache.GetDef<MissionTypeTagDef>("MissionTypeBaseInfestation_MissionTagDef");
               
                
                
                if (!geoMission.MissionDef.MissionTags.Contains(baseInfestationtTag)) return;

             

                //  TFTVLogger.Always($"[MissionModalDataBind_ModalShowHandler_Patch] Base infestation mission detected, modifying briefing.");

                if (__instance?.BackgroundImage != null)
                {
                    //    TFTVLogger.Always($"[MissionModalDataBind_ModalShowHandler_Patch] Setting custom background image for base infestation mission.");

                    var sprite = Helper.CreateSpriteFromImageFile("Background_CoolPP.jpg");
                    if (sprite != null)
                    {
                        __instance.BackgroundImage.sprite = sprite;
                        __instance.BackgroundImage.preserveAspect = true;

                        // TFTVLogger.Always($"[MissionModalDataBind_ModalShowHandler_Patch] Custom background image set successfully.");
                    }
                }

                __instance.ObjectiveTitleText.Term = "KEY_MISSION_PX_BASE_INFESTED_BRIEFING_NAME";
                __instance.DescriptionText.Term = "KEY_MISSION_PX_BASE_INFESTED_BRIEFING_DESCRIPTION";


                CommonMissionDataController commonMissionDataController = modal.GetComponentInChildren<CommonMissionDataController>();
                commonMissionDataController.gameObject.SetActive(false);
            }
            catch (Exception ex)
            {
                TFTVLogger.Error(ex);
                throw;
            }

        }
    }


    [HarmonyPatch(typeof(GeoscapeView), "GetMissionBriefModal")]
    internal static class GeoscapeView_BaseInfestationCheck_DisableVanilla_Patch
    {
        static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
        private static void Postfix(GeoscapeView __instance, GeoMission mission, ref ModalType __result)
        {
            if (!BaseReworkCheck.BaseReworkEnabled)
            {
                return;
            }

            if (mission is GeoPhoenixBaseInfestationMission && !TFTVBaseDefenseGeoscape.PhoenixBasesInfested.Contains(mission.Site.SiteId))
            {
                TFTVLogger.Always($"[GeoscapeView_GetMissionBriefModal] Returning GeoAmbushBrief for GeoPhoenixBaseInfestationMission.");
                __result = ModalType.GeoAmbushBrief;
            }
        }
    }

    /// <summary>
    /// Override the displayed infestation chance on the short Phoenix base tooltip
    /// for unexplored abandoned bases when BaseRework is active.
    ///
    /// Vanilla's BaseInfestationCheck is suppressed for these bases, so InfestedChance
    /// would show 0%. We replace it with our exploration roll chance: 25%, or 50% if in mist.

    [HarmonyPatch(typeof(UIModuleShortPhoenixBaseTooltip), "SetTooltipData")]
    internal static class UIModuleShortPhoenixBaseTooltip_SetTooltipData_ExplorationChance_Patch
    {
        static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
        private static void Postfix(UIModuleShortPhoenixBaseTooltip __instance, PhoenixBaseShortInfoData baseData)
        {
            try
            {
               // TFTVLogger.Always($"[UIModuleShortPhoenixBaseTooltip_SetTooltipData_ExplorationChance_Patch] Checking if tooltip update for unexplored Phoenix base to set infestation chance. " +
                //    $"Base name: {baseData?.BaseName?.Localize()}");

                if (!BaseReworkCheck.BaseReworkEnabled)
                {
                    return;
                }

                if (baseData == null)
                {
                    return;
                }

              /*  // Only modify unexplored (not yet activated, not currently infested) bases.
                if (baseData.IsActivated || baseData.IsBaseInfested)
                {
                    return;
                }*/

                GeoLevelController geoLevel = GameUtl.CurrentLevel().GetComponent<GeoLevelController>();
                if (geoLevel == null)
                {
                    return;
                }

                // Find the matching abandoned Phoenix base site by name.
                GeoSite site = geoLevel.Map.AllSites
                    .FirstOrDefault(s =>s.GetComponent<GeoPhoenixBase>()!=null && s.SiteName.Localize() == baseData.BaseName.Localize());

                //TFTVLogger.Always($"[UIModuleShortPhoenixBaseTooltip_SetTooltipData_ExplorationChance_Patch] Found site: {site?.LocalizedSiteName}");

                if (site == null)
                {
                    return;
                }

                bool isExplored = site.GetVisited(site.GeoLevel.PhoenixFaction);

                if (isExplored)
                {
                    __instance.InfestationSectionGroup.SetActive(value: false);
                    __instance.InfestationThreatText.gameObject.SetActive(value: false);

                }
                else
                {
                  
                    __instance.InfestationSectionGroup.SetActive(value: true);
                    __instance.InfestationThreatText.gameObject.SetActive(value: true);

                    int chance = PhoenixBaseExplorationConfig.InfestationChancePercent;

                    if (site.IsInMist)
                    {
                        chance *= 2;
                    }

                    __instance.InfestationThreatText.text = $"{chance}%";

                }
            }
            catch (Exception ex)
            {
                TFTVLogger.Error(ex);
            }
        }
    }

    [HarmonyPatch(typeof(GeoPhoenixFaction), "ActivateBaseFromExploration")]
    public static class GeoPhoenixFaction_ActivateBaseFromExploration_Patch
    {
        static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;

        public static bool Prefix(GeoPhoenixFaction __instance, GeoSite site)
        {
            try
            {
                if (!BaseReworkCheck.BaseReworkEnabled) return true;

                site.ActiveMission = null;

                // A Phoenix base lost in a base defense and won back: it was already ours, so it
                // comes back active. Only abandoned bases cleared on exploration wait for activation.
                if (TFTVBaseDefenseGeoscape.Reclaim.IsLostPhoenixBase(site))
                {
                    TFTVBaseDefenseGeoscape.Reclaim.Reactivate(site, "reclaim mission won");
                    site.RefreshVisuals();
                    return false;
                }

                site.RefreshVisuals();
                TFTVLogger.Always($"[GeoPhoenixFaction_ActivateBaseFromExploration_Patch] Skipping activation for  " +
                    $"'{site.LocalizedSiteName}' because after infestation.");
                return false;

            }
            catch (Exception ex)
            {
                TFTVLogger.Error(ex);
                throw;
            }
        }
    }
}
