using HarmonyLib;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// A move-and-shoot (MoveAndShoot, TFTV's Peek and Shoot) is chosen by checking the shot with
    /// AIUtil.GetShootTarget from the planned spot. After the move, AIActionMoveAndAttack.GetAttackTarget asks again
    /// without a shooter position, and when that comes back empty vanilla logs "can't execute ... Ability target is
    /// null" and ends the unit's turn. A haven defender sniper lost two turns that way, peeking out of a basement at
    /// an Arthron it had been scored as able to hit (tester 2026-11-24).
    ///
    /// When the rebuilt target is empty, this asks again the way the evaluation did, from the unit's actual
    /// position, for the planned target first and then for any other known enemy, nearest first.
    /// </summary>
    internal static class TFTVAIAttackTargetFallback
    {
        [HarmonyPatch(typeof(AIActionMoveAndAttack), "GetAttackTarget")]
        internal static class AIActionMoveAndAttack_GetAttackTarget_Patch
        {
            private static void Postfix(TacticalAbility __0, TacAITarget __1, ref TacticalAbilityTarget __result)
            {
                try
                {
                    if (__result != null || !(__0 is ShootAbility shoot) || shoot.Weapon == null)
                    {
                        return;
                    }

                    TacticalActor actor = shoot.TacticalActor;
                    if (actor == null || actor.IsDead || actor.TacticalFaction == null || actor.TacticalFaction.IsControlledByPlayer)
                    {
                        return;
                    }

                    Weapon weapon = shoot.Weapon;
                    Vector3 from = actor.Pos;

                    TacticalActorBase planned = __1?.Actor;
                    if (planned != null && planned.IsAlive)
                    {
                        TacticalAbilityTarget again = Shot(weapon, planned, from);
                        if (again != null)
                        {
                            __result = again;
                            TFTVLogger.Always($"[AI shot fallback] {actor.DisplayName}: shot at {planned.DisplayName} rebuilt from its position after the move");
                            return;
                        }
                    }

                    IEnumerable<TacticalActorBase> enemies = actor.TacticalFaction.AIBlackboard
                        .GetEnemies(actor.AIActor.GetEnemyMask(ActorType.Combatant), true)
                        .Where(e => e != null && e != planned && e.IsAlive)
                        .OrderBy(e => (e.Pos - from).sqrMagnitude);

                    foreach (TacticalActorBase enemy in enemies)
                    {
                        TacticalAbilityTarget other = Shot(weapon, enemy, from);
                        if (other != null)
                        {
                            __result = other;
                            TFTVLogger.Always($"[AI shot fallback] {actor.DisplayName}: no shot at {planned?.DisplayName ?? "its target"} after the move; shoots {enemy.DisplayName} instead");
                            return;
                        }
                    }

                    TFTVLogger.Always($"[AI shot fallback] {actor.DisplayName}: no shot at {planned?.DisplayName ?? "its target"} or anyone else after the move to {from}");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static TacticalAbilityTarget Shot(Weapon weapon, TacticalActorBase enemy, Vector3 from)
            {
                return AIUtil.GetShootTarget(weapon, new TacticalAbilityTarget(enemy, (AttackType)0), from, null);
            }
        }
    }
}
