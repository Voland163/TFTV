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

            // Leaving the map also boards: a routing Mindfragger got a MountedStatus on the exit zone it left by, and was
            // cut to its head's HP (tester log 2026-12-11, "rides IntruderExitZone 2"). A host is always a TacticalActor.
            MountedStatus mounted = actor.Status?.GetStatus<MountedStatus>();
            return mounted?.VehicleActorBase is TacticalActor ? mounted : null;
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

            // Max HP is Health's minimum + Toughness + Endurance's current value (not its maximum) x the multiplier
            // (CharacterStats.SetCompositePointStatsBounds). So Endurance's value is set to what gives the head's
            // maximum, and its maximum keeps the distance it had above the value.
            //
            // Mounting swaps the Mindfragger's torso for a lighter one (Facehugger_DroppedTorso), which takes about
            // 7 Endurance off the value: 110 -> 40 HP in the base game, the same as its head. Harsh Attrition's roll
            // is a flat Endurance change made before that, so a low roll left nothing: a 70 HP Mindfragger mounted at
            // 0, and died with no damage at the next UpdateStats (turn start, or here; playtests 2026-12-06 and
            // 2026-12-09). Measuring the creature's own maximum through UpdateStats first would kill it the same way,
            // so the target is worked out from the formula and UpdateStats only ever sees it.
            float gap = Mathf.Max(0f, (float)endurance.Max - (float)endurance);
            float offset = (float)health.Min + (fragger.TacticalActorDef?.Toughness ?? 0);
            float enduranceTarget = Mathf.Max(0.1f, (headMax - offset) / multiplier);

            int tries = 0;

            while (tries < 3)
            {
                tries++;
                endurance.RemoveStatModificationsWithSource(source, false);
                endurance.ReapplyModifications();
                float delta = enduranceTarget + gap - (float)endurance.Max;
                endurance.AddStatModification(new StatModification(StatModificationType.AddMax, endurance.Name, delta, source, delta), false);
                endurance.ReapplyModifications();
                endurance.Set(enduranceTarget);
                fragger.UpdateStats();

                float off = headMax - (float)health.Max;

                if (Mathf.Abs(off) < 0.5f || (float)health.Max <= 0f)
                {
                    break;
                }

                // Something else scales the result: correct by what is missing.
                enduranceTarget = Mathf.Max(0.1f, enduranceTarget + off / multiplier);
            }

            // Its Hit Points are its head's, up or down: a mounted Mindfragger below its maximum looked wounded and
            // allies healed it.
            health.Set(Mathf.Min((float)headHealth, (float)health.Max));

            TFTVLogger.Always($"[FraggerHead] {fragger.name} rides {mounted.VehicleActorBase?.name}: HP {before} -> {(float)health:0}/{(float)health.Max:0} (head {(float)headHealth:0}/{headMax:0}, {tries} tries, Endurance {(float)endurance:0.#}/{(float)endurance.Max:0.#})");
        }

        /// <summary>Puts Endurance's value <paramref name="gap"/> below its maximum (never below 0).</summary>
        private static void SetBelowMax(StatusStat endurance, float gap)
        {
            endurance.Set(Mathf.Max(0f, (float)endurance.Max - gap));
        }

        private static void Remove(TacticalActor fragger, MountedStatus mounted)
        {
            StatusStat endurance = fragger?.CharacterStats?.Endurance;
            object source = mounted?.Def;

            if (endurance?.Modifications == null || source == null || !endurance.Modifications.Any(m => m.Source == source))
            {
                return;
            }

            float gap = Mathf.Max(0f, (float)endurance.Max - (float)endurance);
            endurance.RemoveStatModificationsWithSource(source, false);
            endurance.ReapplyModifications();
            SetBelowMax(endurance, gap);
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

                    if (fragger == null || !fragger.IsAlive || !MindControlTacticalVanillaFixes.IsMindfragger(fragger) || IsDeserializing(__instance)
                        || !(__instance.VehicleActorBase is TacticalActor))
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
