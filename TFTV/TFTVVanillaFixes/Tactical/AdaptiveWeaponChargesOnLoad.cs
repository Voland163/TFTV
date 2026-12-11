using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Weapons grown from a mutation (the Mutoid worm and grenade arms, AdaptiveWeaponStatus) are not in a tactical
    /// save. Loading rebuilds them: AdaptiveWeaponStatus.OnApply adds a new weapon from the def, with an empty
    /// magazine, and nothing fills it (a unit only gets TacticalItem.ReloadForFree when it enters play at mission
    /// start). TFTV gives the worm launchers 5 charges and a free-reload magazine, so after any load in a mission the
    /// launcher was empty: a player fired one fireworm, loaded the quicksave, and had none left (bug report
    /// 2026-12-09, v1.1.4.7, Mutoid_Arm_FireWorm_WeaponDef).
    ///
    /// TFTV's tactical save now keeps each mutation weapon's charges (actor name + weapon def). On load the new weapon
    /// is filled as at mission start, then cut back to the saved count once TFTV's save data is in. Saves made before
    /// this have no record and keep a full weapon.
    /// </summary>
    internal static class AdaptiveWeaponChargesOnLoad
    {
        private static readonly MethodInfo CurrentlyDeserializingGetter = AccessTools.PropertyGetter(typeof(TacStatus), "CurrentlyDeserializing");

        /// <summary>Charges read from TFTV's save data, waiting for the level to be ready.</summary>
        private static Dictionary<string, int> _pending = new Dictionary<string, int>();

        private static string Key(TacticalActor actor, TacticalItemDef def) => $"{actor.name}|{def.Guid}";

        /// <summary>A weapon with magazines that only a mutation status gives.</summary>
        private static bool Tracked(Equipment equipment, HashSet<TacticalItemDef> adaptiveDefs)
        {
            return equipment is Weapon weapon && weapon.TacticalItemDef != null && adaptiveDefs.Contains(weapon.TacticalItemDef)
                && weapon.TacticalItemDef.ChargesMax > 0 && weapon.TacticalItemDef.CompatibleAmmunition != null
                && weapon.TacticalItemDef.CompatibleAmmunition.Length > 0;
        }

        private static HashSet<TacticalItemDef> AdaptiveDefs(TacticalActor actor)
        {
            return new HashSet<TacticalItemDef>(actor.Status?.GetStatuses<AdaptiveWeaponStatus>()
                .Select(s => (TacticalItemDef)s.AdaptiveWeaponStatusDef?.WeaponDef).Where(d => d != null) ?? Enumerable.Empty<TacticalItemDef>());
        }

        /// <summary>For TFTV's tactical save: charges of every mutation weapon in play.</summary>
        internal static Dictionary<string, int> Record(TacticalLevelController level)
        {
            Dictionary<string, int> charges = new Dictionary<string, int>();

            try
            {
                foreach (TacticalActor actor in level?.Map?.GetActors<TacticalActor>() ?? Enumerable.Empty<TacticalActor>())
                {
                    if (actor?.Equipments == null || !actor.IsAlive)
                    {
                        continue;
                    }

                    HashSet<TacticalItemDef> adaptiveDefs = AdaptiveDefs(actor);

                    foreach (Equipment equipment in actor.Equipments.Equipments.Where(e => Tracked(e, adaptiveDefs)))
                    {
                        charges[Key(actor, equipment.TacticalItemDef)] = equipment.CommonItemData.CurrentCharges;
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }

            return charges;
        }

        /// <summary>From TFTV's tactical save; applied in <see cref="ApplyPending"/>.</summary>
        internal static void Load(Dictionary<string, int> charges)
        {
            _pending = charges != null ? new Dictionary<string, int>(charges) : new Dictionary<string, int>();
        }

        /// <summary>At tactical start: cuts rebuilt mutation weapons back to the charges they had when saved.</summary>
        internal static void ApplyPending(TacticalLevelController level)
        {
            if (_pending.Count == 0)
            {
                return;
            }

            try
            {
                foreach (TacticalActor actor in level?.Map?.GetActors<TacticalActor>() ?? Enumerable.Empty<TacticalActor>())
                {
                    if (actor?.Equipments == null)
                    {
                        continue;
                    }

                    HashSet<TacticalItemDef> adaptiveDefs = AdaptiveDefs(actor);

                    foreach (Equipment equipment in actor.Equipments.Equipments.Where(e => Tracked(e, adaptiveDefs)).ToList())
                    {
                        if (!_pending.TryGetValue(Key(actor, equipment.TacticalItemDef), out int saved))
                        {
                            continue;
                        }

                        int before = equipment.CommonItemData.CurrentCharges;
                        int delta = saved - before;

                        if (delta != 0)
                        {
                            equipment.CommonItemData.ModifyCharges(delta, false);
                        }

                        TFTVLogger.Always($"[AdaptiveWeapon] {actor.DisplayName} {equipment.TacticalItemDef.name}: {before} -> {equipment.CommonItemData.CurrentCharges} charges (saved {saved})");
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
            finally
            {
                _pending.Clear();
            }
        }

        [HarmonyPatch(typeof(AdaptiveWeaponStatus), nameof(AdaptiveWeaponStatus.OnApply))]
        internal static class AdaptiveWeaponStatus_OnApply_FillOnLoad_Patch
        {
            private static void Postfix(AdaptiveWeaponStatus __instance)
            {
                try
                {
                    if (!(CurrentlyDeserializingGetter?.Invoke(__instance, null) is bool deserializing) || !deserializing)
                    {
                        return;
                    }

                    TacticalActor actor = __instance.TacticalActor;
                    TacticalItemDef def = __instance.AdaptiveWeaponStatusDef?.WeaponDef;

                    if (actor?.Equipments == null || def == null || def.ChargesMax <= 0)
                    {
                        return;
                    }

                    // The weapon this status just added; fill it as a unit entering play would be.
                    Equipment weapon = actor.Equipments.Equipments.LastOrDefault(e => e.TacticalItemDef == def);

                    if (weapon == null)
                    {
                        return;
                    }

                    int before = weapon.CommonItemData.CurrentCharges;
                    weapon.ReloadForFree();
                    TFTVLogger.Always($"[AdaptiveWeapon] {actor.name} {def.name} rebuilt on load: {before} -> {weapon.CommonItemData.CurrentCharges} charges");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
