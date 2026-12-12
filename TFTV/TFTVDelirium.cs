using Base;
using Base.Core;
using Base.Entities.Statuses;
using Base.UI;
using Base.UI.MessageBox;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.Characters;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.Items;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.View.ViewModules;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.ActorsInstance;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using Random = System.Random;

namespace TFTV
{
    internal class TFTVDelirium
    {
        //  private static readonly DefRepository Repo = TFTVMain.Repo;
        private static readonly SharedData Shared = TFTVMain.Shared;
        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;
        private static readonly GameTagDef bionicalTag = GameUtl.GameComponent<SharedData>().SharedGameTags.BionicalTag;
        private static readonly GameTagDef mutationTag = GameUtl.GameComponent<SharedData>().SharedGameTags.AnuMutationTag;
        // Patch to increase damage by 2% per mutated body part per Delirium point

        private static readonly TacticalAbilityDef InnerSight_AbilityDef = DefCache.GetDef<TacticalAbilityDef>("InnerSight_AbilityDef");
        private static readonly TacticalAbilityDef Terror_AbilityDef = DefCache.GetDef<TacticalAbilityDef>("Terror_AbilityDef");
        private static readonly TacticalAbilityDef feralDeliriumPerk = DefCache.GetDef<TacticalAbilityDef>("FeralNew_AbilityDef");
        private static readonly TacticalAbilityDef hyperalgesiaAbilityDef = DefCache.GetDef<TacticalAbilityDef>("Hyperalgesia_AbilityDef");
        private static readonly TacticalAbilityDef feralAbilityDef = DefCache.GetDef<TacticalAbilityDef>("Feral_AbilityDef");
        private static readonly TacticalAbilityDef bloodthirstyAbilityDef = DefCache.GetDef<TacticalAbilityDef>("Bloodthirsty_AbilityDef");
        private static readonly TacticalAbilityDef fasterSynapsesDef = DefCache.GetDef<TacticalAbilityDef>("FasterSynapses_AbilityDef");
        private static readonly TacticalAbilityDef anxietyDef = DefCache.GetDef<TacticalAbilityDef>("AnxietyAbilityDef");
        private static readonly TacticalAbilityDef newAnxietyDef = DefCache.GetDef<TacticalAbilityDef>("NewAnxietyAbilityDef");
        private static readonly TacticalAbilityDef oneOfThemDef = DefCache.GetDef<TacticalAbilityDef>("OneOfThemPassive_AbilityDef");
        private static readonly TacticalAbilityDef wolverineDef = DefCache.GetDef<TacticalAbilityDef>("Wolverine_AbilityDef");
        private static readonly TacticalAbilityDef wolverineCuredDef = DefCache.GetDef<TacticalAbilityDef>("WolverineCured_AbilityDef");
        private static readonly TacticalAbilityDef derealizationDef = DefCache.GetDef<TacticalAbilityDef>("DerealizationIgnorePain_AbilityDef");
        private static readonly TacticalAbilityDef newDerealizationDef = DefCache.GetDef<TacticalAbilityDef>("Derealization_AbilityDef");

        private static readonly List<TacticalAbilityDef> DeliriumPerks = new List<TacticalAbilityDef>() {InnerSight_AbilityDef, Terror_AbilityDef, feralDeliriumPerk, hyperalgesiaAbilityDef,
        feralAbilityDef, bloodthirstyAbilityDef, fasterSynapsesDef, anxietyDef, newAnxietyDef, oneOfThemDef, wolverineDef, derealizationDef, newDerealizationDef};

        public static Dictionary<int, int> CharactersDeliriumPerksAndMissions = new Dictionary<int, int>();

        /// <summary>VO33 and VO36: a random Delirium perk the character does not have yet, or null.</summary>
        /// <summary>Position of a perk in the (fixed) Delirium perk list, -1 if it is none; used to save which perk a character keeps.</summary>
        internal static int DeliriumPerkIndex(TacticalAbilityDef perk)
        {
            return perk != null ? DeliriumPerks.IndexOf(perk) : -1;
        }

        internal static TacticalAbilityDef DeliriumPerkAt(int index)
        {
            return index >= 0 && index < DeliriumPerks.Count ? DeliriumPerks[index] : null;
        }

        internal static TacticalAbilityDef RollDeliriumPerk(IEnumerable<TacticalAbilityDef> owned)
        {
            List<TacticalAbilityDef> perks = new List<TacticalAbilityDef>
            {
                wolverineDef, InnerSight_AbilityDef, newAnxietyDef, hyperalgesiaAbilityDef, fasterSynapsesDef, Terror_AbilityDef,
                newDerealizationDef, oneOfThemDef, bloodthirstyAbilityDef, feralDeliriumPerk
            };

            if (owned.Contains(wolverineCuredDef))
            {
                perks.Remove(wolverineDef);
            }

            perks = perks.Except(owned).ToList();

            return perks.Count == 0 ? null : perks.GetRandomElement(new Random((int)Stopwatch.GetTimestamp()));
        }

        /// <summary>
        /// VO33 and VO36: a random Delirium perk this character can take, by the same rules as the treatment roll
        /// (no Wolverine once cured of it or with a bionic torso), or null.
        /// </summary>
        internal static TacticalAbilityDef RollDeliriumPerk(GeoCharacter character)
        {
            if (character == null)
            {
                return null;
            }

            List<TacticalAbilityDef> owned = character.GetTacticalAbilities().ToList();

            bool bionicTorso = character.GetBodyParts()
                .Where(bp => bp?.RequiredSlotBinds.Count() > 0 && bp.RequiredSlotBinds[0].RequiredSlot == DefCache.GetDef<ItemSlotDef>("Human_Torso_SlotDef"))
                .Any(bp => bp.Tags.Contains(Shared.SharedGameTags.BionicalTag));

            if (bionicTorso)
            {
                owned.Add(wolverineDef);
            }

            return RollDeliriumPerk(owned);
        }



        [HarmonyPatch(typeof(CorruptionStatus), nameof(CorruptionStatus.GetMultiplier))]
        internal static class TFTV_CorruptionStatus_GetMultiplier_Mutations_patch
        {

            [System.Diagnostics.CodeAnalysis.SuppressMessage("CodeQuality", "IDE0051")]
            private static void Postfix(ref float __result, CorruptionStatus __instance)
            {
                try
                {
                    float numberOfMutations = 0;

                    TacticalActor base_TacticalActor = __instance.TacticalActor;

                    foreach (TacticalItem armourItem in base_TacticalActor.BodyState.GetArmourItems())
                    {
                        if (armourItem.GameTags.Contains(mutationTag))
                        {
                            numberOfMutations++;
                        }
                    }

                    if (numberOfMutations > 0)
                    {
                        __result = 1f + (numberOfMutations * 2) / 100 * (float)base_TacticalActor.CharacterStats.Corruption;
                    }
                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        public static string CurrentDeliriumLevel(GeoLevelController controller)
        {
            try
            {
                string currentDeliriumLevel = "";

                string maxDelirium = new LocalizedTextBind() { LocalizationKey = "KEY_DELIRIUM_CAP_MAX" }.Localize();
                string medDelirium = new LocalizedTextBind() { LocalizationKey = "KEY_DELIRIUM_CAP_MED" }.Localize();
                string lowDelirium = new LocalizedTextBind() { LocalizationKey = "KEY_DELIRIUM_CAP_LOW" }.Localize();

                int currentODIlevel = controller.EventSystem.GetVariable("BC_SDI");
                // TFTVLogger.Always("CurrentODIlevel is " + currentODIlevel);
                int odiPerc = currentODIlevel * 100 / 20; //TFTVSDIandVoidOmenRoll.ODI_EventIDs.Length;

                if (TFTVVoidOmens.VoidOmensCheck[10] || odiPerc >= 45)
                {
                    currentDeliriumLevel = maxDelirium;
                }
                else if (odiPerc < 25)
                {
                    currentDeliriumLevel = lowDelirium;
                }
                else if (odiPerc < 45)
                {
                    currentDeliriumLevel = medDelirium;
                }


                return currentDeliriumLevel;

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }

        //General method to calculate max Delirium a character on geo can have taking into account ODI and bionics
        public static float CalculateMaxCorruption(GeoCharacter character)
        {

            try
            {
                TFTVConfig config = TFTVMain.Main.Config;

                float bonusWillpower = 0;

                if (character.Progression != null)
                {

                    foreach (PassiveModifierAbilityDef passiveModifier in character.PassiveModifiers)
                    {
                        ItemStatModification[] statModifications = passiveModifier.StatModifications;
                        foreach (ItemStatModification statModifier2 in statModifications)
                        {
                            if (statModifier2.TargetStat == StatModificationTarget.Willpower)
                            {
                                bonusWillpower += statModifier2.Value;
                            }

                        }
                    }
                }

                float maxCorruption = 0;
                int bionics = 0;
                int currentODIlevel = character.Faction.GeoLevel.EventSystem.GetVariable("BC_SDI");
                // TFTVLogger.Always("CurrentODIlevel is " + currentODIlevel);
                int odiPerc = currentODIlevel * 100 / 20; //TFTVSDIandVoidOmenRoll.ODI_EventIDs.Length;
                //  TFTVLogger.Always("odiPerc is " + odiPerc);

                int actualWillpower = (int)(character.CharacterStats.Willpower.IntMax + bonusWillpower);

                foreach (GeoItem bionic in character.ArmourItems)
                {
                    if (bionic.ItemDef.Tags.Contains(bionicalTag) && !bionic.ItemDef.Tags.Contains(TFTVChangesToDLC5.MercenaryTag))

                        bionics += 1;
                }

                //For Project Osiris
                if (bionics >= 3)
                {
                    return 0;

                }

                if (!TFTVVoidOmens.VoidOmensCheck[10])
                {
                    if (odiPerc < 25)
                    {
                        maxCorruption = 4;
                    }
                    else if (odiPerc < 45)
                    {
                        maxCorruption = 8;
                    }
                    else
                    {
                        maxCorruption = 12;
                    }
                }
                else
                {
                    maxCorruption = actualWillpower;          
                }

                maxCorruption = Mathf.Max(0, maxCorruption - (4 * bionics));

                if (config.DeliriumCappedAt4)
                {
                    maxCorruption = Mathf.Min(maxCorruption, 4);
                }

                if (maxCorruption < character.CharacterStats.Corruption)
                {
                    character.CharacterStats.Corruption.Set(maxCorruption);

                }
                return maxCorruption;

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            throw new InvalidOperationException();
        }

        // General method to calculate Stamina effect on Delirium, where each 10 stamina reduces Delirium effects by 1
        public static int CalculateStaminaEffectOnDelirium(GeoCharacter character)
        {
            {
                try
                {
                    int deliriumReduction = 0;

                    if (character.Fatigue != null && (character.TemplateDef.IsHuman || character.TemplateDef.IsMutoid))
                    {
                        // TFTVLogger.Always($"{character.DisplayName} has {character.Fatigue.Stamina}");

                        if (character.Fatigue.Stamina == 40)
                        {
                            deliriumReduction = 4;
                        }
                        else if (character.Fatigue.Stamina < 40 && character.Fatigue.Stamina >= 30)
                        {
                            deliriumReduction = 3;
                        }
                        else if (character.Fatigue.Stamina < 30 && character.Fatigue.Stamina >= 20)
                        {
                            deliriumReduction = 2;
                        }
                        else if (character.Fatigue.Stamina < 20 && character.Fatigue.Stamina >= 10)
                        {
                            deliriumReduction = 1;
                        }
                    }

                    deliriumReduction = TFTV.TFTVIncidents.AffinityTacticalEffects.OccultTacticalBenefits
                        .ApplyStaminaDeliriumReductionBonusIfNeeded(character, deliriumReduction);

                    //   TFTVLogger.Always($"so Delirium for {character.DisplayName} with {character.Fatigue.Stamina} should be reduced by {deliriumReduction}");

                    return deliriumReduction;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                throw new InvalidOperationException();
            }
        }


        //  AddAttackBoostStatus
        // ShootAbility


        // Harmony patch to change the result of CorruptionStatus.CalculateValueIncrement() to be capped by ODI
        // When ODI is <25%, max corruption is 4, between 25% and 45% ODI it is 8, and ODI >=45% it is 12
        // Each bionic body part reduces max Delirium by a flat 4 points
        // Tell Harmony what original method in what class should get patched, the following class after this directive will be used to perform own code by injection
        [HarmonyPatch(typeof(CorruptionStatus), "CalculateValueIncrement")] //VERIFIED

        // The class that holds the code we want to inject, the name can be anything, but the more accurate the better it is for bug hunting
        internal static class BC_CorruptionStatus_CalculateValueIncrement_patch
        {
            // This directive is only to prevent a VS message that the following method is never called (it will be called, but through Harmony and not our mod code)
            [System.Diagnostics.CodeAnalysis.SuppressMessage("CodeQuality", "IDE0051")]

            // Finally the method that is called before (Prefix) or after (Postfix) the original method
            // In our case we use Postfix that is called after 'CalculateValueIncrement' was executed
            // The parameters are special variables with their names defined by Harmony:
            // 'ref int __result' is the return value of the original method 'CalculateValueIncrement' and with the prefix 'ref' we get write access to change it (without it would be readonly)
            // 'CorruptionStatus __instance' is status object that holds the original method, each character will have its own instance of this status and so we have access to their individual stats
            private static void Postfix(ref int __result, CorruptionStatus __instance)
            {
                // 'try ... catch' to make the code more stable, errors will most likely not result in game crashes or freezes but log an error message in the mods log file
                try
                {
                    TFTVConfig config = TFTVMain.Main.Config;

                    // With Harmony patches we cannot directly access base.TacticalActor, Harmony's AccessTools uses Reflection to get it through the backdoor
                    TacticalActor tacticalActor = __instance.TacticalActor; //(TacticalActor)AccessTools.Property(typeof(TacStatus), "TacticalActor").GetValue(__instance, null);

                    //Check for bionics
                    int numberOfBionics = 0;
                    float willFromArmor = 0;

                    foreach (TacticalItem armourItem in tacticalActor.BodyState.GetArmourItems())
                    {
                        if (armourItem.GameTags.Contains(bionicalTag) && !armourItem.GameTags.Contains(TFTVChangesToDLC5.MercenaryTag))
                        {
                            numberOfBionics++;
                        }

                        if (!armourItem.TacticalItemDef.IsPermanentAugment)
                        {
                            willFromArmor += armourItem.BodyPartAspect.BodyPartAspectDef.WillPower;

                        }
                    }

                    // Calculate the percentage of current ODI level, these two variables are globally set by our ODI event patches
                    int odiPerc = TFTVODIandVoidOmenRoll.CurrentODI_Level * 100 / 20; //TFTVSDIandVoidOmenRoll.ODI_EventIDs.Length;

                    int maxDelirium = tacticalActor.CharacterStats.Willpower.IntMax - (int)willFromArmor;

                    // Get max corruption dependent on max WP of the selected actor
                    if (!TFTVVoidOmens.VoidOmensCheck[10])
                    {
                        if (odiPerc < 25)
                        {

                            maxDelirium = 4;
                        }
                        else if (odiPerc < 45)
                        {
                           
                            maxDelirium = 8;
                        }
                        else
                        {
                            maxDelirium = 12;
                        }
                    }

                    maxDelirium = Mathf.Max(0, maxDelirium - (4 * numberOfBionics));

                   

                    //For Project Osiris and Pure
                    if (numberOfBionics >= 3)
                    {
                        TFTVLogger.Always($"[CorruptionStatus.CalculateValueIncrement] No Delirium applied to {tacticalActor.DisplayName} due to 3 or more bionics.");
                        __result = 0;
                        return;
                    }

                    if (config.DeliriumCappedAt4)
                    {
                        maxDelirium = Mathf.Min(maxDelirium, 4);

                    }


                    // Like the original calculation, but adapted with 'maxCorruption'
                    // Also '__result' for 'return', '__instance' for 'this' and 'base_TacticalActor' for 'base.TacticalActor'

                    TacticalAbilityDef oneOfThemDef = DefCache.GetDef<TacticalAbilityDef>("OneOfThemPassive_AbilityDef");

                    if (tacticalActor.GetAbilityWithDef<PassiveModifierAbility>(oneOfThemDef) != null)
                    {
                        __result = Mathf.Min(__instance.CorruptionStatusDef.ValueIncrement * 2, maxDelirium - tacticalActor.CharacterStats.Corruption.IntValue);
                        // TFTVLogger.Always($"Applying Delirium to {base_TacticalActor.DisplayName} with One of Them, {__result}");
                    }
                    else
                    {
                        __result = Mathf.Min(__instance.CorruptionStatusDef.ValueIncrement, maxDelirium - tacticalActor.CharacterStats.Corruption.IntValue);
                        // TFTVLogger.Always($"Applying Delirium to {base_TacticalActor.DisplayName}, {__result}");
                    }



                    // TFTVLogger.Always($"{base_TacticalActor.DisplayName} bionics: {numberOfBionics} odi {odiPerc} willpower max: {base_TacticalActor.CharacterStats.Willpower.IntMax}, max delirium {maxCorruption} " +
                    //  $"Delirium {base_TacticalActor.CharacterStats.Corruption.IntValue}, result: {__result} ");

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }


        // Dictionary to transfer the characters geoscape stamina to tactical level by actor ID
        public static Dictionary<GeoTacUnitId, int> StaminaMap = new Dictionary<GeoTacUnitId, int>();

        // Harmony patch to save the characters geoscape stamina by acor ID, this mehtod is called in the deployment phase before switching to tactical mode
        [HarmonyPatch(typeof(CharacterFatigue), nameof(CharacterFatigue.ApplyToTacticalInstance))]

        internal static class BC_CharacterFatigue_ApplyToTacticalInstance_Patch
        {
            [System.Diagnostics.CodeAnalysis.SuppressMessage("CodeQuality", "IDE0051")]
            private static void Postfix(CharacterFatigue __instance, TacCharacterData data)
            {
                try
                {
                    //Logger.Always($"BC_CharacterFatigue_ApplyToTacticalInstance_Patch.POSTFIX called, GeoUnitID {data.Id} with {__instance.Stamina.IntValue} stamina added to dictionary.", false);
                    if (StaminaMap.ContainsKey(data.Id))
                    {
                        StaminaMap[data.Id] = __instance.Stamina.IntValue;
                    }
                    else
                    {
                        StaminaMap.Add(data.Id, __instance.Stamina.IntValue);
                    }

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }



        // Harmony patch to change the result of CorruptionStatus.GetStatModification() to take Stamina into account
        // Corruption application get reduced by 100% when Stamina is between 35-40, by 75% between 30-35, by 50% between 25-30.
        [HarmonyPatch(typeof(CorruptionStatus), "GetStatModification")] //VERIFIED
        internal static class BC_CorruptionStatus_GetStatModification_patch
        {
            [System.Diagnostics.CodeAnalysis.SuppressMessage("CodeQuality", "IDE0051")]
            // We use again Postfix that is called after 'GetStatModification' was executed
            // 'ref StatModification __result' is the return value of the original method 'GetStatModification'
            // 'CorruptionStatus __instance' again like above the status object that holds the original method for each character
            private static void Postfix(ref StatModification __result, CorruptionStatus __instance)
            {
                try
                {
                    // With Harmony patches we cannot directly access base.TacticalActor, Harmony's AccessTools uses Reflection to get it through the backdoor
                    TacticalActor tacticalActor = __instance.TacticalActor; //(TacticalActor)AccessTools.Property(typeof(TacStatus), "TacticalActor").GetValue(__instance, null);

                    // Get characters geoscape stamina by his actor ID

                    int stamina = 40;
                    if (StaminaMap.ContainsKey(tacticalActor.GeoUnitId))
                    {
                        stamina = StaminaMap[tacticalActor.GeoUnitId];
                    }

                    // Calculate WP reduction dependent on stamina
                    float wpReduction = tacticalActor.CharacterStats.Corruption;

                    if (TFTVVoidOmens.VoidOmensCheck[3])
                    {
                        wpReduction = 0;
                    }
                    else
                    {
                        wpReduction = tacticalActor.CharacterStats.Corruption; // stamina between 0 and 10

                        if (stamina == 40)
                        {
                            if (tacticalActor.CharacterStats.Corruption >= 4)
                            {
                                wpReduction = tacticalActor.CharacterStats.Corruption - 4;
                            }
                            else
                            {
                                wpReduction = 0;
                            }
                        }
                        else if (stamina >= 30 && stamina < 40)
                        {
                            if (tacticalActor.CharacterStats.Corruption >= 3)
                            {
                                wpReduction = tacticalActor.CharacterStats.Corruption - 3;
                            }
                            else
                            {
                                wpReduction = 0;
                            }
                        }
                        else if (stamina >= 20 && stamina < 30)
                        {
                            if (tacticalActor.CharacterStats.Corruption >= 2)
                            {
                                wpReduction = tacticalActor.CharacterStats.Corruption - 2;
                            }
                            else
                            {
                                wpReduction = 0;
                            }
                        }
                        else if (stamina >= 10 && stamina < 20)
                        {
                            if (tacticalActor.CharacterStats.Corruption >= 1)
                            {
                                wpReduction = tacticalActor.CharacterStats.Corruption - 1;
                            }
                            else
                            {
                                wpReduction = 0;
                            }

                        }
                    }

                    // Like the original calculation, but adapted with 'maxCorruption'
                    __result = new StatModification(StatModificationType.Add,
                                                    StatModificationTarget.Willpower.ToString(),
                                                    -wpReduction,
                                                    __instance.CorruptionStatusDef,
                                                    -wpReduction);

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        public static void RemoveDeliriumFromAllCharactersWithoutMutations(GeoLevelController controller)
        {
            try
            {
                GameTagDef mutationTag = GameUtl.GameComponent<SharedData>().SharedGameTags.AnuMutationTag;
                foreach (GeoCharacter character in controller.PhoenixFaction.HumanSoldiers)
                {


                    if (character.CharacterStats.Corruption != null
                        && character.CharacterStats.Corruption > 0
                        && !character.ArmourItems.Any(ai => ai.ItemDef.Tags.Contains(mutationTag)))
                    {
                        character.CharacterStats.Corruption.Set(0);

                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }



        [HarmonyPatch(typeof(GeoCharacter), nameof(GeoCharacter.CureCorruption))]
        public static class GeoCharacter_CureCorruption_SetStaminaTo0_patch
        {
            private static readonly PassiveModifierAbilityDef InnerSight_AbilityDef = DefCache.GetDef<PassiveModifierAbilityDef>("InnerSight_AbilityDef");
            //  private static readonly PassiveModifierAbilityDef AnxietyAbilityDef = DefCache.GetDef<PassiveModifierAbilityDef>("AnxietyAbilityDef");
            private static readonly PassiveModifierAbilityDef Hyperalgesia_AbilityDef = DefCache.GetDef<PassiveModifierAbilityDef>("Hyperalgesia_AbilityDef");
            private static readonly PassiveModifierAbilityDef FasterSynapses_AbilityDef = DefCache.GetDef<PassiveModifierAbilityDef>("FasterSynapses_AbilityDef");
            private static readonly PassiveModifierAbilityDef Terror_AbilityDef = DefCache.GetDef<PassiveModifierAbilityDef>("Terror_AbilityDef");
            private static readonly ApplyStatusAbilityDef Wolverine_AbilityDef = DefCache.GetDef<ApplyStatusAbilityDef>("Wolverine_AbilityDef");
            //    private static readonly TacticalAbilityDef Derealization_AbilityDef = DefCache.GetDef<TacticalAbilityDef>("DerealizationIgnorePain_AbilityDef");
            //    private static readonly ApplyStatusAbilityDef feral_AbilityDef = DefCache.GetDef<ApplyStatusAbilityDef>("Feral_AbilityDef");
            private static readonly PassiveModifierAbilityDef OneOfThem_AbilityDef = DefCache.GetDef<PassiveModifierAbilityDef>("OneOfThemPassive_AbilityDef");
            private static readonly ApplyStatusAbilityDef bloodthirsty_AbilityDef = DefCache.GetDef<ApplyStatusAbilityDef>("Bloodthirsty_AbilityDef");
            private static readonly PassiveModifierAbilityDef feralDeliriumPerk = DefCache.GetDef<PassiveModifierAbilityDef>("FeralNew_AbilityDef");
            private static readonly TacticalAbilityDef newAnxietyDef = DefCache.GetDef<TacticalAbilityDef>("NewAnxietyAbilityDef");
            private static readonly TacticalAbilityDef newDerealization_AbilityDef = DefCache.GetDef<TacticalAbilityDef>("Derealization_AbilityDef");

            public static void Postfix(GeoCharacter __instance)
            {
                try
                {

                    List<TacticalAbilityDef> abilityList = new List<TacticalAbilityDef>
                    { Wolverine_AbilityDef, InnerSight_AbilityDef, newAnxietyDef, Hyperalgesia_AbilityDef, FasterSynapses_AbilityDef, Terror_AbilityDef,  newDerealization_AbilityDef,
                    OneOfThem_AbilityDef, bloodthirsty_AbilityDef, feralDeliriumPerk
                    };

                    if (__instance.GetBodyParts()
                        .Where(bp => bp?.RequiredSlotBinds.Count() > 0 && bp?.RequiredSlotBinds[0].RequiredSlot == DefCache.GetDef<ItemSlotDef>("Human_Torso_SlotDef")).
                        Any(bp => bp.Tags.Contains(Shared.SharedGameTags.BionicalTag)))
                    {
                        abilityList.Remove(Wolverine_AbilityDef);
                    }

                    if (__instance.GetTacticalAbilities().Contains(wolverineCuredDef) && abilityList.Contains(Wolverine_AbilityDef))
                    {
                        abilityList.Remove(Wolverine_AbilityDef);
                    }

                    UnityEngine.Random.InitState((int)Stopwatch.GetTimestamp());
                    int num = UnityEngine.Random.Range(0, 200);
                    TFTVLogger.Always("Treatment rolled " + num);

                    if (num >= 0 && num <= 50)
                    {
                        List<TacticalAbilityDef> culledDeliriumPerksList = abilityList.Except(__instance.Progression.Abilities).ToList();

                        if (culledDeliriumPerksList.Count > 0)
                        {
                            //The mergele improvement
                            TacticalAbilityDef abilityToAdd = culledDeliriumPerksList.GetRandomElement(new Random((int)Stopwatch.GetTimestamp()));

                            TFTVLogger.Always("The randomly chosen ability is " + abilityToAdd.name);

                            __instance.Progression.AddAbility(abilityToAdd);

                            string messagePrompt = TFTVCommonMethods.FormatKey(
                                "KEY_DELIRIUM_PERK_PROMPT",
                                __instance.GetName(),
                                abilityToAdd.ViewElementDef.DisplayName1.Localize(),
                                abilityToAdd.ViewElementDef.Description.Localize());


                            ShowPromptAfterCureConfirmation(messagePrompt);

                            TFTVLogger.Always("Added ability " + abilityToAdd.ViewElementDef.DisplayName1.Localize());

                            if (CharactersDeliriumPerksAndMissions == null)
                            {
                                CharactersDeliriumPerksAndMissions = new Dictionary<int, int>();
                            }

                            if (CharactersDeliriumPerksAndMissions.ContainsKey(__instance.Id))
                            {
                                CharactersDeliriumPerksAndMissions[__instance.Id] = 0;
                            }
                            else
                            {
                                CharactersDeliriumPerksAndMissions.Add(__instance.Id, 0);

                            }
                        }
                    }
                    else if (num > 50 && num <= 125)
                    {
                        TFTVCommonMethods.SetStaminaToZero(__instance);
                        string messagePromptNoPerk = TFTVCommonMethods.FormatKey(
                            "KEY_DELIRIUM_PERK_PROMPT_NO_PERK",
                            __instance.GetName());

                        ShowPromptAfterCureConfirmation(messagePromptNoPerk);
                    }
                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }


        /// <summary>
        /// Shows a treatment side-effect prompt once the treatment's confirmation box has closed.
        ///
        /// CureCorruption runs from inside that box's callback. MessageBox.OnPromptResult invokes the
        /// callback and then switches its input blocker off - so a prompt opened from the callback
        /// was left on screen with the blocker off, the soldier screen underneath kept handling input
        /// every frame, and the game lagged until it was closed. One frame later the confirmation has
        /// finished closing and the prompt opens normally.
        /// </summary>
        private static void ShowPromptAfterCureConfirmation(string message)
        {
            try
            {
                PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
                if (game?.Timing == null)
                {
                    GameUtl.GetMessageBox().ShowSimplePrompt(message, MessageBoxIcon.None, MessageBoxButtons.OK, null);
                    return;
                }

                game.Timing.Start(ShowPromptNextFrame(message));
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static IEnumerator<NextUpdate> ShowPromptNextFrame(string message)
        {
            yield return NextUpdate.NextFrame;
            GameUtl.GetMessageBox().ShowSimplePrompt(message, MessageBoxIcon.None, MessageBoxButtons.OK, null);
        }

        public static void RemoveDeliriumPerksGeoMissionApplyMissionResults(GeoMission geoMission, TacMissionResult result, GeoSquad squad)
        {
            try
            {
                if (result.FactionResults.Find(r => r.FactionDef == Shared.PhoenixFactionDef).State == PhoenixPoint.Tactical.Levels.TacFactionState.Won)
                {
                    //  TFTVLogger.Always($" passed the if");
                    RemoveDeliriumPerks(geoMission.Site.GeoLevel, squad);
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static void RemoveDeliriumPerks(GeoLevelController controller, GeoSquad squad)
        {
            try
            {
                if (controller == null || squad?.Soldiers == null || CharactersDeliriumPerksAndMissions == null)
                {
                    return;
                }

                int difficultyLevel = Math.Max(controller.CurrentDifficultyLevel.Order - 1, 1);
                int psychoBonusPercent = TFTVIncidents.AffinityGeoscapeEffects.GetPsychoSociologyDeliriumRecoveryBonusPercent(controller, squad.Soldiers.ToList());

                foreach (GeoCharacter geoCharacter in squad.Soldiers)
                {
                    if (!CharactersDeliriumPerksAndMissions.ContainsKey(geoCharacter.Id))
                    {
                        continue;
                    }

                    CharactersDeliriumPerksAndMissions[geoCharacter.Id] += 1;

                    UnityEngine.Random.InitState((int)Stopwatch.GetTimestamp());
                    int sides = 100 + (10 * difficultyLevel) - (10 * CharactersDeliriumPerksAndMissions[geoCharacter.Id]);

                    if (sides <= 0)
                    {
                        sides = 1;
                    }

                    int num = UnityEngine.Random.Range(0, sides);

                    TFTVLogger.Always($"{geoCharacter.DisplayName} with {CharactersDeliriumPerksAndMissions[geoCharacter.Id]} missions rolls {num} on a {sides} sided dice to get rid of Delirium perks");

                    bool recovered = false;

                    if (num <= 1)
                    {
                        recovered = TryRecoverDeliriumPerk(geoCharacter);
                    }

                    if (!recovered && psychoBonusPercent > 0)
                    {
                        UnityEngine.Random.InitState((int)Stopwatch.GetTimestamp() + geoCharacter.Id);
                        int bonusRoll = UnityEngine.Random.Range(0, 100);

                        TFTVLogger.Always($"{geoCharacter.DisplayName} rolls {bonusRoll} on a 100 sided dice for Psycho-Sociology bonus Delirium recovery ({psychoBonusPercent}% chance)");

                        if (bonusRoll < psychoBonusPercent)
                        {
                            TryRecoverDeliriumPerk(geoCharacter);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        public static bool TryRecoverDeliriumPerk(GeoCharacter geoCharacter)
        {
            try
            {
                if (geoCharacter?.Progression == null)
                {
                    return false;
                }
                bool removedPerk = false;
                List<TacticalAbilityDef> abilities = Traverse.Create(geoCharacter.Progression).Field("_abilities").GetValue<List<TacticalAbilityDef>>();
                if (abilities == null)
                {
                    return false;
                }

                // A perk paid for a third augment under Void Omen 33 is permanent: recovery leaves it alone.
                TacticalAbilityDef permanentPerk = TFTVVoidOmensExpansion.GeoscapeOmens.GetPermanentPerk(geoCharacter);

                foreach (TacticalAbilityDef tacticalAbilityDef in geoCharacter.GetTacticalAbilities().Where(ta => DeliriumPerks.Contains(ta) && ta != permanentPerk).ToList())
                {
                    TFTVLogger.Always($"removing {tacticalAbilityDef.name} from {geoCharacter.DisplayName}");
                    abilities.Remove(tacticalAbilityDef);
                    removedPerk = true;
                    if (tacticalAbilityDef == wolverineDef)
                    {
                        TFTVLogger.Always("Adding cured wolverine ability");
                        abilities.Add(wolverineCuredDef);
                    }
                }
                if (removedPerk)
                {
                    if (CharactersDeliriumPerksAndMissions == null)
                    {
                        CharactersDeliriumPerksAndMissions = new Dictionary<int, int>();
                    }

                    CharactersDeliriumPerksAndMissions[geoCharacter.Id] = -1;
                }

                return removedPerk;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }


        public static void DeliriumPerkRecoveryPrompt(UIModuleActorCycle uIModuleActorCycle)
        {
            try
            {
                if (CharactersDeliriumPerksAndMissions != null && uIModuleActorCycle.CurrentCharacter != null && uIModuleActorCycle.CurrentCharacter.Id != null && CharactersDeliriumPerksAndMissions.ContainsKey(uIModuleActorCycle.CurrentCharacter.Id) &&
                    CharactersDeliriumPerksAndMissions[uIModuleActorCycle.CurrentCharacter.Id] == -1)
                {
                    string messagePrompt = TFTVCommonMethods.FormatKey(
                        "KEY_DELIRIUM_PERK_RECOVERY",
                        uIModuleActorCycle.CurrentCharacter.GetName());
                    GameUtl.GetMessageBox().ShowSimplePrompt(messagePrompt, MessageBoxIcon.None, MessageBoxButtons.OK, null);
                    CharactersDeliriumPerksAndMissions.Remove(uIModuleActorCycle.CurrentCharacter.Id);
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }


        //When getting an augment, each augment reduces corruption by 4
        //And thanks to Mergele also Removes wolverine on installing a bionic torso

        public static void ReduceDeliriumOnAugmentApplied(UIModuleBionics uIModuleBionics, ItemDef augment)
        {
            try
            {
                if (uIModuleBionics.CurrentCharacter.CharacterStats.Corruption >= 4)
                {
                    uIModuleBionics.CurrentCharacter.CharacterStats.Corruption.Set(uIModuleBionics.CurrentCharacter.CharacterStats.Corruption - 4);
                }
                else
                {
                    uIModuleBionics.CurrentCharacter.CharacterStats.Corruption.Set(0);
                }

                if (augment.RequiredSlotBinds[0].RequiredSlot == DefCache.GetDef<ItemSlotDef>("Human_Torso_SlotDef"))
                {

                    List<TacticalAbilityDef> abilities = Traverse.Create(uIModuleBionics.CurrentCharacter.Progression).Field("_abilities").GetValue<List<TacticalAbilityDef>>();

                    if (abilities.Contains(wolverineCuredDef))
                    {
                        abilities.Remove(wolverineCuredDef);

                    }
                    else if (abilities.Contains(wolverineDef))
                    {
                        abilities.Remove(wolverineDef);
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
