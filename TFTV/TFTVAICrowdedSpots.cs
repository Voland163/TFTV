using HarmonyLib;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// Nothing in the AI's score of a firing spot counted who else stands around it. Vortexus could fire at Ruth from 14 m for
    /// 7 AP, and ran 19 AP to fire from 2 m, between six of the player's soldiers, for a slightly better hit chance; one of
    /// them killed it on the next turn (playtest 2026-12-26). MechaPrime did much the same on 2026-12-25. A shot or Overwatch
    /// with a gun counts for less the more enemies the walk there brings near.
    /// </summary>
    internal static class TFTVAICrowdedSpots
    {
        /// <summary>An enemy next to the spot counts 1, one this far off or further nothing.</summary>
        private const float Near = 8f;

        /// <summary>How hard each one counts: one next to it leaves 1 / 1.6 of the score, three 1 / 2.8.</summary>
        private const float Weight = 0.6f;

        private static int _frame = -1;
        private static readonly Dictionary<TacticalActor, List<TacticalActor>> Armed = new Dictionary<TacticalActor, List<TacticalActor>>();

        /// <summary>Known enemies that can do something about it next turn.</summary>
        private static List<TacticalActor> ArmedEnemies(TacticalActor actor)
        {
            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount;
                Armed.Clear();
            }

            if (!Armed.TryGetValue(actor, out List<TacticalActor> enemies))
            {
                Armed[actor] = enemies = TFTVAICombatAbilities.Stances.KnownEnemies(actor).OfType<TacticalActor>()
                    .Where(e => (TFTVAIBlastDanger.Explodes(e) || e.Equipments != null && e.Equipments.GetWeapons().Any(w => w != null && w.IsUsable)) && !TFTVAILowThreatTargets.IsLowThreat(e))
                    .ToList();
            }

            return enemies;
        }

        /// <summary>Going up to the target alone is no crowd, so it isn't counted.</summary>
        private static float CrowdAt(List<TacticalActor> enemies, TacticalActorBase target, Vector3 pos)
        {
            float crowd = 0f;

            foreach (TacticalActor enemy in enemies)
            {
                if (enemy != target)
                {
                    crowd += Mathf.Max(0f, 1f - Vector3.Distance(pos, enemy.Pos) / Near);
                }
            }

            return crowd;
        }

        /// <summary>What is left of a gun's score at a spot, next to where the unit is now.</summary>
        internal static float Factor(TacticalActor actor, Weapon weapon, TacticalActorBase target, Vector3 spot)
        {
            return TFTVAIHitChance.Covers(weapon) ? Factor(actor, target, spot) : 1f;
        }

        /// <summary>The same for a bash, which needs no gun.</summary>
        internal static float Factor(TacticalActor actor, TacticalActorBase target, Vector3 spot)
        {
            if (actor == null || actor.IsControlledByPlayer || !TFTVAICombatAbilities.PeekAndFallBackAI.IsRegularSoldier(actor))
            {
                return 1f;
            }

            List<TacticalActor> enemies = ArmedEnemies(actor);
            float there = CrowdAt(enemies, target, spot);

            return there <= 0f ? 1f : 1f / (1f + Weight * Mathf.Max(0f, there - CrowdAt(enemies, target, actor.Pos)));
        }

        /// <summary>For the log: a unit about to fire from among several enemies all the same.</summary>
        internal static void Log(TacticalActor actor, TacAITarget target)
        {
            if (actor == null || target == null || !target.IsPosValid || !(target.Equipment is Weapon weapon))
            {
                return;
            }

            float factor = Factor(actor, weapon, target.Actor, target.Pos);

            if (factor < 0.8f)
            {
                TFTVLogger.Always($"[AI spot] {actor.DisplayName} goes in among " + string.Join(", ", ArmedEnemies(actor)
                    .Where(e => e != target.Actor && Vector3.Distance(target.Pos, e.Pos) < Near)
                    .Select(e => $"{e.DisplayName} {Vector3.Distance(target.Pos, e.Pos):0}m")) + $", scored x{factor:0.00}");
            }
        }

        [HarmonyPatch(typeof(AIAttackPositionConsideration), "EvaluateWithShootAbility")]
        internal static class AIAttackPositionConsideration_EvaluateWithShootAbility_CrowdedSpots_Patch
        {
            public static void Postfix(Base.AI.IAIActor actor, Base.AI.IAITarget target, ref float __result)
            {
                try
                {
                    if (__result > 0f && target is TacAITarget aiTarget && aiTarget.Equipment is Weapon weapon && aiTarget.IsPosValid)
                    {
                        __result *= Factor(actor as TacticalActor, weapon, aiTarget.Actor, aiTarget.Pos);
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
