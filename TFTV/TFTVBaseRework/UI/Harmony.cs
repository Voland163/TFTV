using Base.Core;
using Base.Serialization.General;
using HarmonyLib;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.UI;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Sites;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using PhoenixPoint.Geoscape.View.ViewModules;
using PhoenixPoint.Geoscape.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using static TFTV.TFTVBaseRework.BaseReworkCheck;
using static TFTV.TFTVBaseRework.PersonnelData;
using static TFTV.TFTVBaseRework.TrainingFacilityRework;
using static TFTV.TFTVBaseRework.Workers;
using Object = UnityEngine.Object;

namespace TFTV.TFTVBaseRework
{

    [HarmonyPatch(typeof(UIModuleGeoRosterTabs), nameof(UIModuleGeoRosterTabs.CheckAvailableTabs))]
    public static class UIModuleGeoRosterTabs_CheckAvailableTabs_Patch
    {
        static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
        private static void Postfix(UIModuleGeoRosterTabs __instance)
        {

            if (!BaseReworkEnabled)
            {
                return;
            }

            if (__instance?.SoldiersTab == null)
                return;

            string replacement = TFTVCommonMethods.ConvertKeyToString("KEY_FIELD_OPERATIVES");


            Text tmp = __instance.SoldiersTab.GetComponentInChildren<Text>(true);
            if (tmp != null)
            {
                tmp.text = replacement;
                return;
            }

        }
    }

    public static partial class PersonnelManagementUI
    {
        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;

        private const string PersonnelContainerName = "TFTV_PersonnelContainer";
        private const string LogPrefix = "[PersonnelUI]";

        private static Font _puristaSemibold;
        internal static Font PuristaSemibold
        {
            get
            {
                if (_puristaSemibold == null)
                {
                    _puristaSemibold = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>()
                        ?.View?.GeoscapeModules?.PhoenixpediaModule?.EntryTitle?.font;
                }
                return _puristaSemibold;
            }
        }

        private static GameObject _personnelPanel;
        private static GameObject _modalRoot;
        private static bool _deploymentUIActive;

        // Cached state/level so button handlers can rebuild the panel.
        private static UIStateRosterRecruits _cachedState;
        private static GeoLevelController _cachedLevel;

        #region Column Icon Placeholder
        /// <summary>
        /// Placeholder: replace with actual sprite lookup per assignment.
        /// Return null to show a gray square placeholder.
        /// </summary>
        /// 

        private static Sprite _unassignedSprite = null;
        private static Sprite _researchSprite = null;
        private static Sprite _manufacturingSprite = null;
        private static Sprite _deployTrainSprite = null;
        private static Sprite _dismissSprite = null;
        private static bool _dismissSpriteReported;
        private static Sprite _deploySprite = null;

        /// <summary>
        /// The Phoenix base glyph, for the control that sends someone to a base: the faction's own
        /// base icon first, and failing that the one the edit screen shows beside an operative's
        /// name to say where they are stationed.
        /// </summary>
        internal static Sprite GetDeployIconSprite()
        {
            if (_deploySprite != null)
            {
                return _deploySprite;
            }

            try
            {
                GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                GeoFactionDef phoenixDef = level?.PhoenixFaction?.Def;

                _deploySprite = phoenixDef?.SmallBaseIcon
                    ?? phoenixDef?.DefaultBaseIcon
                    ?? level?.View?.GeoscapeModules?.ActorCycleModule?.PhoenixBaseIcon?.sprite;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            return _deploySprite;
        }

        /// <summary>Part of the sprite name the geoscape gives its dismiss control.</summary>
        private const string DismissIconNameFragment = "CharacterDismiss";

        /// <summary>
        /// The stop sign the geoscape's own edit-unit controls dismiss an operative with, read back
        /// off that button rather than copied into the mod's textures, so dismissing from this
        /// screen is marked with the same icon as dismissing from the edit screen.
        /// </summary>
        internal static Sprite GetDismissIconSprite()
        {
            if (_dismissSprite != null)
            {
                return _dismissSprite;
            }

            try
            {
                var dismissButton = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>()
                    ?.View?.GeoscapeModules?.ActorCycleModule?.EditUnitButtonsController?.DismissButton;

                if (dismissButton != null)
                {
                    // The module is not on screen while this panel is, so its own objects are
                    // inactive and have to be included in the search.
                    Image[] images = dismissButton.GetComponentsInChildren<Image>(true);

                    _dismissSprite = images.FirstOrDefault(image => IsDismissSprite(image?.sprite))?.sprite
                        // The button's own image is its frame; the icon is one of its children.
                        ?? images.FirstOrDefault(image => image?.sprite != null
                            && image.gameObject != dismissButton.gameObject)?.sprite;
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            if (_dismissSprite != null)
            {
                TFTVLogger.Always($"{LogPrefix} Dismiss icon resolved to '{_dismissSprite.name}'.");
                return _dismissSprite;
            }

            if (!_dismissSpriteReported)
            {
                _dismissSpriteReported = true;
                TFTVLogger.Always($"{LogPrefix} Dismiss icon not found on the edit-unit button; the button falls back to its caption.");
            }

            return null;
        }

        private static bool IsDismissSprite(Sprite sprite)
        {
            if (sprite == null)
            {
                return false;
            }

            return sprite.name.IndexOf(DismissIconNameFragment, StringComparison.OrdinalIgnoreCase) >= 0
                || (sprite.texture != null
                    && sprite.texture.name.IndexOf(DismissIconNameFragment, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static Sprite GetColumnIconSprite(PersonnelAssignment assignment)
        {
            // TODO: Return actual sprites here. Example:
            switch (assignment)
            {
                case PersonnelAssignment.Unassigned:

                    if (_unassignedSprite != null)
                    {
                        return _unassignedSprite;
                    }
                    else
                    {
                        _unassignedSprite = Helper.CreateSpriteFromImageFile("personnel.png");
                        return _unassignedSprite;
                    }


                case PersonnelAssignment.Research:

                    if (_researchSprite != null)
                    {
                        return _researchSprite;
                    }
                    else
                    {
                        _researchSprite = DefCache.GetDef<ViewElementDef>("E_ViewElement [ResearchLab_PhoenixFacilityDef]").SmallIcon;
                        return _researchSprite;
                    }

                case PersonnelAssignment.Manufacturing:
                    if (_manufacturingSprite != null)
                    {
                        return _manufacturingSprite;
                    }
                    else
                    {
                        _manufacturingSprite = DefCache.GetDef<ViewElementDef>("E_ViewElement [FabricationPlant_PhoenixFacilityDef]").SmallIcon;
                        return _manufacturingSprite;
                    }

                case PersonnelAssignment.Training:
                    if (_deployTrainSprite != null)

                    {
                        return _deployTrainSprite;
                    }
                    else
                    {
                        _deployTrainSprite = DefCache.GetDef<ViewElementDef>("E_ViewElement [TrainingFacility_PhoenixFacilityDef]").SmallIcon;
                        return _deployTrainSprite;

                    }

            }
            return null;
        }
        #endregion

        #region Daily Tick
        internal static void DailyTick(GeoLevelController level)
        {
            if (!BaseReworkEnabled)
            {
                return;
            }

            try
            {
                if (level?.PhoenixFaction == null)
                {
                    TFTVLogger.Always($"{LogPrefix} DailyTick skipped: level or PhoenixFaction is null.");
                    return;
                }

                bool opened = TryOpenNextCompletedDeployment(level);

            }
            catch (Exception e) { TFTVLogger.Error(e); }
        }

        // Tracks the currently-hooked level/handler pair so we can unsubscribe safely
        // (GeoLevelController.HourTicked is a real instance event; Harmony patching won't
        // reach it, so we subscribe/unsubscribe explicitly on Geoscape start/end).
        private static GeoLevelController _hourlyHookedLevel;
        private static Action<int> _hourlyTickHandler;

        /// <summary>
        /// Subscribes to GeoLevelController.HourTicked so completed training deployments
        /// are offered to the player up to once per in-game hour, instead of waiting for
        /// the once-per-day DailyUpdate checkpoint. Safe to call multiple times; any
        /// previous subscription is removed first.
        /// </summary>
        internal static void HookHourlyDeploymentCheck(GeoLevelController level)
        {
            try
            {
                UnhookHourlyDeploymentCheck();

                if (level == null)
                {
                    TFTVLogger.Always($"{LogPrefix} HookHourlyDeploymentCheck aborted: level is null.");
                    return;
                }

                _hourlyTickHandler = _ => DailyTick(level);
                level.HourTicked += _hourlyTickHandler;
                _hourlyHookedLevel = level;
                _nextEndedTrainingCheck = 0f;

                TFTVLogger.Always($"{LogPrefix} Hooked GeoLevelController.HourTicked for hourly deployment-completion checks.");
            }
            catch (Exception e) { TFTVLogger.Error(e); }
        }

        /// <summary>
        /// Unsubscribes from GeoLevelController.HourTicked. Must be called on Geoscape end
        /// to avoid leaking a handler onto a stale/destroyed level instance.
        /// </summary>
        internal static void UnhookHourlyDeploymentCheck()
        {
            try
            {
                if (_hourlyHookedLevel != null && _hourlyTickHandler != null)
                {
                    _hourlyHookedLevel.HourTicked -= _hourlyTickHandler;
                    TFTVLogger.Always($"{LogPrefix} Unhooked GeoLevelController.HourTicked.");
                }
            }
            catch (Exception e) { TFTVLogger.Error(e); }
            finally
            {
                _hourlyHookedLevel = null;
                _hourlyTickHandler = null;
            }
        }

        private const float EndedTrainingRetrySeconds = 5f;
        private static float _nextEndedTrainingCheck;

        /// <summary>
        /// Opens the deployment screen as soon as a training's time is up. The hourly check alone left a gap of up to an hour:
        /// a training that ended at 00:06 had no timer any more and read as ready, but nothing opened until 01:00 (user log
        /// 2026-12-28). Called from the agenda's refresh: about every frame while time runs, and once when the Geoscape is
        /// shown on pause, so a save made in that gap opens it too. The hourly check stays as a backup.
        /// </summary>
        internal static void OpenDeploymentIfTrainingEnded(GeoLevelController level, GeoFaction viewer)
        {
            try
            {
                // Only once the save's trainees and assignments are back (the hook is the last step of that), and only with
                // Phoenix as the viewer: the deployment request is dropped otherwise.
                if (!BaseReworkEnabled || _deploymentUIActive || level == null || !ReferenceEquals(level, _hourlyHookedLevel)
                    || viewer == null || viewer != level.PhoenixFaction || Time.unscaledTime < _nextEndedTrainingCheck)
                {
                    return;
                }

                RecruitTrainingSession ended = GetEndedRecruitSessions(level).FirstOrDefault(s =>
                    GetPersonnelByUnitId(s.Character.Id)?.Assignment == PersonnelAssignment.Training
                    && (!s.WasDismissed || level.PhoenixFaction.Skillpoints >= PersonnelRestrictions.GetRedeployCost(s.Character)));

                if (ended == null)
                {
                    return;
                }

                // Set first: closing the training refreshes the agenda, which leads back here.
                _nextEndedTrainingCheck = Time.unscaledTime + EndedTrainingRetrySeconds;
                TFTVLogger.Always($"{LogPrefix} Training of {ended.Character.DisplayName} has ended (paused: {level.Timing.Paused}): opening its deployment");
                TryOpenNextCompletedDeployment(level);
            }
            catch (Exception e) { TFTVLogger.Error(e); }
        }

        private static int _deploymentUIActiveSetAtFrame = -1;
        private const int DeploymentUIStaleFrameThreshold = 180; // ~3s at 60fps safety window

        private static void ResetStaleDeploymentUIFlag()
        {
            if (_deploymentUIActive && _deploymentUIActiveSetAtFrame >= 0
                && Time.frameCount - _deploymentUIActiveSetAtFrame > DeploymentUIStaleFrameThreshold)
            {
                TFTVLogger.Always($"{LogPrefix} _deploymentUIActive detected stale (deployment state never entered); resetting.");
                _deploymentUIActive = false;
                _deploymentUIActiveSetAtFrame = -1;
            }
        }

        private static void AutoOpenVanillaDeploymentUI(GeoLevelController level, GeoPhoenixFaction faction, PersonnelInfo person)
        {
            try
            {
                if (level == null || faction == null || person == null)
                {
                    TFTVLogger.Always($"{LogPrefix} AutoOpenVanillaDeploymentUI aborted: level/faction/person null.");
                    return;
                }

                if (faction != level.PhoenixFaction)
                {
                    TFTVLogger.Always($"{LogPrefix} AutoOpenVanillaDeploymentUI aborted: faction is not the current viewer faction, PrepareDeployAsset would no-op.");
                    return;
                }

                GeoCharacter character = TrainingFacilityRework.FinalizeRecruitTrainingForUI(level, person.Character, early: false);
                if (character == null)
                {
                    TFTVLogger.Always($"{LogPrefix} AutoOpenVanillaDeploymentUI failed: FinalizeRecruitTrainingForUI returned null for {GetPersonnelName(person)}.");
                    return;
                }

                PersonnelData.RemovePersonnel(faction, person);

                CloseModal();

                _deploymentUIActive = true;
                _deploymentUIActiveSetAtFrame = Time.frameCount;

                faction.RemoveCharacter(character);

                level.View.PrepareDeployAsset(faction, character, null, null, manufactured: false, spaceFull: false);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        [HarmonyPatch(typeof(UIStateAssetDeployment), "EnterState")]
        internal static class UIStateAssetDeployment_EnterState_PersonnelManagement
        {
            static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
            private static void Postfix()
            {
                if (!BaseReworkEnabled)
                {
                    return;
                }
                // Confirms the deployment state actually entered; keeps the stale-flag window tight.
                _deploymentUIActiveSetAtFrame = Time.frameCount;
            }
        }

        private static bool TryOpenNextCompletedDeployment(GeoLevelController level)
        {
            try
            {
                if (level?.PhoenixFaction == null)
                {
                    TFTVLogger.Always($"{LogPrefix} TryOpenNextCompletedDeployment aborted: level or PhoenixFaction is null.");
                    return false;
                }

                ResetStaleDeploymentUIFlag();

                if (_deploymentUIActive)
                {
                    TFTVLogger.Always($"{LogPrefix} TryOpenNextCompletedDeployment blocked: deployment UI already active.");
                    return false;
                }

                foreach (PersonnelInfo p in Assignments.Values.OrderBy(x => GetPersonnelName(x)))
                {
                    if (p == null)
                    {
                        TFTVLogger.Always($"{LogPrefix} Candidate skipped: PersonnelInfo is null.");
                        continue;
                    }

                    string name = GetPersonnelName(p);
                    string assignment = p.Assignment.ToString();
                    bool hasCharacter = p.Character != null;


                    if (p.Assignment != PersonnelAssignment.Training)
                    {
                        continue;
                    }

                    if (p.Character == null)
                    {
                        TFTVLogger.Always($"{LogPrefix} Candidate {name} skipped: training assignment but Character is null.");
                        continue;
                    }

                    RecruitTrainingSession session = TrainingFacilityRework.GetRecruitSession(p.Character);
                    bool complete = TrainingFacilityRework.IsRecruitTrainingComplete(p.Character, level);


                    if (complete)
                    {
                        // A dismissed trainee the player can't afford to redeploy would fail silently and block
                        // every trainee after it; skip it until there are enough SP.
                        if (session != null && session.WasDismissed
                            && level.PhoenixFaction.Skillpoints < PersonnelRestrictions.GetRedeployCost(p.Character))
                        {
                            continue;
                        }

                        AutoOpenVanillaDeploymentUI(level, level.PhoenixFaction, p);

                        return true;
                    }
                }


            }
            catch (Exception e) { TFTVLogger.Error(e); }

            return false;
        }
        #endregion

        #region Harmony
        [HarmonyPatch(typeof(UIStateRosterRecruits), "EnterState")]
        internal static class UIStateRosterRecruits_EnterState_PersonnelManagement
        {
            static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
            private static void Postfix(UIStateRosterRecruits __instance)
            {
                if (!BaseReworkEnabled)
                {
                    return;
                }

                try
                {
                    CreatePersonnelPanel(__instance);
                    GeoLevelController controller = GameUtl.CurrentLevel().GetComponent<GeoLevelController>();
                    TFTVHints.BaseReworkHints.TriggerPersonnelHint(controller);
                }
                catch (Exception e) { TFTVLogger.Error(e); }
            }
        }

        [HarmonyPatch(typeof(UIStateRosterRecruits), "ExitState")]
        internal static class UIStateRosterRecruits_ExitState_PersonnelManagement
        {
            static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
            private static void Postfix()
            {
                if (!BaseReworkEnabled)
                {
                    return;
                }

                try
                {

                    if (_personnelPanel != null) { Object.Destroy(_personnelPanel); _personnelPanel = null; }
                    CloseModal();
                    _deploymentUIActive = false;
                    ResetPanelViews();
                    _cachedState = null;
                    _cachedLevel = null;
                    _puristaSemibold = null; // reset so it re-resolves from live level on next open

                }
                catch (Exception e) { TFTVLogger.Error(e); }
            }
        }



        [HarmonyPatch(typeof(UIStateAssetDeployment), "ExitState")]
        internal static class UIStateAssetDeployment_ExitState_PersonnelManagement
        {
            static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
            private static void Postfix()
            {
                if (!BaseReworkEnabled)
                {
                    return;
                }

                try
                {

                    _deploymentUIActive = false;

                    GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();

                    bool opened = TryOpenNextCompletedDeployment(level);

                }
                catch (Exception e) { TFTVLogger.Error(e); }
            }
        }


        [HarmonyPatch(typeof(UIModuleRecruitsList), nameof(UIModuleRecruitsList.SetRecruitsList))]
        public static class PersonnelManagementPatch
        {
            static bool Prepare() => TFTVAircraftReworkMain.AircraftReworkOn;
            public static void Postfix(UIModuleRecruitsList __instance)
            {
                if (!BaseReworkEnabled)
                {
                    return;
                }


                if (__instance == null || __instance.RecruitsListRoot == null) return;
                __instance.NoRecruitsMessage.SetActive(false);
                __instance.NoRecruitsMessageTextBackground.SetActive(false);
                __instance.SpecializationController.gameObject.SetActive(false);
                __instance.InfoController.gameObject.SetActive(false);
            }
        }
        #endregion
    }
}
