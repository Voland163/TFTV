using Base.AI;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Considerations;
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
    /// Flamethrowers that try for more than one enemy (user, 2026-12-24).
    ///
    /// The game counts who stands in the cone, walls or not, and a second enemy does no more than double a score in which
    /// cover and distance weigh as much. This counts only those the flames can get to and makes each further one worth more
    /// than the first.
    ///
    /// It is always pointed at somebody. Pointing it at a spot between two of them hurt nobody in two bursts out of three
    /// (53 of 53 at somebody did; user, 2026-12-25).
    /// </summary>
    internal static class TFTVAIFlames
    {
        /// <summary>What each enemy after the first adds to the worth of all of them.</summary>
        private const float ExtraEnemyBonus = 0.4f;

        /// <summary>Flames that take this share of an enemy's health are worth all of it; fewer, less and less.</summary>
        private const float GoodHarm = 0.4f;
        private const float LeastHarmWorth = 0.1f;
        private const float KillsWorth = 1.25f;

        /// <summary>With no weapon it can use (a spider drone among them) it is no reason to spend the flames there.</summary>
        private const float UnarmedWorth = 0.4f;

        private const float ChestHeight = 1f;

        /// <summary>Beyond twice the cone's own angle no aim takes in both.</summary>
        private const float AngleMargin = 5f;

        /// <summary>
        /// The game's own way to aim at somebody from a spot. Given the place they stand on as well, the weapon found nothing to
        /// aim at in half the cases (playtests up to 2026-12-25).
        /// </summary>
        private static TacticalAbilityTarget StraightAt(Weapon weapon, TacticalActorBase enemy, Vector3 from)
        {
            return AIUtil.GetShootTarget(weapon, new TacticalAbilityTarget(enemy, AttackType.Regular), from, null);
        }

        private static List<TacticalActorBase> Burnt(TacticalActor actor, Weapon weapon, TacticalAbilityTarget aim, out bool friend)
        {
            Vector3 from = aim.ShootFromPos + Vector3.up * ChestHeight;
            friend = false;
            List<TacticalActorBase> burnt = new List<TacticalActorBase>();

            foreach (TacticalActorBase hit in AIUtil.GetAffectedTargetsByShooting(aim.ShootFromPos, actor, weapon, aim, null))
            {
                if (hit == null || hit == actor || !hit.IsAlive || burnt.Contains(hit)
                    || Physics.Linecast(from, hit.Pos + Vector3.up * ChestHeight, UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }

                FactionRelation relation = actor.RelationTo(hit);
                friend |= relation == FactionRelation.Friend;

                if (relation == FactionRelation.Enemy)
                {
                    burnt.Add(hit);
                }
            }

            // The one it can be aimed at burns, whatever stands between their chests: Elros lost 66 HP to a burst that was
            // to reach nobody (playtest 2026-12-25).
            TacticalActorBase aimedAt = aim.GetTargetActor();

            if (aimedAt != null && aimedAt.IsAlive && !burnt.Contains(aimedAt) && actor.RelationTo(aimedAt) == FactionRelation.Enemy)
            {
                burnt.Insert(0, aimedAt);
            }

            return burnt;
        }

        /// <summary>
        /// How often over the burn hurts: once in the attack and about as much again as it burns on (Iskra, 240 HP: 83 at once and
        /// 51 at the start of the next turn). Vehicles don't catch fire, and somebody already burning gains less from it.
        /// </summary>
        internal static float BurnTimes(TacticalActorBase enemy)
        {
            return !(enemy is TacticalActor actor) || TFTVFireRework.IsImmuneToBurning(actor) ? 1f : TFTVFireRework.GetBurning(actor) != null ? 1.5f : 2f;
        }

        /// <summary>
        /// What the flames do to it, as a share of the worth of burning it. Only whether they got through its armour at all used
        /// to count: Infinity burned the ASPIDA twice for 22 of its 700 HP, with a wounded assault next to them (playtest
        /// 2026-12-25).
        /// </summary>
        private static float Harm(Weapon weapon, TacticalActorBase enemy)
        {
            float fire = weapon.GetDamagePayload().DamageKeywords
                .Where(k => k?.DamageKeywordDef == TFTVMain.Shared.SharedDamageKeywords.BurningKeyword).Sum(k => k.Value);
            float health = Mathf.Max(1f, enemy.Health);
            float damage = Mathf.Max(0f, fire - Mathf.Max(0f, enemy.GetAverageArmor())) * BurnTimes(enemy);
            float harm = damage >= health ? KillsWorth : Mathf.Lerp(LeastHarmWorth, 1f, damage / health / GoodHarm);

            bool armed = !(enemy is TacticalActor actor) || (actor.Equipments != null && actor.Equipments.GetWeapons().Any(w => w != null && w.IsUsable));
            return armed ? harm : harm * UnarmedWorth;
        }

        private static float Worth(TacticalActor actor, Weapon weapon, AINonHealthDamageAttackPositionConsiderationDef def, TacticalActorBase enemy)
        {
            if (TFTVAILowThreatTargets.LeftAlone(actor.TacticalFaction, enemy)
                || (def.DamageTypeStatusDef != null && enemy.Status != null && enemy.Status.HasStatus(def.DamageTypeStatusDef)))
            {
                return 0f;
            }

            return AIUtil.GetEnemyWeight(actor.TacticalFaction.AIBlackboard, enemy) * Harm(weapon, enemy);
        }

        private static float WorthOfAll(TacticalActor actor, Weapon weapon, AINonHealthDamageAttackPositionConsiderationDef def, List<TacticalActorBase> enemies)
        {
            List<float> worths = enemies.Select(e => Worth(actor, weapon, def, e)).Where(w => w > 0f).ToList();
            return worths.Sum() * (1f + ExtraEnemyBonus * Mathf.Max(0, worths.Count - 1));
        }

        /// <summary>For the log: who the flames about to be fired should reach.</summary>
        internal static void LogChoice(TacticalActor actor, TacAITarget target)
        {
            if (!(target?.Equipment is Weapon weapon) || target.Actor == null || !TFTVAISquadPlanner.IsLoadedFlamethrower(weapon))
            {
                return;
            }

            TacticalAbilityTarget aim = target.TacticalAbilityTarget ?? StraightAt(weapon, target.Actor, target.Pos);

            if (aim == null)
            {
                TFTVLogger.Always($"[AI flames] {actor.DisplayName} goes for {target.Actor.DisplayName}, but nothing to aim at was found from {target.Pos}");
            }
            else
            {
                List<TacticalActorBase> burnt = Burnt(actor, weapon, aim, out _);
                TFTVLogger.Always($"[AI flames] {actor.DisplayName} goes for {burnt.Count} ({string.Join(", ", burnt.Select(b => $"{b.DisplayName}, {(float)b.Health:0} HP, harm x{Harm(weapon, b):0.00}"))})" +
                    $"");
            }
        }

        [HarmonyPatch(typeof(AINonHealthDamageAttackPositionConsideration), nameof(AINonHealthDamageAttackPositionConsideration.Evaluate))]
        internal static class AINonHealthDamageAttackPositionConsideration_Evaluate_Flames_patch
        {
            // Before the squad's weights are applied to the score.
            [HarmonyPriority(Priority.First)]
            public static void Postfix(AINonHealthDamageAttackPositionConsideration __instance, IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    if (__result <= 0f || !(actor is TacticalActor unit) || !(target is TacAITarget aiTarget) || aiTarget.Actor == null
                        || !(aiTarget.Equipment is Weapon weapon) || !TFTVAISquadPlanner.IsLoadedFlamethrower(weapon))
                    {
                        return;
                    }

                    DamagePayload payload = weapon.GetDamagePayload();
                    Vector3 way = aiTarget.Actor.Pos - aiTarget.Pos;
                    float widest = 2f * Mathf.Atan2(payload.ConeRadius, Mathf.Max(1f, payload.Range)) * Mathf.Rad2Deg + AngleMargin;

                    List<TacticalActorBase> near = unit.TacticalFaction.AIBlackboard.GetEnemies(unit.AIActor.GetEnemyMask(ActorType.All))
                        .Where(e => e != null && e != aiTarget.Actor && e.IsAlive && (e.Pos - aiTarget.Pos).magnitude <= payload.Range + 0.5f
                            && ((e.Pos - aiTarget.Pos).magnitude < 1.5f || Vector3.Angle(e.Pos - aiTarget.Pos, way) <= widest))
                        .ToList();

                    // One enemy: the game's own score, by what the flames do to it.
                    float alone = __result * Harm(weapon, aiTarget.Actor);

                    if (near.Count == 0)
                    {
                        __result = alone;
                        return;
                    }

                    AINonHealthDamageAttackPositionConsiderationDef def = __instance.Def;
                    TacticalAbilityTarget straight = StraightAt(weapon, aiTarget.Actor, aiTarget.Pos);

                    if (straight == null)
                    {
                        __result = alone;
                        return;
                    }

                    float best = WorthOfAll(unit, weapon, def, Burnt(unit, weapon, straight, out bool friend));

                    if (friend)
                    {
                        best = 0f;
                    }

                    if (best <= 0f)
                    {
                        __result = alone;
                        return;
                    }

                    // One enemy scores a third of its weight, as in the game.
                    __result = best / Mathf.Max(1, def.MaxEnemies - def.MinEnemies);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
