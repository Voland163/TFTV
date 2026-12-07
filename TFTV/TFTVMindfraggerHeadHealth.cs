using Base.Entities.Statuses;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using System;
using System.Linq;
using System.Reflection;
using TFTV.TFTVVanillaFixes.Tactical;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// A Mindfragger riding a soldier has as many Hit Points as its head.
    ///
    /// Its head has far fewer Hit Points than the whole creature (template 40 of 110; with Harsh Attrition rolls 29 of 80
    /// or 36 of 140), so shooting a mounted Mindfragger disabled its head long before it died, and it kept its hold on
    /// the soldier with no head (playtest 2026-12-07). Mounting goes through EnterVehicleAbility, so the creature gets a
    /// MountedStatus. While it has one, its maximum Hit Points are lowered to its head's maximum (through Endurance,
    /// which UpdateStats turns into maximum Hit Points), and its Hit Points to its head's. Damage to the head takes the
    /// same off both, so the creature dies when its head goes.
    ///
    /// The lowered maximum is a modification on Endurance with the MountedStatusDef as its source. It is saved with
    /// the actor, so nothing is redone while a save is loading, and it comes off when the Mindfragger lets go.
    ///
    /// Equal Hit Points don't guarantee both reach 0 together, so a riding Mindfragger whose head is disabled is
    /// also killed on the spot (user rule 2026-12-08: never a disabled head on a Mindfragger still in control).
    /// </summary>
    internal static class TFTVMindfraggerHeadHealth
    {
        private const string HeadSlotName = "Head";

        private static readonly MethodInfo CurrentlyDeserializingGetter = AccessTools.PropertyGetter(typeof(TacStatus), "CurrentlyDeserializing");

        private static bool IsDeserializing(TacStatus status)
        {
            try
            {
                return CurrentlyDeserializingGetter != null && (bool)CurrentlyDeserializingGetter.Invoke(status, null);
            }
            catch
            {
                return false;
            }
        }

        private static MountedStatus RiderStatus(TacticalActor actor)
        {
            if (actor == null || !actor.IsAlive || !MindControlTacticalVanillaFixes.IsMindfragger(actor))
            {
                return null;
            }

            return actor.Status?.GetStatus<MountedStatus>();
        }

        /// <summary>Puts the rule on a Mindfragger riding someone, or refreshes it. Safe to call again.</summary>
        internal static void Sync(TacticalActor actor)
        {
            MountedStatus mounted = RiderStatus(actor);

            if (mounted != null)
            {
                Apply(actor, mounted);
            }
        }

        private static void Apply(TacticalActor fragger, MountedStatus mounted)
        {
            StatusStat endurance = fragger.CharacterStats?.Endurance;
            StatusStat health = fragger.CharacterStats?.Health;
            StatusStat headHealth = fragger.BodyState?.GetHealthSlots()?.FirstOrDefault(slot => slot?.GetSlotName() == HeadSlotName)?.GetHealth();
            float multiplier = fragger.TacticalActorDef?.EnduranceToHealthMultiplier ?? 0f;
            object source = mounted.Def;

            if (endurance == null || health == null || headHealth == null || source == null || multiplier <= 0f)
            {
                return;
            }

            float headMax = headHealth.Max;

            if (headMax <= 0f || float.IsInfinity(headMax))
            {
                return;
            }

            string before = $"{(float)health:0}/{(float)health.Max:0}";

            // Start from the creature's own maximum, then take it down to the head's (never up).
            endurance.RemoveStatModificationsWithSource(source, false);
            endurance.ReapplyModifications();
            fragger.UpdateStats();

            float ownMax = health.Max;

            int tries = 0;

            if (headMax < ownMax)
            {
                // Max HP is not always Endurance x the multiplier: other modifications on the creature scale the change
                // (playtest 2026-12-08: -24 asked for, -10 came out). So measure what the change did and correct it.
                float wanted = headMax - ownMax;
                float delta = wanted / multiplier;

                while (tries < 4)
                {
                    tries++;
                    endurance.RemoveStatModificationsWithSource(source, false);
                    endurance.AddStatModification(new StatModification(StatModificationType.AddMax, endurance.Name, delta, source, delta), false);
                    endurance.ReapplyModifications();
                    fragger.UpdateStats();

                    float achieved = health.Max - ownMax;

                    if (Mathf.Abs(health.Max - headMax) < 0.5f || Mathf.Abs(achieved) < 0.01f)
                    {
                        break;
                    }

                    delta *= wanted / achieved;
                }
            }

            float target = Mathf.Min((float)health, (float)headHealth, (float)health.Max);

            if (target < (float)health)
            {
                health.Set(target);
            }

            TFTVLogger.Always($"[FraggerHead] {fragger.name} rides {mounted.VehicleActorBase?.name}: HP {before} -> {(float)health:0}/{(float)health.Max:0} (head {(float)headHealth:0}/{headMax:0}, {tries} tries)");
        }

        private static void Remove(TacticalActor fragger, MountedStatus mounted)
        {
            StatusStat endurance = fragger?.CharacterStats?.Endurance;
            object source = mounted?.Def;

            if (endurance?.Modifications == null || source == null || !endurance.Modifications.Any(m => m.Source == source))
            {
                return;
            }

            endurance.RemoveStatModificationsWithSource(source, false);
            endurance.ReapplyModifications();
            fragger.UpdateStats();

            TFTVLogger.Always($"[FraggerHead] {fragger.name} let go of {mounted.VehicleActorBase?.name}: max HP back to {(float)fragger.CharacterStats.Health.Max:0}");
        }

        /// <summary>The source of the damage a body part is taking right now, for the kill below.</summary>
        [ThreadStatic]
        private static object _slotDamageSource;

        [HarmonyPatch(typeof(ItemSlot), nameof(ItemSlot.ApplyDamage))]
        internal static class ItemSlot_ApplyDamage_FraggerHead_Patch
        {
            private static void Prefix(DamageResult __0, out object __state)
            {
                __state = _slotDamageSource;
                _slotDamageSource = __0.Source;
            }

            private static void Postfix(object __state)
            {
                _slotDamageSource = __state;
            }
        }

        /// <summary>
        /// The backstop: a Mindfragger riding someone dies the moment its head is disabled. Equal Hit Points are not
        /// enough on their own. One hit takes armour off a body part once but off the creature once per damage
        /// keyword, so the head can lose more than the creature; healing can raise the creature but not its head.
        /// A Mindfragger that is not riding anyone can live on with a disabled head.
        /// </summary>
        [HarmonyPatch(typeof(ItemSlot), "OnHealthReachingZero")]
        internal static class ItemSlot_OnHealthReachingZero_FraggerHead_Patch
        {
            private static void Postfix(ItemSlot __instance)
            {
                try
                {
                    if (__instance?.GetSlotName() != HeadSlotName || !(__instance.GetActor() is TacticalActor fragger) || !fragger.InPlay)
                    {
                        return;
                    }

                    MountedStatus mounted = RiderStatus(fragger);
                    StatusStat health = fragger.CharacterStats?.Health;

                    if (mounted == null || health == null || (float)health <= 0f)
                    {
                        return;
                    }

                    TFTVLogger.Always($"[FraggerHead] {fragger.name}'s head was disabled while it rides {mounted.VehicleActorBase?.name}: " +
                        $"it dies (HP {(float)health:0}/{(float)health.Max:0})");

                    fragger.ApplyDamage(new DamageResult { HealthDamage = (float)health, Source = _slotDamageSource ?? fragger });
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(MountedStatus), nameof(MountedStatus.OnApply))]
        internal static class MountedStatus_OnApply_FraggerHead_Patch
        {
            private static void Postfix(MountedStatus __instance)
            {
                try
                {
                    TacticalActor fragger = __instance.TacticalActor;

                    if (fragger == null || !fragger.IsAlive || !MindControlTacticalVanillaFixes.IsMindfragger(fragger) || IsDeserializing(__instance))
                    {
                        return;
                    }

                    // OnApply runs before the status joins the actor's list, so it is passed in rather than looked up.
                    Apply(fragger, __instance);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(MountedStatus), nameof(MountedStatus.OnUnapply))]
        internal static class MountedStatus_OnUnapply_FraggerHead_Patch
        {
            private static void Postfix(MountedStatus __instance)
            {
                try
                {
                    TacticalActor fragger = __instance.TacticalActor;

                    if (fragger != null && fragger.IsAlive && MindControlTacticalVanillaFixes.IsMindfragger(fragger))
                    {
                        Remove(fragger, __instance);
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
