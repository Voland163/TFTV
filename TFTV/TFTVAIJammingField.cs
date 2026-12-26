using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Weapons;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// An infiltrator's Jamming Field makes half of what is fired within 10 m of it fail. The AI took half off every score of a
    /// unit already in the field, grenades and flames included, which it does nothing to, and the plan knew nothing of it:
    /// Helix was sent to kill Avaris from 1 m away and both bursts failed (playtest 2026-12-26). Judged by the spot now.
    /// </summary>
    internal static class TFTVAIJammingField
    {
        private static ApplyStatusAbilityDef _ability;
        private static GameTagDef _spitter;

        private static int _frame = -1;
        private static readonly Dictionary<object, List<KeyValuePair<Vector3, float>>> Fields = new Dictionary<object, List<KeyValuePair<Vector3, float>>>();

        /// <summary>Share of the shots with this weapon from this spot that go off.</summary>
        internal static float GoesOff(TacticalActor shooter, Weapon weapon, Vector3 spot)
        {
            if (shooter?.TacticalFaction == null || shooter.IsControlledByPlayer || weapon?.WeaponDef?.DamagePayload == null
                || weapon.WeaponDef.DamagePayload.DamageDeliveryType != DamageDeliveryType.DirectLine)
            {
                return 1f;
            }

            if (_ability == null)
            {
                _ability = TFTVMain.Main.DefCache.GetDef<ApplyStatusAbilityDef>("JammingFiled_AbilityDef");
                _spitter = TFTVMain.Main.DefCache.GetDef<GameTagDef>("SpitterWeapon_TagDef");
            }

            if (_ability == null || weapon.WeaponDef.Tags.Contains(_spitter))
            {
                return 1f;
            }

            foreach (KeyValuePair<Vector3, float> field in FieldsAgainst(shooter))
            {
                if ((field.Key - spot).sqrMagnitude <= field.Value * field.Value)
                {
                    return 1f - Chance / 100f;
                }
            }

            return 1f;
        }

        private static float Chance => (_ability.StatusDef as Tactical.Entities.Statuses.FumbleChanceStatusDef)?.FumbleChancePerc ?? 0f;

        private static List<KeyValuePair<Vector3, float>> FieldsAgainst(TacticalActor shooter)
        {
            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount;
                Fields.Clear();
            }

            if (!Fields.TryGetValue(shooter.TacticalFaction, out List<KeyValuePair<Vector3, float>> fields))
            {
                float range = _ability.TargetingDataDef.Origin.Range;
                Fields[shooter.TacticalFaction] = fields = TFTVAICombatAbilities.Stances.KnownEnemies(shooter)
                    .Where(e => e.GetAbilityWithDef<ApplyStatusAbility>(_ability) != null)
                    .Select(e => new KeyValuePair<Vector3, float>(e.Pos, range)).ToList();
            }

            return fields;
        }
    }
}
