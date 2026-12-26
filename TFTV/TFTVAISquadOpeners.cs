using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Weapons;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    internal static partial class TFTVAISquadPlanner
    {
        #region weapon roles

        /// <summary>A gun that takes a good piece of armour off a burst (see <see cref="WeaponRoles"/>).</summary>
        internal static bool IsShreddingGun(Weapon weapon) => WeaponRoles.IsShredder(weapon);

        /// <summary>
        /// Which weapons the plan uses to open for the others (user, 2026-12-24): a Synedrion rifle fired at an armoured
        /// soldier before a team mate stunned them, five Pure shot a sniper to pieces before the flamethrower got there,
        /// and the snipers with Armour Break fired last. The task pass (TFTVAISquadTasks.cs) puts them in order.
        /// </summary>
        private static class WeaponRoles
        {
            /// <summary>Armour a whole burst can take off. Most rifles shred a point a round.</summary>
            private const float MinShredPerAttack = 10f;

            /// <summary>Range of its flamethrower (any burning cone it can fire), 0 without one.</summary>
            internal static float FlameRange(TacticalActor actor)
            {
                Weapon weapon = actor?.Equipments?.GetWeapons().FirstOrDefault(IsFlamethrower);
                return weapon != null ? RangeOf(weapon) : 0f;
            }

            internal static bool IsFlamethrower(Weapon weapon)
            {
                return weapon?.WeaponDef != null && weapon.IsUsable && weapon.HasCharges
                    && weapon.WeaponDef.DamagePayload.DamageDeliveryType == DamageDeliveryType.Cone
                    && weapon.GetDamagePayload()?.DamageKeywords != null
                    && weapon.GetDamagePayload().DamageKeywords.Any(k => k.DamageKeywordDef == TFTVMain.Shared.SharedDamageKeywords.BurningKeyword && k.Value > 0f);
            }

            /// <summary>A gun, not a grenade someone happens to carry: that made half the Pure count as shredders.</summary>
            internal static bool IsShredder(Weapon weapon)
            {
                if (!TFTVAICombatAbilities.SuppressAI.CanFire(weapon) || weapon.GetDamagePayload()?.DamageKeywords == null)
                {
                    return false;
                }

                DamagePayload payload = weapon.WeaponDef.DamagePayload;
                float rounds = Mathf.Max(1, payload.AutoFireShotCount) * Mathf.Max(1, payload.ProjectilesPerShot);

                return weapon.GetDamagePayload().DamageKeywords.Any(k => k.DamageKeywordDef == TFTVMain.Shared.SharedDamageKeywords.ShreddingKeyword
                    && k.Value * rounds >= MinShredPerAttack);
            }

            internal static float RangeOf(Weapon weapon)
            {
                float range = weapon.WeaponDef.EffectiveRange;

                if (range <= 0f || float.IsInfinity(range) || !TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(weapon))
                {
                    float payloadRange = weapon.WeaponDef.DamagePayload.Range;
                    range = payloadRange > 0f && !float.IsInfinity(payloadRange) ? payloadRange : Mathf.Max(1.5f, float.IsInfinity(range) ? 0f : range);
                }

                return range;
            }
        }

        #endregion
    }
}
