using Base.Core;
using Base.Serialization.General;
using PhoenixPoint.Common.Levels.Missions;
using PhoenixPoint.Modding;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using TFTV.TFTVBaseRework;

namespace TFTV
{

    /// <summary>
    /// Mod's custom save data for tactical.
    /// </summary>
    [SerializeType(SerializeMembersByDefault = SerializeMembersType.SerializeAll)]
    public class TFTVTacInstanceData
    {
        // public int ExampleData;
        // Dictionary to transfer the characters geoscape stamina to tactical level by actor ID
        public Dictionary<int, List<string>> charactersWithBrokenLimbs = TFTVStamina.charactersWithDisabledBodyParts;
        public int TBTVVariable;
        public bool UmbraResearched;
        public Dictionary<int, int> DeadSoldiersDelirium;// = TFTVRevenant.DeadSoldiersDelirium;
                                                         //    public TimeUnit timeRevenantLastSeenSaveData = TFTVRevenant.timeRevenantLastSeen;
                                                         //    public TimeSpan timeLastRevenantSpawned = TFTVRevenant.timeLastRevenantSpawned;
        public List<string> revenantSpecialResistance;// = TFTVRevenant.revenantSpecialResistance;
        public bool revenantSpawned;// = TFTVRevenant.revenantSpawned;
        public bool revenantCanSpawnSaveDate;// = TFTVRevenant.revenantCanSpawn;
        public bool revenantCooldownOver;
        public bool VO19ResistanceDeployed;
        public List<int> ExtraRevenantIds;
        public Dictionary<string, int> humanEnemiesLeaderTacticsSaveData;// = TFTVHumanEnemies.HumanEnemiesAndTactics;
        public int difficultyLevelForTacticalSaveData;// = TFTVHumanEnemies.difficultyLevel;
        public int infestedHavenPopulationSaveData;// = TFTVInfestationStory.HavenPopulation;
        public string infestedHavenOriginalOwnerSaveData;// = TFTVInfestationStory.OriginalOwner;
        public Dictionary<int, int[]> ProjectOsirisStatsTacticalSaveData;// = TFTVRevenantResearch.ProjectOsirisStats;
        public bool ProjectOrisisCompletedSaveData;// = TFTVRevenantResearch.ProjectOsiris;
        public int RevenantId;
        public bool[] VoidOmensCheck = TFTVVoidOmens.VoidOmensCheck;
        public bool LOTAReworkActiveInTactical;
        public bool TurnZeroMethodsExecuted;
        public bool[] BaseDefenseConsole;
        public float BaseDefenseAttackProgress;
        public int BaseDefenseStratToBeAnnounced;
        public int BaseDefenseStratToBeImplemented;
        public bool[] StratsAlreadyImplementedAtBD;
        public bool AutomataResearched;
        public List<string> HopliteKillList;
        public Dictionary<float, float> ConsolePositionsInBaseDefense;
        public Dictionary<int, int> CyclopsMolecularTargeting;
        public int DeployedAircraftCaptureCapacity;
        public bool ContainmentFacilityPresent;
        public bool ScyllaCaptureModule;
        public int AvailableContainment;

        public string AircraftName;
        public string AircraftViewElement;

        public bool Update35TacticalCheck;
        public bool DeploymentPromptHidden;
        public bool StrongerPandoransTactical;
        public bool NerfAncientsWeaponsTactical;
        public bool StaminaSetToZeroAfterInjury;
        public bool HarshAttritionTactical;
        public List<string> HarshAttritionAutopsies;
        public List<string> HarshAttritionVivisections;
        public List<string> HarshAttritionTemplates;
        public List<string> HarshAttritionParts;
        public List<string> HarshAttritionNewTemplates;
        public List<string> HarshAttritionNewParts;
        public int ODILevel;
        public int internalDifficultyCheck;
        public Dictionary<string, int> PandoransInContainment;
        public Dictionary<string, int> PandoransInContainmentEscaped;
        public bool ScyllaLoose;
        public bool Breach;
        public List<float> SecondaryStrikeForceCoordinates;
        public int EtermesVulnerabilityResistanceTactical = TFTVNewGameOptions.EtermesResistanceAndVulnerability;
        public int RevenantPoints;
        public Dictionary<string, int> UnDesirablesActorsSpawned;
        public Dictionary<int, string> OperativesPortraits;
        public List<string> AvailableSecondaryObjectives;
        public int AccumulatedRevenantPoints;
        /// <summary>Charges of mutation weapons (actor name|weapon def guid): they aren't in the game's own save.</summary>
        public Dictionary<string, int> AdaptiveWeaponCharges;
        public List<string> HumanEnemiesGangNames;
        public string RevenantResistanceDamageTypeGuid;
        public int[] AircraftModulesInTactical;
        public int AblativeVestTierIndex;
        public int HazmatVestTierIndex;
        public Dictionary<string, int> AffinityTacticalBenefitChoices;
        public Dictionary<string, float> BiotechMedkitOption2RestoreAppliedByActorId;
        public List<string> AIStanceContactFactions;
        public List<string> AIStanceTactics;
        public List<string> AIBottleTest;
        public int SpiderDroneLaunchers;
    }

    /// <summary>
    /// Represents a mod instance specific for Tactical game.
    /// Each time Tactical level is loaded, new mod's ModTactical is created. 
    /// </summary>
    public class TFTVTactical : ModTactical
    {
        // private static readonly DefCache DefCache = TFTVMain.Main.DefCache;
        private static void ImplementSpecialMissions(TacticalLevelController controller)
        {
            try
            {
                TFTVBaseDefenseTactical.Map.Consoles.SpawnConsoles.PlaceObjectives(controller);
                TFTVRescueVIPMissions.CheckAndImplementVIPRescueMIssions(controller);
                TFTVPalaceMission.CheckPalaceMission();
                TFTVAncients.CyclopsAbilities.CyclopsResistance.ResetCyclopsDefense();
                TFTVAncientsGeo.AncientsResearch.CheckResearchStateOnGeoscapeEndAndOnTacticalStart(null);
                TFTVAncientsGeo.AncientsResearch.SyncLiveAutomataAbilities(controller);
                //  TFTVAncients.AncientDeployment.ImplementSpecialMission(controller);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }

        private static void ImplementConfigOptions(TacticalLevelController controller)
        {
            try
            {
                TFTVConfig config = TFTVMain.Main.Config;

                if (config.Flinching)
                {
                    TFTVLogger.Always($"Flinching should be on");

                    controller.FireTargetTimeScale = 1f;
                    //  Controller.FirstPersonShootingTimeScale = 0.2f;
                }
                else
                {
                    controller.FireTargetTimeScale = 0.1f;
                    //  Controller.FirstPersonShootingTimeScale = 0.1f;

                }


                if (config.DisableTacSaves)
                {
                    GameUtl.CurrentLevel().GetComponent<TacticalLevelController>().GameController.SaveManager.IsSaveEnabled = false;
                }

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }


        private static void RunChecksForAllMissions(TacticalLevelController controller)
        {
            try
            {
                TFTVHumanEnemies.RollCount = 0;
                TFTVSpecialDifficulties.DefModifying.CheckForSpecialDifficulties();
                TFTVRevenant.Resistance.CheckIfRevenantPresent(controller);
                TFTVUI.Tactical.DamagePrediction.RemoveDamagePredictionBar();
            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }


        }

        private static void RunBetaTestChecks()
        {
            try
            {
                TFTVBetaSaveGamesFixes.CorrrectPhoenixSaveManagerDifficulty();
                // TFTVNewGameOptions.Change_Crossbows();
            }

            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }

        }



        public static bool TurnZeroMethodsExecuted = false;
        /// <summary>
        /// Called when Tactical starts.
        /// </summary>
        public override void OnTacticalStart()
        {

            /// Tactical level controller is accessible at any time.
            TacticalLevelController tacController = Controller;

            // Mutation weapons rebuilt by a load get the charges they had when saved.
            TFTVVanillaFixes.Tactical.AdaptiveWeaponChargesOnLoad.ApplyPending(tacController);

            // Runs again from the deployment phase's release, once the held-back factions have spawned.
            if (TFTVPlayerDeploymentPhase.TryDeferTacticalStart(this, tacController))
            {
                return;
            }

            /// ModMain is accesible at any time

            TFTVLogger.Always("OnTacticalStarted");
            ImplementSpecialMissions(tacController);
            ImplementConfigOptions(tacController);
            RunChecksForAllMissions(tacController);
            TFTVAICombatAbilities.AlertState.AlertOnTacticalStart(tacController);
            RunBetaTestChecks();


            /*             List<BreachEntrance> breachEntrances = tacController.Map.GetActors<BreachEntrance>().ToList();

                         foreach(BreachEntrance breachEntrance in breachEntrances) 
                 {
                     TFTVLogger.Always($"{breachEntrance.Pos}");

                 }*/


            // TFTVTacticalUtils.RevealAllSpawns(tacController);

            TFTVLogger.Always("The count of Human tactics in play is " + TFTVHumanEnemies.HumanEnemiesAndTactics.Count);
            foreach (TFTVVoidOmensExpansion.VoidOmenEntry voidOmen in TFTVVoidOmensExpansion.VoidOmenCatalog.Entries)
            {
                if (voidOmen.TacticalScope != TFTVVoidOmensExpansion.VoidOmenTacticalScope.None)
                {
                    TFTVLogger.Always($"VO{voidOmen.Id} Active {TFTVVoidOmens.VoidOmensCheck[voidOmen.Id]}");
                }
            }
            TFTVLogger.Always("Project Osiris researched " + TFTVRevenant.TFTVRevenantResearch.ProjectOsiris);

            TFTVLogger.Always($"Deployed Aircraft capture capacity is {TFTVCapturePandorans.AircraftCaptureCapacity}");
            TFTVLogger.Always($"Available containment is {TFTVCapturePandorans.ContainmentSpaceAvailable}");
            TFTVLogger.Always($"Containment facility is present {TFTVCapturePandorans.ContainmentFacilityPresent}");
            TFTVLogger.Always($"Scylla Capture Module is present {TFTVCapturePandorans.ScyllaCaptureModulePresent}");
            TFTVLogger.Always($"Stronger Pandorans {TFTVNewGameOptions.StrongerPandoransSetting}");
            TFTVLogger.Always($"Nerf ancients weapons {TFTVNewGameOptions.ImpossibleWeaponsAdjustmentsSetting}");
            TFTVLogger.Always($"Harsh Attrition {TFTVNewGameOptions.HarshAttritionSetting}");
            TFTVLogger.Always($"Mission: {Controller.TacMission.MissionData.MissionType.name}");
            TFTVLogger.Always($"Current ODI level: {TFTVODIandVoidOmenRoll.CurrentODI_Level}");
            TFTVLogger.Always($"Difficulty level is {tacController.Difficulty.name} and treated as {TFTVSpecialDifficulties.DifficultyOrderConverter(tacController.Difficulty.Order)} after TFTV conversion.");
            TFTVLogger.Always($"Etermes vulnerability/resistance: {TFTVNewGameOptions.EtermesResistanceAndVulnerability}");

            if (TFTVAircraftReworkMain.AircraftReworkOn)
            {
                TFTVLogger.Always($"# Aircraft modules in tactical: {TFTVAircraftReworkMain.InternalData.ModulesInTactical.Where(b => b > 0).Count()}\n" +
                    $"{AircraftReworkTacticalModules.ReportModulesPresent()}");

                TFTVDrills.DrillsHarmony.NeuralLink.RefreshNeuralLinkStatus();
                AircraftReworkTacticalModules.HeliosStatisChamber.ImplementVestBuff();
                AircraftReworkTacticalModules.GroundAttackWeapon.ImplementGroundAttackWeaponModule(Controller);
                TFTVIncidents.MachineryRepairDefs.GrantRankAbilitiesOnMissionStart(Controller);
                TFTVIncidents.AffinityTacticalEffects.ComputeTacticalBenefits.ApplyMissionStartBenefits(Controller);

            }



            TFTVLimbHitMalus.RefreshAll(Controller);
            TFTVHarshAttrition.PandoranVariance.RefreshKillScyllaObjectiveText();
            TFTVVanillaFixes.Tactical.StairRampShotFix.RecordRamps();
            TFTVVanillaFixes.Tactical.PropDrawnColliders.Apply();
            TFTVVanillaFixes.Tactical.ColliderSeamFillers.AddFillers();
            TFTVVanillaFixes.Tactical.IglooDoorwayColliderTrim.Trim();
            TFTVVanillaFixes.Tactical.DeadPoseOnLoadTacticalVanillaFixes.CheckCorpsesLater(Controller);
            TFTVVanillaFixes.Tactical.BrokenClimbLinks.SwitchOffLater(Controller);

            TFTVLogger.Always("Tactical start completed");

            TFTVNJQuestline.IntroMission.RunOnTacticalStart(Controller);

           
        }

        /// <summary>
        /// Called when Tactical ends.
        /// </summary>
        public override void OnTacticalEnd()
        {

            TFTVLogger.Always("OnTacticalEnd check");
            TFTVRevenant.revenantCanSpawn = false;
            TFTVRevenant.revenantCooldownOver = false;
            TFTVRevenant.TFTVRevenantResearch.CheckRevenantCapturedOrKilled(Controller);
            TFTVHarshAttrition.PandoranVariance.RecordCaptures(Controller);

            base.OnTacticalEnd();

        }

        /// <summary>
        /// Called when Tactical save is being process. At this point level is already created, but TacticalStart is not called.
        /// </summary>
        /// <param name="data">Instance data serialized for this mod. Cannot be null.</param>
        public override void ProcessTacticalInstanceData(object instanceData)
        {
            try
            {

                TFTVLogger.Always("Tactical save is being processed");

                TFTVCommonMethods.ClearInternalVariablesOnStateChangeAndLoad();

                PersonnelData.ClearAssignments();
                TrainingFacilityRework.ClearAllSessions();

                TFTVTacInstanceData data = (TFTVTacInstanceData)instanceData;
                TFTVStamina.charactersWithDisabledBodyParts = data.charactersWithBrokenLimbs;
                TFTVVoidOmens.VoidOmensCheck = TFTVVoidOmens.ToFullFlagArray(data.VoidOmensCheck);
                TFTVTouchedByTheVoid.TBTVVariable = data.TBTVVariable;
                TFTVTouchedByTheVoid.UmbraResearched = data.UmbraResearched;
                TFTVRevenant.DeadSoldiersDelirium = data.DeadSoldiersDelirium;

                TFTVRevenant.revenantSpawned = data.revenantSpawned;
                TFTVRevenant.revenantSpecialResistance = data.revenantSpecialResistance;
                TFTVRevenant.revenantCanSpawn = data.revenantCanSpawnSaveDate;
                TFTVRevenant.revenantCooldownOver = data.revenantCooldownOver;
                TFTVRevenant.Resistance.VO19ResistanceDeployed = data.VO19ResistanceDeployed;
                TFTVRevenant.ExtraRevenantIds = data.ExtraRevenantIds ?? new List<int>();
                TFTVSpiderDroneLaunchers.HandedOut = data.SpiderDroneLaunchers;
                TFTVRevenant.TFTVRevenantResearch.ProjectOsirisStats = data.ProjectOsirisStatsTacticalSaveData;
                TFTVRevenant.TFTVRevenantResearch.ProjectOsiris = data.ProjectOrisisCompletedSaveData;
                TFTVRevenant.TFTVRevenantResearch.PreviousRevenantPoints = data.AccumulatedRevenantPoints;
                TFTVVanillaFixes.Tactical.AdaptiveWeaponChargesOnLoad.Load(data.AdaptiveWeaponCharges);
                TFTVRevenant.Resistance.RevenantResistanceDamageTypeGuid = data.RevenantResistanceDamageTypeGuid;

                TFTVHumanEnemies.HumanEnemiesAndTactics = data.humanEnemiesLeaderTacticsSaveData;
                TFTVHumanEnemies.HumanEnemiesGangNames = data.HumanEnemiesGangNames;
                TFTVInfestation.HavenPopulation = data.infestedHavenPopulationSaveData;
                TFTVInfestation.OriginalOwner = data.infestedHavenOriginalOwnerSaveData;
                TFTVRevenant.revenantID = data.RevenantId;
                TFTVBaseDefenseTactical.TimeLeft = data.BaseDefenseAttackProgress;
                TFTVBaseDefenseTactical.StratToBeAnnounced = data.BaseDefenseStratToBeAnnounced;
                TFTVBaseDefenseTactical.StratToBeImplemented = data.BaseDefenseStratToBeImplemented;
                TFTVBaseDefenseTactical.UsedStrats = data.StratsAlreadyImplementedAtBD;
                TFTVBaseDefenseTactical.ConsolePositions = data.ConsolePositionsInBaseDefense;
                TFTVAncients.CyclopsMolecularDamageBuff = data.CyclopsMolecularTargeting;
                TFTVCapturePandorans.AircraftCaptureCapacity = data.DeployedAircraftCaptureCapacity;
                TFTVCapturePandorans.ContainmentFacilityPresent = data.ContainmentFacilityPresent;
                TFTVCapturePandorans.ScyllaCaptureModulePresent = data.ScyllaCaptureModule;
                TFTVCapturePandorans.AircraftName = data.AircraftName;
                TFTVCapturePandorans.AircraftViewElement = data.AircraftViewElement;
                TFTVODIandVoidOmenRoll.CurrentODI_Level = data.ODILevel;

                //  TFTVVoidOmens.ModifyVoidOmenTacticalObjectives(Controller.TacMission.MissionData.MissionType);
                //TFTVCapturePandorans.ModifyCapturePandoransTacticalObjectives(Controller.TacMission.MissionData.MissionType);
                TFTVBaseDefenseTactical.Objectives.ModifyBaseDefenseTacticalObjectives(Controller.TacMission.MissionData.MissionType);
                TFTVVoidOmens.ImplementHavenDefendersAlwaysHostile(Controller);
                TFTVAncientsGeo.AutomataResearched = data.AutomataResearched;
                TFTVAncients.AlertedHoplites = data.HopliteKillList;
                TFTVCapturePandorans.ContainmentSpaceAvailable = data.AvailableContainment;
                TFTVNewGameOptions.Update35Check = data.Update35TacticalCheck;
                TFTVPlayerDeploymentPhase.PromptHidden = TFTVPlayerDeploymentPhase.PromptHidden || data.DeploymentPromptHidden;
                TFTVNewGameOptions.StrongerPandoransSetting = data.StrongerPandoransTactical;
                TFTVNewGameOptions.ImpossibleWeaponsAdjustmentsSetting = data.NerfAncientsWeaponsTactical;
                TFTVNewGameOptions.StaminaPenaltyFromInjurySetting = data.StaminaSetToZeroAfterInjury;
                TFTVNewGameOptions.HarshAttritionSetting = data.HarshAttritionTactical;
                TFTVHarshAttrition.PandoranVariance.AutopsiedClassTags = data.HarshAttritionAutopsies ?? new List<string>();
                // Saves from before vivisections were told apart: the autopsy list held both.
                TFTVHarshAttrition.PandoranVariance.VivisectedClassTags = data.HarshAttritionVivisections ?? TFTVHarshAttrition.PandoranVariance.AutopsiedClassTags;
                TFTVHarshAttrition.PandoranVariance.EncounteredTemplates = new HashSet<string>(data.HarshAttritionTemplates ?? new List<string>());
                TFTVHarshAttrition.PandoranVariance.EncounteredParts = new HashSet<string>(data.HarshAttritionParts ?? new List<string>());
                TFTVHarshAttrition.PandoranVariance.NewTemplates = new HashSet<string>(data.HarshAttritionNewTemplates ?? new List<string>());
                TFTVHarshAttrition.PandoranVariance.NewParts = new HashSet<string>(data.HarshAttritionNewParts ?? new List<string>());
                TFTVNewGameOptions.InternalDifficultyCheckTactical = data.internalDifficultyCheck;
                TFTVBaseDefenseTactical.Map.DeploymentZones.SecondaryStrikeForceVector = data.SecondaryStrikeForceCoordinates;
                TFTVRevenant.TFTVRevenantResearch.RevenantPoints = data.RevenantPoints;
                TFTVUI.Tactical.SecondaryObjectivesTactical.AvailableSecondaryObjectivesTactical = data.AvailableSecondaryObjectives;

                //  TFTVLogger.Always($"TFTVUITactical.SecondaryObjectivesTactical.AvailableSecondaryObjectivesTactical.Count: {TFTVUITactical.SecondaryObjectivesTactical.AvailableSecondaryObjectivesTactical.Count}");

                TFTVUI.Tactical.SecondaryObjectivesTactical.AddAllAvailableSecondaryObjectivesToMission(Controller.TacMission.MissionData.MissionType);

                TFTVDefsWithConfigDependency.ImplementConfigChoicesForTactical();

                if (data.UnDesirablesActorsSpawned != null)
                {
                    TFTVTacticalDeploymentEnemies.UndesirablesSpawned = data.UnDesirablesActorsSpawned;
                }


                if (TFTVNewGameOptions.EtermesResistanceAndVulnerability == 0 && data.EtermesVulnerabilityResistanceTactical == 0 && TFTVNewGameOptions.InternalDifficultyCheckTactical == 6)
                {
                    TFTVLogger.Always($"Old Etermes game; setting TFTVNewGameOptions.EtermesResistanceAndVulnerability to 1");
                    TFTVNewGameOptions.EtermesResistanceAndVulnerability = 1;
                    data.EtermesVulnerabilityResistanceTactical = 1;
                }
                else if (TFTVNewGameOptions.EtermesResistanceAndVulnerability == 0 && data.EtermesVulnerabilityResistanceTactical == 0 && TFTVNewGameOptions.InternalDifficultyCheckTactical != 6)
                {
                    TFTVLogger.Always($"Old non-Etermes game; setting TFTVNewGameOptions.EtermesResistanceAndVulnerability to 2");
                    TFTVNewGameOptions.EtermesResistanceAndVulnerability = 2;
                    data.EtermesVulnerabilityResistanceTactical = 2;
                }
                else
                {
                    TFTVNewGameOptions.EtermesResistanceAndVulnerability = data.EtermesVulnerabilityResistanceTactical;
                }

                if (data.PandoransInContainment != null)
                {
                    TFTVBaseDefenseTactical.PandoransInContainment = data.PandoransInContainment;
                }

                if (data.PandoransInContainmentEscaped != null)
                {
                    TFTVBaseDefenseTactical.PandoransInContainmentThatEscaoed = data.PandoransInContainmentEscaped;
                }

                TFTVBaseDefenseTactical.Breach = data.Breach;
                TFTVBaseDefenseTactical.ScyllaLoose = data.ScyllaLoose;

                TFTVLogger.Always($"Config settings:" +
                    $"\nStrongerPandoransSetting {TFTVNewGameOptions.StrongerPandoransSetting}\nImpossibleWeaponsAdjustmentsSetting: {TFTVNewGameOptions.ImpossibleWeaponsAdjustmentsSetting}" +
                    $"\nStaminaLossAfterInjurySetting: {TFTVNewGameOptions.StaminaPenaltyFromInjurySetting}");

                if (data.OperativesPortraits != null)
                {
                    TFTVCustomPortraits.CharacterPortrait.characterPics = data.OperativesPortraits;
                }
                //    TFTVDefsWithConfigDependency.ImplementConfigChoices();

                if (TFTVAircraftReworkMain.AircraftReworkOn)
                {
                    TFTVAircraftReworkMain.InternalData.ModulesInTactical = data.AircraftModulesInTactical;
                    AircraftReworkTacticalModules.LoadInternalDataForTactical();
                    TFTVIncidents.Affinities.AffinityBenefitsChoices.ImportTacticalBenefitChoiceSnapshot(data.AffinityTacticalBenefitChoices);
                    TFTVIncidents.MachineryRepairDefs.ApplyChoiceFromSnapshot();
                    TFTVIncidents.BiotechMedkit.ImportOption2RestoreAppliedSnapshot(data.BiotechMedkitOption2RestoreAppliedByActorId);
                    TFTVIncidents.Affinities.AffinityBenefitsChoices.ImportTacticalBenefitChoiceSnapshot(data.AffinityTacticalBenefitChoices);
                    TFTVIncidents.Affinities.AffinityBenefitsChoices.RefreshTacticalAbilityDescriptionsFromSnapshot();
                }

                TFTVVests.Tiers.VestTierUpgradesPatch.ApplyTierUpgradesFromIndexes(
                    data.AblativeVestTierIndex,
                    data.HazmatVestTierIndex);
              

                TurnZeroMethodsExecuted = data.TurnZeroMethodsExecuted;

                TFTVAICombatAbilities.Stances.ImportContacts(data.AIStanceContactFactions);
                TFTVAICombatAbilities.Stances.ImportTactics(data.AIStanceTactics);
                TFTVAICombatAbilities.BottleTest.Import(data.AIBottleTest);

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

        }
        /// <summary>
        /// Called when Tactical save is going to be generated, giving mod option for custom save data.
        /// </summary>
        /// <returns>Object to serialize or null if not used.</returns>
        public override object RecordTacticalInstanceData()
        {

            if (TFTVAircraftReworkMain.AircraftReworkOn)
            {
                AircraftReworkTacticalModules.SaveInternalDataForTactical();
            }


            TFTVLogger.Always("Tactical data will be saved");
            return new TFTVTacInstanceData()
            {
                charactersWithBrokenLimbs = TFTVStamina.charactersWithDisabledBodyParts,
                VoidOmensCheck = TFTVVoidOmens.VoidOmensCheck,
                TBTVVariable = TFTVTouchedByTheVoid.TBTVVariable,
                UmbraResearched = TFTVTouchedByTheVoid.UmbraResearched,
                DeadSoldiersDelirium = TFTVRevenant.DeadSoldiersDelirium,
                revenantSpawned = TFTVRevenant.revenantSpawned,
                revenantSpecialResistance = TFTVRevenant.revenantSpecialResistance,
                revenantCanSpawnSaveDate = TFTVRevenant.revenantCanSpawn,
                revenantCooldownOver = TFTVRevenant.revenantCooldownOver,
                VO19ResistanceDeployed = TFTVRevenant.Resistance.VO19ResistanceDeployed,
                ExtraRevenantIds = TFTVRevenant.ExtraRevenantIds,
                SpiderDroneLaunchers = TFTVSpiderDroneLaunchers.HandedOut,
                RevenantResistanceDamageTypeGuid = TFTVRevenant.Resistance.RevenantResistanceDamageTypeGuid,
                ProjectOsirisStatsTacticalSaveData = TFTVRevenant.TFTVRevenantResearch.ProjectOsirisStats,
                ProjectOrisisCompletedSaveData = TFTVRevenant.TFTVRevenantResearch.ProjectOsiris,
                humanEnemiesLeaderTacticsSaveData = TFTVHumanEnemies.HumanEnemiesAndTactics,
                HumanEnemiesGangNames = TFTVHumanEnemies.HumanEnemiesGangNames,
                infestedHavenPopulationSaveData = TFTVInfestation.HavenPopulation,
                infestedHavenOriginalOwnerSaveData = TFTVInfestation.OriginalOwner,
                RevenantId = TFTVRevenant.revenantID,
                BaseDefenseAttackProgress = TFTVBaseDefenseTactical.TimeLeft,
                BaseDefenseStratToBeImplemented = TFTVBaseDefenseTactical.StratToBeImplemented,
                BaseDefenseStratToBeAnnounced = TFTVBaseDefenseTactical.StratToBeAnnounced,
                StratsAlreadyImplementedAtBD = TFTVBaseDefenseTactical.UsedStrats,
                ConsolePositionsInBaseDefense = TFTVBaseDefenseTactical.ConsolePositions,
                AutomataResearched = TFTVAncientsGeo.AutomataResearched,
                CyclopsMolecularTargeting = TFTVAncients.CyclopsMolecularDamageBuff,
                HopliteKillList = TFTVAncients.AlertedHoplites,
                DeployedAircraftCaptureCapacity = TFTVCapturePandorans.AircraftCaptureCapacity,
                ContainmentFacilityPresent = TFTVCapturePandorans.ContainmentFacilityPresent,
                AircraftName = TFTVCapturePandorans.AircraftName,
                AircraftViewElement = TFTVCapturePandorans.AircraftViewElement,
                ScyllaCaptureModule = TFTVCapturePandorans.ScyllaCaptureModulePresent,
                AvailableContainment = TFTVCapturePandorans.ContainmentSpaceAvailable,
                Update35TacticalCheck = TFTVNewGameOptions.Update35Check,
                DeploymentPromptHidden = TFTVPlayerDeploymentPhase.PromptHidden,
                NerfAncientsWeaponsTactical = TFTVNewGameOptions.ImpossibleWeaponsAdjustmentsSetting,
                StrongerPandoransTactical = TFTVNewGameOptions.StrongerPandoransSetting,
                StaminaSetToZeroAfterInjury = TFTVNewGameOptions.StaminaPenaltyFromInjurySetting,
                HarshAttritionTactical = TFTVNewGameOptions.HarshAttritionSetting,
                HarshAttritionAutopsies = TFTVHarshAttrition.PandoranVariance.AutopsiedClassTags,
                HarshAttritionVivisections = TFTVHarshAttrition.PandoranVariance.VivisectedClassTags,
                HarshAttritionTemplates = TFTVHarshAttrition.PandoranVariance.EncounteredTemplates.ToList(),
                HarshAttritionParts = TFTVHarshAttrition.PandoranVariance.EncounteredParts.ToList(),
                HarshAttritionNewTemplates = TFTVHarshAttrition.PandoranVariance.NewTemplates.ToList(),
                HarshAttritionNewParts = TFTVHarshAttrition.PandoranVariance.NewParts.ToList(),
                ODILevel = TFTVODIandVoidOmenRoll.CurrentODI_Level,
                PandoransInContainment = TFTVBaseDefenseTactical.PandoransInContainment,
                PandoransInContainmentEscaped = TFTVBaseDefenseTactical.PandoransInContainmentThatEscaoed,
                Breach = TFTVBaseDefenseTactical.Breach,
                ScyllaLoose = TFTVBaseDefenseTactical.ScyllaLoose,
                SecondaryStrikeForceCoordinates = TFTVBaseDefenseTactical.Map.DeploymentZones.SecondaryStrikeForceVector,
                RevenantPoints = TFTVRevenant.TFTVRevenantResearch.RevenantPoints,
                EtermesVulnerabilityResistanceTactical = TFTVNewGameOptions.EtermesResistanceAndVulnerability,
                UnDesirablesActorsSpawned = TFTVTacticalDeploymentEnemies.UndesirablesSpawned,
                OperativesPortraits = TFTVCustomPortraits.CharacterPortrait.characterPics,
                AvailableSecondaryObjectives = TFTVUI.Tactical.SecondaryObjectivesTactical.AvailableSecondaryObjectivesTactical,
                AccumulatedRevenantPoints = TFTVRevenant.TFTVRevenantResearch.PreviousRevenantPoints,
                AdaptiveWeaponCharges = TFTVVanillaFixes.Tactical.AdaptiveWeaponChargesOnLoad.Record(Controller),
                AircraftModulesInTactical = TFTVAircraftReworkMain.InternalData.ModulesInTactical,

                internalDifficultyCheck = Controller.Difficulty.Order,

                TurnZeroMethodsExecuted = TurnZeroMethodsExecuted,
                AblativeVestTierIndex = TFTVVests.Tiers.VestTierUpgradesPatch.CurrentAblativeTierIndex,
                HazmatVestTierIndex = TFTVVests.Tiers.VestTierUpgradesPatch.CurrentHazmatTierIndex,
                AffinityTacticalBenefitChoices = TFTVIncidents.Affinities.AffinityBenefitsChoices.ExportTacticalBenefitChoiceSnapshot(),
                BiotechMedkitOption2RestoreAppliedByActorId = TFTVIncidents.BiotechMedkit.ExportOption2RestoreAppliedSnapshot(),
                AIStanceContactFactions = TFTVAICombatAbilities.Stances.ExportContacts(),
                AIStanceTactics = TFTVAICombatAbilities.Stances.ExportTactics(),
                AIBottleTest = TFTVAICombatAbilities.BottleTest.Export(),

            };
        }
        /// <summary>
        /// Called when new turn starts in tactical. At this point all factions must play in their order.
        /// </summary>
        /// <param name="turnNumber">Current turn number</param>
        public override void OnNewTurn(int turnNumber)
        {
            try
            {
                // Runs again from the deployment phase's release, once the held-back factions have spawned.
                if (TFTVPlayerDeploymentPhase.TryDeferNewTurn(this, Controller, turnNumber))
                {
                    return;
                }

                TFTVLogger.Always($"The turn is {turnNumber} for faction{Controller?.CurrentFaction?.Faction?.FactionDef?.GetName()}");

                if (!Controller.TacMission.MissionData.MissionType.name.Contains("Tutorial"))
                {
                    //This is to ensure correct functionality of parapsychosis; otherwise wild faction turns out of sync for status effects
                    if (Controller.CurrentFaction == Controller.GetTacticalFaction(Controller.TacticalLevelControllerDef.WildBeastFaction)
                        && turnNumber < Controller.GetTacticalFaction(TacMissionParticipant.Player).TurnNumber)
                    {
                        turnNumber = Controller.GetTacticalFaction(TacMissionParticipant.Player).TurnNumber;
                        Controller.CurrentFaction.TurnNumber = turnNumber;
                    }

                    if (turnNumber == 0 && TFTVHumanEnemies.HumanEnemiesAndTactics.Count == 0)
                    {
                        TFTVHumanEnemies.ImplementHumanEnemies(Controller);
                    }

                    if (turnNumber == 0 && !TurnZeroMethodsExecuted)
                    {
                        TFTVLogger.Always("Turn 0 check");
                        if (TFTVAncients.CheckIfAncientMap(Controller))
                        {
                            TFTVAncients.AncientDeployment.AdjustAncientsOnDeployment(Controller);
                        }

                        TFTVRevenant.Resistance.ModifyRevenantResistanceAbility(Controller);
                        TFTVRevenant.PrespawnChecks.CheckForNotDeadSoldiers(Controller);
                        TFTVRevenant.Spawning.RevenantCheckAndSpawn(Controller);
                        TFTVRevenant.Resistance.ImplementVO19(Controller);
                        TFTVVoidOmens.VO5TurnHostileCivviesFriendly(Controller);
                        TFTVBaseDefenseTactical.Map.FirstTurnBaseDefenseDeployment(Controller);
                        TFTVNJQuestline.IntroMission.MissionStartChanges.TurnNeutralGruntsOverToNJAndApplyMCStatus(Controller);

                        if (TFTVAircraftReworkMain.AircraftReworkOn)
                        {

                            AircraftReworkTacticalModules.FirstTurn.ImplementModuleEffectsOnFirstTurn(Controller);
                            TFTVIncidents.Affinities.AffinityBenefitsChoices.RefreshTacticalAbilityDescriptionsFromSnapshot();
                            TFTVIncidents.AffinityTacticalEffects.ExplorationTacticalBenefits.ApplyHavenDefenseMissionStartBenefits(Controller);
                        }

                     

                        //  TFTVBaseDefenseTactical.ModifyObjectives(Controller.TacMission.MissionData.MissionType);
                        TurnZeroMethodsExecuted = true;

                    }

                  


                    TFTVTacticalUtils.RevealExfilPoint(Controller, turnNumber);

                    // TFTVRevenant.Resistance.ApplySpecialRevenantResistanceArmorStack(Controller);
                    // TFTVRevenant.revenantSpecialResistance.Clear();
                    TFTVTouchedByTheVoid.Umbra.UmbraTactical.RollTouchByTheVoid(Controller);
                    TFTVHumanEnemies.ChampRecoverWPAura(Controller);
                    TFTVHumanEnemies.ApplyTacticStartOfPlayerTurn(Controller);
                    TFTVSpecialDifficulties.CounterSpawned = 0;
                    // MissionQuips.PropagandaQuips();
                }
                else
                {
                    TFTVLogger.Always($"Playing tutorial mission; disabling saves");
                    GameUtl.CurrentLevel().GetComponent<TacticalLevelController>().GameController.SaveManager.IsSaveEnabled = false;

                }



                //  TFTVVanillaFixes.ClearDataActorsParalysisDamage();

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);

            }

        }
    }
}