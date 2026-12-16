using Base.AI.Defs;
using Base.Defs;
using HarmonyLib;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.AI.TargetGenerators;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    internal partial class TFTVAICombatAbilities
    {
        /// <summary>
        /// Harsh Attrition: an Arthron whose arm gun has run dry, with no other attack (a melee claw, another loaded
        /// gun; the head spitter doesn't count), leaves the battlefield and comes back the turn after it got away, its
        /// gun full - the same way a human or Triton whose weapon was destroyed does
        /// (<see cref="TFTVHarshAttrition.DisarmedReturn"/>: once per mission, above half its HP, someone of its side
        /// still on the map).
        ///
        /// Tester 2026-12-12 (NJ haven defence): an Arthron Tyrant fired its six bursts by turn 3, then spent three
        /// turns with 18 AP walking around and ended up next to a soldier without shooting. Arthrons can't reload.
        ///
        /// Leaving is the bottle test's rout (<see cref="BottleTest"/>: flee weight, to an exit zone of its side, one
        /// made on its deploy zone farthest from the player if the map has none, then the exit-mission ability). Before
        /// the Arthron's turn is evaluated it gets the exit ability, the exit zone and the disarmed record with its gun.
        /// While the gun is empty its other moves exit early, so it doesn't walk back toward the squad; if the rout has
        /// nowhere to go, <c>TFTV_EmptyGunRetreat_AIActionDef</c> moves it out of sight of the enemies it knows.
        /// </summary>
        internal static class EmptyGunRetreat
        {
            private const float RetreatWeight = 900f;

            /// <summary>Distance from the nearest known enemy at which a hidden spot scores full.</summary>
            private const float FarEnough = 30f;

            internal static AIActionMoveToPositionDef RetreatActionDef;

            private static AIHasEquipmentConsiderationDef _shouldRetreatDef;
            private static AIHasEquipmentConsiderationDef _notEmptyGunDef;
            private static AIRoofAboveConsiderationDef _retreatSpotDef;

            private static ClassTagDef _arthronTag;
            private static GameTagDef _spitterTag;

            private static readonly HashSet<TacticalActor> RetreatedThisTurn = new HashSet<TacticalActor>();
            private static readonly HashSet<TacticalActor> Prepared = new HashSet<TacticalActor>();

            #region defs

            internal static void CreateDefs()
            {
                try
                {
                    _arthronTag = DefCache.GetDef<ClassTagDef>("Crabman_ClassTagDef");
                    _spitterTag = DefCache.GetDef<GameTagDef>("SpitterWeapon_TagDef");

                    AIHasEquipmentConsiderationDef hasGun = DefCache.GetDef<AIHasEquipmentConsiderationDef>("HasGun_AIConsiderationDef");
                    AIRoofAboveConsiderationDef roof = DefCache.GetDef<AIRoofAboveConsiderationDef>("RoofAbove_AIConsiderationDef");

                    _shouldRetreatDef = Helper.CreateDefFromClone(hasGun, "2857d7ca-7f10-409f-bbe8-54b8a0f90a10", "TFTV_EmptyGunShouldRetreat_AIConsiderationDef");
                    _notEmptyGunDef = Helper.CreateDefFromClone(hasGun, "3fb4a918-5f37-41b4-9e5c-28d76da46ead", "TFTV_NotEmptyGun_AIConsiderationDef");
                    _retreatSpotDef = Helper.CreateDefFromClone(roof, "c4cf809c-899e-44c0-a6a3-890a8aaf74e3", "TFTV_EmptyGunRetreatSpot_AIConsiderationDef");

                    RetreatActionDef = Helper.CreateDefFromClone(
                        DefCache.GetDef<AIActionMoveToPositionDef>("MoveToSafePosition_AIActionDef"),
                        "0e31fcbd-6fae-42cc-a2f3-38531e6fad22",
                        "TFTV_EmptyGunRetreat_AIActionDef");

                    RetreatActionDef.Weight = RetreatWeight;
                    RemoveConsiderations(RetreatActionDef, typeof(AIVisibleEnemiesConsiderationDef));
                    PeekAndFallBackAI.AddEarlyExit(RetreatActionDef, _shouldRetreatDef);

                    AITargetEvaluation positions = RetreatActionDef.Evaluations[0];

                    AIActorMovementZoneTargetGeneratorDef zone = Helper.CreateDefFromClone(
                        (AIActorMovementZoneTargetGeneratorDef)positions.TargetGeneratorDef,
                        "765f9428-41b3-4e37-8a63-b30721434f1e",
                        "TFTV_EmptyGunRetreatZone_AITargetGeneratorDef");

                    zone.ZoneRange = 1f;
                    zone.IncludeSelfActorPosition = false;
                    positions.TargetGeneratorDef = zone;

                    List<AIAdjustedConsideration> considerations = new List<AIAdjustedConsideration>
                    {
                        new AIAdjustedConsideration { Consideration = _retreatSpotDef, ScoreCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f) }
                    };

                    AIAdjustedConsideration spread = positions.Considerations.FirstOrDefault(c => c.Consideration is AISpreadConsiderationDef);

                    if (spread != null)
                    {
                        considerations.Add(spread);
                    }

                    positions.Considerations = considerations.ToArray();

                    int templates = 0;
                    HashSet<AIActionDef> gated = new HashSet<AIActionDef>();

                    foreach (AIActionsTemplateDef template in TFTVMain.Repo.GetAllDefs<AIActionsTemplateDef>()
                        .Where(t => t.ActionDefs != null && t.ActionDefs.Any(a => a != null && a.name.StartsWith("Crabman_"))))
                    {
                        if (!template.ActionDefs.Contains(RetreatActionDef))
                        {
                            template.ActionDefs = template.ActionDefs.Append(RetreatActionDef).ToArray();
                            templates++;
                        }

                        // Panic and flee keep running as in vanilla.
                        foreach (AIActionDef move in template.ActionDefs.Where(a => a is AIActionMoveToPositionDef && a != RetreatActionDef
                            && !a.name.Contains("Panic") && !a.name.Contains("Flee")))
                        {
                            if (gated.Add(move) && (move.EarlyExitConsiderations == null || !move.EarlyExitConsiderations.Any(c => c.Consideration == _notEmptyGunDef)))
                            {
                                PeekAndFallBackAI.AddEarlyExit(move, _notEmptyGunDef);
                            }
                        }
                    }

                    TFTVLogger.Always($"TFTV AI: empty-gun retreat added to {templates} Arthron templates; {gated.Count} move actions wait while the gun is empty");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            internal static bool TryScoreGate(BaseDef def, TacticalActor actor, out float score)
            {
                score = 0f;

                if (def == null || _shouldRetreatDef == null || (def != _shouldRetreatDef && def != _notEmptyGunDef))
                {
                    return false;
                }

                try
                {
                    bool empty = actor != null && IsEmptyGunned(actor);

                    if (def == _notEmptyGunDef)
                    {
                        score = empty ? 0f : 1f;
                    }
                    else
                    {
                        score = empty && !RetreatedThisTurn.Contains(actor) && Stances.KnownEnemies(actor).Any() ? 1f : 0f;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    score = def == _notEmptyGunDef ? 1f : 0f;
                }

                return true;
            }

            internal static bool TryScorePosition(BaseDef def, TacticalActor actor, TacAITarget target, out float score)
            {
                score = 1f;

                if (def == null || _retreatSpotDef == null || def != _retreatSpotDef)
                {
                    return false;
                }

                try
                {
                    score = actor != null && target != null ? RetreatSpot(actor, target.Pos) : 0f;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    score = 0f;
                }

                return true;
            }

            #endregion

            #region rules

            /// <summary>
            /// Out of sight of every known enemy, farther from the nearest the better; a spot in view scores little, and
            /// one whose walk crosses an Overwatch nothing.
            /// </summary>
            private static float RetreatSpot(TacticalActor actor, Vector3 pos)
            {
                List<TacticalActorBase> enemies = Stances.KnownEnemies(actor).ToList();

                if (enemies.Count == 0 || Stances.CrossesOverwatch(actor, pos))
                {
                    return 0f;
                }

                float nearest = enemies.Min(e => Stances.FlatDistance(pos, e.Pos));
                float far = Mathf.Clamp01(nearest / FarEnough);
                bool seen = enemies.Any(e => Stances.CanSee(e, actor, pos));

                return seen ? 0.1f * far : 0.5f + 0.5f * far;
            }

            /// <summary>
            /// With Harsh Attrition on, an AI-run Arthron on the map with a usable gun that is out of charges, and no
            /// other attack: no loaded gun but the head spitter, no melee weapon.
            /// </summary>
            internal static bool IsEmptyGunned(TacticalActor actor)
            {
                return EmptyGun(actor) != null;
            }

            /// <summary>The empty gun that makes it leave; null if it doesn't.</summary>
            private static Weapon EmptyGun(TacticalActor actor)
            {
                if (!TFTVHarshAttrition.IsEnabled || actor == null || !actor.IsAlive || actor.IsEvacuated || actor.TacticalFaction == null
                    || actor.TacticalFaction.IsControlledByPlayer || _arthronTag == null || actor.GameTags == null
                    || !actor.GameTags.Contains(_arthronTag) || actor.Equipments == null)
                {
                    return null;
                }

                Weapon empty = null;

                foreach (Weapon weapon in actor.Equipments.GetWeapons())
                {
                    if (weapon?.WeaponDef == null || !weapon.IsUsable || IsSpitter(weapon))
                    {
                        continue;
                    }

                    if (weapon.InfiniteCharges || weapon.HasCharges)
                    {
                        return null;
                    }

                    if (empty == null && PeekAndFallBackAI.IsGun(weapon) && weapon.ChargesMax > 0)
                    {
                        empty = weapon;
                    }
                }

                return empty;
            }

            internal static bool IsSpitter(Weapon weapon)
            {
                return _spitterTag != null && weapon?.WeaponDef != null && weapon.WeaponDef.Tags.Contains(_spitterTag);
            }

            /// <summary>
            /// Before its turn is evaluated: an empty-gunned Arthron gets the disarmed record with its gun (so it comes
            /// back with it filled), the exit ability and an exit zone for its side.
            /// </summary>
            internal static void BeforeEvaluation(TacticalActor actor)
            {
                Weapon gun = EmptyGun(actor);

                if (gun == null)
                {
                    return;
                }

                TFTVHarshAttrition.DisarmedReturn.MarkEmptyGun(actor, gun);

                if (Prepared.Add(actor))
                {
                    TFTVLogger.Always($"TFTV AI empty gun: {actor.DisplayName}'s {gun.WeaponDef.name} is empty and it has no other attack; it leaves the battlefield to come back with it full");
                }

                BottleTest.PrepareOneToRun(actor);
            }

            /// <summary>The bottle test's rout takes it: empty-gunned, with its exit ability.</summary>
            internal static bool Leaves(TacticalActor actor)
            {
                return IsEmptyGunned(actor);
            }

            internal static bool RecordMove(AIActionDef actionDef, TacticalActor actor, TacAITarget target)
            {
                if (RetreatActionDef == null || actionDef != RetreatActionDef)
                {
                    return false;
                }

                RetreatedThisTurn.Add(actor);
                TFTVLogger.Always($"TFTV AI empty gun: {actor.DisplayName} can't reach an exit; falls back {Vector3.Distance(actor.Pos, target.Pos):0.0}m to {target.Pos}, " +
                    $"spot score {RetreatSpot(actor, target.Pos):0.00} (0.5 or more: out of sight of every known enemy)");

                return true;
            }

            internal static void OnFactionStartTurn()
            {
                RetreatedThisTurn.Clear();
                Prepared.RemoveWhere(a => a == null || !a.IsAlive || a.IsEvacuated);
            }

            #endregion
        }

        [HarmonyPatch(typeof(AIBlackboard), nameof(AIBlackboard.BeforeAIActorEvaluation))]
        internal static class TFTV_AIBlackboard_BeforeAIActorEvaluation_EmptyGun_patch
        {
            public static void Prefix(TacAIActor aiActor)
            {
                try
                {
                    EmptyGunRetreat.BeforeEvaluation(aiActor?.TacticalActor);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
