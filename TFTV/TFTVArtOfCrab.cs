using Base;
using Base.AI;
using Base.Core;
using Base.Defs;
using Base.Entities.Effects;
using Base.Entities.Statuses;
using Base.Levels.Nav.Tiled;
using Base.Utils.Maths;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Common.Entities.Items;
using PhoenixPoint.Tactical;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.DamageKeywords;
using PhoenixPoint.Tactical.Entities.Effects.DamageTypes;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.Mist;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TFTV.Tactical.Entities.Statuses;
using UnityEngine;

namespace TFTV
{
    internal class TFTVArtOfCrab
    {
        private static readonly SharedData Shared = TFTVMain.Shared;
        private static readonly DefCache DefCache = TFTVMain.Main.DefCache;
        private static readonly DefRepository Repo = TFTVMain.Repo;

        private static GameTagDef _explosiveWeaponTag;

        /// <summary>Tagged explosive, or a payload with a blast radius (rockets, grenades).</summary>
        internal static bool IsExplosive(Weapon weapon)
        {
            if (_explosiveWeaponTag == null)
            {
                _explosiveWeaponTag = DefCache.GetDef<GameTagDef>("ExplosiveWeapon_TagDef");
            }

            WeaponDef def = weapon?.WeaponDef;
            return def != null && ((_explosiveWeaponTag != null && def.Tags.Contains(_explosiveWeaponTag)) || TFTVAITargetSelection.BlastRadius(def) > 0f);
        }

        /// <summary>
        /// Puts the best gun for overwatch and return fire in an AI soldier's hand.
        ///
        /// Runs after each ability the soldier finishes outside its own turn (OnAbilityExecuteFinished postfix) and
        /// for every other side's AI soldiers when a side starts its turn (PlayTurnCrt prefix below). Not during the
        /// soldier's own turn: there it landed between the parts of an AI action. A move-and-throw moved with the
        /// grenade in hand, the switch put the machine gun back, the throw took the grenade again, and the turn to the
        /// target waited 3.7 s for a machine-gun animation that never played (playtest 2026-12-11).
        ///
        /// Not while a shield is deployed: the shield is in hand, which is what keeps vanilla return fire from firing.
        /// Putting the gun back after the AI raised its shield let a Juggernaut return fire with the shield up
        /// (playtest 2026-12-11). Firing from behind a shield is the player's Shielded Riposte drill.
        /// </summary>
        public static void GetBestWeaponForOWRF(TacticalActor tacticalActor, bool turnStart = false)
        {
            try
            {
                if (tacticalActor == null || !tacticalActor.IsControlledByAI || !tacticalActor.TacticalActorDef.name.Equals("Soldier_ActorDef") || tacticalActor.IsDead || tacticalActor.IsDisabled || tacticalActor.IsEvacuated
                    || tacticalActor.Equipments == null || tacticalActor.Equipments.GetWeapons() == null)
                {
                    return;
                }

                if (!turnStart && tacticalActor.TacticalFaction != null && tacticalActor.TacticalFaction.IsPlayingTurn)
                {
                    return;
                }

                if (tacticalActor.Status != null && tacticalActor.Status.HasStatus<ShieldDeployedStatus>())
                {
                    return;
                }

                if (tacticalActor.GetAbility<ReturnFireAbility>() == null && tacticalActor.GetAbility<ApplyStatusAbility>("ExtremeFocus_AbilityDef") == null)
                {
                    return;
                }

                List<Weapon> weapons = new List<Weapon>(tacticalActor.Equipments.GetWeapons().Where(
                    w => w.IsUsable && w.HasCharges && w.TacticalItemDef.Tags.Contains(DefCache.GetDef<ItemClassificationTagDef>("GunWeapon_TagDef"))
                    && !w.WeaponDef.Tags.Contains(DefCache.GetDef<GameTagDef>("SpitterWeapon_TagDef"))
                    ));

                // Return fire and overwatch want a gun that fires back, not an explosive: a heavy that had just fired its
                // rocket launcher kept it in hand (the longest effective range), so return fire answered with rockets or
                // not at all (playtest 2026-11-23). Explosives only when there is nothing else.
                List<Weapon> nonExplosive = weapons.Where(w => !IsExplosive(w)).ToList();
                if (nonExplosive.Count > 0)
                {
                    weapons = nonExplosive;
                }

                if (weapons.Count == 0)
                {
                    return;
                }


                Weapon bestWeapon = weapons.OrderByDescending(w => w.WeaponDef.EffectiveRange).ToList().First();

                if (tacticalActor.Equipments.SelectedWeapon == null || tacticalActor.Equipments.SelectedWeapon != bestWeapon)
                {
                    TFTVLogger.Always($"Applying GetBestWeaponForOWRF {tacticalActor.name} was holding {tacticalActor?.Equipments?.SelectedWeapon?.DisplayName}, switching to {bestWeapon.DisplayName}");
                    tacticalActor.Equipments.SetSelectedEquipment(bestWeapon);
                }
                
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>
        /// When a side starts its turn, the AI soldiers of every other side get their overwatch / return fire gun:
        /// their own turn is over, and this is when reactions can happen.
        /// </summary>
        [HarmonyPatch(typeof(TacticalFaction), nameof(TacticalFaction.PlayTurnCrt))]
        internal static class TacticalFaction_PlayTurnCrt_OWRFWeapon_Patch
        {
            private static void Prefix(TacticalFaction __instance)
            {
                try
                {
                    List<TacticalFaction> factions = __instance?.TacticalLevel?.Factions;

                    if (factions == null)
                    {
                        return;
                    }

                    foreach (TacticalFaction faction in factions)
                    {
                        if (faction == null || faction == __instance || faction.TacticalActors == null)
                        {
                            continue;
                        }

                        foreach (TacticalActor actor in faction.TacticalActors.ToList())
                        {
                            GetBestWeaponForOWRF(actor, turnStart: true);
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        public static void GetBestWeaponForQA(TacticalActor tacticalActor)
        {
            try
            {

                if (!tacticalActor.IsControlledByAI || !tacticalActor.TacticalActorDef.name.Equals("Soldier_ActorDef") || tacticalActor.IsDead || tacticalActor.IsDisabled
                    || tacticalActor.IsEvacuated || tacticalActor.Equipments == null || tacticalActor.Equipments.GetWeapons() == null || !tacticalActor.Equipments.GetWeapons().Any(w => w.IsUsable && w.HasCharges))
                {
                    return;
                }

                List<Weapon> weapons = new List<Weapon>(tacticalActor.Equipments.GetWeapons().Where(
                    w => w.IsUsable && w.HasCharges && w.TacticalItemDef.Tags.Contains(DefCache.GetDef<ItemClassificationTagDef>("GunWeapon_TagDef"))
                    && !w.WeaponDef.Tags.Contains(DefCache.GetDef<GameTagDef>("SpitterWeapon_TagDef"))
                    ));

                //  TFTVLogger.Always($"got here for {tacticalActor.name}, weapons count: {weapons.Count}");

                if (weapons.Count == 0)
                {
                    return;
                }

                Weapon bestWeapon = weapons.OrderByDescending(w => w.WeaponDef.EffectiveRange).ToList().First();

                //   TFTVLogger.Always($"best weapon for {tacticalActor.name} is {bestWeapon}. currently selectedWeapon null? {tacticalActor.Equipments.SelectedWeapon==null} currently selected equipment null? {tacticalActor.Equipments.SelectedEquipment==null}");

                if (tacticalActor.Equipments.SelectedWeapon == null || tacticalActor.Equipments.SelectedWeapon != bestWeapon)
                {
                    TFTVLogger.Always($"Applying GetBestWeaponForQA {tacticalActor.name} was holding {tacticalActor?.Equipments?.SelectedWeapon?.DisplayName}, switching to {bestWeapon?.DisplayName}");
                    tacticalActor.Equipments.SetSelectedEquipment(bestWeapon);
                }
                ;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

        }

        public static bool Has1APWeapon(TacCharacterDef tacCharacterDef)
        {
            try
            {
                DelayedEffectStatusDef reinforcementStatusUnder1AP = DefCache.GetDef<DelayedEffectStatusDef>("E_Status [ReinforcementStatusUnder1AP]");
                DelayedEffectStatusDef reinforcementStatus1AP = DefCache.GetDef<DelayedEffectStatusDef>("E_Status [ReinforcementStatus1AP]");
                DelayedEffectStatusDef reinforcementStatusUnder2AP = DefCache.GetDef<DelayedEffectStatusDef>("E_Status [ReinforcementStatusUnder2AP]");


                foreach (ItemDef itemDef in tacCharacterDef.Data.BodypartItems)
                {
                    // TFTVLogger.Always($"{itemDef.name}");

                    if (itemDef.name.Contains("Pincer") || itemDef.name.Contains("Pistol"))
                    {
                        TFTVLogger.Always($"reinforcement {tacCharacterDef.name} has {itemDef.name}, so should get {reinforcementStatus1AP.EffectName}");
                        return true;
                    }
                }

                TFTVLogger.Always($"reinforcement {tacCharacterDef.name} has no 1AP weapon, so applying {reinforcementStatusUnder2AP.EffectName}");
                return false;

            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                throw;
            }
        }





        //makes AI avoid moving to positions without cover if it has ranged weapon and not panicked
        internal class StepOutOfCoverFix
        {

            [HarmonyPatch(typeof(AIActionMoveToPosition), nameof(AIActionMoveToPosition.Execute))]
            public static class AIActionMoveToPosition_Execute_patch
            {
                private static void Prefix(AIActionMoveToPosition __instance, ref AIScoredTarget aiTarget)
                {
                    try
                    {
                        TacticalActor actor = (TacticalActor)aiTarget.Actor;
                        TacAITarget target = (TacAITarget)aiTarget.Target;

                        if (target is TFTVAISquadPlanner.Scouting.ScoutTarget)
                        {
                            return;
                        }

                        //falling back moves to spots no enemy can see on purpose, which Cover() would cancel
                        if (__instance.ActionDef == TFTVAICombatAbilities.PeekAndFallBackAI.FallBackActionDef
                            || TFTVAICombatAbilities.ClassSkillsAI.IsCoverMove(__instance.ActionDef))
                        {
                            TFTVAICombatAbilities.PeekAndFallBackAI.RecordFallBack(actor, target);
                            return;
                        }

                        //so do holding and scouting, and going into the Mist
                        if (TFTVAICombatAbilities.Stances.RecordMove(__instance.ActionDef, actor, target)
                            || TFTVAICombatAbilities.MistSeeking.RecordMove(__instance.ActionDef, actor, target)
                            || TFTVAICombatAbilities.Scavenging.RecordMove(__instance.ActionDef, actor, target)
                            || TFTVAICombatAbilities.NestAndAmbush.RecordMove(__instance.ActionDef, actor, target)
                            || TFTVAICombatAbilities.Rescuees.RecordMove(__instance.ActionDef, actor, target)
                            || TFTVAICombatAbilities.EmptyGunRetreat.RecordMove(__instance.ActionDef, actor, target))
                        {
                            return;
                        }

                        if (actor.NavigationComponent.AgentNavSettings.AgentRadius >= TacticalMap.HalfTileSize || actor.Status != null && actor.Status.HasStatus<PanicStatus>())
                        {
                            return;
                        }

                        List<Weapon> weapons = new List<Weapon>(actor.Equipments.GetWeapons().Where(
                        w => w.IsUsable
                        && w.WeaponDef.Tags.Contains(DefCache.GetDef<GameTagDef>("GunWeapon_TagDef"))
                        && !w.WeaponDef.Tags.Contains(DefCache.GetDef<GameTagDef>("SpitterWeapon_TagDef"))
                        ));

                        if (weapons.Count == 0)
                        {
                            return;
                        }
                        else
                        {
                            weapons = weapons.OrderBy(w => w.ApToUse).ToList();
                        }

                        Weapon weapon = weapons.First();

                        //  TFTVLogger.Always($"lowest AP ranged weapon is {weapon.DisplayName}, with {weapon.ApToUse}");

                        if (actor.CharacterStats.ActionPoints <= weapon.ApToUse)
                        {
                            // Leaving a burning tile beats staying put for cover: the fire burns the unit again at
                            // the start of its next turn (playtest 2026-12-13: a legless Forsaken low on AP was held
                            // in the flames).
                            if (TFTVFireRework.GetGroundFireDamageAt(actor, actor.Pos) > 0f
                                && TFTVFireRework.GetGroundFireDamageAt(actor, target.Pos) <= 0f)
                            {
                                TFTVLogger.Always($"[FireAI] {actor.DisplayName} low on AP leaves a burning tile for {target.Pos} without cover");
                                return;
                            }

                            //    TFTVLogger.Always($"{actor.name} has {actor.CharacterStats.ActionPoints} AP is at POS {actor.Pos}, current target POS {target.Pos}");

                            if (!Cover(actor, target))
                            {
                                //      TFTVLogger.Always($"Position has no cover!");
                                target.Pos = actor.Pos;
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

            /// <summary>
            /// Whether the Execute prefix above would hold a plain move to <paramref name="target"/> in place: a gunner
            /// (not big, not panicked) with no more AP than its cheapest shot, going to a spot an enemy would see it on,
            /// and not stepping out of fire. Used by Advance_Normal's position score so the AI doesn't pick such a spot,
            /// get its move cancelled and decide again (10 such moves in 6 AI turns, 2026-12-16 A/B log).
            /// </summary>
            internal static bool WouldHoldInPlace(TacticalActor actor, TacAITarget target)
            {
                if (actor == null || target == null || actor.CharacterStats == null
                    || actor.NavigationComponent.AgentNavSettings.AgentRadius >= TacticalMap.HalfTileSize
                    || actor.Status != null && actor.Status.HasStatus<PanicStatus>())
                {
                    return false;
                }

                GameTagDef gun = DefCache.GetDef<GameTagDef>("GunWeapon_TagDef");
                GameTagDef spitter = DefCache.GetDef<GameTagDef>("SpitterWeapon_TagDef");
                Weapon cheapest = actor.Equipments.GetWeapons()
                    .Where(w => w.IsUsable && w.WeaponDef.Tags.Contains(gun) && !w.WeaponDef.Tags.Contains(spitter))
                    .OrderBy(w => w.ApToUse)
                    .FirstOrDefault();

                if (cheapest == null || actor.CharacterStats.ActionPoints > cheapest.ApToUse)
                {
                    return false;
                }

                if (TFTVFireRework.GetGroundFireDamageAt(actor, actor.Pos) > 0f && TFTVFireRework.GetGroundFireDamageAt(actor, target.Pos) <= 0f)
                {
                    return false;
                }

                return (target.Pos - actor.Pos).sqrMagnitude > 0.01f && !Cover(actor, target);
            }

            private static bool Cover(TacticalActor tacticalActor, TacAITarget tacAITarget)
            {
                try
                {
                    float adjustedPerception = tacticalActor.GetAdjustedPerceptionValue();
                    float perceptionRange = adjustedPerception * adjustedPerception;

                    Dictionary<TacticalActorBase, Vector3> relevantEnemies = new Dictionary<TacticalActorBase, Vector3>();

                    foreach (TacticalActorBase enemy in tacticalActor.TacticalFaction.AIBlackboard.GetEnemies(tacticalActor.AIActor.GetEnemyMask(ActorType.Combatant)))
                    {

                        if (!((tacAITarget.Pos - enemy.Pos).sqrMagnitude < perceptionRange
                            && TacticalFactionVision.CheckVisibleLineBetweenActors(enemy, enemy.Pos, tacticalActor, checkAllPoints: true, tacAITarget.Pos)))
                        {
                            continue;
                        }

                        Vector3 vector = enemy.Pos - tacAITarget.Pos;
                        if (Utl.Equals(vector.x, 0f) && Utl.Equals(vector.z, 0f))
                        {

                            continue;
                        }

                        relevantEnemies.Add(enemy, vector);
                    }

                    if (relevantEnemies.Count == 0)
                    {

                        return false;
                    }

                    TacticalActorBase closestRelevantEnemy = relevantEnemies
                        .OrderBy(kvp => kvp.Value.sqrMagnitude)
                        .First().Key;

                    Vector3 coverDirection = tacticalActor.TacticalPerception.GetCoverDirection(tacAITarget.Pos, relevantEnemies[closestRelevantEnemy]);

                    CoverInfo coverInfoInDirection = tacticalActor.Map.GetCoverInfoInDirection(tacAITarget.Pos, coverDirection, tacticalActor.TacticalPerception.Height);

                    if (coverInfoInDirection.CoverType >= CoverType.Low)
                    {
                        return true;
                    }
                    else
                    {
                        return false;
                    }

                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

        }
        //temporarily increases burst of 1AP weapons to avoid multiple shots when more than 1 AP is available, reverts once that shot finishes (end of turn as fallback)
        internal class SingleAPWeaponsMultipleShots 
        
        {

            private static Weapon _weaponChanged = null;
            private static int _autoFireShotCountInitial;


            [HarmonyPatch(typeof(TacAIActor), nameof(TacAIActor.EndTurn))]
            public static class TacAIActor_EndTurn_patch
            {
                public static void Postfix(TacAIActor __instance)
                {
                    try
                    {
                        RevertAdjustForMultipleSingleAPAttack();
                        TFTVAICombatAbilities.SpiderDroneLauncherAI.LogTurnDiagnostics(__instance?.TacticalActor);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }
            }

            private static Dictionary<WeaponDef, int> _kludgedWeapons = new Dictionary<WeaponDef, int>();

            private static void AddWeaponToKludgeWeaponsList(WeaponDef weapon, int ogShots)
            {
                try
                {
                    if (!_kludgedWeapons.ContainsKey(weapon))
                    {
                        _kludgedWeapons.Add(weapon, ogShots);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            public static void ClearData()
            {
                try
                {
                    if (_kludgedWeapons != null && _kludgedWeapons.Count > 0)
                    {
                        foreach (WeaponDef weapon in _kludgedWeapons.Keys)
                        {
                            TFTVLogger.Always($"reverted {weapon.name} on new turn start");
                            weapon.APToUsePerc = 25;
                            weapon.DamagePayload.AutoFireShotCount = _kludgedWeapons[weapon];
                        }

                        _kludgedWeapons.Clear();
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }


            }

            private static void CheckAndAdjustForMultipleSingleAPAttack(TacticalActor shooter, TacticalActorBase target, Weapon weapon)
            {
                try
                {
                    //    TFTVLogger.Always($"{shooter.DisplayName} has {shooter.CharacterStats.ActionPoints.Ratio}");

                    if (weapon.WeaponDef.APToUsePerc == 25 && !weapon.WeaponDef.Traits.Contains("rocket_launcher"))
                    {
                        //      TFTVLogger.Always($"target.Health: {target.Health} weapon.GetDamage(): {weapon.GetDamage()}");

                        if (target.Health > weapon.GetDamage() * 3 && shooter.CharacterStats.ActionPoints.Ratio >= 1f && weapon.CommonItemData.CurrentCharges >= 4)
                        {

                            _autoFireShotCountInitial = weapon.WeaponDef.DamagePayload.AutoFireShotCount;
                            AddWeaponToKludgeWeaponsList(weapon.WeaponDef, _autoFireShotCountInitial);
                            weapon.WeaponDef.APToUsePerc = 100;
                            weapon.WeaponDef.DamagePayload.AutoFireShotCount *= 4;
                            _weaponChanged = weapon;


                        }
                        else if (target.Health > weapon.GetDamage() * 2 && shooter.CharacterStats.ActionPoints.Ratio >= 0.75f && weapon.CommonItemData.CurrentCharges >= 3)
                        {
                            _autoFireShotCountInitial = weapon.WeaponDef.DamagePayload.AutoFireShotCount;
                            AddWeaponToKludgeWeaponsList(weapon.WeaponDef, _autoFireShotCountInitial);
                            weapon.WeaponDef.APToUsePerc = 75;
                            weapon.WeaponDef.DamagePayload.AutoFireShotCount *= 3;
                            _weaponChanged = weapon;


                        }
                        else if (target.Health > weapon.GetDamage() && shooter.CharacterStats.ActionPoints.Ratio >= 0.5f && weapon.CommonItemData.CurrentCharges >= 2)
                        {
                            _autoFireShotCountInitial = weapon.WeaponDef.DamagePayload.AutoFireShotCount;
                            AddWeaponToKludgeWeaponsList(weapon.WeaponDef, _autoFireShotCountInitial);
                            weapon.WeaponDef.APToUsePerc = 50;
                            weapon.WeaponDef.DamagePayload.AutoFireShotCount *= 2;
                            _weaponChanged = weapon;

                        }
                    }

                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            // The kludge edits the shared WeaponDef, so every weapon of that type (player's included) sees it while it lasts.
            // AIActionMoveAndAttack applies it (GetAttackTarget) right before firing, so restore it as soon as that shot is done.
            // EndTurn / new faction turn remain as fallbacks, e.g. if the shot never executes.
            public static void RevertAfterKludgedShot(TacticalAbility ability)
            {
                try
                {
                    if (_weaponChanged != null && ability is ShootAbility shootAbility && shootAbility.Weapon == _weaponChanged)
                    {
                        RevertAdjustForMultipleSingleAPAttack();
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            public static void RevertAdjustForMultipleSingleAPAttack()
            {
                try
                {
                    if (_weaponChanged != null && _weaponChanged.WeaponDef != null)
                    {
                        _weaponChanged.WeaponDef.APToUsePerc = 25;
                        _weaponChanged.WeaponDef.DamagePayload.AutoFireShotCount = _autoFireShotCountInitial;
                        if (_kludgedWeapons.ContainsKey(_weaponChanged.WeaponDef))
                        {
                            _kludgedWeapons.Remove(_weaponChanged.WeaponDef);
                        }
                        //   TFTVLogger.Always($"reverted {_weaponChanged.DisplayName} normally");
                        _weaponChanged = null;

                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }




            [HarmonyPatch(typeof(AIActionMoveAndAttack), "GetAttackTarget")] //VERIFIED
            public static class AIActionMoveAndAttack_GetAttackTarget_patch
            {
                public static bool Prefix(AIActionMoveAndAttack __instance, TacticalAbility ability, TacAITarget aiTarget, ref TacticalAbilityTarget __result)
                {
                    try
                    {
                        // Check if ability is enabled.
                        if (!ability.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsAndEquipmentNotSelected))
                        {
                            __result = null;
                            return false;
                        }

                        // The spider drone launcher aims at open ground short of the enemy rather than at
                        // the enemy itself; null for everything else, and when no drop point works out.
                        TacticalAbilityTarget launchTarget = TFTVAICombatAbilities.SpiderDroneLauncherAI.TryGetLaunchTarget(__instance, ability, aiTarget);

                        if (launchTarget != null)
                        {
                            __result = launchTarget;
                            return false;
                        }

                        // If the ability is a ShootAbility, perform the necessary null checks and adjustments.
                        if (ability is ShootAbility shootAbility)
                        {
                            // If the tactical ability target is already set, just return that.
                            if (aiTarget.TacticalAbilityTarget != null)
                            {
                                __result = aiTarget.TacticalAbilityTarget;
                                return false;
                            }

                            // Perform null checks and log errors as in the original method.
                            if (shootAbility.TacticalActor == null)
                            {
                                Debug.LogError("ShootAbility " + shootAbility.ShootAbilityDef.name + " is missing TacticalActor");
                                __result = null;
                                return false;
                            }

                            if (shootAbility.TacticalActor.TacticalFaction == null)
                            {
                                Debug.LogError("TacticalActor " + shootAbility.TacticalActor.name + " is missing TacticalFaction");
                                __result = null;
                                return false;
                            }

                            if (shootAbility.Weapon == null)
                            {
                                Debug.LogError("ShootAbility " + shootAbility.ShootAbilityDef.name + " is missing Weapon");
                                __result = null;
                                return false;
                            }

                            // Additional null check for the Vision component.
                            if (shootAbility.TacticalActor.TacticalFaction.Vision == null)
                            {
                                Debug.LogError("TacticalFaction Vision is null for " + shootAbility.TacticalActor.TacticalFaction.TacticalFactionDef.name);
                                __result = null;
                                return false;
                            }

                            bool visionRevealsTarget = false;

                            if (aiTarget.Actor != null && shootAbility.TacticalActor.TacticalFaction.Vision.IsRevealed(aiTarget.Actor))
                            {
                                visionRevealsTarget = true;
                            }

                            bool isDirectLineDamage = shootAbility.Weapon.GetDamagePayload().DamageDeliveryType == DamageDeliveryType.DirectLine;

                            // Generate a shoot target.
                            TacticalAbilityTarget shootTarget = AIUtil.GetShootTarget(shootAbility.Weapon, new TacticalAbilityTarget(aiTarget.Actor));

                            // If no actor, or if vision reveals the target, or if weapon is not direct line,
                            // perform our adjustments (if applicable) and return the generated shoot target.
                            if (aiTarget.Actor == null || visionRevealsTarget || !isDirectLineDamage)
                            {
                                if (aiTarget.Actor != null)
                                {
                                    CheckAndAdjustForMultipleSingleAPAttack(shootAbility.TacticalActor, aiTarget.Actor, shootAbility.Weapon);
                                }
                                __result = shootTarget;
                                return false;
                            }

                            // Otherwise, adjust the target’s position.
                            Vector3 offset = 1.25f * Vector3.up;
                            shootTarget.PositionToApply = aiTarget.Actor.Pos + offset;
                            // Also adjust weapon properties as needed.
                            CheckAndAdjustForMultipleSingleAPAttack(shootAbility.TacticalActor, aiTarget.Actor, shootAbility.Weapon);
                            __result = shootTarget;
                            return false;
                        }

                        // If the ability is a BashAbility, return the first matching target.
                        if (ability is BashAbility bashAbility)
                        {
                            if (aiTarget.Actor != null)
                            {
                                __result = bashAbility.GetTargets().FirstOrDefault(x => x.Actor == aiTarget.Actor);
                            }
                            else
                            {
                                __result = null;
                            }

                            return false;
                        }

                        // For any other ability type, return null.
                        __result = null;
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
        //Culls dash evaluation so that it is only considered when character has at least 3 AP
        internal class DashFix
        {
            [HarmonyPatch(typeof(AIHasEnemiesInRangeConsideration), nameof(AIHasEnemiesInRangeConsideration.Evaluate))]
            public static class AIHasEnemiesInRangeConsideration_Evaluate_patch
            {
                public static void Postfix(AIHasEnemiesInRangeConsideration __instance, IAIActor actor, IAITarget target, object context, ref float __result)
                {
                    try
                    {
                        if (__instance.Def.name.Equals("Dash_RangeClearanceConsiderationDef"))
                        {
                            TacticalActor tacticalActor = (TacticalActor)actor;

                            //  TFTVLogger.Always($"{tacticalActor.name} so far has {__result} in Dash_RangeClearanceConsiderationDef");

                            if (tacticalActor.CharacterStats.ActionPoints < tacticalActor.CharacterStats.ActionPoints.Max * 0.75f)
                            {
                                //  TFTVLogger.Always($"{tacticalActor.name} has {tacticalActor.CharacterStats.ActionPoints} AP, less than max {tacticalActor.CharacterStats.ActionPoints.Max * 0.75f}, so failing eval for dash");
                                __result = 1;
                            }





                        }

                        // return true;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }

            }
        }
        //takes the share of shots a Jamming Field makes fail off the score of the spots inside it
        internal class JammingFieldReduceShootScore
        {

            [HarmonyPatch(typeof(AIAttackPositionConsideration), "EvaluateWithShootAbility")] //VERIFIED
            internal static class AIAttackPositionConsideration_EvaluateWithShootAbility_patch
            {
                public static void Postfix(AIAttackPositionConsideration __instance, IAIActor actor, IAITarget target, ref float __result)
                {
                    try
                    {
                        if (__result > 0)
                        {
                            TacAITarget aiTarget = target as TacAITarget;

                            if (aiTarget != null)
                            {
                                __result *= TFTVAIJammingField.GoesOff(actor as TacticalActor, aiTarget.Equipment as Weapon, aiTarget.Pos);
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
        //sets turn order priority for AI actors based on various criteria
        internal class TurnOrder
        {

            public static void SortOutAITurnOrder(List<TacticalActor> tacticalActors)
            {
                try
                {


                    TacticalFactionVision factionVision = tacticalActors[0].TacticalFaction.Vision;
                    // TFTVLogger.Always("test 1");
                    List<TacticalActorBase> enemyBases =
                          new List<TacticalActorBase>(factionVision.GetKnownActors(KnownState.Revealed, PhoenixPoint.Common.Core.FactionRelation.Enemy));

                    List<TacticalActor> enemies = new List<TacticalActor>();

                    int ScoutCounter = 0;


                    if (enemyBases.Count > 0)
                    {
                        foreach (TacticalActorBase tacticalActorBase in enemyBases)
                        {
                            if (tacticalActorBase is TacticalActor)
                            {
                                enemies.Add(tacticalActorBase as TacticalActor);
                                //  TFTVLogger.Always("faction " + factionVision.Faction.Faction.FactionDef.name + " has revealed enemy " + tacticalActorBase.DisplayName);
                            }
                        }
                    }


                    //  TFTVLogger.Always("test 2");
                    foreach (TacticalActor tacticalActor in tacticalActors)
                    {
                        // Overrides persist on TacAIActor until explicitly reset. Recompute the
                        // current turn's priority from scratch rather than retaining last turn's role.
                        tacticalActor.AIActor.ResetTurnOrderPriority();


                       
                        if (enemies.Count > 0)
                        {
                            if (CheckWorms(tacticalActor, enemies))//, tacticalActors)) 
                            {
                                tacticalActor.AIActor.SetTurnOrderPriorityOverride(-950);
                                //  TFTVLogger.Always(tacticalActor.DisplayName + " should act second");
                            }
                        }
                        if (CheckUmbra(tacticalActor))
                        {
                            TFTVLogger.Always("Setting Umbra to act last");
                            tacticalActor.AIActor.SetTurnOrderPriorityOverride(1000);

                        }



                        if (CheckForShred(tacticalActor))
                        {
                            tacticalActor.AIActor.SetTurnOrderPriorityOverride(-900);

                        }

                        if (enemies.Count <= 2 && ScoutCounter < 2)
                        {
                            TFTVLogger.Always("Two or fewer enemies detected. Giving turn priority order to scouts");

                            if (CheckScouts(tacticalActor, tacticalActors))
                            {
                                tacticalActor.AIActor.SetTurnOrderPriorityOverride(-940);
                                ScoutCounter += 1;
                            }
                        }

                        // Instil Frenzy pays most before the allies it reaches have moved, so the caster goes first
                        // whenever the AI would cast it (same rule as the action's gate).
                        if (tacticalActor.GetAbility<InstilFrenzyAbility>() != null)
                        {
                            float frenzyValue = TFTVAICombatAbilities.ClassSkillsAI.FrenzyValue(tacticalActor, true);

                            if (TFTVAICombatAbilities.ClassSkillsAI.FrenzyWorthCasting(tacticalActor, true))
                            {
                                TFTVLogger.Always($"[Frenzy] {tacticalActor.DisplayName} acts first: Instil Frenzy reaches {frenzyValue:0} allies not frenzied yet");
                                tacticalActor.AIActor.SetTurnOrderPriorityOverride(-1000);
                            }
                            else
                            {
                                TFTVLogger.Always($"[Frenzy] {tacticalActor.DisplayName} keeps its place: Instil Frenzy reaches {frenzyValue:0} allies not frenzied yet" +
                                    $" (needs {TFTVAICombatAbilities.ClassSkillsAI.FrenzyMinAllies:0} and a known enemy)");
                            }
                        }

                        if (CheckForFireQuenchers(tacticalActor))
                        {
                            TFTVLogger.Always("Found a fire quenecher and a fire to quench!");

                            tacticalActor.AIActor.SetTurnOrderPriorityOverride(-950);
                        }
                    }
                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            public static bool CheckForFireQuenchers(TacticalActor tacticalActor)
            {
                try
                {
                    DamageMultiplierStatusDef fireQuencherStatus = DefCache.GetDef<DamageMultiplierStatusDef>("FireQuencherStatus");

                    if (tacticalActor.Status.HasStatus(fireQuencherStatus))
                    {

                        float range = tacticalActor.MaxMoveRange;
                        TacticalLevelController controller = tacticalActor.TacticalLevel;
                        List<TacticalVoxelEntity> litVoxelEntities = controller.VoxelMatrix.GetEntities(TacticalVoxelType.Fire).ToList();

                        foreach (TacticalVoxelEntity tacticalVoxelEntity in litVoxelEntities)
                        {
                            foreach (TacticalVoxel voxel in tacticalVoxelEntity.Voxels)
                            {
                                if ((voxel.Position - tacticalActor.Pos).magnitude < range)
                                {

                                    return true;
                                }
                            }
                        }

                        return false;
                    }
                    else
                    {
                        return false;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            public static bool CheckForShred(TacticalActor tacticalActor)
            {
                try
                {
                    // Compared a keyword with a damage type until 2026-12-24, so no shredder ever went first.
                    Weapon shredder = tacticalActor.Equipments.GetWeapons().FirstOrDefault(TFTVAISquadPlanner.IsShreddingGun);

                    if (shredder != null)
                    {
                        TFTVLogger.Always(tacticalActor.DisplayName + " has a shredding weapon " + shredder.DisplayName + " it should move first, to shred some armor");
                        return true;
                    }

                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            public static bool CheckScouts(TacticalActor tacticalActor, List<TacticalActor> friendlies)
            {
                try
                {
                    List<TacticalActor> allFactionActorsOrderedByPerception = new List<TacticalActor>(friendlies.OrderByDescending(a => a.GetAdjustedPerceptionValue()).ToList());

                    foreach (TacticalActor actor in allFactionActorsOrderedByPerception)
                    {
                        if (actor.Equipments.SelectedWeapon != null)
                        {
                            if ((!actor.Equipments.SelectedWeapon.IsUsable || actor.Equipments.SelectedWeapon.WeaponDef.APToUsePerc < 75) && actor == tacticalActor)
                            {
                                TFTVLogger.Always(actor.DisplayName + " has perception of " + actor.GetAdjustedPerceptionValue() + " and no 3AP weapon, so would make for a good scout");
                                return true;

                            }
                        }
                        else
                        {
                            foreach (Weapon weapon in actor.Equipments.GetWeapons())
                            {
                                //  TFTVLogger.Always("the weapon is " + weapon.DisplayName);

                                if (actor == tacticalActor && weapon.WeaponDef.APToUsePerc < 75)
                                {
                                    TFTVLogger.Always(actor.DisplayName + " has perception of " + actor.GetAdjustedPerceptionValue() + " and no 3AP weapon, so would make for a good scout");
                                    return true;
                                }
                            }

                        }
                    }
                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            public static bool CheckUmbra(TacticalActor tacticalActor)
            {
                try
                {
                    if (tacticalActor.name.Contains("Oilcrab") || tacticalActor.name.Contains("Oilfish"))
                    {
                        return true;

                    }
                    return false;
                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            private static readonly string[] ExplodingClassTags = { "Acidworm_ClassTagDef", "Poisonworm_ClassTagDef", "Fireworm_ClassTagDef", "SpiderDrone_ClassTagDef" };

            /// <summary>A worm or a spider drone: it runs up to somebody and blows up.</summary>
            internal static bool Explodes(TacticalActor actor)
            {
                return actor != null && ExplodingClassTags.Any(name => actor.HasGameTag(DefCache.GetDef<GameTagDef>(name)));
            }

            /// <summary>
            /// They take armour off (a drone's blast shreds 10, an acidworm leaves acid) and are best spent before their side
            /// closes in, so they act before the others (user, 2026-12-25; drones came after everyone's shots, fireworms too).
            /// </summary>
            public static bool CheckWorms(TacticalActor actor, List<TacticalActor> enemies)//, List<TacticalActor> friendlies)
            {
                try
                {
                    float range = actor.MaxMoveRange + 2.5f;

                    if (Explodes(actor))
                    {
                        foreach (TacticalActor enemy in enemies)
                        {
                            if (CheckDistance(actor, enemy, range))
                            {
                                TFTVLogger.Always(enemy.DisplayName + " is within range of " + actor.DisplayName);

                            
                                return true;
                            }
                        }
                        return false;
                    }
                    else
                    {
                        return false;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }

            public static bool CheckDistance(TacticalActor actor, TacticalActor target, float range)
            {
                try
                {
                    if ((target.Pos - actor.Pos).magnitude < range)
                    {
                        return true;
                    }
                    else
                    {
                        return false;
                    }
                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }


            public static bool CheckForMeleeTargets(TacticalActor actor, List<TacticalActor> enemies)
            {
                try
                {
                    GameTagDef meleeTag = DefCache.GetDef<GameTagDef>("MeleeWeapon_TagDef");
                    Weapon meleeWeapon = null;
                    //  TacticalFactionVision factionVision = actor.TacticalFaction.Vision;

                    foreach (Weapon weapon in actor.Equipments.GetWeapons())
                    {
                        //  TFTVLogger.Always("the weapon is " + weapon.DisplayName);

                        if (weapon.WeaponDef.Tags.Contains(meleeTag))
                        {
                            meleeWeapon = weapon;
                        }
                    }

                    if (meleeWeapon != null)
                    {
                        TFTVLogger.Always("The melee weapon is " + meleeWeapon.DisplayName);
                        float range = actor.GetMaxMoveAndActRange(meleeWeapon);
                        TFTVLogger.Always("The actor " + actor.DisplayName + " has a melee weapon " + meleeWeapon.DisplayName + " and has maximum move and act range of " + range);

                        foreach (TacticalActor enemy in enemies)
                        {
                            if (CheckDistance(actor, enemy, range))
                            {
                                TFTVLogger.Always(enemy.DisplayName + " is within range of " + actor.DisplayName);
                                return true;
                            }

                        }
                        return false;
                    }
                    else
                    {
                        return false;
                    }
                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    throw;
                }
            }






        }
        //forces Scylla to use cannons after using head attack
        internal class ScyllaBlasterAttack
        {



            [HarmonyPatch(typeof(AISlowTargetsInConeConsideration), nameof(AISlowTargetsInConeConsideration.Evaluate))]
            public static class AISlowTargetsInConeConsideration_GetMovementDataInRange_patch
            {
                // Resolved once: the AI runs this for every candidate position.
                private static readonly MethodInfo method = typeof(AISlowTargetsInConeConsideration).GetMethod("GetEnemiesInCone", BindingFlags.NonPublic | BindingFlags.Instance);

                private static bool Prefix(AISlowTargetsInConeConsideration __instance, ref float __result, IAIActor actor, IAITarget target)
                {
                    try
                    {

                        TacticalActor tacticalActor = (TacticalActor)actor;
                        TacAITarget tacAITarget = (TacAITarget)target;
                        List<TacticalActorBase> list = tacticalActor.TacticalFaction.AIBlackboard.GetEnemies(tacticalActor.AIActor.GetEnemyMask(__instance.Def.EnemyMask)).ToList();
                        if (list.Count == 0)
                        {
                            __result = 0f;
                            return false;
                        }

                        float num = 0f;
                        foreach (Vector3 allGridDirection in TacticalMap.AllGridDirections)
                        {
                            Vector3 zero = Vector3.zero;
                            float num2 = 0f;

                            Vector3 actorPos = tacAITarget.Pos;
                            Vector3 actorDir = tacAITarget.Pos;

                            IEnumerable<TacticalActorBase> enemies = list;

                            // Invoke the method on the instance
                            IEnumerable<TacticalActorBase> enemiesInCone = (IEnumerable<TacticalActorBase>)method.Invoke(__instance, new object[] { actorPos, actorDir, enemies });

                            List<TacticalActorBase> toRemoveBecauseCompletelyBlocked = new List<TacticalActorBase>();

                            foreach (TacticalActorBase tacticalActorBase in list)
                            {
                                if (tacticalActorBase is TacticalActor tacticalActor1)
                                {
                                    if (!TacticalFactionVision.CheckVisibleLineBetweenActorsInTheory(tacticalActor, actorPos, DefCache.GetDef<ComponentSetDef>("Queen_ComponentSetDef"), tacticalActor1.Pos))
                                    {
                                        //  TFTVLogger.Always($"can't see {tacticalActor1.DisplayName} from {actorPos}");
                                        toRemoveBecauseCompletelyBlocked.Add(tacticalActorBase);
                                    }
                                }
                            }

                            List<TacticalActorBase> culledList = new List<TacticalActorBase>(enemiesInCone);

                            culledList.RemoveRange(toRemoveBecauseCompletelyBlocked);


                            foreach (TacticalActorBase item in culledList)
                            {
                                // TFTVLogger.Always($"{item.name}");

                             
                                zero += (item.Pos - tacAITarget.Pos).normalized;
                                num2 += 1;
                            }

                            if (num < num2)
                            {
                                num = num2;
                                tacAITarget.Direction = zero.normalized;
                                tacAITarget.AngleInRadians = __instance.Def.FieldOfView / 2f * ((float)Math.PI / 180f);
                                tacAITarget.TacticalAbilityTarget = new TacticalAbilityTarget(tacAITarget.Pos + tacAITarget.Direction * 30f);
                            }
                        }

                        __result = Mathf.Min(num / (float)__instance.Def.NumberOfTartgetsToConsider, 1f);
                        // TFTVLogger.Always($"result is {__result}");
                        return false;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }

            }

            public static void ForceScyllaToUseCannonsAfterUsingHeadAttack(TacticalAbility ability, TacticalActor actor, object parameter)
            {
                try
                {
                    //    TacticalAbilityTarget target = parameter as TacticalAbilityTarget;
                    //  TFTVLogger.Always($"ability {ability.TacticalAbilityDef.name} executed by {__instance.DisplayName} and the TacticalAbilityTarget position to apply is {target.PositionToApply} ");

                    ShootAbilityDef scyllaSpit = DefCache.GetDef<ShootAbilityDef>("GooSpit_ShootAbilityDef");
                    ShootAbilityDef scyllaScream = DefCache.GetDef<ShootAbilityDef>("SonicBlast_ShootAbilityDef");

                    //   TFTVLogger.Always($"ability {ability.TacticalAbilityDef.name} executed by {__instance.DisplayName}");
                    if (ability.TacticalAbilityDef == scyllaSpit || ability.TacticalAbilityDef == scyllaScream)
                    {
                        StartPreparingShootAbilityDef scyllaStartPreparing = DefCache.GetDef<StartPreparingShootAbilityDef>("Queen_StartPreparing_AbilityDef");
                        //    TFTVLogger.Always("");
                        StartPreparingShootAbility startPreparingShootAbility = actor.GetAbilityWithDef<StartPreparingShootAbility>(scyllaStartPreparing);

                        // Not when a friendly (other than a small critter) stands in the guns' cone.
                        if (startPreparingShootAbility != null
                            && TFTVAICombatAbilities.ScyllaGunsAI.ClearToFire(actor, startPreparingShootAbility, parameter))
                        {
                            startPreparingShootAbility.Activate(parameter);
                        }
                    }


                }

                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
        //allows Scylla, Cyclops and Chiron to move more freely by adding navAreas from other large critters
        internal class SquashCrittersForScylllaCyclopsChiron
        {
            [HarmonyPatch(typeof(CaterpillarMoveAbility), nameof(CaterpillarMoveAbility.AbilityAdded))]
            internal static class TFTV_CaterpillarMoveAbility_AbilityAdded_ScyllaCaterpillar_patch
            {

                public static void Postfix(CaterpillarMoveAbility __instance)
                {
                    try
                    {
                        if (__instance.TacticalActor.ActorDef.name.Equals("Queen_ActorDef"))
                        {

                            TacticalNavigationComponent component = __instance.TacticalActor.GetComponent<TacticalNavigationComponent>();
                            string[] dilloNavAreas = new string[] { "WalkableArmadilloWorms" };
                            string[] extraNavAreas = new string[] { "WalkableBigMonster" };


                            __instance.TacticalActor.TacticalNav.RemoveNavAreas(dilloNavAreas);
                            __instance.TacticalActor.TacticalNav.AddNavAreas(extraNavAreas);
                            //  TFTVLogger.Always($"{__instance.TacticalActor.DisplayName} has {component.NavAreas.GetAreaCount()} navigation areas, " +
                            //       $"navcomp agent is {component.AgentTypeName}");

                        }
                        else if (__instance.TacticalActor.ActorDef.name.Equals("MediumGuardian_ActorDef"))
                        {
                            //add Scylla navAreas to Cyclops so that it is less constrained by scenery
                            TacticalNavigationComponent component = __instance.TacticalActor.GetComponent<TacticalNavigationComponent>();
                            string[] extraNavAreas = new string[] { "WalkableBigMonster" };
                            __instance.TacticalActor.TacticalNav.AddNavAreas(extraNavAreas);

                            // TFTVLogger.Always($"{__instance.TacticalActor.DisplayName} has {component.NavAreas.GetAreaCount()} navigation areas, " +
                            //     $"navcomp agent is {component.AgentTypeName}");


                            //Refresh cache> Codemite trick
                            component.CurrentPath = component.CreatePathRequest();

                        }
                        else if (__instance.TacticalActor.ActorDef.name.Equals("Chiron_ActorDef"))
                        {

                            TacticalNavigationComponent component = __instance.TacticalActor.GetComponent<TacticalNavigationComponent>();

                          
                            component.CurrentPath = component.CreatePathRequest();
                        }


                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);

                    }
                }
            }

            [HarmonyPatch(typeof(CaterpillarMoveAbility), nameof(CaterpillarMoveAbility.Activate))]
            internal static class TFTV_CaterpillarMoveAbility_Activate_ScyllaCaterpillar_patch
            {

                public static void Postfix(CaterpillarMoveAbility __instance)
                {
                    try
                    {
                        if (__instance.TacticalActor.ActorDef.name.Equals("Queen_ActorDef")
                            || __instance.TacticalActor.ActorDef.name.Equals("MediumGuardian_ActorDef")
                            || __instance.TacticalActor.ActorDef.name.Equals("Chiron_ActorDef"))
                        {
                            EffectTarget effectTarget = new EffectTarget() { Object = __instance.TacticalActor.gameObject };

                            TacStatusEffectDef scyllaImmunity = DefCache.GetDef<TacStatusEffectDef>("E_MakeImmuneToBlastDamageEffect [ScyllaSquisher]");
                            Effect.Apply(Repo, scyllaImmunity, effectTarget, __instance.TacticalActor);
                        }

                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);

                    }
                }
            }

            [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.OnFinishedMovingActor))]
            public static class TacticalActor_OnFinishedMovingActor_Scylla_Experiment_patch
            {
                public static void Postfix(TacticalActor __instance)
                {
                    try
                    {
                        //   CaterpillarMoveAbilityDef caterpillarAbility = DefCache.GetDef<CaterpillarMoveAbilityDef>("CaterpillarMoveAbilityDef");

                        //  if (ability.TacticalAbilityDef == caterpillarAbility)
                        //  {

                        if (__instance.ActorDef.name.Equals("Queen_ActorDef")
                          || __instance.ActorDef.name.Equals("MediumGuardian_ActorDef")
                          || __instance.ActorDef.name.Equals("Chiron_ActorDef"))
                        {
                            DamageMultiplierStatusDef scyllaImmunity = DefCache.GetDef<DamageMultiplierStatusDef>("E_BlastImmunityStatus [ScyllaSquisher]");

                            //   TFTVLogger.Always($"{__instance.DisplayName} moved");

                            if (__instance.HasStatus(scyllaImmunity))
                            {
                                TFTVLogger.Always($"{__instance.DisplayName} has {scyllaImmunity.name}");
                                Status status = __instance.Status.GetStatusByName(scyllaImmunity.EffectName);
                                __instance.Status.Statuses.Remove(status);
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
        //prevents facehugger explosion from killing the host and prevents Scylla caterpillar explosion from damaging Scylla
        internal class PreventDamageFromSomeExplosions
        {
            [HarmonyPatch(typeof(DieAbility), "SpawnDeathEffect")] //VERIFIED
            internal static class TFTV_DieAbility_SpawnDeathEffect_patch
            {

                public static bool Prefix(DieAbility __instance)
                {
                    try
                    {
                        //  TFTVLogger.Always($"running SpawnDeathEffect for {__instance.TacticalAbilityDef.name}.");
                        TacticalAbility tacticalAbility = TacUtil.GetSourceOfType<TacticalAbility>(__instance.TacticalActorBase.LastDamageSource);

                        if (tacticalAbility != null)
                        {

                            // TFTVLogger.Always($"tactical ability def is {tacticalAbility.TacticalAbilityDef.name}");
                            if (tacticalAbility.TacticalAbilityDef is RemoveFacehuggerAbilityDef)
                            {
                                return false;

                            }
                        }

                        return true;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }
            }

            [HarmonyPatch(typeof(ApplyDamageEffectAbility), "GetCharactersToIgnore")] //VERIFIED
            public static class ApplyDamageEffectAbility_Activate_Scylla_Caterpillar_patch
            {
                public static void Postfix(ApplyDamageEffectAbility __instance, ref IEnumerable<TacticalActorBase> __result)
                {
                    try
                    {
                        //  TFTVLogger.Always($"applying damage effect ability {__instance.AbilityDef.name}");
                        RagdollDieAbilityDef mindFraggerExplosion = DefCache.GetDef<RagdollDieAbilityDef>("BC_SwarmerAcidExplosion_Die_AbilityDef");

                        TacticalLevelController controller = GameUtl.CurrentLevel().GetComponent<TacticalLevelController>();

                        GameTagDef damagedByCaterpillar = DefCache.GetDef<GameTagDef>("DamageByCaterpillarTracks_TagDef");
                        if (__instance.TacticalActor.HasGameTag(damagedByCaterpillar) && __instance.TacticalActor.TacticalFaction != controller.CurrentFaction)
                        {
                            CaterpillarMoveAbilityDef scyllaSquisher = DefCache.GetDef<CaterpillarMoveAbilityDef>("ScyllaSquisher");

                            List<TacticalActorBase> additionalCharactersToIgnore = new List<TacticalActorBase>(__result);

                            additionalCharactersToIgnore.AddRange(

                                from t in __instance.TacticalActorBase.Map.GetActors<TacticalActor>()
                                where t.GetAbilityWithDef<CaterpillarMoveAbility>(scyllaSquisher) != null
                                select t

                            );

                            __result = additionalCharactersToIgnore;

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
     
        internal class TargetCulling
        {
            /// <summary>
            /// Defs used by the target-culling helpers below.
            ///
            /// These helpers hang off AI consideration evaluation and off TacticalAbility.GetTargetActors,
            /// i.e. they run per actor x per candidate position x per enemy during an AI turn, and once
            /// per candidate target whenever targeting is recomputed. Resolving the defs by name on every
            /// call (which is what they used to do - eleven lookups per target in IsValidTarget alone)
            /// is pure overhead: these are all fixed defs that exist for the whole session.
            ///
            /// They are resolved on first use rather than in a static initialiser so that def injection
            /// has definitely finished by the time we look them up.
            /// </summary>
            internal static class CachedDefs
            {
                private static bool _resolved;

                internal static AIClosestEnemyConsiderationDef UmbraClosestPathToEnemy;
                internal static AIClosestEnemyConsiderationDef QueenClosestEnemy;
                internal static AIClosestEnemyConsiderationDef ChironClosestEnemy;
                internal static AIClosestEnemyConsiderationDef AcheronClosestLineToEnemy;

                internal static ClassTagDef QueenTag;
                internal static ClassTagDef AcheronTag;
                internal static ClassTagDef ChironTag;
                internal static ClassTagDef CyclopsTag;

                internal static GameTagDef CaterpillarDamageTag;

                internal static DamageKeywordDef ParalysingKeyword;
                internal static DamageKeywordDef ViralKeyword;

                internal static void Ensure()
                {
                    if (_resolved)
                    {
                        return;
                    }

                    UmbraClosestPathToEnemy = DefCache.GetDef<AIClosestEnemyConsiderationDef>("Umbra_ClosestPathToEnemy_AIConsiderationDef");
                    QueenClosestEnemy = DefCache.GetDef<AIClosestEnemyConsiderationDef>("Queen_ClosestEnemy_AIConsiderationDef");
                    ChironClosestEnemy = DefCache.GetDef<AIClosestEnemyConsiderationDef>("Chiron_ClosestEnemy_AIConsiderationDef");
                    AcheronClosestLineToEnemy = DefCache.GetDef<AIClosestEnemyConsiderationDef>("Acheron_ClosestLineToEnemy_AIConsiderationDef");

                    // Note: IsValidTarget also used to resolve Swarmer/Crabman/Siren/Fishman/Human/
                    // MeleeWeapon defs on every call without ever reading them; those are dropped.
                    QueenTag = DefCache.GetDef<ClassTagDef>("Queen_ClassTagDef");
                    AcheronTag = DefCache.GetDef<ClassTagDef>("Acheron_ClassTagDef");
                    ChironTag = DefCache.GetDef<ClassTagDef>("Chiron_ClassTagDef");
                    CyclopsTag = DefCache.GetDef<ClassTagDef>("MediumGuardian_ClassTagDef");

                    CaterpillarDamageTag = DefCache.GetDef<GameTagDef>("DamageByCaterpillarTracks_TagDef");

                    SharedDamageKeywordsDataDef sharedKeywords = GameUtl.GameComponent<SharedData>().SharedDamageKeywords;
                    ParalysingKeyword = sharedKeywords.ParalysingKeyword;
                    ViralKeyword = sharedKeywords.ViralKeyword;

                    _resolved = true;
                }
            }

            [HarmonyPatch(typeof(AIClosestEnemyConsideration), nameof(AIClosestEnemyConsideration.Evaluate))]
            public static class AIClosestEnemyConsideration_Evaluate_patch
            {

                public static bool Prefix(AIClosestEnemyConsideration __instance, IAIActor actor, IAITarget target, object context, ref float __result)
                {
                    try
                    {

                        // The helper returns false when it has supplied Umbra's custom score; in
                        // that case vanilla must not immediately overwrite the result.
                        if (!Umbra.UmbraAIClosestEnemyConsideration(__instance, actor, target, context, ref __result))
                        {
                            return false;
                        }

                        if (BadTargets.CullSmallCrittersForBigAndMedMonsters(__instance.BaseDef as AIClosestEnemyConsiderationDef, actor, target, context, ref __result))
                        {
                            return false;
                        }

                        // Path distance by A*, but only to the enemies that could still be nearest (Dash, worms).
                        if (TFTVAIClosestPath.TryScore(__instance, actor, target, ref __result))
                        {
                            if (__result > 0f && target is TacAITarget spot)
                            {
                                __result *= TFTVAIBlastDanger.Factor(actor as TacticalActor, spot.Pos);
                            }

                            return false;
                        }

                        _vanillaScored = true;
                        return true;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }

                /// <summary>Set when the prefix leaves the score to vanilla. Per thread: the AI scores on worker threads too.</summary>
                [ThreadStatic]
                private static bool _vanillaScored;

                /// <summary>
                /// Vanilla gives 0 to a spot with every known enemy past MaxDistance (32 m); give it a small score that
                /// falls with distance instead, so far units still close in (see TFTVAIClosestPath.TryFarScore).
                /// </summary>
                public static void Postfix(AIClosestEnemyConsideration __instance, IAIActor actor, IAITarget target, ref float __result)
                {
                    if (!_vanillaScored)
                    {
                        return;
                    }

                    _vanillaScored = false;

                    try
                    {
                        if (__result <= 0f && actor is TacticalActor tacticalActor && target is TacAITarget tacAITarget
                            && TFTVAIClosestPath.TryFarScore(__instance.BaseDef as AIClosestEnemyConsiderationDef, tacticalActor, tacAITarget.Pos, out float far))
                        {
                            __result = far;
                        }
                    }
                    catch (Exception e)
                    {
                        // No popup: this runs on AI worker threads.
                        TFTVLogger.Always($"[AI far score] {e.GetType().Name}: {e.Message}");
                    }
                }
            }


            internal class Umbra
            {
                //Need to patch to check if enemy has Delirium, is in Mist or VO in effect
                //  AIVisibleEnemiesConsiderationDef aIVisibleEnemiesConsiderationDef = DefCache.GetDef<AIVisibleEnemiesConsiderationDef>("AnyFactionVisibleEnemy_AIConsiderationDef");

                public static bool UmbraAIClosestEnemyConsideration(AIClosestEnemyConsideration __instance, IAIActor actor, IAITarget target, object context, ref float __result)
                {
                    try
                    {
                        CachedDefs.Ensure();

                        AIClosestEnemyConsiderationDef aIClosestEnemyConsiderationDef = CachedDefs.UmbraClosestPathToEnemy;

                        if (__instance.BaseDef != aIClosestEnemyConsiderationDef)
                        {
                            return true;
                        }

                        TacticalActor tacticalActor = (TacticalActor)actor;

                        if (!CheckIfUmbra(tacticalActor))
                        {
                            return true;
                        }

                        TacAITarget tacAITarget = (TacAITarget)target;
                        float num = 0f;
                        TacticalActorBase tacticalActorBase = null;
                        foreach (TacticalActorBase enemy in tacticalActor.TacticalFaction.AIBlackboard.GetEnemies(tacticalActor.AIActor.GetEnemyMask(aIClosestEnemyConsiderationDef.EnemyMask)))
                        {
                            if (enemy is TacticalActor targetActor && CheckValidTarget(targetActor))
                            {
                                float num2 = 0f;
                                float num3 = TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, tacticalActor);
                                float num4 = TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, enemy);
                                float destinationRadius = num3 + num4 + aIClosestEnemyConsiderationDef.DestinationRadius;
                                num2 = TFTVAIClosestPath.WalkLength(tacticalActor, tacAITarget.Pos, enemy.Pos, destinationRadius);

                                float num5 = num2.Clamp(aIClosestEnemyConsiderationDef.MinDistance, aIClosestEnemyConsiderationDef.MaxDistance);
                                float num6 = 1f - (num5 - aIClosestEnemyConsiderationDef.MinDistance) / (aIClosestEnemyConsiderationDef.MaxDistance - aIClosestEnemyConsiderationDef.MinDistance);

                                if (num6 > num)
                                {
                                    num = num6;
                                    tacticalActorBase = enemy;
                                }
                            }
                        }

                        if (tacticalActorBase == null)
                        {
                            __result = 0f;
                            return false;
                        }

                        num = Mathf.Clamp(num, 0f, 1f);
                        if (Utl.Equals(num, 0f, 0.01f))
                        {
                            num = 0.1f;
                        }

                        __result = num;
                        return false;
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }

                private static bool CheckIfUmbra(TacticalActor actor)
                {
                    try
                    {
                        if (TFTVVoidOmens.VoidOmensCheck[16])
                        {
                            return false;
                        }

                        if (actor == null)
                        {
                            return false;
                        }

                        if (actor.ActorDef.name.Equals("Oilcrab_ActorDef") || actor.ActorDef.name.Equals("Oilfish_ActorDef"))
                        {
                            return true;
                        }

                        return false;

                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }

                private static bool CheckValidTarget(TacticalActor targetActor)
                {
                    try
                    {
                        return targetActor.CharacterStats.Corruption > 0 || targetActor.TacticalPerceptionBase.IsTouchingVoxel(TacticalVoxelType.Mist);

                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }

                [HarmonyPatch(typeof(AIVisibleEnemiesConsideration), nameof(AIVisibleEnemiesConsideration.Evaluate))]
                public static class AIVisibleEnemiesConsideration_Evaluate_patch
                {
                    // Resolved once: the AI runs this for every candidate position.
                    private static readonly MethodInfo enemiesToConsiderMethod = typeof(AIVisibleEnemiesConsideration).GetMethod("EnemiesToConsider", BindingFlags.Instance | BindingFlags.NonPublic);

                    public static bool Prefix(AIVisibleEnemiesConsideration __instance, IAIActor actor, IAITarget target, object context, ref float __result)
                    {
                        try
                        {

                            TacticalActor tacticalActor = (TacticalActor)actor;

                            if (!CheckIfUmbra(tacticalActor))
                            {
                                return true;
                            }

                            TacAITarget tacTarget = target as TacAITarget;


                            if (__instance.Def.VisibilityType == VisibilityType.Faction)
                            {
                                IEnumerable<TacticalActorBase> source = (IEnumerable<TacticalActorBase>)enemiesToConsiderMethod.Invoke(__instance, new object[] { tacTarget, tacticalActor.TacticalFaction.AIBlackboard.GetEnemies(tacticalActor.AIActor.GetEnemyMask(__instance.Def.EnemyMask)) });
                                IEnumerable<TacticalActorBase> culledSource = source.Where(tab => tab is TacticalActor tacActor && CheckValidTarget(tacActor));

                                if (__instance.Def.Visible)
                                {
                                    if (!culledSource.Any())
                                    {
                                        __result = 0f;
                                        return false;
                                    }

                                    __result = 1f;
                                    return false;
                                }

                                if (!culledSource.Any())
                                {
                                    __result = 1f;
                                    return false;
                                }

                                __result = 0f;
                                return false;
                            }

                            __result = 0f;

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
            internal class Healing
            {

                [HarmonyPatch(typeof(AIHealPositionConsideration), nameof(AIHealPositionConsideration.Evaluate))]
                public static class AIHealPositionConsideration_Evaluate_patch
                {
                    private static bool CheckActorSuitability(TacticalActor targetActor, TacticalActor actor)
                    {
                        try
                        {
                            //if target or actor is MCed, don't heal
                            if (targetActor.Status.HasStatus<MindControlStatus>() || actor.Status.HasStatus<MindControlStatus>() ||
                                (
                                targetActor.HasGameTag(Shared.SharedGameTags.MutoidTag)
                                && !targetActor.Status.HasStatus<BleedStatus>()
                                && !targetActor.HasStatus(DefCache.GetDef<DamageOverTimeStatusDef>("Poison_DamageOverTimeStatusDef"))
                                && !targetActor.HasStatus(DefCache.GetDef<ParalysisDamageOverTimeStatusDef>("Paralysis_DamageOverTimeStatusDef"))
                                && TFTVFireRework.GetBurning(targetActor) == null
                                ))
                            {
                                return false;
                            }

                            //unless actor is Aspida, don't heal actor in fire, unless the target is actor, don't heal actors with disabled hands unless they have ignore pain
                            if (actor.GetAbilityWithDef<HealAbility>(DefCache.GetDef<HealAbilityDef>("SY_FullRestoration_AbilityDef")) == null)
                            {
                                if ((targetActor.TacticalPerception.IsTouchingVoxel(TacticalVoxelType.Fire) && targetActor != actor)
                                    || !targetActor.Status.HasStatus<FreezeAspectStatsStatus>() && targetActor.HasLostHandStatus())
                                {

                                    return false;
                                }
                            }

                            return true;
                        }
                        catch (Exception e)
                        {
                            TFTVLogger.Error(e);
                            throw;
                        }
                    }


                    public static bool Prefix(AIHealPositionConsideration __instance, IAIActor actor, IAITarget target, object context, ref float __result)
                    {
                        try
                        {

                            TacticalActor obj = (TacticalActor)actor;
                            TacAITarget tacAITarget = (TacAITarget)target;

                            // Every heal the unit has (medkit, stimpack, Field Medic, the technician's arms), not just the
                            // first one: each patient is matched with the heal that does most for it, disabled limbs included.
                            List<HealAbility> healAbilities = TFTVAICombatAbilities.ClassSkillsAI.UsableHeals(obj).ToList();
                            if (healAbilities.Count == 0)
                            {
                                __result = 0f;
                                return false;
                            }

                            TFTVAISquadPlanner.UnitTask healTask = TFTVAISquadPlanner.HealTaskOf(obj);
                            TacticalAbilityTarget tacticalAbilityTarget = null;
                            HealAbility bestHeal = null;
                            float num = 0f;
                            foreach (HealAbility healAbility in healAbilities)
                            foreach (TacticalAbilityTarget item in healAbility.GetTargetsAt(tacAITarget.Pos))
                            {
                                float num3 = TFTVAICombatAbilities.ClassSkillsAI.HealValue(healAbility, item.Actor);

                                // A healing item puts out burning, so it is worth what the fire would still take,
                                // weighted by its value and the parts it burns on.
                                if (item.Actor is TacticalActor burningActor && TFTVFireRework.IsHealingItem(healAbility))
                                {
                                    num3 += TFTVFireRework.ExpectedRemainingHealthLoss(burningActor, TFTVFireRework.GetBurning(burningActor));
                                }

                                //adding check if actor or target are mindcontrolled, etc.
                                if (item.Actor is TacticalActor tacticalActor && !CheckActorSuitability(tacticalActor, obj))
                                {
                                    num3 = 0;
                                }

                                // On a go meant for somebody else's wounds it treated its own (Cytherea, playtest 2026-12-25).
                                if ((healTask == null || healTask.Patient != item.Actor) && num3 > 0f
                                    && (TFTVAISquadPlanner.HealsForOthersNow(obj) || TFTVAICombatAbilities.ClassSkillsAI.OnlyAScratch(healAbility, item.Actor)))
                                {
                                    num3 = 0f;
                                }

                                // The squad's plan sent it to this patient with this heal.
                                if (healTask != null && healTask.Patient == item.Actor && healTask.Heal == healAbility)
                                {
                                    num3 += Mathf.Max(1f, (float)item.Actor.Health.Max);
                                }

                                if (num3 > num)
                                {
                                    tacticalAbilityTarget = item;
                                    bestHeal = healAbility;
                                    num = num3;
                                }
                            }

                            if (num > 0f)
                            {
                                tacAITarget.Actor = tacticalAbilityTarget.Actor;
                                TFTVAICombatAbilities.ClassSkillsAI.RememberHeal(tacAITarget, bestHeal);
                                __result = Mathf.Min(1f, num / (float)tacAITarget.Actor.Health.Max);
                                return false;
                            }

                            __result = 0f;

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
            internal class MindControl
            {

                [HarmonyPatch(typeof(AIMindControlPickAvailableTargetConsideration), nameof(AIMindControlPickAvailableTargetConsideration.Evaluate))]
                public static class AIMindControlPickAvailableTargetConsideration_Evaluate_patch
                {

                    //internal so that TFTVAICombatAbilities.MindControlReservations can predict the same pick
                    internal static float CheckActorSuitability(TacticalActor actor)
                    {
                        try
                        {
                            // A worm is gone after one explosion: an Anu priest walked out of cover and spent its willpower
                            // on a fireworm that could be shot (agent battles 2026-12-26).
                            if (TurnOrder.Explodes(actor))
                            {
                                return 0f;
                            }

                            float score = 1f;
                            int hands = 2;
                            int legs = 2;

                            if (actor.Status.HasStatus<FreezeAspectStatsStatus>())
                            {
                                return score;
                            }

                            foreach (ItemSlot bodyPart in actor.BodyState.GetHealthSlots().Where(hs => !hs.Enabled))
                            {
                                if (bodyPart.ItemSlotDef.ProvidesHand)
                                {
                                    hands--;
                                }
                                else if (bodyPart.ItemSlotDef.SlotName == "LeftLeg" || bodyPart.ItemSlotDef.SlotName == "RightLeg")
                                {
                                    legs--;
                                }
                            }

                            if (hands == 0 || legs == 0)
                            {
                                score = 0f;
                            }
                            else
                            {
                                score -= 0.25f * (2 - hands);
                                score -= 0.25f * (2 - legs);
                            }

                            return score;
                        }
                        catch (Exception e)
                        {
                            TFTVLogger.Error(e);
                            throw;
                        }
                    }

                    public static bool Prefix(AIMindControlPickAvailableTargetConsideration __instance, IAIActor actor, IAITarget target, object context, ref float __result)
                    {
                        try
                        {

                            TacticalActor tacticalActor = (TacticalActor)actor;
                            TacAITarget tacAITarget = (TacAITarget)target;
                            MindControlAbility mindControlAbility = __instance.Def.GetAbility(tacticalActor, tacAITarget) as MindControlAbility;
                            if (mindControlAbility == null)
                            {
                                __result = 0f;
                                return false;
                            }
                         
                            IEnumerable<TacticalAbilityTarget> abilityTargets = null;
                            if (tacAITarget.IsPosValid)
                            {
                                abilityTargets = mindControlAbility.GetTargetsAt(tacAITarget.Pos);
                            }
                            else
                            {
                                abilityTargets = mindControlAbility.GetTargets();
                            }

                            abilityTargets = abilityTargets.Where((TacticalAbilityTarget t) => t.Actor != null && !t.Actor.IsDisabled && !t.Actor.IsDeadNextTurn()); //added checks IsDisabled and IsDeadNextTurn
                            IEnumerable<TacticalActorBase> enumerable = from a in tacticalActor.TacticalFaction.AIBlackboard.GetEnemies(tacticalActor.AIActor.GetEnemyMask(__instance.Def.EnemyMask))
                                                                        where abilityTargets.Any((TacticalAbilityTarget t) => t.Actor == a)
                                                                        select a;
                            float num = -1f;
                            TacticalActorBase enemyWithMaxWeight = null;
                            foreach (TacticalActorBase item in enumerable)
                            {
                                float enemyWeight = AIUtil.GetEnemyWeight(tacticalActor.TacticalFaction.AIBlackboard, item);
                                float num2 = 1f;
                                if ((int)(float)tacticalActor.CharacterStats.Willpower != 0)
                                {
                                    num2 = Mathf.Clamp(((float)tacticalActor.CharacterStats.WillPoints - (float)((TacticalActor)item).CharacterStats.WillPoints - (float)((TacticalActor)item).TacticalActorDef.WillPointWorth) / (float)tacticalActor.CharacterStats.Willpower, 0f, 1f);
                                }
                                else if (mindControlAbility.MindControlAbilityDef.CheckAgainstTargetWillPoints)
                                {
                                    __result = 0f;
                                    return false;
                                }

                                //Adding to make targets touching fire less appealing
                                if (item != null)
                                {
                                    if (item.TacticalPerceptionBase != null && item.TacticalPerceptionBase.IsTouchingVoxel(TacticalVoxelType.Fire))
                                    {
                                        num2 *= 0.5f;
                                    }

                                    //setting score to 0 if both arms or both legs disabled, reducing by 0.25f per disabled arm or leg otherwise
                                    if (item is TacticalActor targetTacticalActor)
                                    {
                                        num2 *= CheckActorSuitability(targetTacticalActor);
                                    }
                                }
                                enemyWeight *= num2;
                                if (enemyWeight > num)
                                {
                                    num = enemyWeight;
                                    enemyWithMaxWeight = item;
                                }
                            }

                            TacticalAbilityTarget tacticalAbilityTarget = abilityTargets.FirstOrDefault((TacticalAbilityTarget t) => t.Actor == enemyWithMaxWeight);
                            if (tacticalAbilityTarget == null)
                            {
                                __result = 0f;
                                return false;
                            }

                            tacAITarget.Actor = tacticalAbilityTarget.Actor;
                            __result = Mathf.Clamp(num, 0f, 1f);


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
            internal class BadTargets
            {

                //This removes small critters from move related considerations of the Big and Med monsters.
                public static bool CullSmallCrittersForBigAndMedMonsters(AIClosestEnemyConsiderationDef closestEnemyConsiderationDef, IAIActor actor, IAITarget target, object context, ref float score)
                {
                    try
                    {
                        CachedDefs.Ensure();

                        GameTagDef caterpillarDamage = CachedDefs.CaterpillarDamageTag;

                        if (closestEnemyConsiderationDef == CachedDefs.QueenClosestEnemy
                            || closestEnemyConsiderationDef == CachedDefs.ChironClosestEnemy
                            || closestEnemyConsiderationDef == CachedDefs.AcheronClosestLineToEnemy)
                        {

                            TacticalActor tacticalActor = (TacticalActor)actor;
                            TacAITarget tacAITarget = (TacAITarget)target;
                            float num = 0f;
                            TacticalActorBase tacticalActorBase = null;

                            //  TFTVLogger.Always($"{tacticalActor.name} considering closest enemy");

                            foreach (TacticalActorBase enemy in tacticalActor.TacticalFaction.AIBlackboard.GetEnemies(tacticalActor.AIActor.GetEnemyMask(closestEnemyConsiderationDef.EnemyMask)).Where(ta => !ta.HasGameTag(caterpillarDamage)))
                            {

                                float num2 = 0f;
                                if (closestEnemyConsiderationDef.DistanceType == DistanceType.Line)
                                {
                                    num2 = (tacAITarget.Pos - enemy.Pos).magnitude;
                                }
                                else if (closestEnemyConsiderationDef.DistanceType == DistanceType.PathLength)
                                {
                                    float num3 = TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, tacticalActor);
                                    float num4 = TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, enemy);
                                    float destinationRadius = num3 + num4 + closestEnemyConsiderationDef.DestinationRadius;
                                                                   
                                    num2 = TFTVAIClosestPath.WalkLength(tacticalActor, tacAITarget.Pos, enemy.Pos, destinationRadius);
                                }

                                float num5 = num2.Clamp(closestEnemyConsiderationDef.MinDistance, closestEnemyConsiderationDef.MaxDistance);
                                float num6 = 1f - (num5 - closestEnemyConsiderationDef.MinDistance) / (closestEnemyConsiderationDef.MaxDistance - closestEnemyConsiderationDef.MinDistance);
                                if (closestEnemyConsiderationDef.ConsiderEnemyWeight)
                                {
                                    num6 *= AIUtil.GetEnemyWeight(tacticalActor.TacticalFaction.AIBlackboard, enemy);
                                }

                                if (num6 > num)
                                {
                                    num = num6;
                                    tacticalActorBase = enemy;
                                }

                                // TFTVLogger.Always($"the enemy is {enemy.name} and their score is {num6}");
                            }

                            if (tacticalActorBase == null)
                            {
                                score = closestEnemyConsiderationDef.NoEnemiesValue;
                                //  TFTVLogger.Always($"no enemies!");
                                return false;
                            }

                            if (closestEnemyConsiderationDef.SetEnemyAsTarget)
                            {
                                tacAITarget.Actor = tacticalActorBase;
                            }

                            num = Mathf.Clamp(num, 0f, 1f);
                            if (Utl.Equals(num, 0f, 0.01f))
                            {
                                num = 0.1f;
                            }

                            score = num;
                            //  TFTVLogger.Always($"the score is {num}");
                            return true;
                        }
                        return false;
                    }

                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }

                }





           


                //Patch to prevent Scylla from MELEE targeting tiny critters like worms and spider drones
                [HarmonyPatch(typeof(TacticalAbility), nameof(TacticalAbility.GetTargetActors), new Type[] { typeof(TacticalTargetData), typeof(TacticalActorBase), typeof(Vector3) })]
                public static class TFTV_TacticalAbility_GetTargetActors_Scylla_Patch
                {
                    public static IEnumerable<TacticalAbilityTarget> Postfix(IEnumerable<TacticalAbilityTarget> results, TacticalActorBase sourceActor, TacticalAbility __instance)
                    {
                        // Both the mass-stomp check and the weapon lookup are per-ability, not per-target,
                        // so hoist them out of the loop instead of redoing them for every candidate.
                        if (__instance.AbilityDef == BehemothMassStompAbility)
                        {
                            foreach (TacticalAbilityTarget target in results)
                            {
                                yield return target;
                            }

                            yield break;
                        }

                        Weapon weapon = __instance.SelectedEquipment as Weapon;
                        TacticalActor tacticalActor = __instance.TacticalActor;

                        foreach (TacticalAbilityTarget target in results)
                        {
                            if (IsValidTarget(tacticalActor, target, weapon))
                            {
                                yield return target;
                            }
                        }
                    }

                    private static TacticalAbilityDef _behemothMassStompAbility;
                    private static bool _behemothMassStompResolved;

                    private static TacticalAbilityDef BehemothMassStompAbility
                    {
                        get
                        {
                            if (!_behemothMassStompResolved)
                            {
                                _behemothMassStompAbility = DefCache.GetDef<TacticalAbilityDef>("BehemothMassStomp_ApplyEffectAbilityDef");
                                _behemothMassStompResolved = true;
                            }

                            return _behemothMassStompAbility;
                        }
                    }
                }

                public static bool IsValidTarget(TacticalActor actor, TacticalAbilityTarget target, Weapon weapon = null)
                {
                    try
                    {
                        // bool isValid = true;


                        // TFTVLogger.Always($"culling targets for {actor.name}");

                        TacticalActor targetActor = target.GetTargetActor() as TacticalActor;

                        if (targetActor == null)
                        {
                            return true;
                        }

                        if (!CheckValidParalyzedTarget(actor, targetActor))
                        {
                            //  TFTVLogger.Always($"{targetActor.DisplayName} culled for {actor.DisplayName}");
                            return false;
                        }

                        if (IsUnhittablePart(target.TacticalItem))
                        {
                            return false;
                        }


                        CachedDefs.Ensure();

                        GameTagDef caterpillarDamage = CachedDefs.CaterpillarDamageTag;

                        // Big monsters ignore enemy critters; everyone else may target critters at any range.
                        if (actor.GameTags.Contains(CachedDefs.QueenTag)
                            || actor.GameTags.Contains(CachedDefs.AcheronTag)
                            || actor.GameTags.Contains(CachedDefs.ChironTag)
                            || actor.GameTags.Contains(CachedDefs.CyclopsTag))
                        {
                            if (targetActor.GameTags.Contains(caterpillarDamage) && targetActor.TacticalFaction != actor.TacticalFaction)
                            {
                                return false;
                            }
                        }

                        // The drone/turret name test is checked first because GetDamagePayload() builds a
                        // payload, and almost no target is a drone or a turret.
                        if (weapon != null && IsDroneOrTurret(targetActor) && HasExcludedDamageKeyword(weapon))
                        {
                            return false;
                        }

                        return true;

                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }

                /// <summary>
                /// Acheron arm weapons (the spray and spit emitters, Acheron*_Arms_WeaponDef) are listed among the
                /// body parts a gun can aim at, but their aim point is the Acheron's own position lifted 0.6 m: empty
                /// air under its belly, with no collider. The shot check traces a line to that point, hits nothing,
                /// and calls it clear, so an Acheron hidden behind a pillar could be targeted and every bullet went
                /// into the pillar or under the Acheron (playtest 2026-12-05, lair, Deimos at an Achlys). Nothing
                /// can ever hit these parts with a bullet, so they are not shot targets.
                /// </summary>
                private static readonly Dictionary<TacticalItemDef, bool> UnhittablePartDefs = new Dictionary<TacticalItemDef, bool>();

                internal static bool IsUnhittablePart(TacticalItem item)
                {
                    TacticalItemDef def = item?.TacticalItemDef;
                    if (def == null)
                    {
                        return false;
                    }

                    if (!UnhittablePartDefs.TryGetValue(def, out bool unhittable))
                    {
                        string name = def.name ?? "";
                        unhittable = def is WeaponDef && name.StartsWith("Acheron") && name.EndsWith("_Arms_WeaponDef");
                        UnhittablePartDefs[def] = unhittable;
                    }

                    return unhittable;
                }

                private static bool IsDroneOrTurret(TacticalActor targetActor)
                {
                    string actorDefName = targetActor.ActorDef?.name;
                    if (actorDefName == null)
                    {
                        return false;
                    }

                    return actorDefName.Equals("SpiderDrone_ActorDef") || actorDefName.Contains("Turret_ActorDef");
                }

                private static bool HasExcludedDamageKeyword(Weapon weapon)
                {
                    foreach (DamageKeywordPair damageKeywordPair in weapon.GetDamagePayload().DamageKeywords)
                    {
                        DamageKeywordDef keyword = damageKeywordPair.DamageKeywordDef;
                        if (keyword == CachedDefs.ParalysingKeyword || keyword == CachedDefs.ViralKeyword)
                        {
                            return true;
                        }
                    }

                    return false;
                }

                public static bool CheckIfTargetingAcheron(TacticalAbilityTarget target)
                {
                    try
                    {
                        CachedDefs.Ensure();

                        if (target.Actor != null && !target.Actor.IsDead && target.Actor is TacticalActor tacticalActor && tacticalActor.GameTags != null && tacticalActor.HasGameTag(CachedDefs.AcheronTag))
                        {

                            return true;

                        }

                        return false;
                    }

                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }



            

                /// <summary>
                /// Codemite's solution to Acheron targetting issues. All hail Codemite!
                /// </summary>
                [HarmonyPatch(typeof(Weapon), nameof(Weapon.GetShootTargets))]
                public static class TFTV_Weapon_GetShootTargets2_Patch
                {
                    private static readonly MethodInfo methodInfoCheckShootTarget = typeof(Weapon).GetMethod("CheckShootTarget", BindingFlags.Instance | BindingFlags.NonPublic);

                    public static IEnumerable<TacticalAbilityTarget> Postfix(IEnumerable<TacticalAbilityTarget> results, Weapon __instance, TacticalTargetData ____originData,
                        Vector3? shooterPosition, TacticalTargetData targetData, TacticalAbilityTarget target)
                    {
                        //  TFTVLogger.Always($"Weapon.GetShootTargets {__instance.WeaponDef.name}");


                        if (CheckIfTargetingAcheron(target))
                        {
                            //  TFTVLogger.Always($"got here");


                            if (targetData == null)
                            {
                                targetData = ____originData;
                            }

                            Vector3 shooterPos = shooterPosition ?? __instance.TacticalActorBase.Pos;
                            Vector3 enemyPos = target.GetActorOrWorkingPosition();
                            var enemyDir = enemyPos - shooterPos;

                            float range = targetData.Range;
                            float dist = enemyDir.magnitude;

                            if (dist < targetData.MinRange)
                            {
                                yield break;
                            }

                            if (target.GetTargetActor() != null)
                            {
                                range = TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(range, target.GetTargetActor());
                            }

                            bool inRange = dist <= range;
                            if (!inRange && targetData.HorizontalRangeOnly)
                            {
                                inRange = Vector3.Distance(shooterPos.SetY(enemyPos.y), enemyPos) <= range;
                            }

                            if (!inRange)
                            {
                                yield break;
                            }

                            TacticalAbilityTarget testedTarget = new TacticalAbilityTarget(target);
                            testedTarget.DamageReceiver = target.Actor;
                            if (!Utl.IsZero(enemyDir.x) || !Utl.IsZero(enemyDir.z))
                            {
                                testedTarget.CoverDirection = __instance.TacticalActor.TacticalPerception.GetCoverDirection(shooterPos, enemyDir);
                            }

                            // Activate all actor dummy colliders, to check if some are in the way.
                            using (new MultiForceDummyTargetableLock(__instance.TacticalActor.Map.GetActors<TacticalActor>()))
                            {
                                DamageDeliveryType deliveryType = __instance.GetDamagePayload().DamageDeliveryType;
                                bool shouldTestBodyparts =
                                    deliveryType != DamageDeliveryType.Parabola &&
                                    deliveryType != DamageDeliveryType.Sphere
                                    ;

                                if (testedTarget.Actor == null
                                    || testedTarget.TacticalItem != null
                                    || testedTarget.Equipment != null
                                    || !shouldTestBodyparts)
                                {
                                    bool canShoot = (bool)methodInfoCheckShootTarget.Invoke(__instance, new object[] { testedTarget, shooterPos, targetData.HorizontalRangeOnly }); //__instance.CheckShootTarget(testedTarget, shooterPos, targetData.HorizontalRangeOnly);
                                    if (canShoot)
                                        yield return testedTarget;

                                    yield break;
                                }

                                // Get default aim point body part
                                TacticalPerception targetPerception = testedTarget.Actor.GetComponent<TacticalPerception>();
                                BodyPartAspect defaultTargetPart = null;
                                if (targetPerception != null)
                                {
                                    var defaultSlot = (ItemSlot)testedTarget.Actor.AddonsManager.RootAddon
                                        .FindAddonSlot(targetPerception.TacticalPerceptionDef.DefaultAimSlot);
                                    var defaultItem = defaultSlot.GetAllDirectItems().FirstOrDefault();
                                    if (defaultItem != null && defaultItem.BodyPartAspect != null && !IsUnhittablePart(defaultItem))
                                    {
                                        defaultTargetPart = defaultItem.BodyPartAspect;
                                        testedTarget.TacticalItem = defaultItem;
                                        testedTarget.DamageReceiver = defaultItem;
                                        bool canShoot = (bool)methodInfoCheckShootTarget.Invoke(__instance, new object[] { testedTarget, shooterPos, targetData.HorizontalRangeOnly });//CheckShootTarget(testedTarget, shooterPos, targetData.HorizontalRangeOnly);
                                        if (canShoot)
                                            yield return new TacticalAbilityTarget(testedTarget);
                                    }
                                }

                                var targetBodyParts = __instance.GetTargetBodyParts(testedTarget.Actor);
                                foreach (BodyPartAspect part in targetBodyParts)
                                {
                                    if (part == defaultTargetPart || IsUnhittablePart(part.OwnerItem))
                                    {
                                        // Already returned above, or a part no bullet can hit (IsUnhittablePart)
                                        continue;
                                    }

                                    testedTarget.TacticalItem = part.OwnerItem;
                                    testedTarget.DamageReceiver = part.OwnerItem;
                                    bool canShoot = (bool)methodInfoCheckShootTarget.Invoke(__instance, new object[] { testedTarget, shooterPos, targetData.HorizontalRangeOnly });//CheckShootTarget(testedTarget, shooterPos, targetData.HorizontalRangeOnly);
                                    if (canShoot)
                                        yield return new TacticalAbilityTarget(testedTarget);
                                }
                            }
                        }



                        foreach (TacticalAbilityTarget targetInResults in results)
                        {
                            if (IsValidTarget(__instance.TacticalActor, targetInResults, __instance)) // <- create a method to check the target
                            {
                                yield return targetInResults;
                            }

                        }
                    }
                }

                //method to cull fully paralyzed enemy targets from PX allies
                //(and from Phoenix's own turrets and spider drones, which the AI controls)

                private static bool CheckValidParalyzedTarget(TacticalActorBase actor, TacticalActor target)
                {
                    try
                    {
                        if (actor.TacticalFaction != null && !actor.TacticalFaction.IsControlledByPlayer
                            && ParalysedCaptureTargets.IgnoresParalysed(actor.TacticalFaction, target))
                        {
                            return false;
                        }

                        TacticalFaction phoenix = actor.TacticalLevel.GetFactionByCommandName("px");


                        if (phoenix == null
                            || actor.TacticalFaction != null &&
                            (actor.TacticalFaction == phoenix && !actor.HasGameTag(DefCache.GetDef<ClassTagDef>("TechTurret_ClassTagDef"))
                            && !actor.HasGameTag(DefCache.GetDef<ClassTagDef>("SpiderDrone_ClassTagDef")) || target.TacticalFaction == phoenix))

                        {
                            return true;
                        }

                        ParalysedStatusDef paralysedStatusDef = DefCache.GetDef<ParalysedStatusDef>("Paralysed_StatusDef");

                        // TFTVLogger.Always($"{target.HasStatus(paralysedStatusDef)} {actor.TacticalFaction.GetRelationTo(phoenix) == FactionRelation.Friend}");

                        if (target.HasStatus(paralysedStatusDef) && (actor.TacticalFaction.GetRelationTo(phoenix) == FactionRelation.Friend || actor.TacticalFaction == phoenix))
                        {
                            return false;
                        }

                        // Hostile and neutral humans (haven defenders hostile to Phoenix, raiders...) leave fully
                        // paralysed Pandorans alone too: it can't act, and killing it can spawn an Umbra next to the
                        // player's squad (tester voda 2026-12-02, hostile defenders blasted a paralysed Arthron).
                        if (target.HasStatus(paralysedStatusDef) && ParalysedCaptureTargets.IsPandoran(target) && !ParalysedCaptureTargets.IsPandoran(actor))
                        {
                            return false;
                        }

                        return true;

                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        throw;
                    }
                }

                /// <summary>
                /// The target culls above only cover weapon and ability target lists. AI movement and area attacks
                /// pick their targets from the faction's AI blackboard instead: a spider drone walks up to an enemy
                /// from GetEnemies and is scored on every enemy its explosion would catch. So fully paralysed
                /// Pandorans, which the player wants to capture, kept drawing friendly drones in.
                /// </summary>
                internal static class ParalysedCaptureTargets
                {
                    private static ParalysedStatusDef _paralysedStatus;

                    private static ParalysedStatusDef ParalysedStatus
                    {
                        get
                        {
                            if (_paralysedStatus == null)
                            {
                                _paralysedStatus = DefCache.GetDef<ParalysedStatusDef>("Paralysed_StatusDef");
                            }

                            return _paralysedStatus;
                        }
                    }

                    // Phoenix's blackboard only drives Phoenix's AI-controlled turrets and drones.
                    private static bool SparesParalysedEnemies(TacticalFaction faction)
                    {
                        if (faction == null)
                        {
                            return false;
                        }

                        TacticalFaction phoenix = faction.TacticalLevel.GetFactionByCommandName("px");

                        return phoenix != null && (faction == phoenix || faction.GetRelationTo(phoenix) == FactionRelation.Friend);
                    }

                    internal static bool IsPandoran(TacticalActorBase actor)
                    {
                        return actor?.TacticalFaction?.Faction?.FactionDef?.MatchesShortName("aln") == true;
                    }

                    private static bool IsPandoran(TacticalFaction faction)
                    {
                        return faction?.Faction?.FactionDef?.MatchesShortName("aln") == true;
                    }

                    /// <summary>
                    /// The AI of this faction leaves this enemy alone: it is fully paralysed and either the faction is
                    /// Phoenix's or a friend of it, or the enemy is a Pandoran and the faction isn't, or the faction knows
                    /// of somebody else to fight: Synedrion and the Pure kept at a soldier who couldn't move (user,
                    /// 2026-12-24). Same rule as GetEnemies below; TFTV's squad planner uses it for its own target list.
                    /// </summary>
                    internal static bool IgnoresParalysed(TacticalFaction faction, TacticalActor target)
                    {
                        if (faction == null || target == null || !target.HasStatus(ParalysedStatus))
                        {
                            return false;
                        }

                        if (!IsPandoran(faction) && (SparesParalysedEnemies(faction) || IsPandoran(target)))
                        {
                            return true;
                        }

                        return !faction.IsControlledByPlayer && target.TacticalFaction != null
                            && faction.GetRelationTo(target.TacticalFaction) == FactionRelation.Enemy && KnowsAnother(faction);
                    }

                    private static readonly Dictionary<TacticalFaction, bool> KnowsAnotherByFrame = new Dictionary<TacticalFaction, bool>();
                    private static int _knowsAnotherFrame;

                    /// <summary>The faction sees an enemy that isn't paralysed.</summary>
                    private static bool KnowsAnother(TacticalFaction faction)
                    {
                        if (_knowsAnotherFrame != UnityEngine.Time.frameCount)
                        {
                            _knowsAnotherFrame = UnityEngine.Time.frameCount;
                            KnowsAnotherByFrame.Clear();
                        }

                        if (!KnowsAnotherByFrame.TryGetValue(faction, out bool knows))
                        {
                            KnowsAnotherByFrame[faction] = knows = faction.Vision.GetKnownActors(KnownState.Revealed, FactionRelation.Enemy, false)
                                .OfType<TacticalActor>().Any(a => a.IsAlive && a.Status != null && !a.HasStatus(ParalysedStatus));
                        }

                        return knows;
                    }

                    /// <summary>
                    /// Phoenix and its friends ignore every fully paralysed enemy, and every other faction except the
                    /// Pandorans ignores fully paralysed Pandorans. Any faction ignores a paralysed enemy while it sees
                    /// one that isn't (with nobody else left, a paralysed soldier can still be finished off).
                    /// </summary>
                    [HarmonyPatch(typeof(AIBlackboard), nameof(AIBlackboard.GetEnemies), new Type[] { typeof(ActorType), typeof(bool) })]
                    public static class AIBlackboard_GetEnemies_patch
                    {
                        public static void Postfix(TacticalFaction ____faction, ref IEnumerable<TacticalActorBase> __result)
                        {
                            try
                            {
                                if (____faction == null)
                                {
                                    return;
                                }

                                TacticalFaction faction = ____faction;
                                __result = __result.Where(enemy => !(enemy is TacticalActor actor && IgnoresParalysed(faction, actor)));
                            }
                            catch (Exception e)
                            {
                                TFTVLogger.Error(e);
                            }
                        }
                    }

                    /// <summary>
                    /// A self-centred blast (the spider drone's explosion) still catches a paralysed Pandoran standing
                    /// next to another enemy. Such a position scores nothing. For the factions that only leave paralysed
                    /// enemies alone as not worth the trouble, it scores nothing unless it catches somebody else too.
                    /// </summary>
                    [HarmonyPatch(typeof(AIAttackPositionConsideration), "EvaluateWithAbility")]
                    public static class AIAttackPositionConsideration_EvaluateWithAbility_patch
                    {
                        public static void Postfix(IAIActor actor, IAITarget target, TacticalAbilityDef abilityDef, ref float __result)
                        {
                            try
                            {
                                if (__result <= 0f || !(actor is TacticalActor tacActor) || !(target is TacAITarget tacAITarget))
                                {
                                    return;
                                }

                                bool spares = SparesParalysedEnemies(tacActor.TacticalFaction);

                                TacticalAbility ability = tacActor.GetAbilityWithDef<TacticalAbility>(abilityDef);

                                if (ability == null || !ability.OriginTargetData.TargetSelf || !(ability is IDamageDealer damageDealer))
                                {
                                    return;
                                }

                                if (!spares && !tacActor.TacticalLevel.Map.GetTacActors<TacticalActor>(tacActor.TacticalFaction, FactionRelation.Enemy).Any(a => a.HasStatus(ParalysedStatus)))
                                {
                                    return;
                                }

                                bool paralysed = false, others = false;

                                foreach (TacticalActorBase hit in AIUtil.GetAffectedTargetsByDamageAbility(tacActor, tacAITarget.Pos, damageDealer))
                                {
                                    if (!(hit is TacticalActor hitActor))
                                    {
                                        continue;
                                    }

                                    if (!CheckValidParalyzedTarget(tacActor, hitActor))
                                    {
                                        paralysed = true;
                                    }
                                    else if (hitActor.IsAlive && tacActor.RelationTo(hitActor) == FactionRelation.Enemy)
                                    {
                                        others = true;
                                    }
                                }

                                if (paralysed && (spares || !others))
                                {
                                    __result = 0f;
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

        }
    }
}
