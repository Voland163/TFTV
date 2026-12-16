using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.Mist;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// How much a burning tile costs the pathfinder.
    ///
    /// TacticalNavCostFactorFuncs prices a fire tile at a multiple of a normal tile equal to the fire's damage
    /// number (fire resistance applied), up to Fire_DamageEffectDef.MaximumDamage. That multiplier is the detour
    /// the pathfinder is willing to make to stay off the tile.
    ///
    /// Under the fire rework walking into a burning tile only costs the tile's fire value less the character's
    /// average body-part armour (TFTVFireRework.OnMovedIntoFire), often next to nothing: a berserker took 4 of
    /// 260 Hit Points per tile but would only cross one tile at a time (playtest 2026-12-12). So a fire tile is
    /// priced by what entering it would cost this character, as a share of its current Hit Points: 1 + 25 x
    /// damage / HP, never above 25. Armour that stops it all means fire is crossed like any tile; a hit that
    /// would kill costs the full 25, as before. Ending a turn on fire is the AI's separate concern (FireAI).
    ///
    /// Only fire tiles reach the new code (vanilla returns 1 for every other tile and for frenzied units).
    /// No Unity calls, so it is safe if the pathfinder runs off the main thread.
    /// </summary>
    internal static class FirePathCostTacticalVanillaFixes
    {
        internal const float MaxFirePathCostFactor = 25f;

        private static readonly AccessTools.FieldRef<TacticalNavCostFactorFuncs, TacticalActor> ActorRef =
            AccessTools.FieldRefAccess<TacticalNavCostFactorFuncs, TacticalActor>("_actor");

        private static readonly AccessTools.FieldRef<TacticalNavCostFactorFuncs, float> FireMultiplierRef =
            AccessTools.FieldRefAccess<TacticalNavCostFactorFuncs, float>("_fireDamageMultiplier");

        private static bool _errorLogged;

        /// <summary>The cost factor of entering the burning tile at dstPos, from the damage it would do; null to keep vanilla's.</summary>
        private static float? EntryCostFactor(TacticalNavCostFactorFuncs funcs, Vector3 dstPos)
        {
            TacticalActor actor = ActorRef(funcs);

            if (actor?.BodyState == null || actor.CharacterStats == null)
            {
                return null;
            }

            TacticalVoxel voxel = actor.TacticalLevel?.VoxelMatrix?.GetVoxel(dstPos);

            if (voxel == null || voxel.GetVoxelType() != TacticalVoxelType.Fire || !(voxel.VoxelManager is FireVoxelManager fire))
            {
                return null;
            }

            float armour = 0f;
            int parts = 0;

            foreach (ItemSlot slot in actor.BodyState.GetHealthSlots())
            {
                if (slot == null)
                {
                    continue;
                }

                armour += (float)slot.GetArmor().Value;
                parts++;
            }

            if (parts > 0)
            {
                armour /= parts;
            }

            float damage = Mathf.Max(0f, fire.CurrentDamage - armour) * FireMultiplierRef(funcs);
            float health = Mathf.Max(1f, (float)actor.CharacterStats.Health);

            return Mathf.Clamp(1f + MaxFirePathCostFactor * damage / health, 1f, MaxFirePathCostFactor);
        }

        [HarmonyPatch(typeof(TacticalNavCostFactorFuncs), nameof(TacticalNavCostFactorFuncs.CostFactorFunc))]
        internal static class TacticalNavCostFactorFuncs_CostFactorFunc_Patch
        {
            private static void Postfix(TacticalNavCostFactorFuncs __instance, Vector3 dstPos, ref float __result)
            {
                if (__result <= 1f)
                {
                    return;
                }

                try
                {
                    float? factor = EntryCostFactor(__instance, dstPos);

                    if (factor.HasValue)
                    {
                        __result = factor.Value;
                    }
                }
                catch (Exception e)
                {
                    if (!_errorLogged)
                    {
                        _errorLogged = true;
                        TFTVLogger.Error(e);
                    }
                }

                if (__result > MaxFirePathCostFactor)
                {
                    __result = MaxFirePathCostFactor;
                }
            }
        }

        /// <summary>
        /// The search budget is the path length multiplied by this, so it has to move with the
        /// cap above or the pathfinder keeps exploring routes it can no longer price.
        /// </summary>
        [HarmonyPatch(typeof(TacticalNavCostFactorFuncs), nameof(TacticalNavCostFactorFuncs.MaxCostFactorFunc))]
        internal static class TacticalNavCostFactorFuncs_MaxCostFactorFunc_Patch
        {
            private static void Postfix(ref float __result)
            {
                if (__result > MaxFirePathCostFactor)
                {
                    __result = MaxFirePathCostFactor;
                }
            }
        }
    }
}
