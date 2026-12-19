using Base.Core;
using Base.Defs;
using Base.Entities.Abilities;
using Base.Entities.Statuses;
using Base.Utils.Maths;
using com.ootii.Helpers;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.Addons;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Common.Entities.Items;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.PhoenixBases.FacilityComponents;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Tactical;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Effects;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.PathProcessors;
using PhoenixPoint.Tactical.UI.Abilities;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;
using static TFTV.TFTVDrills.DrillsDefs;
using static TFTV.TFTVDrills.DrillsPublicClasses;



namespace TFTV.TFTVDrills
{
    internal class DrillsHarmony
    {

        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;
        private static readonly DefRepository Repo = TFTVMain.Repo;
        private static readonly SharedData Shared = TFTVMain.Shared;

        internal class TrainingFacilitiesSPs 
        {
            [HarmonyPatch(typeof(ExperienceFacilityComponent), "get_SkillpointsOutput")]
            internal static class ExperienceFacilityComponent_CreateCharacterFromDescriptor_Patch
            {
                private static void Postfix(ExperienceFacilityComponent __instance, ref int __result)
                {
                    try
                    {
                        if (TFTVNewGameOptions.IsReworkEnabled())
                        {
                            GeoLevelController controller = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                            if (controller != null)
                            {
                                if (TFTVNewGameOptions.NewTrainingFacilities)
                                {
                                    __result = 7 - controller.CurrentDifficultyLevel.Order;
                                    
                                }
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }
            }
        }

        internal class Mutoids
        {
            [HarmonyPatch(typeof(GeoLevelController), nameof(GeoLevelController.CreateCharacterFromDescriptor))]
            internal static class GeoLevelController_CreateCharacterFromDescriptor_Patch
            {
                private static void Postfix(GeoLevelController __instance, GeoCharacter __result)
                {
                    //   TFTVLogger.Always($"GeoLevelController_CreateCharacterFromDescriptor: {__result.IsMutoid}");

                    if (TFTVNewGameOptions.IsReworkEnabled())
                    {
                        if (__result.IsMutoid)
                        {
                            var stamina = __result.Fatigue?.Stamina;
                            if (stamina != null && stamina.Value > 0f)
                            {
                                stamina.Set(0f, true);
                                // TFTVLogger.Always($"Stamina should be set 0 for new Mutoid");
                            }
                        }
                    }
                }
            }

        }

        internal static class ShockDrop
        {
           private static readonly BashAbilityDef takedownBashDef = DefCache.GetDef<BashAbilityDef>("Takedown_Bash_AbilityDef");

            [HarmonyPatch(typeof(AbilitySummaryData), "ProcessDamageTypeFlowPayload")] //VERIFIED
            public static class AbilitySummaryData_ProcessDamageTypeFlowPayload_Patch
            {
                
                [HarmonyPrefix]
                public static bool Prefix(AbilitySummaryData __instance, TacticalActor tacticalActor, DamagePayload payload, int numActions)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return true;
                    }

                    if (payload == null)
                    {
                        return false; // nothing to do, skip original
                    }

                    

                    bool hasShockDropBash = tacticalActor.GetAbilityWithDef<BashAbility>(_shockDropBash) != null;
                   // bool hasTakedownBash = tacticalActor.GetAbilityWithDef<BashAbility>(takedownBashDef) != null && tacticalActor.Status.HasStatus(_shockDropStatus);

                    if (!hasShockDropBash) //&& !hasTakedownBash)
                    {
                        return true; // not a bash we care about, let original run
                    }

                    DamageEffectDef damageEffectDef = payload.TryGetDamageEffectDef();
                    if (damageEffectDef != null && damageEffectDef.DamageTypeDef != null)
                    {
                        KeywordData keywordData = new KeywordData
                        {
                            ViewElementDef = damageEffectDef.DamageTypeDef.Visuals,
                            Value = damageEffectDef.MaximumDamage,
                            NumActions = numActions
                        };
                        __instance.Keywords.Add(keywordData);

                       

                        if (damageEffectDef is MeleeBashDamageEffectDef meleeBashDamageEffectDef)
                        {
                            // Recalculate bash damage value using actor and equipment
                            try
                            {
                                keywordData.Value = MeleeBashDamageEffect.GetDamageValue(
                                    tacticalActor,
                                    tacticalActor?.Equipments?.SelectedEquipment,
                                    meleeBashDamageEffectDef.EnduranceToDamageCoefficient,
                                    meleeBashDamageEffectDef.MeleeWeaponTagDef
                                );

                            }
                            catch
                            {
                                // If anything goes wrong during calculation, keep the original MaximumDamage value.
                            }

                            KeywordData item = new KeywordData
                            {
                                ViewElementDef = meleeBashDamageEffectDef.SecondaryDamageTypeDef.Visuals,
                                Value = keywordData.Value + _shockDropStatus.DamageKeywordPairs[0].Value,
                                NumActions = numActions
                            };



                            __instance.Keywords.Add(item);
                        }
                    }

                    // Return false to skip the original method (we have replicated it)
                    return false;
                }
            }


            


            [HarmonyPatch(typeof(BashAbility), nameof(BashAbility.GetDamage))]
            internal static class BashAbilityShockPatch
            {
                private static readonly BashAbilityDef SpecialBashAbilityDef = _shockDropBash;

                private static void Postfix(BashAbility __instance, ref float __result)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }

                    TacticalActor actor = __instance?.TacticalActor;
                    if (actor == null)
                    {
                        return;
                    }

                    BashAbilityDef bashDef = __instance.BashAbilityDef;
                    if (bashDef != SpecialBashAbilityDef) //&& bashDef != takedownBashDef)
                    {
                        return;
                    }

                    float shock = _shockDropStatus.DamageKeywordPairs[0].Value;
                    float original = __result;
                    __result += shock;

                    //TFTVLogger.Always(
                    //    $"ShockDrop bonus applied to {bashDef.name} for {actor.DisplayName}: {original} -> {__result} (+{shock})");
                }
            }


            [HarmonyPatch(typeof(JetJumpAbility), nameof(JetJumpAbility.Activate))]
            public static class JetJumpAbility_Activate_ShockDrop_Patch
            {
                public static void Postfix(JetJumpAbility __instance)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }



                    try
                    {
                        if (_shockDrop == null || _shockDropStatus == null)
                        {
                            return;
                        }

                        TacticalActor actor = __instance?.TacticalActor;
                        if (actor == null || actor.Status == null)
                        {
                            return;
                        }

                        if (actor.GetAbilityWithDef<PassiveModifierAbility>(_shockDrop) == null)
                        {
                            return;
                        }

                        ShockDropStatus existingStatus = actor.Status.GetStatus<ShockDropStatus>(_shockDropStatus);
                        if (existingStatus != null)
                        {
                            actor.Status.UnapplyStatus(existingStatus);
                        }

                        actor.Status.ApplyStatus(_shockDropStatus);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }
            }
        }

        internal class OneHandedGrip
        {
            /// <summary>
            /// Provides shared helpers for attaching and detaching the one-handed accuracy penalty ability.
            /// The mod that defines the actual ability can set <see cref="OneHandedGrip"/> at runtime before
            /// the patches execute (for example during mod initialization).
            /// </summary>
            public static class OneHandedPenaltyAbilityManager
            {
                /// <summary>
                /// Gets or sets the tactical ability definition that should be granted while a pawn has exactly one disabled hand.
                /// This should be assigned by the mod bootstrap code once the ability definition is available.
                /// </summary>
                public static PassiveModifierAbilityDef OneHandedGrip { get; set; }
                public static StanceStatusDef OneHandedGripAccPenalty { get; set; }
                /// <summary>
                /// Internal token used as the source when adding the accuracy penalty ability.
                /// </summary>
                private static readonly object AbilitySource = new object();

                /// <summary>
                /// Adds the configured ability to the actor if needed.
                /// </summary>
                /// <param name="status">The status that triggered the check.</param>
                public static void TryAddStatus(TacticalActor tacticalActor)
                {


                    TFTVLogger.Always($"running TryAddAbility for {tacticalActor.DisplayName}");

                    if (tacticalActor.HasStatus(OneHandedGripAccPenalty))
                    {
                        return;
                    }

                    tacticalActor.Status.ApplyStatus(OneHandedGripAccPenalty);
                    TFTVLogger.Always($"{tacticalActor.DisplayName} has accpenalty status (should)? " +
                        $"{tacticalActor.HasStatus(OneHandedGripAccPenalty)}");
                }

                /// <summary>
                /// Removes the configured ability from the actor when no remaining statuses require it.
                /// </summary>
                /// <param name="status">The status that triggered the check.</param>
                public static void TryRemoveStatus(TacticalActor tacticalActor)
                {
                    try
                    {

                        TFTVLogger.Always($"running TryRemoveStatus for {tacticalActor.DisplayName}");


                        Status accPenaltyStatus = tacticalActor.Status.GetStatusesByName(OneHandedGripAccPenalty.EffectName).FirstOrDefault();

                        tacticalActor.Status.UnapplyStatus(accPenaltyStatus);
                        TFTVLogger.Always($"{tacticalActor.DisplayName} has accpenalty status (should not)? " +
                            $"{tacticalActor.HasStatus(OneHandedGripAccPenalty)}");
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }

                }
            }


            [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.RecalculateUsableHands))]
            public static class TacticalActor_RecalculateUsableHands_Patch
            {
                public static bool Prefix(TacticalActor __instance, ref int ____usableHands)
                {
                    try
                    {
                        if (!TFTVNewGameOptions.IsReworkEnabled())
                        {
                            return true;
                        }


                        if (__instance.GetAbilityWithDef<PassiveModifierAbility>(OneHandedPenaltyAbilityManager.OneHandedGrip) == null)
                        {
                            return true;
                        }

                        int num = 0;

                        foreach (UnusableHandStatus status in __instance.Status.GetStatuses<UnusableHandStatus>())
                        {
                            num += status.HandsDisabled;
                        }

                        int num2 = 0;
                        bool providesHandsIfDisabled = __instance.Status.HasStatus<FreezeAspectStatsStatus>();

                        foreach (ItemSlot slot in __instance.BodyState.GetSlots())
                        {
                            num2 += slot.GetHandsProvided(providesHandsIfDisabled);
                        }

                        if (num2 == 1)
                        {
                            TFTVLogger.Always($"{__instance.DisplayName} has 1 hand enabled and the OneHandedGrip ability, so number of usable hands should increase to 2");
                            num2++;
                            OneHandedPenaltyAbilityManager.TryAddStatus(__instance);

                        }
                        else if (num2 == 2 && __instance.HasStatus(OneHandedPenaltyAbilityManager.OneHandedGripAccPenalty))
                        {
                            TFTVLogger.Always($"{__instance.DisplayName} has 2 hand enabled and still has the acc penalty, so going to remove it");
                            OneHandedPenaltyAbilityManager.TryRemoveStatus(__instance);

                        }


                        int usableHands = ____usableHands;
                        ____usableHands = num2 - num;

                        if (____usableHands < 0)
                        {
                            ____usableHands = 0;
                        }

                        if (____usableHands < usableHands)
                        {
                            __instance.TacticalLevel.ActorUsableHandsDecreased(__instance);
                        }

                        return false;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }


                }
            }



        }

        internal static class NeuralLink
        {
            private const string PhoenixCommandName = "px";

            [HarmonyPatch(typeof(StatusComponent), nameof(StatusComponent.ApplyStatus), typeof(Status))]
            private static class StatusComponent_ApplyStatus_CommandOverlayPatch
            {
                public static void Postfix(StatusComponent __instance, Status status)
                {

                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }


                    try
                    {
                        TacticalLevelController tacticalLevelController = GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();


                        if (tacticalLevelController == null || !tacticalLevelController.TurnIsPlaying)
                        {
                            return;
                        }

                        if (status?.Def == _commandOverlayStatus)
                        {
                            RefreshNeuralLinkStatus();
                        }
                    }
                    catch (Exception ex)
                    {
                        TFTVLogger.Error(ex);
                        throw;
                    }
                }
            }

            [HarmonyPatch(typeof(StatusComponent), nameof(StatusComponent.UnapplyStatus), typeof(Status))]
            private static class StatusComponent_UnapplyStatus_CommandOverlayPatch
            {
                public static void Postfix(StatusComponent __instance, Status status)
                {
                    try
                    {
                        if (!TFTVNewGameOptions.IsReworkEnabled())
                        {
                            return;
                        }

                        TacticalLevelController tacticalLevelController = GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();

                        if (tacticalLevelController == null || !tacticalLevelController.TurnIsPlaying)
                        {
                            return;
                        }


                        if (status?.Def == _commandOverlayStatus)
                        {
                            RefreshNeuralLinkStatus();
                        }
                    }
                    catch (Exception ex)
                    {
                        TFTVLogger.Error(ex);
                        throw;
                    }
                }
            }

            internal static void RefreshNeuralLinkStatus()
            {
                try
                {

                    TacticalLevelController controller = GameUtl.CurrentLevel().GetComponent<TacticalLevelController>();

                    if (controller == null || _neuralLink == null || _neuralLinkControlStatus == null || _commandOverlayStatus == null || _remoteControlAbilityDef == null)
                    {
                        return;
                    }

                    TacticalFaction phoenixFaction = controller.GetFactionByCommandName(PhoenixCommandName);
                    if (phoenixFaction == null)
                    {
                        return;
                    }

                    bool hasCommandOverlay = phoenixFaction.TacticalActors.Any(HasNeuralLinkAbility);

                    foreach (TacticalActor actor in phoenixFaction.TacticalActors)
                    {
                        if (actor?.Status == null || actor.TacticalActorDef != DefCache.GetDef<TacticalActorDef>("Soldier_ActorDef"))
                        {
                            continue;
                        }

                        AddAbilityStatus existingStatus = actor.Status.GetStatus<AddAbilityStatus>(_neuralLinkControlStatus);

                        if (!actor.IsAlive || actor.IsEvacuated)
                        {
                            if (existingStatus != null)
                            {
                                actor.Status.UnapplyStatus(existingStatus);
                            }
                            continue;
                        }

                        bool shouldHave = hasCommandOverlay
                            && actor.Status.HasStatus(_commandOverlayStatus);

                        // TFTVLogger.Always($"{actor?.DisplayName} has {actor.Status.HasStatus(_commandOverlayStatus)}  {actor.GetAbilityWithDef<TacticalAbility>(_remoteControlAbilityDef) == null}");

                        if (shouldHave)
                        {
                            if (existingStatus == null && actor.GetAbilityWithDef<TacticalAbility>(_remoteControlAbilityDef) == null)
                            {
                                // TFTVLogger.Always($"{actor?.DisplayName} should get neuralLinkControlStatus");
                                actor.Status.ApplyStatus(_neuralLinkControlStatus);
                            }
                        }
                        else if (existingStatus != null)
                        {
                            // TFTVLogger.Always($"{actor?.DisplayName} should lose neuralLinkControlStatus");
                            actor.Status.UnapplyStatus(existingStatus);
                        }
                    }
                }
                catch (Exception ex)
                {
                    TFTVLogger.Error(ex);
                    throw;
                }

            }

            private static bool HasNeuralLinkAbility(TacticalActor actor)
            {
                return actor != null
                    && actor.IsAlive
                    && !actor.IsEvacuated
                    && actor.GetAbilityWithDef<PassiveModifierAbility>(_neuralLink) != null;
            }
        }

        internal class BulletHell
        {
            private static readonly GameTagDef AssaultRifleTag = DefCache.GetDef<GameTagDef>("AssaultRifleItem_TagDef");


            public static void CheckForBulletHellDrillAplicationOnDisabledLimb(TacticalActor tacticalActor, TacticalItemAspectBase aspect) 
            {

                try
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }


                    if (_bulletHell == null || aspect == null)
                    {
                        return;
                    }

                    if (!(aspect is BodyPartAspect))
                    {
                        return;
                    }

                    TacticalItem tacticalItem = aspect.OwnerItem;
                    if (tacticalItem == null)
                    {
                        return;
                    }

                    TacticalActor attacker = TacUtil.GetSourceTacticalActorBase(tacticalActor.LastDamageSource) as TacticalActor;

                    TacticalActor selectedActor = tacticalActor?.TacticalLevel?.View?.SelectedActor;

                 //   TFTVLogger.Always($"attacker?.DisplayName: {attacker?.DisplayName} selectedActor?.DisplayName: {selectedActor?.DisplayName}");

                    if (attacker == null || selectedActor == null || attacker != selectedActor)
                    {
                        return;
                    }

                    if (attacker.Status == null || !attacker.Status.HasStatus(_bulletHellSlowStatus))
                    {
                        return;
                    }


                    Weapon weapon = attacker.Equipments?.SelectedWeapon;


                    if (weapon?.WeaponDef == null || !weapon.WeaponDef.Tags.Contains(AssaultRifleTag))
                    {
                        return;
                    }

                    ApplyEffects(attacker);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

           

            private static void ApplyEffects(TacticalActor attacker)
            {
                try
                {
                    if (attacker?.Status == null)
                    {
                        return;
                    }


                    AddAttackBoostStatusDef rapidClearanceAttackBoostStatusDef = (AddAttackBoostStatusDef)Repo.GetDef("9385a73f-8d20-4022-acc1-9210e2e29b8f");
                    ChangeAbilitiesCostStatusDef rapidClearanceAPCostReductionStatusDef = (ChangeAbilitiesCostStatusDef)Repo.GetDef("e3062779-8f2f-4407-bc4f-a20f5c2d267b");
                    // Looked up by TacStatusDef reference rather than GetStatusByName(EffectName): the AP cost
                    // reduction child statuses are clones that never got a unique EffectName set, so name-based
                    // lookup silently found nothing and left them orphaned on the actor.
                    TacStatus existingBulletHellStatus = attacker.Status.GetStatus<TacStatus>(_bulletHellAttackBoostStatus);
                    TacStatus existingRapidClearanceStatus = attacker.Status.GetStatus<TacStatus>(rapidClearanceAttackBoostStatusDef);
                    TacStatus existingBulletHellAPCostReduction = attacker.Status.GetStatus<TacStatus>(_bulletHellAPCostReductionStatus);
                    TacStatus existingRapidClearanceAPCostReduction = attacker.Status.GetStatus<TacStatus>(rapidClearanceAPCostReductionStatusDef);

                    if (existingBulletHellStatus != null)
                    {
                        attacker.Status.UnapplyStatus(existingBulletHellStatus);
                    }

                    if (existingBulletHellAPCostReduction != null)
                    {
                        attacker.Status.UnapplyStatus(existingBulletHellAPCostReduction);
                    }


                    if (existingRapidClearanceStatus != null)
                    {
                        TFTVLogger.Always($"Replacing Rapid Clearance attack boost with Bullet Hell for {attacker.DisplayName}");
                        attacker.Status.UnapplyStatus(existingRapidClearanceStatus);
                    }

                    // Rapid Clearance's own AP cost reduction is a separate status applied alongside its attack
                    // boost status. Manually unapplying the attack boost status above (instead of letting it expire
                    // naturally through its attack counter) does not cascade-remove this child status, so it has to
                    // be cleaned up explicitly here or it lingers on the actor granting free attacks indefinitely.
                    if (existingRapidClearanceAPCostReduction != null)
                    {
                        attacker.Status.UnapplyStatus(existingRapidClearanceAPCostReduction);
                    }

                    TFTVLogger.Always($"Applying Bullet Hell attack boost to {attacker.DisplayName}");
                    attacker.Status.ApplyStatus(_bulletHellAttackBoostStatus);

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            /// <summary>
            /// The Flinching option lets targets keep animating while they are being shot, which makes the
            /// later shots of a burst miss in free aim. Bullet Hell is nothing but one very long burst, so
            /// while the Bullet Hell operative is the one shooting, the target slowdown is put back to the
            /// no-flinching value. Anyone else shooting - including the same turn, after switching soldiers -
            /// gets the player's Flinching setting back.
            ///
            /// The slowdown is a plain field on the level controller that the shooting code both adds and
            /// removes by value, so it must never change while a shot is in flight. Every write is therefore
            /// gated on FiringSlowdownActive, and it is only ever written from a shot's Activate (before that
            /// shot has taken its own copy) or once the Bullet Hell status is gone.
            /// </summary>
            internal static class FlinchingSuppression
            {
                private const float NoFlinchingFireTargetTimeScale = 0.1f;

                private const float FlinchingFireTargetTimeScale = 1f;

                private static TacticalLevelController _suppressedLevel;
                private static float _timeScaleBeforeSuppression;
                private static TacticalLevelController _pendingConfigLevel;

                /// <summary>
                /// The Flinching option was changed during a mission (TFTV tab of the game Options). The field is
                /// otherwise only set at tactical start (TFTVTactical.ImplementConfigOptions). Under Bullet Hell
                /// suppression only the value to restore changes; while a shot is in flight the change waits for
                /// the next shot.
                /// </summary>
                internal static void ApplyConfig(TacticalLevelController controller)
                {
                    if (controller == null)
                    {
                        return;
                    }

                    ForgetStaleLevel(controller);

                    if (_suppressedLevel == controller)
                    {
                        _timeScaleBeforeSuppression = ConfigTimeScale;
                        return;
                    }

                    if (controller.FiringSlowdownActive)
                    {
                        _pendingConfigLevel = controller;
                        return;
                    }

                    _pendingConfigLevel = null;
                    controller.FireTargetTimeScale = ConfigTimeScale;
                    TFTVLogger.Always($"Flinching option changed in mission: FireTargetTimeScale -> {controller.FireTargetTimeScale}.");
                }

                private static float ConfigTimeScale => TFTVMain.Main.Config.Flinching ? FlinchingFireTargetTimeScale : NoFlinchingFireTargetTimeScale;

                /// <summary>A change that waited for the shot in flight is applied as the next shot begins.</summary>
                internal static void ApplyPendingConfig(TacticalActor shooter)
                {
                    TacticalLevelController controller = shooter?.TacticalLevel;

                    if (_pendingConfigLevel == null || controller == null || controller.FiringSlowdownActive)
                    {
                        return;
                    }

                    bool sameLevel = _pendingConfigLevel == controller;
                    _pendingConfigLevel = null;

                    if (sameLevel)
                    {
                        ApplyConfig(controller);
                    }
                }

                /// <summary>
                /// Called as a shot begins, with whether its shooter is running Bullet Hell.
                /// </summary>
                internal static void OnShotStarting(TacticalActor shooter, bool shooterHasBulletHell)
                {
                    TacticalLevelController controller = shooter?.TacticalLevel;

                    if (controller == null || !TFTVMain.Main.Config.Flinching)
                    {
                        return;
                    }

                    ForgetStaleLevel(controller);

                    // A shot is already playing (return fire, overwatch): its target has taken a copy of the
                    // current value and will hand exactly that back, so leave the field alone.
                    if (controller.FiringSlowdownActive)
                    {
                        return;
                    }

                    if (shooterHasBulletHell)
                    {
                        Suppress(controller, shooter);
                    }
                    else
                    {
                        Restore(controller);
                    }
                }

                /// <summary>
                /// End of the Bullet Hell turn. Nothing is shooting at this point, so the field can go back.
                /// </summary>
                internal static void OnBulletHellStatusUnapplied(TacticalActorBase actor)
                {
                    TacticalLevelController controller = actor?.TacticalLevel;

                    if (controller == null)
                    {
                        return;
                    }

                    ForgetStaleLevel(controller);

                    if (controller.FiringSlowdownActive)
                    {
                        return;
                    }

                    Restore(controller);
                }

                private static void Suppress(TacticalLevelController controller, TacticalActor shooter)
                {
                    if (_suppressedLevel != null)
                    {
                        return;
                    }

                    _suppressedLevel = controller;
                    _timeScaleBeforeSuppression = controller.FireTargetTimeScale;
                    controller.FireTargetTimeScale = NoFlinchingFireTargetTimeScale;

                    TFTVLogger.Always($"Bullet Hell shot by {shooter.DisplayName ?? shooter.name}: suppressing flinching (FireTargetTimeScale {_timeScaleBeforeSuppression} -> {NoFlinchingFireTargetTimeScale}).");
                }

                private static void Restore(TacticalLevelController controller)
                {
                    if (_suppressedLevel == null)
                    {
                        return;
                    }

                    controller.FireTargetTimeScale = _timeScaleBeforeSuppression;
                    _suppressedLevel = null;

                    TFTVLogger.Always($"Restoring flinching (FireTargetTimeScale -> {_timeScaleBeforeSuppression}).");
                }

                // A mission that ends mid-Bullet Hell would otherwise leave the suppressed level behind; the
                // next mission gets its own controller, which starts from the config value anyway.
                private static void ForgetStaleLevel(TacticalLevelController controller)
                {
                    if (_suppressedLevel != null && _suppressedLevel != controller)
                    {
                        _suppressedLevel = null;
                    }
                }
            }

            [HarmonyPatch(typeof(ShootAbility), nameof(ShootAbility.Activate))]
            internal static class ShootAbility_Activate_BulletHellFlinching_Patch
            {
                public static void Prefix(ShootAbility __instance)
                {
                    try
                    {
                        TacticalActor shooter = __instance?.TacticalActor;

                        // Not tied to the rework: a Flinching change made in the options mid-shot lands here.
                        FlinchingSuppression.ApplyPendingConfig(shooter);

                        if (!TFTVNewGameOptions.IsReworkEnabled() || _bulletHellSlowStatus == null || shooter == null)
                        {
                            return;
                        }

                        bool shooterHasBulletHell = shooter.Status != null && shooter.Status.HasStatus(_bulletHellSlowStatus);

                        FlinchingSuppression.OnShotStarting(shooter, shooterHasBulletHell);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

            [HarmonyPatch(typeof(TacStatus), nameof(TacStatus.OnUnapply))]
            internal static class TacStatus_OnUnapply_BulletHellFlinching_Patch
            {
                public static void Prefix(TacStatus __instance)
                {
                    try
                    {
                        if (!TFTVNewGameOptions.IsReworkEnabled()
                            || _bulletHellSlowStatus == null
                            || __instance?.TacStatusDef != _bulletHellSlowStatus)
                        {
                            return;
                        }

                        FlinchingSuppression.OnBulletHellStatusUnapplied(__instance.TacticalActorBase);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

            // Rapid Clearance's kill-triggered boost is applied through the vanilla OnActorDeathEffectStatus
            // pipeline, which has no awareness of Bullet Hell. Without this patch, killing an enemy while a
            // Bullet Hell attack boost is active leaves both boosts (and both of their AP cost reduction child
            // statuses) stacked on the actor, and the Bullet Hell ones are then never cleaned up since nothing
            // else checks for them, leaving the actor with permanently free attacks.
            [HarmonyPatch(typeof(OnActorDeathEffectStatus), "ShouldApplyEffect")]
            internal static class RapidClearance_ShouldApplyEffect_Patch
            {
                public static void Postfix(OnActorDeathEffectStatus __instance, ref bool __result)
                {
                    try
                    {
                        if (!TFTVNewGameOptions.IsReworkEnabled() || !__result || _bulletHell == null)
                        {
                            return;
                        }

                        ApplyStatusAbilityDef rapidClearance = DefCache.GetDef<ApplyStatusAbilityDef>("RapidClearance_AbilityDef");
                        if (__instance.OnActorDeathEffectStatusDef != rapidClearance.StatusDef)
                        {
                            return;
                        }

                        TacticalActor attacker = __instance.TacticalActorBase as TacticalActor;
                        if (attacker?.Status == null)
                        {
                            return;
                        }
                        TacStatus existingBulletHellStatus = attacker.Status.GetStatus<TacStatus>(_bulletHellAttackBoostStatus);
                        TacStatus existingBulletHellAPCostReduction = attacker.Status.GetStatus<TacStatus>(_bulletHellAPCostReductionStatus);

                        if (existingBulletHellStatus != null)
                        {
                            TFTVLogger.Always($"Replacing Bullet Hell attack boost with Rapid Clearance for {attacker.DisplayName}");
                            attacker.Status.UnapplyStatus(existingBulletHellStatus);
                        }

                        if (existingBulletHellAPCostReduction != null)
                        {
                            attacker.Status.UnapplyStatus(existingBulletHellAPCostReduction);
                        }
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

            [HarmonyPatch(typeof(EquipmentComponent))]
            internal static class EquipmentComponentPatches
            {
                [HarmonyPatch(nameof(EquipmentComponent.SetSelectedEquipment))]
                [HarmonyPrefix]
                private static bool PreventSwitchingWhenLocked(EquipmentComponent __instance, Equipment equipment)
                {
                   

                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return true;
                    }


                    TacticalActor actor = __instance.TacticalActor;
                    if (actor != null && equipment != null && equipment != __instance.SelectedEquipment && actor.Status.HasStatus(_bulletHellSlowStatus))
                    {
                       
                        if (__instance.TacticalActor.TacticalLevel.IsLoadingSavedGame) 
                        {
                            TFTVLogger.Always($"Trying to set equipment for actor {__instance?.TacticalActor?.DisplayName} who has bullet hell slow status: " +
                      $"{__instance.TacticalActor.Status.HasStatus(_bulletHellSlowStatus)}. __instance.TacticalActor.TacticalLevel.IsLoadingSavedGame: {__instance.TacticalActor.TacticalLevel.IsLoadingSavedGame}");

                            return true;
                        }

                        return false;
                    }

                    return true;
                }
            }

            [HarmonyPatch(typeof(TacticalView))]
            internal static class TacticalViewPatches
            {
                [HarmonyPatch(nameof(TacticalView.CanSwitchEquipment))]
                [HarmonyPostfix]
                private static void BlockUiSwitchingWhenLocked(TacticalActor actor, ref bool __result)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }


                    if (__result && actor != null && actor.Status.HasStatus(_bulletHellSlowStatus))
                    {
                        __result = false;
                    }
                }
            }

            [HarmonyPatch(typeof(ReloadAbility))]
            internal static class ReloadAbilityPatches
            {
                [HarmonyPatch("GetDisabledStateInternal")] //VERIFIED
                [HarmonyPostfix]
                private static void BlockReloadingWhenLocked(ReloadAbility __instance, ref AbilityDisabledState __result)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }



                    if (__result == AbilityDisabledState.NotDisabled && __instance?.TacticalActor?.Status != null && __instance.TacticalActor.Status.HasStatus(_bulletHellSlowStatus))
                    {
                        __result = AbilityDisabledState.BlockedByStatus;
                    }
                }
            }

        }

        internal class OrdenanceResupply
        {
            [HarmonyPatch(typeof(ReloadAbility))]
            internal static class ReloadOthersReloadAbilityPatch
            {
                private static readonly MethodInfo GetReloadOthersWeaponTargetsMethod =
                    AccessTools.Method(
                        typeof(ReloadAbility),
                        "GetReloadOthersWeaponTargets",
                        new[] { typeof(TacticalTargetData), typeof(TacticalActorBase), typeof(Vector3) });

                [HarmonyPatch(nameof(ReloadAbility.GetTargets))]
                [HarmonyPostfix]
                private static void AllowReloadWithoutInventoryClips(
                    ReloadAbility __instance,
                    TacticalTargetData targetData,
                    TacticalActorBase sourceActor,
                    Vector3 sourcePosition,
                    ref IEnumerable<TacticalAbilityTarget> __result)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled() || __instance.ReloadAbilityDef != _ordnanceResupply)
                    {
                        return;
                    }

                    List<TacticalAbilityTarget> results = (__result ?? Enumerable.Empty<TacticalAbilityTarget>()).ToList();

                    HashSet<Weapon> weaponsWithValidAmmo = new HashSet<Weapon>(
                        results
                            .Select(t => t?.Equipment as Weapon)
                            .Where(w => w != null && w.CommonItemData?.CurrentCharges > 0));

                    List<TacticalAbilityTarget> candidateTargets = new List<TacticalAbilityTarget>();
                    candidateTargets.AddRange(InvokeReloadOthersWeaponTargets(__instance, targetData, sourceActor, sourcePosition));

                    foreach (TacticalAbilityTarget fallbackTarget in __instance.GetTargetActors(targetData, sourceActor, sourcePosition))
                    {
                        TacticalActorBase fallbackActor = fallbackTarget?.Actor ?? fallbackTarget?.GetTargetActor();
                        if (fallbackActor == null)
                        {
                            continue;
                        }

                        if (candidateTargets.Any(t => (t?.Actor ?? t?.GetTargetActor()) == fallbackActor))
                        {
                            continue;
                        }

                        candidateTargets.Add(fallbackTarget);
                    }

                    foreach (TacticalAbilityTarget candidate in candidateTargets)
                    {
                        TacticalActorBase actor = candidate?.Actor ?? candidate?.GetTargetActor();
                        if (actor == null)
                        {
                            continue;
                        }

                        InventoryComponent targetInventory = actor.Inventory;
                        if (targetInventory == null)
                        {
                            continue;
                        }

                        foreach (Weapon weapon in GetReloadableWeapons(actor))
                        {
                            if (!weaponsWithValidAmmo.Add(weapon))
                            {
                                continue;
                            }

                            TacticalItem ammoFromVehicleInventory = FindAmmoInInventoryForWeapon(weapon, targetInventory);
                            if (ammoFromVehicleInventory == null)
                            {
                                continue;
                            }

                            TacticalAbilityTarget syntheticTarget = new TacticalAbilityTarget(candidate)
                            {
                                Equipment = weapon,
                                TacticalItem = ammoFromVehicleInventory
                            };

                            results.Add(syntheticTarget);
                        }
                    }

                    // IMPORTANT: for TargetResult.Actor, vanilla will pick FirstOrDefault(x => x.Actor == clickedActor).
                    // Reorder targets so the vehicle's currently selected weapon is first for that actor.
                    PreferSelectedVehicleWeaponFirst(results);

                    __result = results;
                }

                private static void PreferSelectedVehicleWeaponFirst(List<TacticalAbilityTarget> results)
                {
                    if (results == null || results.Count == 0)
                    {
                        return;
                    }

                    // Grouping while preserving "all targets", but for each actor put selected-weapon target first.
                    Dictionary<TacticalActorBase, Weapon> preferredWeaponByActor = new Dictionary<TacticalActorBase, Weapon>();

                    foreach (TacticalAbilityTarget t in results)
                    {
                        TacticalActorBase actor = t?.Actor ?? t?.GetTargetActor();
                        if (actor == null)
                        {
                            continue;
                        }

                        // Only applies to vehicles where "selected weapon" exists.
                        TacticalActor tacticalActor = actor as TacticalActor;
                        Weapon selectedWeapon = tacticalActor?.Equipments?.SelectedWeapon;
                        if (selectedWeapon == null)
                        {
                            continue;
                        }

                        if (!preferredWeaponByActor.ContainsKey(actor))
                        {
                            preferredWeaponByActor.Add(actor, selectedWeapon);
                        }
                    }

                    if (preferredWeaponByActor.Count == 0)
                    {
                        return;
                    }

                    results.Sort((a, b) =>
                    {
                        TacticalActorBase actorA = a?.Actor ?? a?.GetTargetActor();
                        TacticalActorBase actorB = b?.Actor ?? b?.GetTargetActor();

                        if (actorA == null || actorB == null)
                        {
                            return 0;
                        }

                        // Keep different actors in their existing relative order (stable-ish):
                        // only influence ordering *within* the same actor.
                        if (!ReferenceEquals(actorA, actorB))
                        {
                            return 0;
                        }

                        Weapon preferred;
                        if (!preferredWeaponByActor.TryGetValue(actorA, out preferred) || preferred == null)
                        {
                            return 0;
                        }

                        Weapon weaponA = a.Equipment as Weapon;
                        Weapon weaponB = b.Equipment as Weapon;

                        bool isPreferredA = (weaponA != null && ReferenceEquals(weaponA, preferred));
                        bool isPreferredB = (weaponB != null && ReferenceEquals(weaponB, preferred));

                        if (isPreferredA == isPreferredB)
                        {
                            return 0;
                        }

                        return isPreferredA ? -1 : 1;
                    });
                }

                private static IEnumerable<Weapon> GetReloadableWeapons(TacticalActorBase actor)
                {
                    IEnumerable<Weapon> weapons = Enumerable.Empty<Weapon>();

                    if (actor is TacticalActor tacticalActor && tacticalActor.Equipments != null)
                    {
                        weapons = tacticalActor.Equipments.Equipments.OfType<Weapon>();
                    }
                    else if (actor?.AddonsManager?.RootAddon != null)
                    {
                        weapons = actor.AddonsManager.RootAddon.OfType<Weapon>();
                    }

                    return weapons.Where(w => w != null && !w.InfiniteCharges && w.CommonItemData.CurrentCharges < w.ChargesMax);
                }

                private static TacticalItem FindAmmoInInventoryForWeapon(Weapon weapon, InventoryComponent inventory)
                {
                    if (weapon?.WeaponDef?.CompatibleAmmunition == null || inventory?.Items == null)
                    {
                        return null;
                    }

                    return inventory.Items
                        .OfType<TacticalItem>()
                        .FirstOrDefault(i =>
                            i != null
                            && i.CommonItemData != null
                            && i.CommonItemData.CurrentCharges > 0
                            && weapon.WeaponDef.CompatibleAmmunition.Contains(i.ItemDef));
                }

                private static IEnumerable<TacticalAbilityTarget> InvokeReloadOthersWeaponTargets(
                    ReloadAbility instance,
                    TacticalTargetData targetData,
                    TacticalActorBase sourceActor,
                    Vector3 sourcePosition)
                {
                    if (GetReloadOthersWeaponTargetsMethod == null)
                    {
                        return Enumerable.Empty<TacticalAbilityTarget>();
                    }

                    object invocation = GetReloadOthersWeaponTargetsMethod.Invoke(
                        instance,
                        new object[] { targetData, sourceActor, sourcePosition });

                    return invocation as IEnumerable<TacticalAbilityTarget> ?? Enumerable.Empty<TacticalAbilityTarget>();
                }

                [HarmonyPatch(nameof(ReloadAbility.FractActionPointCost), MethodType.Getter)]
                [HarmonyPostfix]
                private static void EnsureActionPointCost(ReloadAbility __instance, ref float __result)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }

                    if (__instance?.ReloadAbilityDef?.TargetingDataDef?.Origin?.TargetResult == TargetResult.Actor)
                    {
                        __result = __instance.ReloadAbilityDef.ActionPointCost;
                    }
                }
            }
        }
        internal class DesperateShot
        {

            //Allow activation even with insufficient AP (when our status says OK)
            [HarmonyPatch(typeof(TacticalAbility), "get_ActionPointRequirementSatisfied")] //VERIFIED
            static class TacticalAbility_CanActivate_Desperate_Patch
            {


                static void Postfix(TacticalAbility __instance, ref bool __result)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }


                    try
                    {
                        var actor = __instance?.TacticalActor;

                        if (__instance?.TacticalAbilityDef == _partingShot)
                        {
                            float fractCost = actor?.CharacterStats?.ActionPoints?.Max.EndValue * 0.25f ?? 0f;
                            float currentAp = actor?.CharacterStats?.ActionPoints?.Value.EndValue ?? 0f;

                            if (currentAp > 0f && currentAp < fractCost)
                            {
                                __result = true;
                            }
                            else
                            {
                                __result = false;
                            }

                            return;
                        }

                        if (__result) return; // already allowed

                        if (actor?.GetAbilityWithDef<PassiveModifierAbility>(_snapBraceLegacy) != null && __instance is DeployShieldAbility)
                        {
                            __result = true;
                            return;
                        }
                    }
                    catch (Exception e) { TFTVLogger.Always($"[TFTV] Desperate CanActivate patch failed: {e}"); }
                }

            }


            //With the legacy Snap Brace drill (characters who took it before the rework), Deploy Shield costs 0 AP.
            //On FractActionPointCost, not ActionPointCost: ActionPointCost is derived from it, and it is what the
            //ability tooltip and the weapon card show - patching ActionPointCost made the use free while the UI
            //still said 1 AP.
            [HarmonyPatch(typeof(TacticalAbility), "get_FractActionPointCost")]
            static class TacticalAbility_ActionPointCost_SnapBrace_Patch
            {
                static void Postfix(TacticalAbility __instance, ref float __result)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }

                    try
                    {
                        if (__instance is DeployShieldAbility)
                        {
                            var actor = __instance.TacticalActor;

                            if (actor?.GetAbilityWithDef<PassiveModifierAbility>(_snapBraceLegacy) != null)
                            {
                                __result = 0f;
                            }
                        }
                    }
                    catch (Exception e) { TFTVLogger.Always($"[TFTV] Snap Brace DeployShield AP cost patch failed: {e}"); }
                }
            }

            /// <summary>
            /// Temporary diagnostics for the report that Snap Brace stops working for characters who
            /// have the drill and a riot shield.
            ///
            /// The whole effect is one ChangeAbilitiesCostStatus instance, applied when the (passive)
            /// Snap Brace ability is added and removed with it. So there are two ways it can fail, and
            /// the turn-start audit below tells them apart:
            ///
            ///   status absent        - the status was removed, or never applied
            ///   status present, cost - the status is there but its cost modification is not
            ///   above zero             registered against the ability the actor actually has
            ///
            /// The second case is what a mid-mission reload would look like, since statuses have a
            /// separate OnApplyOnLoad path from OnApply. The apply/unapply lines, with the
            /// IsLoadingSavedGame flag, say which turn it went wrong on and whether a load was
            /// involved. Remove all of this once the cause is known.
            /// </summary>
            internal static class SnapBraceDiagnostics
            {
                private static bool IsSnapBraceStatus(TacStatus status)
                {
                    return _snapBraceAPCostStatus != null
                        && status?.TacStatusDef == _snapBraceAPCostStatus;
                }

                [HarmonyPatch(typeof(TacStatus), nameof(TacStatus.OnApply))]
                internal static class TacStatus_OnApply_SnapBrace_Log
                {
                    public static void Postfix(TacStatus __instance)
                    {
                        try
                        {
                            if (!IsSnapBraceStatus(__instance))
                            {
                                return;
                            }

                            TacticalActorBase actor = __instance.TacticalActorBase;

                            TFTVLogger.Always($"[SnapBrace] status APPLIED to {actor?.DisplayName}, " +
                                $"turn {actor?.TacticalLevel?.TurnNumber}, " +
                                $"loading save? {actor?.TacticalLevel?.IsLoadingSavedGame}");
                        }
                        catch (Exception e) { TFTVLogger.Error(e); }
                    }
                }

                [HarmonyPatch(typeof(TacStatus), nameof(TacStatus.OnUnapply))]
                internal static class TacStatus_OnUnapply_SnapBrace_Log
                {
                    public static void Prefix(TacStatus __instance)
                    {
                        try
                        {
                            if (!IsSnapBraceStatus(__instance))
                            {
                                return;
                            }

                            TacticalActorBase actor = __instance.TacticalActorBase;

                            TFTVLogger.Always($"[SnapBrace] status REMOVED from {actor?.DisplayName}, " +
                                $"turn {actor?.TacticalLevel?.TurnNumber}, " +
                                $"loading save? {actor?.TacticalLevel?.IsLoadingSavedGame}");
                        }
                        catch (Exception e) { TFTVLogger.Error(e); }
                    }
                }

                [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.StartTurn))]
                internal static class TacticalActor_StartTurn_SnapBrace_Audit
                {
                    public static void Postfix(TacticalActor __instance)
                    {
                        try
                        {
                            if (!TFTVNewGameOptions.IsReworkEnabled()
                                || _snapBrace == null
                                || __instance == null
                                || __instance.GetAbilityWithDef<TacticalAbility>(_snapBrace) == null)
                            {
                                return;
                            }

                            bool hasStatus = _snapBraceAPCostStatus != null
                                && __instance.Status != null
                                && __instance.Status.HasStatus(_snapBraceAPCostStatus);

                            List<DeployShieldAbility> shieldAbilities =
                                __instance.GetAbilities<DeployShieldAbility>().ToList();

                            if (shieldAbilities.Count == 0)
                            {
                                TFTVLogger.Always($"[SnapBrace] {__instance.DisplayName} has the drill, status? " +
                                    $"{hasStatus}, but no Deploy Shield ability (no shield equipped?)");
                                return;
                            }

                            foreach (DeployShieldAbility shieldAbility in shieldAbilities)
                            {
                                TacticalAbilityDef def = shieldAbility.TacticalAbilityDef;
                                bool tagged = _snapBraceDeployShieldTag != null
                                    && def?.SkillTags != null
                                    && def.SkillTags.Contains(_snapBraceDeployShieldTag);

                                TFTVLogger.Always($"[SnapBrace] {__instance.DisplayName} turn " +
                                    $"{__instance.TacticalLevel?.TurnNumber}: status? {hasStatus}, " +
                                    $"ability {def?.name}, tagged? {tagged}, " +
                                    $"AP cost {shieldAbility.ActionPointCost} " +
                                    $"(def cost {def?.ActionPointCost}), " +
                                    $"AP now {__instance.CharacterStats?.ActionPoints?.Value}, " +
                                    $"disabled: {shieldAbility.GetDisabledState()}");
                            }
                        }
                        catch (Exception e) { TFTVLogger.Error(e); }
                    }
                }
            }


            [HarmonyPatch(typeof(ShootAbility), nameof(ShootAbility.Activate))]
            static class ShootAbility_Activate_PartingShot_Patch
            {
                static void Postfix(ShootAbility __instance)
                {

                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }

                    try
                    {
                        if (__instance?.TacticalAbilityDef != _partingShot)
                        {
                            return;
                        }

                        TacticalActor actor = __instance.TacticalActor;
                        if (actor?.CharacterStats?.ActionPoints != null)
                        {
                            actor.CharacterStats.ActionPoints.Set(0f);
                        }
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Always($"[TFTV] Parting Shot AP clamp failed: {e}");
                    }
                }
            }


        }

        internal class HeavySharpshoot
        {
            [HarmonyPatch(typeof(TacticalAbility), nameof(TacticalAbility.GetDisabledState))]
            static class TacticalAbility_GetDisabledState_HeavySharpshot_Patch
            {
                static void Postfix(TacticalAbility __instance, ref AbilityDisabledState __result, IAbilityDisabledStatesFilter filter = null)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled()) return;
                    if (__instance?.TacticalActor?.BodyState == null) return;

                    // If already disabled by vanilla, keep vanilla reason.
                    if (__result != AbilityDisabledState.NotDisabled) return;

                    // IMPORTANT: include every related def here, not only _heavySharpshot
                    if (!IsHeavySharpshotFamily(__instance.TacticalAbilityDef)) return;

                    bool hasRequiredLegs = __instance.TacticalActor.BodyState
                        .GetArmourItems()
                        .Any(item => item?.ItemDef is TacticalItemDef tid && HeavySharpshotLegItems.Contains(tid));

                    if (!hasRequiredLegs)
                    {
                        __result = AbilityDisabledState.RequirementsNotMet;
                    }
                }

                static bool IsHeavySharpshotFamily(TacticalAbilityDef def)
                {
                    if (def == null) return false;

                    return def == _heavySharpshot;
                           
                }
            }
        }



    
        //ADDED TO VANILLA OVERWATCH FIX
       /* internal class MarkedWatch
        {
            [HarmonyPatch]
            internal static class MarkedWatchOverwatchAccuracyPatch
            {

                private const string MarkedWatchEffectName = "markedwatch";
                private const float AccuracyBuff = 0.5f;

                private static readonly ConditionalWeakTable<ShootAbility, AppliedAccuracyModifier> ActiveAccuracyModifiers = new ConditionalWeakTable<ShootAbility, AppliedAccuracyModifier>();

                [HarmonyPatch(typeof(ShootAbility), nameof(ShootAbility.Activate))]
                private static class ShootAbility_Activate_MarkedWatchAccuracy
                {
                    public static void Postfix(ShootAbility __instance, object parameter)
                    {
                        try
                        {
                            ApplyAccuracyBonus(__instance, parameter);
                        }
                        catch (Exception ex)
                        {
                            Debug.LogException(ex);
                            RemoveAccuracyBonus(__instance);
                        }
                    }
                }

                [HarmonyPatch(typeof(ShootAbility), "OnPlayingActionEnd")]
                private static class ShootAbility_OnPlayingActionEnd_MarkedWatchAccuracy
                {
                    public static void Prefix(ShootAbility __instance)
                    {
                        try
                        {
                            RemoveAccuracyBonus(__instance);
                        }
                        catch (Exception ex)
                        {
                            Debug.LogException(ex);
                        }
                    }
                }

                private static void ApplyAccuracyBonus(ShootAbility ability, object parameter)
                {
                    if (ability == null || ability.TacticalActor == null)
                    {
                        return;
                    }

                    TacticalAbilityTarget tacticalAbilityTarget = parameter as TacticalAbilityTarget;
                    if (tacticalAbilityTarget == null || tacticalAbilityTarget.AttackType != AttackType.Overwatch)
                    {
                        return;
                    }

                    TacticalActor targetActor = tacticalAbilityTarget.Actor as TacticalActor;
                    if (targetActor?.Status == null)
                    {
                        return;
                    }

#pragma warning disable CS0252 // Possible unintended reference comparison; left hand side needs cast
                    TacStatus markedStatus = targetActor.Status
                        .GetStatusesByName(MarkedWatchEffectName)
                        .OfType<TacStatus>()
                        .FirstOrDefault(status => status.Source == ability.TacticalActor);
#pragma warning restore CS0252 // Possible unintended reference comparison; left hand side needs cast

                    if (markedStatus == null)
                    {
                        return;
                    }

                    BaseStat accuracyStat = ability.TacticalActor.CharacterStats?.TryGetStat(StatModificationTarget.Accuracy);
                    if (accuracyStat == null)
                    {
                        return;
                    }

                    RemoveAccuracyBonus(ability);

                    StatModification modifier = new StatModification(StatModificationType.Add, accuracyStat.Name, AccuracyBuff, ability, 0f);
                    accuracyStat.AddStatModification(modifier, true);

                    ActiveAccuracyModifiers.Add(ability, new AppliedAccuracyModifier
                    {
                        Modification = modifier,
                        BonusAmount = AccuracyBuff
                    });
                }

                private static void RemoveAccuracyBonus(ShootAbility ability)
                {
                    if (ability == null)
                    {
                        return;
                    }

                    if (ActiveAccuracyModifiers.TryGetValue(ability, out AppliedAccuracyModifier appliedModifier))
                    {
                        BaseStat accuracyStat = ability.TacticalActor?.CharacterStats?.TryGetStat(StatModificationTarget.Accuracy);
                        if (accuracyStat != null)
                        {
                            accuracyStat.RemoveStatModification(appliedModifier.Modification, true);
                        }

                        ActiveAccuracyModifiers.Remove(ability);
                    }
                }

                private sealed class AppliedAccuracyModifier
                {
                    public StatModification Modification;
                    public float BonusAmount;
                }
            }

            [HarmonyPatch(typeof(TacticalLevelController), "TriggerOverwatch")]
            internal static class TacticalLevelController_TriggerOverwatch
            {
                static bool Prefix(TacticalLevelController __instance, TacticalActor target)
                {

                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return true;
                    }

                    try
                    {
                        if (target == null || !target.TacticalFaction.TacticalActors.Any(a => a.Status != null && a.Status.HasStatus(_markedwatchStatus)))
                        {
                            return true;
                        }




                        if (__instance.OverwatchTarget == null)
                        {
                            List<Status> listOfMarkedForOverwatch = (from actor in target.TacticalFaction.TacticalActors
                                                                     let status = actor.Status.GetStatusesByName(_markedwatchStatus.EffectName).FirstOrDefault()
                                                                     where status != null
                                                                     select status).ToList();


                            List<OverwatchStatus> listOfOverwatches = (from actor in __instance.Map.GetActors<TacticalActor>()
                                                                       let status = actor.Status.GetStatus<OverwatchStatus>()
                                                                       where status != null && !actor.DuringOwnTurn && actor.RelationTo(target) == FactionRelation.Enemy
                                                                       orderby (actor.Pos - target.Pos).sqrMagnitude
                                                                       select status).ToList();




                            if (target.Status.HasStatus(_markedwatchStatus) && listOfMarkedForOverwatch.Count() == 1)
                            {


                            }
                            else
                            {


                                List<TacticalActor> actorsWithMarkedForOverwatchTargets = (from actor in listOfMarkedForOverwatch
                                                                                           select actor.Source as TacticalActor).ToList();


                                if (!target.Status.HasStatus(_markedwatchStatus))
                                {

                                    listOfOverwatches.RemoveAll(s => actorsWithMarkedForOverwatchTargets.Contains(s.TacticalActor));
                                }
                                else
                                {
                                    TacStatus tacStatus = (TacStatus)target.Status.GetStatusesByName(_markedwatchStatus.EffectName).FirstOrDefault();
                                    TacticalActor sourceActor = tacStatus.Source as TacticalActor;
                                    if (sourceActor != null)
                                    {
                                        listOfOverwatches.RemoveAll(s => actorsWithMarkedForOverwatchTargets.Contains(s.TacticalActor) && s.TacticalActor != sourceActor);
                                    }
                                }
                            }

                            if (listOfOverwatches.Count > 0)
                            {
                                // TFTVLogger.Always($"before final check");

                                MethodInfo methodInfo = typeof(TacticalLevelController)
    .GetMethod("ExecuteOverwatch", BindingFlags.Instance | BindingFlags.NonPublic);

                                var enumerator = (IEnumerator<NextUpdate>)methodInfo.Invoke(
                                    __instance,
                                    new object[] { target, listOfOverwatches }
                                );

                                __instance.Timing.Start(enumerator, NextUpdate.ThisFrame);

                                //   TFTVLogger.Always($"final check cleared!");
                            }
                        }
                        return false;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        return true;
                    }
                }
            }
        }*/
        internal class DrawFire
        {
            private const float Multiplier = 100f;

            private static readonly Stack<TacAIActor> _currentActors = new Stack<TacAIActor>();

            // GetEnemyWeight runs for every enemy at every candidate position the AI scores, and
            // ShouldApplyTauntMultiplier does a pathfinding query. The acting AI does not move during
            // one evaluation, so the answer per taunting enemy is fixed for its duration.
            private static readonly Dictionary<TacticalActorBase, bool> _tauntReachableThisEvaluation = new Dictionary<TacticalActorBase, bool>();

            [HarmonyPatch(typeof(AIBlackboard), nameof(AIBlackboard.BeforeAIActorEvaluation))]
            private static class Patch_AIBlackboard_BeforeAIActorEvaluation
            {
                private static void Prefix(TacAIActor aiActor)
                {
                    _currentActors.Push(aiActor);
                    _tauntReachableThisEvaluation.Clear();
                }
            }

            [HarmonyPatch(typeof(AIBlackboard), nameof(AIBlackboard.AfterAIActorEvaluation))]
            private static class Patch_AIBlackboard_AfterAIActorEvaluation
            {
                private static void Postfix()
                {
                    if (_currentActors.Count > 0)
                    {
                        _currentActors.Pop();
                    }

                    _tauntReachableThisEvaluation.Clear();
                }
            }

            [HarmonyPatch(typeof(AIUtil), nameof(AIUtil.GetEnemyWeight))]
            private static class Patch_AIUtil_GetEnemyWeight
            {
                private static void Postfix(AIBlackboard blackboard, TacticalActorBase enemy, ref float __result)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }

                    try
                    {
                        if (!HasTauntStatus(enemy))
                        {
                            return;
                        }

                        TacAIActor currentAiActor = GetCurrentActor();
                        if (!_tauntReachableThisEvaluation.TryGetValue(enemy, out bool applies))
                        {
                            applies = ShouldApplyTauntMultiplier(enemy, currentAiActor);
                            _tauntReachableThisEvaluation[enemy] = applies;

                            TacticalActorBase actingActor = currentAiActor != null ? currentAiActor.TacticalActor : null;
                            string actorName = actingActor != null ? actingActor.DisplayName : "unknown actor";
                            TFTVLogger.Always(applies
                                ? $"Taunt: {actorName} can reach {enemy.DisplayName}; multiplying its enemy weight by {Multiplier}."
                                : $"Taunt: skipping multiplier for {enemy.DisplayName}; {actorName} cannot reach this turn.");
                        }

                        if (!applies)
                        {
                            return;
                        }

                        __result *= Multiplier;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }
            }

            private static TacAIActor GetCurrentActor()
            {
                return _currentActors.Count > 0 ? _currentActors.Peek() : null;
            }

            private static bool ShouldApplyTauntMultiplier(TacticalActorBase enemy, TacAIActor aiActor)
            {
                if (enemy == null)
                {
                    return false;
                }

                if (aiActor == null)
                {
                    return true;
                }

                TacticalActor tacticalActor = aiActor.TacticalActor;
                if (tacticalActor == null || tacticalActor.IsDead || !tacticalActor.InPlay)
                {
                    return false;
                }

                EquipmentComponent equipmentComponent = tacticalActor.Equipments;
                if (equipmentComponent == null)
                {
                    return false;
                }

                foreach (Equipment equipment in equipmentComponent.Equipments)
                {
                    Weapon weapon = equipment as Weapon;
                    if (weapon == null || !weapon.IsUsable)
                    {
                        continue;
                    }

                    TacticalAbility attackAbility = tacticalActor.GetDefaultAttackAbility(weapon);
                    if (attackAbility == null || !attackAbility.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsAndEquipmentNotSelected))
                    {
                        continue;
                    }

                    DamagePayload damagePayload = weapon.GetDamagePayload();
                    if (damagePayload == null)
                    {
                        continue;
                    }

                    if (damagePayload.DamageDeliveryType != DamageDeliveryType.Melee)
                    {
                        return true;
                    }

                    float moveAndActRange = tacticalActor.GetMaxMoveAndActRange(weapon, null);
                    if (moveAndActRange <= 0f)
                    {
                        continue;
                    }

                    float actorRadius = TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, tacticalActor);
                    float enemyRadius = TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, enemy);
                    float destinationRadius = actorRadius + enemyRadius;
                    float pathLength = AIUtil.GetPathLength(tacticalActor, tacticalActor.Pos, enemy.Pos, true, destinationRadius);
                    if (!float.IsPositiveInfinity(pathLength) && Utl.LesserThanOrEqualTo(pathLength, moveAndActRange, 0.01f))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static bool HasTauntStatus(TacticalActorBase actor)
            {
                try
                {


                    if (actor != null && actor.Status != null && actor.Status.HasStatus(_drawfireStatus))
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

            [HarmonyPatch(typeof(MindControlStatus), nameof(MindControlStatus.OnApply))]
            internal static class MindControlStatus_OnApply_Patch
            {
                private static void Postfix(
                    MindControlStatus __instance,
                    StatusComponent statusComponent)
                {
                    try
                    {
                        if (!TFTVNewGameOptions.IsReworkEnabled())
                        {
                            return;
                        }

                        TFTVLogger.Always($"MindControlStatus applied to {__instance.TacticalActor?.DisplayName}");

                        // Do not react if this mind-control application was rejected,
                        // for example because an existing control cannot be overridden.
                        if (__instance.UnapplyRequested)
                        {
                            return;
                        }
                        
                        Status drillStatus =
                            statusComponent.GetStatus<Status>(_drawfireStatus);

                        TFTVLogger.Always($"MindControlStatus applied to {__instance.TacticalActor?.DisplayName}, checking for drawFireStatus: {(drillStatus != null ? "found" : "not found")}");

                        if (drillStatus != null)
                        {
                            statusComponent.UnapplyStatus(drillStatus);

                        }
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

        }
        internal class MentorProtocol
        {
            public static bool CheckForMentorProtocolAbility(TacticalActor tacticalActor)
            {
                try
                {

                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return false;
                    }

                    return _mentorProtocol != null && tacticalActor.GetAbilityWithDef<PassiveModifierAbility>(_mentorProtocol) != null;

                }
                catch (Exception ex)
                {
                    TFTVLogger.Error(ex);
                    throw;
                }

            }

        }
        internal class PounceProtocol
        {
            private const string PhoenixCommandName = "px";


            [HarmonyPatch(typeof(TacticalLevelController), "ActorEnteredPlay")] //VERIFIED
            private static class TacticalLevelController_ActorEnteredPlay_PounceProtocolPatch
            {
                public static void Postfix(TacticalLevelController __instance)
                {
                    try
                    {
                        if (!TFTVNewGameOptions.IsReworkEnabled())
                        {
                            return;
                        }

                        RefreshPounceProtocolStatus(__instance);
                    }
                    catch (Exception ex)
                    {
                        TFTVLogger.Error(ex);
                        throw;
                    }
                }
            }

            [HarmonyPatch(typeof(TacticalLevelController), "ActorDied")] //VERIFIED
            private static class TacticalLevelController_ActorDied_PounceProtocolPatch
            {
                public static void Postfix(TacticalLevelController __instance)
                {
                    try
                    {
                        if (!TFTVNewGameOptions.IsReworkEnabled())
                        {
                            return;
                        }

                        RefreshPounceProtocolStatus(__instance);
                    }
                    catch (Exception ex)
                    {
                        TFTVLogger.Error(ex);
                        throw;
                    }
                }
            }

            private static void RefreshPounceProtocolStatus(TacticalLevelController controller)
            {
                try
                {
                    if (controller == null || _pounceProtocol == null || _pounceProtocolSpeedStatus == null)
                    {
                        return;
                    }

                    TacticalFaction phoenixFaction = controller.GetFactionByCommandName(PhoenixCommandName);
                    if (phoenixFaction == null)
                    {
                        return;
                    }

                    bool hasPounceOperative = phoenixFaction.TacticalActors.Any(HasPounceProtocolAbility);

                    foreach (TacticalActor drone in phoenixFaction.TacticalActors.Where(actor => IsPlayerSpiderDrone(actor, phoenixFaction)))
                    {
                        if (drone?.Status == null)
                        {
                            continue;
                        }

                        TacStatsModifyStatus existingStatus = drone.Status.GetStatus<TacStatsModifyStatus>(_pounceProtocolSpeedStatus);

                        if (hasPounceOperative)
                        {
                            if (existingStatus == null)
                            {
                                drone.Status.ApplyStatus(_pounceProtocolSpeedStatus);
                            }
                        }
                        else if (existingStatus != null)
                        {
                            drone.Status.UnapplyStatus(existingStatus);
                        }
                    }
                }
                catch (Exception ex)
                {
                    TFTVLogger.Error(ex);
                    throw;
                }
            }

            private static bool HasPounceProtocolAbility(TacticalActor actor)
            {
                if (actor == null || !actor.IsAlive || actor.IsEvacuated)
                {
                    return false;
                }

                return actor.GetAbilityWithDef<PassiveModifierAbility>(_pounceProtocol) != null;
            }

            private static bool IsPlayerSpiderDrone(TacticalActor actor, TacticalFaction phoenixFaction)
            {
                if (actor == null || actor.TacticalFaction != phoenixFaction)
                {
                    return false;
                }

                if (!actor.IsAlive || actor.IsEvacuated)
                {
                    return false;
                }

                return actor.GameTags.Contains(DefCache.GetDef<GameTagDef>("SpiderDrone_ClassTagDef"));

            }

        }
        internal class ViralPuppeteerToxicLink
        {


            [HarmonyPatch(typeof(TacticalAbility), "TargetFilterPredicate")] //VERIFIED
            internal static class TacticalAbility_TargetFilterPredicate_Postfix
            {
                // Resolved on first use rather than per call: this runs for every candidate target of
                // every ability whenever targets are gathered, and most calls return straight away.
                private static MindControlAbilityDef _mindControlAbilityDef;
                private static ApplyStatusAbilityDef _inducePanicAbilityDef;
                private static ApplyEffectAbilityDef _parasychosisAbilityDef;
                private static DamageOverTimeStatusDef _poisonStatusDef;

                static void Postfix(
                    TacticalAbility __instance,
                    TacticalTargetData targetData,
                    TacticalActorBase sourceActor,
                    Vector3 sourcePosition,
                    TacticalActorBase targetActor,
                    Vector3 targetPosition,
                    ref bool __result)
                {

                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }

                    try
                    {
                        // If already valid, don’t touch it.
                        if (__result) return;

                        // Ability defs we care about
                        if (_mindControlAbilityDef == null) _mindControlAbilityDef = DefCache.GetDef<MindControlAbilityDef>("Priest_MindControl_AbilityDef");
                        if (_inducePanicAbilityDef == null) _inducePanicAbilityDef = DefCache.GetDef<ApplyStatusAbilityDef>("InducePanic_AbilityDef");
                        if (_parasychosisAbilityDef == null) _parasychosisAbilityDef = DefCache.GetDef<ApplyEffectAbilityDef>("Parasychosis_AbilityDef");

                        // Status defs / ability mods
                        if (_poisonStatusDef == null) _poisonStatusDef = DefCache.GetDef<DamageOverTimeStatusDef>("Poison_DamageOverTimeStatusDef");

                        var mindControlAbilityDef = _mindControlAbilityDef;
                        var inducePanicAbilityDef = _inducePanicAbilityDef;
                        var parasychosisAbilityDef = _parasychosisAbilityDef;
                        var poisonStatusDef = _poisonStatusDef;

                        var def = __instance != null ? __instance.TacticalAbilityDef : null;
                        if (def == null) return;

                        // Only proceed if we're on one of the three abilities
                        bool isMindOrPanic = (def == mindControlAbilityDef || def == inducePanicAbilityDef);
                        bool isParasychosis = (def == parasychosisAbilityDef);
                        if (!isMindOrPanic && !isParasychosis) return;

                        // --- Combo gates ---
                        bool comboA =
                            isMindOrPanic &&
                            HasInfected(targetActor) &&
                            HasPassive(sourceActor, _viralPuppeteer);

                        bool comboB =
                            isParasychosis &&
                            HasPoison(targetActor, poisonStatusDef) &&
                            HasPassive(sourceActor, _toxicLink);

                        if (!comboA && !comboB) return;

                        // Re-run the non-range/LOS parts of the predicate. If any of these fail, bail.
                        // 1) Interactable gate
                        if (!def.UsableOnNonInteractableActor && !(targetActor != null && targetActor.Interactable)) return;

                        // 2) Cull tags
                        if (targetData.CullTargetTags.Any() && targetActor.HasGameTags(targetData.CullTargetTags, false)) return;

                        // 3) Self-targeting rules
                        bool isSelf = sourceActor == targetActor;
                        if (isSelf && !targetData.TargetSelf) return;

                        // 4) Require target tags if any are specified
                        if (targetData.TargetTags.Any() && !targetActor.HasGameTags(targetData.TargetTags, false)) return;

                        // 5) Friend/Neutral/Enemy filter
                        bool friendOk = targetData.TargetFriendlies && sourceActor.RelationTo(targetActor) == FactionRelation.Friend;
                        bool neutralOk = targetData.TargetNeutrals && sourceActor.RelationTo(targetActor) == FactionRelation.Neutral;
                        bool enemyOk = targetData.TargetEnemies && sourceActor.RelationTo(targetActor) == FactionRelation.Enemy;
                        if (!friendOk && !neutralOk && !enemyOk) return;

                        // 6) Faction-visibility (NOT line-of-sight) check — preserve original intent
                        bool isRevealed = sourceActor.TacticalFaction.Vision.IsRevealed(targetActor);

                        // Ignore/Any -> leave as true

                        if (!isRevealed) return;

                        // If we reached here, the only reasons it could have failed are range or LOS.
                        // Grant an exception: ignore MinRange/MaxRange and LOS for this specific target.
                        __result = true;
                    }
                    catch (Exception ex)
                    {
                        TFTVLogger.Error(ex);
                    }
                }

                // --- Helpers ---

                // A: target must be infected
                private static bool HasInfected(TacticalActorBase actor)
                {
                    if (actor == null || actor.Status == null) return false;
                    // Original API used in your code:
                    return actor.Status.HasStatus<InfectedStatus>();
                }

                // B: target must be poisoned (by specific Poison DoT def)
                private static bool HasPoison(TacticalActorBase actor, DamageOverTimeStatusDef poisonDef)
                {
                    if (actor == null || actor.Status == null || poisonDef == null) return false;


                    // If this call exists in your version, it will work and is fastest.
                    return actor.Status.HasStatus(poisonDef);

                }

                // C: source must have the given passive ability def (works for Viral Puppeteer / Toxic Link)
                private static bool HasPassive(TacticalActorBase actor, TacticalAbilityDef passiveDef)
                {
                    if (actor == null || passiveDef == null) return false;

                    // Most passives of this type derive from PassiveModifierAbility.
                    var a = actor.GetAbilityWithDef<PassiveModifierAbility>(passiveDef);
                    return a != null;
                }
            }

        }
        internal class VirulentGrip
        {
            public static bool CheckForVirulentGripAbility(TacticalActor controllerActor, TacticalActor controlledActor)
            {
                try
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return false;
                    }


                    return controllerActor.GetAbilityWithDef<PassiveModifierAbility>(_virulentGrip) != null && controlledActor.Status.HasStatus<InfectedStatus>();

                }
                catch (Exception ex)
                {
                    TFTVLogger.Error(ex);
                    throw;
                }
            }

        }
        internal class ShieldedRiposte
        {
            private static readonly System.Reflection.FieldInfo SourceEquipmentField =
                AccessTools.Field(typeof(ShieldDeployedStatus), "_sourceEquipment");

            private static TacticalActor _shieldRiposteSwitchActor;
            private static Equipment _shieldRiposteSwitchShield;

            private static bool IsShieldRiposteSwitch(TacticalActor actor, Equipment previousEquipment)
            {
                return actor != null
                    && previousEquipment != null
                    && ReferenceEquals(actor, _shieldRiposteSwitchActor)
                    && ReferenceEquals(previousEquipment, _shieldRiposteSwitchShield);
            }

            private static Weapon GetBestRiposteWeapon(TacticalActor tacticalActor)
            {
                if (tacticalActor == null)
                {
                    return null;
                }

                List<Weapon> weapons = new List<Weapon>(tacticalActor.Equipments.GetWeapons().Where(
                    w => w.IsUsable
                        && w.HasCharges
                        && w.TacticalItemDef.Tags.Contains(DefCache.GetDef<ItemClassificationTagDef>("GunWeapon_TagDef"))
                        && !w.WeaponDef.Tags.Contains(DefCache.GetDef<GameTagDef>("SpitterWeapon_TagDef"))));

                return weapons
                    .OrderByDescending(w => w.WeaponDef.EffectiveRange)
                    .FirstOrDefault();
            }

            private static bool TryGetDeployedShield(ShieldDeployedStatus status, out Equipment shield)
            {
                shield = null;

                TacticalItem sourceItem = SourceEquipmentField?.GetValue(status) as TacticalItem;
                if (!(sourceItem is Equipment equipment))
                {
                    return false;
                }

                shield = equipment;
                return true;
            }

            private static void RemoveSelectedStatModifiersWithoutUpdatingModel(Equipment equipment)
            {
                TacticalActor tacticalActor = equipment?.TacticalActor;
                if (tacticalActor == null)
                {
                    return;
                }

                foreach (EquipmentItemTagStatModification equipmentItemTagStatModification in tacticalActor.ItemTagModifications.Where(
                    m => m.ItemTag == equipment.ItemTypeTag || m.ItemTag == equipment.ItemClassTag))
                {
                    tacticalActor.Status.RemoveStatModification(equipmentItemTagStatModification.GetStatModification(null));
                }
            }

            [HarmonyPatch(typeof(ShieldDeployedStatus), nameof(ShieldDeployedStatus.OnApply))]
            private static class ShieldDeployedStatus_OnApply_Patch
            {
                public static void Postfix(ShieldDeployedStatus __instance)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }

                    try
                    {
                        TacticalActor tacticalActor = __instance?.TacticalActor;
                        if (tacticalActor == null)
                        {
                            return;
                        }

                        if (tacticalActor.GetAbilityWithDef<PassiveModifierAbility>(_shieldedRiposte) == null)
                        {
                            return;
                        }

                        if (!TryGetDeployedShield(__instance, out Equipment deployedShield))
                        {
                            return;
                        }

                        Weapon bestWeapon = GetBestRiposteWeapon(tacticalActor);
                        if (bestWeapon == null)
                        {
                            return;
                        }

                        if (tacticalActor.Equipments.SelectedWeapon == bestWeapon)
                        {
                            return;
                        }

                        TFTVLogger.Always($"Getting ready for shield riposte {tacticalActor.name} was holding " +
                            $"{tacticalActor.Equipments?.SelectedWeapon?.DisplayName}, switching to {bestWeapon.DisplayName}");

                        _shieldRiposteSwitchActor = tacticalActor;
                        _shieldRiposteSwitchShield = deployedShield;
                        try
                        {
                            tacticalActor.Equipments.SetSelectedEquipment(bestWeapon);
                        }
                        finally
                        {
                            _shieldRiposteSwitchActor = null;
                            _shieldRiposteSwitchShield = null;
                        }
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        // Do not rethrow from a postfix. The shield has already been applied by
                        // the original OnApply, so throwing here can destabilize status setup.
                    }
                }
            }

            /// <summary>
            /// After a load the game restores a deployed shield's look from the status alone (ForceVisualState plays the
            /// IdleShield pose); the shield normally sits in the hand because it is the selected item. With the riposte
            /// drill the gun is selected instead, so the loaded shield was put away on the back and the hand left empty
            /// (user, 2026-12-19). Put it back in its draw-out slot, the way the live switch leaves it.
            /// </summary>
            [HarmonyPatch(typeof(ShieldDeployedStatus), "ForceVisualState")]
            private static class ShieldDeployedStatus_ForceVisualState_Patch
            {
                public static void Postfix(ShieldDeployedStatus __instance)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }

                    try
                    {
                        TacticalActor tacticalActor = __instance?.TacticalActor;

                        if (tacticalActor == null || tacticalActor.GetAbilityWithDef<PassiveModifierAbility>(_shieldedRiposte) == null
                            || !TryGetDeployedShield(__instance, out Equipment shield) || tacticalActor.Equipments?.SelectedEquipment == shield)
                        {
                            return;
                        }

                        AddonSlot drawOutSlot = shield.FindSuitableAddonSlotsForMeAt(shield.GetRootAddon());

                        if (drawOutSlot == null)
                        {
                            TFTVLogger.Always($"[ShieldedRiposte] {tacticalActor.name}: no hand slot found for the loaded deployed shield");
                            return;
                        }

                        bool moved = shield.ParentSlot != drawOutSlot;

                        if (moved)
                        {
                            shield.ForceReattachMeTo(drawOutSlot);
                        }

                        TFTVLogger.Always($"[ShieldedRiposte] {tacticalActor.name}: loaded with its shield deployed and " +
                            $"{tacticalActor.Equipments?.SelectedEquipment?.DisplayName} in hand; " + (moved ? "shield put back in its hand slot" : "shield already in its hand slot"));
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

            [HarmonyPatch(typeof(ShieldDeployedStatus), nameof(ShieldDeployedStatus.OnUnapply))]
            private static class ShieldDeployedStatus_OnUnapply_Patch
            {
                public static void Postfix(ShieldDeployedStatus __instance)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return;
                    }

                    if (__instance?.TacticalActor == null)
                    {
                        return;
                    }

                    if (!TryGetDeployedShield(__instance, out Equipment equipment))
                    {
                        return;
                    }

                    if (__instance.TacticalActor.Equipments?.SelectedEquipment == equipment)
                    {
                        AddonSlot drawOutSlot = equipment.FindSuitableAddonSlotsForMeAt(equipment.GetRootAddon());
                        if (drawOutSlot != null && equipment.ParentSlot != drawOutSlot)
                        {
                            equipment.ForceReattachMeTo(drawOutSlot);
                        }
                        equipment.UpdateModelVisibility();
                        return;
                    }

                    AddonSlot holsterSlot = equipment.HolsterSlot;
                    if (holsterSlot == null || equipment.ParentSlot == holsterSlot)
                    {
                        return;
                    }

                    equipment.ForceReattachMeTo(holsterSlot);
                    equipment.UpdateModelVisibility();
                }
            }

          /*  [HarmonyPatch(typeof(PathProcessorUtils), nameof(PathProcessorUtils.UsesTurnAnimations))]
            private static class PathProcessorUtils_UsesTurnAnimations_Patch
            {
                public static bool Prefix(TacticalActor actor, ref bool __result)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return true;
                    }

                    if (actor == null)
                    {
                        return true;
                    }

                    if (!actor.ExecutingAbilities.Any(ability => ability is DeployShieldAbility))
                    {
                        return true;
                    }

                    __result = false;
                    return false;
                }
            }*/

            [HarmonyPatch(typeof(EquipmentComponent), nameof(EquipmentComponent.SetSelectedEquipment))]
            public static class EquipmentComponent_SetSelectedEquipment_Patch
            {
                public static bool Prefix(EquipmentComponent __instance, Equipment equipment)
                {
                    if (!TFTVNewGameOptions.IsReworkEnabled())
                    {
                        return true;
                    }

                    TacticalActor actor = __instance.TacticalActor;
                    Equipment previousEquipment = __instance.SelectedEquipment;

                    // Only intercept the exact post-OnApply switch from the deployed shield to the riposte weapon.
                    // All other equipment changes use the vanilla method.
                    if (!IsShieldRiposteSwitch(actor, previousEquipment))
                    {
                        return true;
                    }

                    // Set SelectedEquipment via the property because its setter is not public.
                    AccessTools.Property(typeof(EquipmentComponent), "SelectedEquipment")
                        ?.SetValue(__instance, equipment, null);

                    if (previousEquipment != null)
                    {
                        var handlerMethod = AccessTools.Method(typeof(EquipmentComponent), "SelectedEquipmentIsDisabled");
                        var handler = (DamageReceiverImplementation.DamageReceiverStatusChanged)
                            Delegate.CreateDelegate(typeof(DamageReceiverImplementation.DamageReceiverStatusChanged), __instance, handlerMethod);

                        previousEquipment.DamageImplementation.ReachedZeroHealth -= handler;

                        // Do not call SetSelected(false) for the deployed shield here.
                        // SetSelected starts with UpdateModelVisibility(); after SelectedEquipment has already
                        // been changed to the gun, the shield is no longer selected, so that visibility update
                        // treats it as holsterable and can reattach/detach it immediately after OnApply.
                        // That makes the log show ShieldDeployedStatus applied while the shield model/status
                        // is effectively removed. Remove the selected stat modifiers, but leave the deployed
                        // shield model attachment alone.
                        RemoveSelectedStatModifiersWithoutUpdatingModel(previousEquipment);
                    }

                    if (equipment != null)
                    {
                        var handlerMethod = AccessTools.Method(typeof(EquipmentComponent), "SelectedEquipmentIsDisabled");
                        var handler = (DamageReceiverImplementation.DamageReceiverStatusChanged)
                            Delegate.CreateDelegate(typeof(DamageReceiverImplementation.DamageReceiverStatusChanged), __instance, handlerMethod);

                        equipment.DamageImplementation.ReachedZeroHealth += handler;
                        equipment.SetSelected(selected: true);
                    }

                    if (equipment != null && equipment.HolsterSlot != null && equipment.EquipmentDef.HolsterWhenNotSelected)
                    {
                        AccessTools.Method(typeof(EquipmentComponent), "DrawOut")
                            ?.Invoke(__instance, new object[] { new AnimationEvent() });
                    }

                    var evtField = AccessTools.Field(typeof(EquipmentComponent), "EquipmentChangedEvent");
                    var evt = (EquipmentComponent.EquipmentChangedHandler)evtField?.GetValue(__instance);
                    evt?.Invoke(equipment);

                    return false;
                }
            }
        }
        internal class PackLoyalty
        {
            private static readonly Dictionary<TacticalActor, HashSet<DamageMultiplierStatus>> _activeMindWardLinks = new Dictionary<TacticalActor, HashSet<DamageMultiplierStatus>>();
            private static readonly object _packLoyaltyImmunitySource = new object();

            private static DamageMultiplierStatusDef _psychicWardStatusDef;
            private static TacStatusDef _mindControlImmunityStatusDef;

            private static DamageMultiplierStatusDef PsychicWardStatusDef
            {
                get
                {
                    if (_psychicWardStatusDef == null)
                    {
                        _psychicWardStatusDef = DefCache.GetDef<DamageMultiplierStatusDef>("PsychicWard_StatusDef");
                    }

                    return _psychicWardStatusDef;
                }
            }

            private static TacStatusDef MindControlImmunityStatusDef
            {
                get
                {
                    if (_mindControlImmunityStatusDef == null)
                    {
                        _mindControlImmunityStatusDef = DefCache.GetDef<TacStatusDef>("MindControlImmunity_StatusDef");
                    }

                    return _mindControlImmunityStatusDef;
                }
            }

            public static void CheckForPackLoyaltyDrill(TacticalLevelController controller)
            {
                try
                {
                    _activeMindWardLinks.Clear();
                }
                catch (Exception ex)
                {
                    TFTVLogger.Error(ex);
                    throw;
                }
            }

            private static bool TryGetPackLoyaltyParticipants(DamageMultiplierStatus status, out TacticalActor priest, out TacticalActor mutog)
            {
                priest = null;
                mutog = null;

                if (status == null)
                {
                    return false;
                }

                if (PsychicWardStatusDef == null || status.TacStatusDef != PsychicWardStatusDef)
                {
                    return false;
                }

                mutog = status.TacticalActor as TacticalActor;
                if (mutog == null)
                {
                    return false;
                }

                priest = ResolveSourceActor(status.Source);
                return priest != null;
            }

            private static TacticalActor ResolveSourceActor(object source)
            {
                switch (source)
                {
                    case TacticalActor actor:
                        return actor;
                    case TacticalActorBase actorBase:
                        return actorBase as TacticalActor;
                    case TacticalAbility ability:
                        return ability.TacticalActor;
                    default:
                        return null;
                }
            }

            private static bool ShouldApplyPackLoyalty(TacticalActor priest, TacticalActor mutog)
            {
                if (priest == null || mutog == null || MindControlImmunityStatusDef == null)
                {
                    return false;
                }

                if (!mutog.HasGameTag(Shared.SharedGameTags.MutogTag))
                {
                    return false;
                }

                if (priest.GetAbilityWithDef<PassiveModifierAbility>(_packLoyalty) == null)
                {
                    return false;
                }

                if (priest.RelationTo(mutog) != FactionRelation.Friend)
                {
                    return false;
                }

                return true;
            }

            private static void RegisterMindWard(DamageMultiplierStatus status, TacticalActor priest, TacticalActor mutog)
            {
                if (status == null || priest == null || mutog == null)
                {
                    return;
                }

                if (!_activeMindWardLinks.TryGetValue(mutog, out var links))
                {
                    links = new HashSet<DamageMultiplierStatus>();
                    _activeMindWardLinks[mutog] = links;
                }

                int previousCount = links.Count;
                links.Add(status);

                if (previousCount == 0 && links.Count > 0)
                {
                    EnsureImmunity(mutog);
                }
            }

            private static void EnsureImmunity(TacticalActor mutog)
            {
                try
                {
                    if (mutog?.Status == null)
                    {
                        return;
                    }

                    TacStatusDef immunityDef = MindControlImmunityStatusDef;
                    if (immunityDef == null)
                    {
                        return;
                    }

                    if (!HasPackLoyaltyImmunity(mutog))
                    {
                        mutog.Status.ApplyStatus(immunityDef, _packLoyaltyImmunitySource);
                    }
                }
                catch (Exception ex)
                {
                    TFTVLogger.Error(ex);
                }
            }

            private static bool HasPackLoyaltyImmunity(TacticalActor mutog)
            {
                TacStatusDef immunityDef = MindControlImmunityStatusDef;
                if (mutog?.Status == null || immunityDef == null)
                {
                    return false;
                }

                TacStatus status = mutog.Status.GetStatus<TacStatus>(immunityDef);
                return status != null && status.Source == _packLoyaltyImmunitySource;
            }

            private static void UnregisterMindWard(DamageMultiplierStatus status)
            {
                if (status == null)
                {
                    return;
                }

                TacticalActor mutog = status.TacticalActor as TacticalActor;
                if (mutog == null)
                {
                    return;
                }

                if (_activeMindWardLinks.TryGetValue(mutog, out var links))
                {
                    links.Remove(status);
                    if (links.Count == 0)
                    {
                        _activeMindWardLinks.Remove(mutog);
                        RemoveImmunityIfOwned(mutog);
                    }
                }
            }

            private static void RemoveImmunityIfOwned(TacticalActor mutog)
            {
                try
                {
                    TacStatusDef immunityDef = MindControlImmunityStatusDef;
                    if (mutog?.Status == null || immunityDef == null)
                    {
                        return;
                    }

                    TacStatus status = mutog.Status.GetStatus<TacStatus>(immunityDef);
                    if (status != null && status.Source == _packLoyaltyImmunitySource)
                    {
                        mutog.Status.UnapplyStatus(status);
                    }
                }
                catch (Exception ex)
                {
                    TFTVLogger.Error(ex);
                    throw;
                }
            }

            [HarmonyPatch(typeof(DamageMultiplierStatus), nameof(DamageMultiplierStatus.OnApply))]
            public static class DamageMultiplierStatus_OnApply_PackLoyalty_Patch
            {
                public static void Postfix(DamageMultiplierStatus __instance)
                {
                    try
                    {
                        if (!TFTVNewGameOptions.IsReworkEnabled())
                        {
                            return;
                        }


                        if (!TryGetPackLoyaltyParticipants(__instance, out var priest, out var mutog))
                        {
                            return;
                        }

                        if (!ShouldApplyPackLoyalty(priest, mutog))
                        {
                            return;
                        }

                        RegisterMindWard(__instance, priest, mutog);
                    }
                    catch (Exception ex)
                    {
                        TFTVLogger.Error(ex);
                    }
                }
            }

            [HarmonyPatch(typeof(TacStatus), nameof(TacStatus.OnUnapply))]
            public static class DamageMultiplierStatus_OnUnapply_PackLoyalty_Patch
            {
                // Patches the base TacStatus.OnUnapply, so it runs for every status: take TacStatus and filter.
                public static void Postfix(TacStatus __instance)
                {
                    try
                    {
                        if (!TFTVNewGameOptions.IsReworkEnabled())
                        {
                            return;
                        }

                        if (PsychicWardStatusDef == null || !(__instance is DamageMultiplierStatus damageMultiplierStatus)
                            || damageMultiplierStatus.TacStatusDef != PsychicWardStatusDef)
                        {
                            return;
                        }

                        UnregisterMindWard(damageMultiplierStatus);
                    }
                    catch (Exception ex)
                    {
                        TFTVLogger.Error(ex);
                    }
                }
            }
        }

    }

}





































