using Base.AI;
using Base.AI.Defs;
using Base.Core;
using Base.Defs;
using HarmonyLib;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.AI.TargetGenerators;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.StructuralTargets;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// "Dash, then shoot" looked for a line of fire at every enemy from every tile a Dash reaches, a hundred tiles against
    /// the seven or so "walk, then shoot" looks at: 3.5 of the 6.8 seconds Anu's thirteen units thought for in a turn
    /// (measured 2026-12-26). Now a quick look at all of them, one line to the nearest enemies, range and cover, picks the
    /// few that are looked at properly. The same goes for a leap before a shot and for walking up to disrupt somebody; an
    /// advance, which looks at two or three hundred tiles, leaves out most of those in the open and some of those along a wall.
    /// </summary>
    internal static class TFTVAIDashShots
    {
        private const int SpotsLookedAt = 14;
        private const int WalkingSpotsLookedAt = 30;
        private const int EnemiesLookedAt = 6;
        private const float WithoutLine = 0.05f;

        /// <summary>A line to a structure ends short of its own walls.</summary>
        private const float StructureDepth = 1.5f;

        /// <summary>No line from the middle of the tile, but it can lean out from behind the cover there.</summary>
        private const float RoundTheCorner = 0.5f;

        /// <summary>An advance with fewer tiles than this looks at all of them.</summary>
        private const int ManyTiles = 80;

        private enum Cut
        {
            Best,
            BestOfWalk,
            BestToWatch,
            Nearest,
            Thin
        }

        private static readonly Dictionary<BaseDef, Cut> Zones = new Dictionary<BaseDef, Cut>();

        /// <summary>Other actions share these tiles: they keep all of them.</summary>
        internal static void CreateDefs()
        {
            OwnZone("DashAndShoot_AIActionDef", "5b3f2c0e-8d41-4b7e-9c55-7a1f0e6d2b94", Cut.Best);
            OwnZone("LeapAndAttack_AIActionDef", "0c9f4a7d-61be-4e02-8f3a-d25b7c1e9a60", Cut.Best);
            OwnZone("MoveAndDoSilence_AIActionDef", "e27a5d18-3b9c-4f64-a0d7-48c6f1b2e573", Cut.Best);
            OwnZone("MoveAndShoot_AIActionDef", "3a8e0b57-c46d-4d19-92f8-5e7b1d0a6c34", Cut.BestOfWalk);
            OwnZone("BC_MoveAndShoot_AIActionDef", "b7f4c2d9-1e85-4a3b-8c60-f93d2a5e7016", Cut.BestOfWalk);
            OwnZone("TFTV_MoveAndSuppress_AIActionDef", "6c1f9e84-0b73-4da5-a2e7-8f4b3c5d1609", Cut.BestOfWalk);
            OwnZone("Dash_AIActionDef", "f18c3b6a-2d95-47e0-8b4c-e60a9d7f1c52", Cut.Nearest);
            OwnZone("Overwatch_AIActionDef", "d52a7e19-4c8b-4f06-9e31-b06f8d7c2a45", Cut.BestToWatch);
            OwnZone("Advance_Normal_AIActionDef", "94d1b6e3-7f2a-4c58-b1e9-0a6d3c8f5721", Cut.Thin);
        }

        private static void OwnZone(string actionName, string guid, Cut cut)
        {
            try
            {
                AIActionDef action = TFTVMain.Main.DefCache.GetDef<AIActionDef>(actionName);
                AITargetEvaluation tiles = action.Evaluations.FirstOrDefault(e => e.TargetGeneratorDef is AIActorMovementZoneTargetGeneratorDef
                    || e.TargetGeneratorDef is AIActorRangeZoneTargetGeneratorDef);

                if (tiles == null)
                {
                    TFTVLogger.Always($"TFTV AI: no tiles to pick from in {actionName}");
                    return;
                }

                AITargetGeneratorDef zone = Helper.CreateDefFromClone(tiles.TargetGeneratorDef, guid,
                    "TFTV_" + actionName.Replace("_AIActionDef", "_Zone_AITargetGeneratorDef"));
                tiles.TargetGeneratorDef = zone;
                Zones[zone] = cut;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        [HarmonyPatch]
        private static class AIZoneTargetGenerators_FillTargets_FewerTiles_patch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(AIActorMovementZoneTargetGenerator), nameof(AIActorMovementZoneTargetGenerator.FillTargets));
                yield return AccessTools.Method(typeof(AIActorRangeZoneTargetGenerator), nameof(AIActorRangeZoneTargetGenerator.FillTargets));
            }

            private static void Postfix(AITargetGenerator __instance, IAIActor actor, IList<AIScoredTarget> targets, ref IEnumerator<NextUpdate> __result)
            {
                if (__instance.BaseDef != null && Zones.TryGetValue(__instance.BaseDef, out Cut cut) && actor is TacticalActor unit && targets != null)
                {
                    __result = Fewer(__result, unit, targets, cut);
                }
            }
        }

        private static IEnumerator<NextUpdate> Fewer(IEnumerator<NextUpdate> original, TacticalActor unit, IList<AIScoredTarget> targets, Cut cut)
        {
            int before = targets.Count;

            while (original.MoveNext())
            {
                yield return original.Current;
            }

            if (cut == Cut.Thin)
            {
                Thin(unit, targets, before);
            }
            else
            {
                Pick(unit, targets, before, cut == Cut.Best || cut == Cut.Nearest ? SpotsLookedAt : WalkingSpotsLookedAt, cut != Cut.BestToWatch, cut == Cut.Nearest);
            }
        }

        private static void Thin(TacticalActor unit, IList<AIScoredTarget> targets, int before)
        {
            try
            {
                if (targets.Count - before <= ManyTiles)
                {
                    return;
                }

                float height = unit.TacticalPerception.Height;
                Dictionary<AIScoredTarget, int> covers = new Dictionary<AIScoredTarget, int>();

                for (int i = before; i < targets.Count; i++)
                {
                    if (targets[i].Target is TacAITarget spot)
                    {
                        covers[targets[i]] = unit.Map.GetCoversAround(spot.Pos, height, true).Count;
                    }
                }

                bool manyCovered = covers.Values.Count(c => c > 0) > ManyTiles;

                for (int i = targets.Count - 1; i >= before; i--)
                {
                    if (!(targets[i].Target is TacAITarget spot) || (spot.Pos - unit.Pos).sqrMagnitude <= 0.25f)
                    {
                        continue;
                    }

                    int x = Mathf.FloorToInt(spot.Pos.x), z = Mathf.FloorToInt(spot.Pos.z);
                    int around = covers[targets[i]];

                    // In the open one tile in four; along a wall every other one; a corner always.
                    bool keep = around == 0 ? (x & 1) == 0 && (z & 1) == 0 : around > 1 || !manyCovered || ((x + z) & 1) == 0;

                    if (!keep)
                    {
                        targets.RemoveAt(i);
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static void Pick(TacticalActor unit, IList<AIScoredTarget> targets, int before, int most, bool forTask, bool closeIn)
        {
            try
            {
                if (targets.Count - before <= most)
                {
                    return;
                }

                List<TacticalActorBase> enemies = unit.TacticalFaction.AIBlackboard.GetEnemies(unit.AIActor.GetEnemyMask(ActorType.Combatant))
                    .Where(e => e != null && e.IsAlive).OrderBy(e => (e.Pos - unit.Pos).sqrMagnitude).Take(EnemiesLookedAt).ToList();

                // With a task only the enemy it is about counts.
                if (forTask && TFTVAISquadPlanner.TaskTarget(unit) is TacticalActor planned && planned.IsAlive)
                {
                    enemies = new List<TacticalActorBase> { planned };
                }

                // An attacker with nobody left to look for goes for the structures.
                if (enemies.Count == 0)
                {
                    enemies.AddRange(TFTVAISquadPlanner.Scouting.RaidTargets(unit));
                }

                if (enemies.Count == 0)
                {
                    return;
                }

                List<Vector3> heads = enemies.Select(e => e is StructuralTarget ? e.GetAimPoint().position : e.TacticalPerceptionBase.GetVisionPointAt(e.Pos)).ToList();
                List<AIScoredTarget> found = targets.Skip(before).ToList();
                HashSet<AIScoredTarget> kept = new HashSet<AIScoredTarget>();

                // The plan has looked properly at this one already: it stays, with the tiles next to it.
                Vector3? planSpot = TFTVAISquadPlanner.TaskSpot(unit);

                foreach (IGrouping<Equipment, AIScoredTarget> gun in found.GroupBy(t => (t.Target as TacAITarget)?.Equipment))
                {
                    float range = closeIn ? 3f : Mathf.Max(5f, (gun.Key as Weapon)?.WeaponDef.EffectiveRange ?? 20f);
                    kept.UnionWith(gun.OrderByDescending(t => Rough(unit, t.Target as TacAITarget, enemies, heads, range)).Take(most));
                    kept.UnionWith(gun.Where(t => t.Target is TacAITarget spot && ((spot.Pos - unit.Pos).sqrMagnitude < 0.25f
                        || planSpot.HasValue && (spot.Pos - planSpot.Value).sqrMagnitude < 2.5f)));
                }

                for (int i = targets.Count - 1; i >= before; i--)
                {
                    if (!kept.Contains(targets[i]))
                    {
                        targets.RemoveAt(i);
                    }
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static float Rough(TacticalActor unit, TacAITarget spot, List<TacticalActorBase> enemies, List<Vector3> heads, float range)
        {
            if (spot == null)
            {
                return 0f;
            }

            Vector3 eye = unit.TacticalPerceptionBase.GetVisionPointAt(spot.Pos);
            float best = 0f;

            for (int i = 0; i < enemies.Count; i++)
            {
                float distance = Vector3.Distance(spot.Pos, enemies[i].Pos);
                float cover = TFTVAICombatAbilities.Stances.CoverToward(unit, spot.Pos, enemies[i].Pos);
                bool line = !Physics.Linecast(eye, enemies[i] is StructuralTarget ? Vector3.MoveTowards(heads[i], eye, StructureDepth) : heads[i], UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore);
                float worth = (line ? 1f : cover > 0.4f ? RoundTheCorner : WithoutLine) * (distance <= range ? 1f : range / distance) * (1f + 0.3f * cover);

                best = Mathf.Max(best, worth);
            }

            return best - 0.005f * spot.PathLength;
        }
    }
}
