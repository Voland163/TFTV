using Base.AI.Defs;
using Base.Defs;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Levels.Missions;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.AI.TargetGenerators;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.ActorDeployment;
using PhoenixPoint.Tactical.Levels.FactionObjectives;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    internal partial class TFTVAICombatAbilities
    {
        /// <summary>
        /// Haven defenders never turn on their own haven. Vanilla's AI turn rule (TacticalFaction.
        /// ShouldBecomeEnemyToEnvironment, run by AIUpdateCrt and by Tactical Tempo's copy) makes a faction that is losing
        /// and hostile to the player turn hostile to the mission's Environment participant, unless the player already is.
        /// In a haven defence that participant holds the haven's civilians and buildings, so hostile NJ defenders that
        /// were losing shot their own civilians and structures ("NewJericho became enemy with Environment" in Player.log;
        /// tester mar.sch, 2026-11-20 and 2026-11-25). Refused for the haven's residents. The attackers keep the rule.
        /// </summary>
        [HarmonyPatch(typeof(TacticalFaction), "ShouldBecomeEnemyToEnvironment")]
        internal static class TacticalFaction_ShouldBecomeEnemyToEnvironment_HavenDefenders_Patch
        {
            private static void Postfix(TacticalFaction __instance, ref bool __result)
            {
                try
                {
                    if (__result && AlertState.IsHavenDefenders(__instance))
                    {
                        __result = false;
                        TFTVLogger.Always($"TFTV AI defender: {__instance.Faction?.FactionDef?.name} is losing but stays off its haven's civilians and buildings");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>
        /// Rescuees defend. On a Rescue Soldiers mission the soldiers to rescue are AI units of their own faction until a
        /// Phoenix unit reaches them. Fighting like any squad, they advanced 10-15 m into the open towards the raiders and
        /// were cut down (tester report 2026-11-18); held in place, they stood idle on a roof with no shot (2026-11-19).
        ///
        /// Now a rescuee never advances or dashes, and never ends a move nearer the nearest known enemy than where it began
        /// its turn (<see cref="CloseInMargin"/>) or further than <see cref="DefendRadius"/> from it. With an enemy known and
        /// no shot from where it stands, it takes a defensive position (<see cref="TakePositionActionDef"/>): within half a
        /// move, a spot behind cover with a line of fire toward the nearest enemy (Stances.FiringPost). Its shots and
        /// Overwatch move it only to such a spot. With no shot to take, it sets the watch from cover (Stances' watch:
        /// Overwatch toward the nearest known enemy, seen or not). Once Phoenix takes it over it is the player's to move.
        ///
        /// After stepping out to shoot it goes back (<see cref="ReturnActionDef"/>). The soldiers' fall back only takes spots
        /// no enemy can see, so a sniper whose own spot was in view stayed where it had stepped out to, in the open
        /// (2026-11-19). The return takes the spot it began its turn on, or a better covered one in reach, seen or not;
        /// a fall back out of sight, when there is one, still comes first.
        ///
        /// Haven defenders with a gun follow the same rules (2026-11-19): NJ defenders stood where they spawned in the
        /// open on turn 1 and fell back to spots with no cover. With no enemy known yet, cover is measured toward the
        /// enemy sides' deploy zones, so defenders take cover on turn 1; every defender falls back only behind low cover
        /// or better.
        ///
        /// Haven defenders differ from rescuees in three ways (tester 2026-11-19, they "did nothing"): when no known enemy
        /// is within their guns' effective range they close in, cover to cover, up to <see cref="CloseInRadius"/> a turn;
        /// a shot from a spot with little cover counts x<see cref="DefenderOpenShotFactor"/>, so it beats the watch; and
        /// they move to a spot with no line of fire only to get out of the open.
        ///
        /// 2026-11-21: haven defenders move around the haven, not suicidally: up to <see cref="CloseInRadius"/> a turn,
        /// nearer the enemy only to a spot with low cover or better, never closing in through open ground a known enemy
        /// can see, and after a shot they step back only to a covered spot (a Priest kept stepping back to the same open
        /// one).
        /// </summary>
        internal static class Rescuees
        {
            private const float DefendRadius = 8f;
            private const float CloseInMargin = 1.5f;

            /// <summary>
            /// Above Overwatch, the watch and the shots: the action only runs when there is no shot from where it stands, and
            /// with an enemy known the spots it picks are those with a shot left this turn (<see cref="NoShotFactor"/>), so
            /// the move leads to the shot.
            /// </summary>
            private const float TakePositionWeight = 20f;
            /// <summary>
            /// The whole move. Spots beyond <see cref="NearShare"/> of the AP left only count for a haven defender, and only
            /// as a real firing post: a sniper in a basement sat blind behind high cover for four turns with an Arthron
            /// 12 m away, because no post lay within half its move (tester 2026-11-24).
            /// </summary>
            private const float TakePositionZoneRange = 1f;

            /// <summary>The share of the AP left within which every kind of defensive spot counts (the old zone range).</summary>
            private const float NearShare = 0.5f;

            /// <summary>A far post costs the shot this turn, so it scores a little under a near one.</summary>
            private const float FarPostFactor = 0.9f;

            /// <summary>A spot to move to must be at least this good a firing post: a step-out from high cover or a lane over low cover.</summary>
            private const float MinPost = 0.85f;

            /// <summary>Every spot but the current one counts this much less, so a rescuee doesn't shuffle between equal spots.</summary>
            private const float MoveAwayFactor = 0.9f;

            /// <summary>The current spot never scores below this, so staying is always an option.</summary>
            private const float StayFloor = 0.2f;

            /// <summary>A spot with cover but no line of fire counts this share of its cover, below any good firing post.</summary>
            private const float CoverOnlyShare = 0.6f;

            /// <summary>Cover toward the enemy a spot needs to be worth moving to without a line of fire: low cover or better.</summary>
            private const float MinCoverToMoveTo = 0.5f;

            /// <summary>
            /// With an enemy known, a spot from which the defender can't shoot this turn (no line of fire to a known enemy
            /// in range, or not the AP left for the shot) counts this much. "Post 1.00" only meant a clear lane a few metres
            /// long: Synedrion defenders moved between such posts every turn, the sniper ended each one with no shot, and
            /// none of them fired in five turns (tester 2026-12-11).
            /// </summary>
            private const float NoShotFactor = 0.7f;

            /// <summary>How many of the nearest known enemies in range a spot's line of fire is checked against.</summary>
            private const int ShotEnemiesChecked = 3;

            private static readonly Dictionary<KeyValuePair<TacticalActor, Vector3>, KeyValuePair<int, bool>> LineOfFireByFrame =
                new Dictionary<KeyValuePair<TacticalActor, Vector3>, KeyValuePair<int, bool>>();

            /// <summary>Below the fall back (1500), so a spot out of sight wins when there is one.</summary>
            private const float ReturnWeight = 1000f;

            /// <summary>Another spot than the starting one must have this much more cover toward the enemy than where it stands.</summary>
            private const float ReturnCoverGain = 0.2f;

            internal static AIActionMoveToPositionDef TakePositionActionDef;
            internal static AIActionMoveToPositionDef ReturnActionDef;

            private static AIHasEquipmentConsiderationDef _shouldReturnDef;
            private static AIRoofAboveConsiderationDef _returnSpotDef;
            private static readonly HashSet<TacticalActor> ReturnedThisTurn = new HashSet<TacticalActor>();

            private static AIHasEquipmentConsiderationDef _notAwaitingRescueDef;
            private static AIHasEquipmentConsiderationDef _shouldTakePositionDef;
            private static AIRoofAboveConsiderationDef _tetherDef;
            private static AIRoofAboveConsiderationDef _defensiveSpotDef;
            private static AIRoofAboveConsiderationDef _shotSpotDef;
            private static AIRoofAboveConsiderationDef _peekFromOpenDef;

            /// <summary>
            /// A shot taken from a spot in the open (from where it stands, or stepping out from it and back) counts this much,
            /// so a move to a covered firing post and the shot from there come first when one is in reach. A sniper rescuee
            /// started in the open, stepped out to shoot twice and went back to the same spot, and two berserkers cut it
            /// down (2026-11-19).
            /// </summary>
            private const float OpenShotFactor = 0.3f;

            /// <summary>
            /// Haven defenders' shots from a spot with little cover count this much: a New Jericho sniper on a roof set
            /// Overwatch (3.53) over shooting a Triton 14 m away (3.21 after x0.3), tester 2026-11-19. A covered post
            /// still comes first, but a shot always beats the watch.
            /// </summary>
            private const float DefenderOpenShotFactor = 0.8f;

            /// <summary>
            /// Haven defenders whose guns can't reach any known enemy move up, cover to cover, this far a turn. Under the
            /// rescuees' rules Anu defenders 25-36 m from the Purists never moved closer and spent the whole mission ending
            /// turns or watching with a shotgun (tester 2026-11-19).
            /// </summary>
            private const float CloseInRadius = 12f;

            /// <summary>Closing in: how much a spot's cover adds to the ground it gains.</summary>
            private const float CloseInCoverShare = 0.6f;

            /// <summary>Fallback effective range for a gun whose def gives none.</summary>
            private const float DefaultEffectiveRange = 20f;

            /// <summary>A shot at an enemy further than this many effective ranges away is no reason not to watch.</summary>
            private const float WorthwhileShotRanges = 1.5f;

            private static readonly Dictionary<KeyValuePair<TacticalActor, Vector3>, KeyValuePair<int, bool>> ExposedByFrame =
                new Dictionary<KeyValuePair<TacticalActor, Vector3>, KeyValuePair<int, bool>>();

            private static readonly Dictionary<TacticalActor, KeyValuePair<int, bool>> DefenderByFrame = new Dictionary<TacticalActor, KeyValuePair<int, bool>>();

            /// <summary>With no enemy known, cover is measured toward this many of the nearest enemy deploy zones.</summary>
            private const int ThreatZonesCounted = 3;

            private static readonly Dictionary<TacticalFaction, KeyValuePair<int, List<Vector3>>> ThreatZonesByFaction =
                new Dictionary<TacticalFaction, KeyValuePair<int, List<Vector3>>>();

            private static AIRoofAboveConsiderationDef _fallBackCoverDef;

            /// <summary>Where each rescuee began its current turn, by turn number.</summary>
            private static readonly Dictionary<TacticalActor, KeyValuePair<int, Vector3>> TurnStart = new Dictionary<TacticalActor, KeyValuePair<int, Vector3>>();

            private static readonly HashSet<TacticalActor> TookPositionThisTurn = new HashSet<TacticalActor>();
            private static readonly HashSet<TacticalActor> LoggedThisTurn = new HashSet<TacticalActor>();

            #region defs

            internal static void CreateDefs()
            {
                try
                {
                    AIHasEquipmentConsiderationDef hasGun = DefCache.GetDef<AIHasEquipmentConsiderationDef>("HasGun_AIConsiderationDef");
                    AIRoofAboveConsiderationDef roof = DefCache.GetDef<AIRoofAboveConsiderationDef>("RoofAbove_AIConsiderationDef");

                    _notAwaitingRescueDef = Helper.CreateDefFromClone(hasGun, "5e2c8b71-9d34-4f60-a1b7-3c8e06d4f219", "TFTV_NotAwaitingRescue_AIConsiderationDef");
                    _shouldTakePositionDef = Helper.CreateDefFromClone(hasGun, "d7a41e9c-2b58-4f03-9c6e-81f5a2d0b374", "TFTV_RescueeShouldTakePosition_AIConsiderationDef");
                    _tetherDef = Helper.CreateDefFromClone(roof, "b81f4a26-3c7e-4d95-8e02-6a9d17c5e348", "TFTV_RescueeTether_AIConsiderationDef");
                    _defensiveSpotDef = Helper.CreateDefFromClone(roof, "3f9b6c12-e84d-4a71-b5d0-9c27e1f6a843", "TFTV_RescueeDefensiveSpot_AIConsiderationDef");
                    _shotSpotDef = Helper.CreateDefFromClone(roof, "a62e0d85-7c13-4b9f-8e46-f1b3d9c27a05", "TFTV_RescueeShotSpot_AIConsiderationDef");
                    _shouldReturnDef = Helper.CreateDefFromClone(hasGun, "4d8e2a19-6f73-4c05-b1e8-a93c07d5f162", "TFTV_RescueeShouldReturn_AIConsiderationDef");
                    _returnSpotDef = Helper.CreateDefFromClone(roof, "e05c7b43-9a21-4f68-8d3e-1b6f4c92a7d8", "TFTV_RescueeReturnSpot_AIConsiderationDef");
                    _peekFromOpenDef = Helper.CreateDefFromClone(roof, "c39e7a15-8b02-4d64-a1f7-5e0d92b6c813", "TFTV_RescueePeekFromOpen_AIConsiderationDef");
                    _fallBackCoverDef = Helper.CreateDefFromClone(roof, "8a3d5f20-6c41-4e97-b2d8-1f7e9c04a356", "TFTV_DefenderFallBackCover_AIConsiderationDef");

                    foreach (string name in new[] { "Advance_Normal_AIActionDef", "Dash_AIActionDef" })
                    {
                        AIActionDef move = DefCache.GetDef<AIActionDef>(name);

                        if (move != null && (move.EarlyExitConsiderations == null || !move.EarlyExitConsiderations.Any(c => c.Consideration == _notAwaitingRescueDef)))
                        {
                            PeekAndFallBackAI.AddEarlyExit(move, _notAwaitingRescueDef);
                        }
                    }

                    CreateTakePosition();
                    CreateReturn();

                    // A shot or Overwatch that moves first ends on a covered firing post, or doesn't move. From a spot in
                    // the open, moving to such a post to shoot comes first, and so does it over stepping out and back.
                    foreach (string name in new[] { "MoveAndShoot_AIActionDef", "Overwatch_AIActionDef" })
                    {
                        AppendPositionConsideration(DefCache.GetDef<AIActionDef>(name), _shotSpotDef);
                    }

                    AppendPositionConsideration(PeekAndFallBackAI.PeekActionDef, _peekFromOpenDef);
                    AppendPositionConsideration(PeekAndFallBackAI.FallBackActionDef, _fallBackCoverDef);

                    int tethered = 0;

                    foreach (AIActionDef action in TFTVMain.Repo.GetAllDefs<AIActionDef>())
                    {
                        if (action?.Evaluations == null)
                        {
                            continue;
                        }

                        foreach (AITargetEvaluation evaluation in action.Evaluations.Where(IsPositionEvaluation))
                        {
                            if (evaluation.Considerations == null || evaluation.Considerations.Any(c => c.Consideration == _tetherDef))
                            {
                                continue;
                            }

                            evaluation.Considerations = evaluation.Considerations.Append(Linear(_tetherDef)).ToArray();
                            tethered++;
                        }
                    }

                    TFTVLogger.Always($"TFTV AI: rescuees and haven defenders with guns defend - no Advance/Dash, take position added to {SoldierAITemplate}, tether added to {tethered} move evaluations");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static void CreateTakePosition()
            {
                TakePositionActionDef = Helper.CreateDefFromClone(
                    DefCache.GetDef<AIActionMoveToPositionDef>("MoveToSafePosition_AIActionDef"),
                    "6c0e8f37-4a92-4d1b-b7e5-2f8a9d13c60e",
                    "TFTV_RescueeTakePosition_AIActionDef");

                TakePositionActionDef.Weight = TakePositionWeight;

                RemoveConsiderations(TakePositionActionDef, typeof(AIVisibleEnemiesConsiderationDef));
                PeekAndFallBackAI.AddEarlyExit(TakePositionActionDef, _shouldTakePositionDef);

                AITargetEvaluation positions = TakePositionActionDef.Evaluations[0];

                AIActorMovementZoneTargetGeneratorDef zone = Helper.CreateDefFromClone(
                    (AIActorMovementZoneTargetGeneratorDef)positions.TargetGeneratorDef,
                    "9e4b2d70-15c8-4f3a-a6d9-c0e7b81f5a24",
                    "TFTV_RescueeTakePositionZone_AITargetGeneratorDef");

                zone.ZoneRange = TakePositionZoneRange;
                zone.IncludeSelfActorPosition = true;
                positions.TargetGeneratorDef = zone;

                List<AIAdjustedConsideration> considerations = new List<AIAdjustedConsideration> { Linear(_defensiveSpotDef) };
                AIAdjustedConsideration spread = positions.Considerations.FirstOrDefault(c => c.Consideration is AISpreadConsiderationDef);

                if (spread != null)
                {
                    considerations.Add(spread);
                }

                positions.Considerations = considerations.ToArray();

                AddActionToTemplate(SoldierAITemplate, TakePositionActionDef);
            }

            private static void CreateReturn()
            {
                ReturnActionDef = Helper.CreateDefFromClone(
                    DefCache.GetDef<AIActionMoveToPositionDef>("MoveToSafePosition_AIActionDef"),
                    "7b3f9e05-c1d4-4a82-96e7-0f5d2b8c4a61",
                    "TFTV_RescueeReturn_AIActionDef");

                ReturnActionDef.Weight = ReturnWeight;

                RemoveConsiderations(ReturnActionDef, typeof(AIVisibleEnemiesConsiderationDef));
                PeekAndFallBackAI.AddEarlyExit(ReturnActionDef, _shouldReturnDef);

                AITargetEvaluation positions = ReturnActionDef.Evaluations[0];

                AIActorMovementZoneTargetGeneratorDef zone = Helper.CreateDefFromClone(
                    (AIActorMovementZoneTargetGeneratorDef)positions.TargetGeneratorDef,
                    "2c6a0f84-b937-4e15-a7d2-58e1c3f09b76",
                    "TFTV_RescueeReturnZone_AITargetGeneratorDef");

                zone.IncludeSelfActorPosition = false;
                positions.TargetGeneratorDef = zone;
                positions.Considerations = new AIAdjustedConsideration[] { Linear(_returnSpotDef) };

                AddActionToTemplate(SoldierAITemplate, ReturnActionDef);
            }

            private static bool IsPositionEvaluation(AITargetEvaluation evaluation)
            {
                return evaluation.TargetGeneratorDef is AIActorMovementZoneTargetGeneratorDef || evaluation.TargetGeneratorDef is AIActorRangeZoneTargetGeneratorDef;
            }

            private static AIAdjustedConsideration Linear(AIConsiderationDef def)
            {
                return new AIAdjustedConsideration { Consideration = def, ScoreCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f) };
            }

            private static void AppendPositionConsideration(AIActionDef action, AIConsiderationDef def)
            {
                AITargetEvaluation positions = action?.Evaluations?.FirstOrDefault(IsPositionEvaluation);

                if (positions == null || positions.Considerations.Any(c => c.Consideration == def))
                {
                    return;
                }

                positions.Considerations = positions.Considerations.Append(Linear(def)).ToArray();
            }

            #endregion

            #region scoring

            internal static bool TryScoreGate(BaseDef def, TacticalActor actor, out float score)
            {
                score = 0f;

                if (def == null || _notAwaitingRescueDef == null || (def != _notAwaitingRescueDef && def != _shouldTakePositionDef && def != _shouldReturnDef))
                {
                    return false;
                }

                try
                {
                    if (def == _notAwaitingRescueDef)
                    {
                        score = actor != null && IsDefending(actor) ? 0f : 1f;
                    }
                    else if (def == _shouldReturnDef)
                    {
                        score = actor != null && ShouldReturn(actor) ? 1f : 0f;
                    }
                    else
                    {
                        score = actor != null && CanTakePosition(actor) ? 1f : 0f;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    score = def == _notAwaitingRescueDef ? 1f : 0f;
                }

                return true;
            }

            internal static bool TryScorePosition(BaseDef def, TacticalActor actor, TacAITarget target, out float score)
            {
                score = 1f;

                if (def == null || _tetherDef == null
                    || (def != _tetherDef && def != _defensiveSpotDef && def != _shotSpotDef && def != _returnSpotDef && def != _peekFromOpenDef && def != _fallBackCoverDef))
                {
                    return false;
                }

                // An error here would stop the AI's turn (the scoring patch rethrows), so it counts as no preference.
                try
                {
                    if (actor == null || target == null || !IsDefending(actor))
                    {
                        return true;
                    }

                    if (def == _tetherDef)
                    {
                        score = WithinTether(actor, target.Pos) ? 1f : 0f;
                    }
                    else if (def == _defensiveSpotDef)
                    {
                        score = DefensiveSpot(actor, target.Pos, target.PathLength);
                    }
                    else if (def == _returnSpotDef)
                    {
                        score = ReturnSpot(actor, target.Pos);
                    }
                    else if (def == _fallBackCoverDef)
                    {
                        // Behind real cover, not just out of sight: NJ haven defenders fell back to spots with cover 0.00-0.05 (2026-11-18).
                        score = DefenderCover(actor, target.Pos) >= MinCoverToMoveTo ? 1f : 0f;
                    }
                    else if (def == _peekFromOpenDef)
                    {
                        score = IsExposed(actor, Anchor(actor)) ? OpenShotFactorFor(actor) : 1f;
                    }
                    else if (Stances.IsOwnTile(actor, target.Pos))
                    {
                        score = IsExposed(actor, actor.Pos) ? OpenShotFactorFor(actor) : 1f;
                    }
                    else
                    {
                        score = Post(actor, target.Pos) >= MinPost ? 1f : 0f;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    score = 1f;
                }

                return true;
            }

            /// <summary>
            /// Within reach of where the turn began, and no nearer the nearest known enemy than that - except a haven
            /// defender whose guns reach no known enemy, which may close in up to <see cref="CloseInRadius"/>.
            /// </summary>
            private static bool WithinTether(TacticalActor actor, Vector3 pos)
            {
                // Staying put is always allowed. A walk stopped half way by a newly seen enemy left an NJ Assault nearer it with
                // little cover: its own tile was outside the tether, every shot from it scored 0, and it ended its turn with
                // 12 of 15 AP and an enemy in its sights 8 m away (tester 2026-12-27).
                if (Stances.IsOwnTile(actor, pos))
                {
                    return true;
                }

                Vector3 anchor = Anchor(actor);
                bool closingIn = IsClosingIn(actor);

                if (Stances.FlatDistance(anchor, pos) > CloseInRadius)
                {
                    return false;
                }

                if (closingIn)
                {
                    return true;
                }

                // Haven defenders roam the haven: within the wider radius, and nearer the enemy too, as long as they
                // end behind cover (tester 2026-11-20: "we do want them to move around, just not be suicidal").
                if (IsHavenDefender(actor))
                {
                    return Stances.FlatDistance(anchor, pos) <= CloseInRadius
                        && (!NearerTheEnemy(actor, pos) || DefenderCover(actor, pos) >= MinCoverToMoveTo);
                }

                return Stances.FlatDistance(anchor, pos) <= DefendRadius && !NearerTheEnemy(actor, pos);
            }

            /// <summary>
            /// Whether the spot is nearer the known enemies than where the turn began: the nearest enemy from the spot,
            /// against the nearest from the start. Measured against the enemy nearest the start only, an Anu Assault
            /// slid sideways in the open to 2.8 m from an Arthron Brute (the Shieldbearer it was measured to stayed as
            /// far) and stood there with no shot (tester haven defence, 2026-12-17).
            /// </summary>
            private static bool NearerTheEnemy(TacticalActor actor, Vector3 pos)
            {
                List<TacticalActorBase> enemies = Stances.KnownEnemies(actor).Where(e => e != null).ToList();

                if (enemies.Count == 0)
                {
                    return false;
                }

                Vector3 anchor = Anchor(actor);
                float before = enemies.Min(e => Stances.FlatDistance(anchor, e.Pos));
                float after = enemies.Min(e => Stances.FlatDistance(pos, e.Pos));
                return after < before - CloseInMargin;
            }

            /// <summary>
            /// A spot within 3 m of a known enemy counts as a perfect firing post (FiringPost: "enemy next to it"), but
            /// with no shot from it this turn (the Arthrons had their shields down in front) a defender only ends up
            /// standing next to the enemy in the open (same haven defence).
            /// </summary>
            private static bool NextToEnemyWithoutShot(TacticalActor actor, Vector3 pos, float pathLength)
            {
                return Stances.KnownEnemies(actor).Any(e => e != null && Stances.FlatDistance(pos, e.Pos) < 3f)
                    && !HasShotFromSpot(actor, pos, pathLength);
            }

            private static TacticalActorBase NearestFromAnchor(TacticalActor actor)
            {
                Vector3 anchor = Anchor(actor);
                return Stances.KnownEnemies(actor).OrderBy(e => (e.Pos - anchor).sqrMagnitude).FirstOrDefault();
            }

            private static float OpenShotFactorFor(TacticalActor actor)
            {
                return IsHavenDefender(actor) ? DefenderOpenShotFactor : OpenShotFactor;
            }

            /// <summary>A defender that is one of the haven's residents (not a soldier awaiting rescue).</summary>
            private static bool IsHavenDefender(TacticalActor actor)
            {
                return IsDefending(actor) && !AlertState.IsAwaitingRescue(actor.TacticalFaction);
            }

            /// <summary>Longest effective range among the guns it can fire.</summary>
            private static float EffectiveRange(TacticalActor actor)
            {
                float best = 0f;

                foreach (Weapon weapon in actor.Equipments?.GetWeapons() ?? Enumerable.Empty<Weapon>())
                {
                    if (weapon?.WeaponDef != null && SuppressAI.CanFire(weapon))
                    {
                        float range = weapon.WeaponDef.EffectiveRange;
                        best = Mathf.Max(best, range > 0f && !float.IsInfinity(range) ? range : DefaultEffectiveRange);
                    }
                }

                return best > 0f ? best : DefaultEffectiveRange;
            }

            private static readonly Dictionary<TacticalActor, KeyValuePair<int, bool>> ClosingInByFrame = new Dictionary<TacticalActor, KeyValuePair<int, bool>>();
            private static readonly HashSet<TacticalActor> ClosingInLogged = new HashSet<TacticalActor>();

            /// <summary>A haven defender with a known enemy, none of them within its guns' effective range of where its turn began. Cached per frame.</summary>
            private static bool IsClosingIn(TacticalActor actor)
            {
                int frame = Time.frameCount;

                if (ClosingInByFrame.TryGetValue(actor, out KeyValuePair<int, bool> cached) && cached.Key == frame)
                {
                    return cached.Value;
                }

                bool closing = false;

                if (IsHavenDefender(actor))
                {
                    TacticalActorBase enemy = NearestFromAnchor(actor);

                    if (enemy != null)
                    {
                        float distance = Stances.FlatDistance(Anchor(actor), enemy.Pos);
                        float range = EffectiveRange(actor);
                        closing = distance > range;

                        if (closing && ClosingInLogged.Add(actor))
                        {
                            TFTVLogger.Always($"TFTV AI defender: {actor.DisplayName} (haven defender) closes in: nearest known enemy {enemy.DisplayName} " +
                                $"{distance:0.0}m away, beyond its {range:0}m range; moves up to {CloseInRadius:0}m, cover to cover");
                        }
                    }
                }

                ClosingInByFrame[actor] = new KeyValuePair<int, bool>(frame, closing);
                return closing;
            }

            /// <summary>
            /// Closing in: the ground a spot gains toward the nearest enemy, weighted by its cover; a firing post within
            /// range of that enemy counts in full.
            /// </summary>
            private static float CloseInSpot(TacticalActor actor, Vector3 pos)
            {
                TacticalActorBase enemy = NearestFromAnchor(actor);

                if (enemy == null)
                {
                    return 0f;
                }

                float before = Stances.FlatDistance(Anchor(actor), enemy.Pos);
                float after = Stances.FlatDistance(pos, enemy.Pos);
                float gain = Mathf.Clamp01((before - after) / CloseInRadius);

                if (gain <= 0f)
                {
                    return 0f;
                }

                float cover = DefenderCover(actor, pos);

                // In the open where a known enemy can see it: not a step to take (a Berserker closed in to an open
                // spot, cover 0.00, tester 2026-11-20).
                if (cover < MinCoverToMoveTo && AlertState.SeenBySide(actor).Any(e => Stances.CanSee(e, actor, pos)))
                {
                    return 0f;
                }

                float score = gain * ((1f - CloseInCoverShare) + CloseInCoverShare * cover);

                if (after <= EffectiveRange(actor))
                {
                    score = Mathf.Max(score, Post(actor, pos));
                }

                return score * MoveAwayFactor;
            }

            /// <summary>
            /// Half its move wouldn't bring its guns within range of the nearest enemy, so there is no shot to keep AP for: heavies
            /// closed in 5 m a turn and stood there with the other half unspent while their sniper died alone (agent battles
            /// 2026-12-26, New Jericho against Anu).
            /// </summary>
            private static bool TooFarToFire(TacticalActor actor)
            {
                TacticalActorBase enemy = NearestFromAnchor(actor);
                return enemy != null && Stances.FlatDistance(actor.Pos, enemy.Pos) - EffectiveRange(actor) > NearShare * (float)actor.CharacterStats.ActionPoints;
            }

            /// <summary>Stays where it is although it should be closing in: nothing to take instead of a step it can make.</summary>
            internal static bool StaysInsteadOfClosingIn(TacticalActor actor, Vector3 pos) => Stances.IsOwnTile(actor, pos) && IsClosingIn(actor);

            /// <summary>
            /// A good firing post scores most. With none in reach, a spot behind real cover toward the enemy still beats
            /// standing in the open: a heavy whose shot cost most of its AP stood exposed and blind for a whole mission
            /// (2026-11-19). The current spot scores the better of the two, never under <see cref="StayFloor"/>.
            /// </summary>
            private static float DefensiveSpot(TacticalActor actor, Vector3 pos, float pathLength)
            {
                bool closingIn = IsClosingIn(actor);

                if (!Stances.IsOwnTile(actor, pos) && pathLength > NearShare * (float)actor.CharacterStats.ActionPoints + 0.01f)
                {
                    // Beyond half the move: only a haven defender, only to a firing post toward a known enemy, and never
                    // across an overwatch.
                    if (!IsHavenDefender(actor) || !Stances.KnownEnemies(actor).Any() || Stances.CrossesOverwatch(actor, pos))
                    {
                        return 0f;
                    }

                    if (closingIn)
                    {
                        return TooFarToFire(actor) ? CloseInSpot(actor, pos) : 0f;
                    }

                    float farPost = Post(actor, pos);

                    if (farPost >= MinPost && NextToEnemyWithoutShot(actor, pos, pathLength))
                    {
                        return 0f;
                    }

                    return farPost >= MinPost ? farPost * MoveAwayFactor * FarPostFactor * ShotFactor(actor, pos, pathLength) : 0f;
                }

                if (Stances.IsOwnTile(actor, pos))
                {
                    // Closing in, staying put is the last choice.
                    return closingIn ? StayFloor : Mathf.Max(StayFloor, Mathf.Max(Post(actor, pos) * ShotFactor(actor, pos, 0f), CoverOnlyShare * DefenderCover(actor, pos)));
                }

                if (Stances.CrossesOverwatch(actor, pos))
                {
                    return 0f;
                }

                if (closingIn)
                {
                    return CloseInSpot(actor, pos);
                }

                float post = Post(actor, pos);

                if (post >= MinPost && NextToEnemyWithoutShot(actor, pos, pathLength))
                {
                    post = 0f;
                }

                if (post >= MinPost)
                {
                    return post * MoveAwayFactor * ShotFactor(actor, pos, pathLength);
                }

                // A spot with cover but no line of fire: for a haven defender, only to get out of the open. Defenders
                // moved between blind spots behind high cover ("post 0.00") and never fired (tester 2026-11-19).
                if (IsHavenDefender(actor) && !IsExposed(actor, actor.Pos))
                {
                    return 0f;
                }

                float cover = DefenderCover(actor, pos);
                return cover >= MinCoverToMoveTo ? CoverOnlyShare * cover * MoveAwayFactor : 0f;
            }

            /// <summary>1 with no enemy known (nothing to shoot at yet); otherwise 1 for a spot with a shot this turn, <see cref="NoShotFactor"/> for one without.</summary>
            private static float ShotFactor(TacticalActor actor, Vector3 pos, float pathLength)
            {
                if (!Stances.KnownEnemies(actor).Any())
                {
                    return 1f;
                }

                return HasShotFromSpot(actor, pos, pathLength) ? 1f : NoShotFactor;
            }

            /// <summary>
            /// After getting to pos, the AP for a shot with the selected gun, and a line of fire (from the spot or a step-out
            /// of the high cover in front of it) to one of the nearest known enemies within its guns' effective range. The
            /// line of fire is cached per frame and spot.
            /// </summary>
            private static bool HasShotFromSpot(TacticalActor actor, Vector3 pos, float pathLength)
            {
                Weapon weapon = actor.Equipments?.SelectedWeapon;

                if (weapon == null || !PeekAndFallBackAI.IsGun(weapon))
                {
                    return false;
                }

                float apLeft = (float)actor.CharacterStats.ActionPoints - (Stances.IsOwnTile(actor, pos) ? 0f : pathLength);

                if (apLeft + 0.01f < actor.Equipments.GetAPToUseEquipment(weapon))
                {
                    return false;
                }

                KeyValuePair<TacticalActor, Vector3> key = new KeyValuePair<TacticalActor, Vector3>(actor, pos);
                int frame = Time.frameCount;

                if (!LineOfFireByFrame.TryGetValue(key, out KeyValuePair<int, bool> cached) || cached.Key != frame)
                {
                    if (LineOfFireByFrame.Count > 512)
                    {
                        LineOfFireByFrame.Clear();
                    }

                    float range = EffectiveRange(actor);
                    bool line = Stances.KnownEnemies(actor)
                        .Where(e => Stances.FlatDistance(pos, e.Pos) <= range)
                        .OrderBy(e => (e.Pos - pos).sqrMagnitude)
                        .Take(ShotEnemiesChecked)
                        .Any(e => Stances.HasLineOfFire(actor, pos, e.Pos));

                    cached = new KeyValuePair<int, bool>(frame, line);
                    LineOfFireByFrame[key] = cached;
                }

                return cached.Value;
            }

            private static bool IsStartSpot(TacticalActor actor, Vector3 pos)
            {
                Vector3 anchor = Anchor(actor);
                return Stances.FlatDistance(pos, anchor) <= 0.5f && Mathf.Abs(pos.y - anchor.y) < 1f;
            }

            /// <summary>
            /// Less than low cover toward the known enemies, and not a firing post toward the nearest one. A post over low
            /// cover toward the nearest enemy averaged only 0.10 cover over the three nearest, and the rescuee that had just
            /// moved there was scored as standing in the open: its shots counted x0.3 and it set Overwatch instead
            /// (2026-11-19). Cached per frame and spot.
            /// </summary>
            private static bool IsExposed(TacticalActor actor, Vector3 pos)
            {
                KeyValuePair<TacticalActor, Vector3> key = new KeyValuePair<TacticalActor, Vector3>(actor, pos);
                int frame = Time.frameCount;

                if (!ExposedByFrame.TryGetValue(key, out KeyValuePair<int, bool> cached) || cached.Key != frame)
                {
                    if (ExposedByFrame.Count > 256)
                    {
                        ExposedByFrame.Clear();
                    }

                    cached = new KeyValuePair<int, bool>(frame, DefenderCover(actor, pos) < MinCoverToMoveTo && Post(actor, pos) < MinPost);
                    ExposedByFrame[key] = cached;
                }

                return cached.Value;
            }

            /// <summary>
            /// 1 on the spot the turn began on, unless it is worse covered than where it stands now (it moved to a post on
            /// purpose); another spot only if clearly better covered than where it stands now.
            /// </summary>
            private static float ReturnSpot(TacticalActor actor, Vector3 pos)
            {
                // A haven defender's start counts only if it has cover: a Priest stepped back to the same open spot
                // (cover 0.00) after every shot (tester 2026-11-20).
                if (IsStartSpot(actor, pos) && DefenderCover(actor, pos) >= DefenderCover(actor, actor.Pos) - 0.01f
                    && (!IsHavenDefender(actor) || DefenderCover(actor, pos) >= MinCoverToMoveTo))
                {
                    return 1f;
                }

                if (IsHavenDefender(actor) && DefenderCover(actor, pos) < MinCoverToMoveTo)
                {
                    return 0f;
                }

                if (Stances.CrossesOverwatch(actor, pos))
                {
                    return 0f;
                }

                float there = DefenderCover(actor, pos);
                return there >= DefenderCover(actor, actor.Pos) + ReturnCoverGain ? 0.8f * there : 0f;
            }

            /// <summary>
            /// How good a firing post the spot is toward the nearest known enemy. With none known yet,
            /// FiringPostTowardNearest scores every spot 1 (it leaves the choice to other scores), and the defenders took
            /// that as a perfect post: on turn 1 of an NJ haven defence the Assault and the Heavy moved to spots with no
            /// cover at all and were swarmed there (tester 2026-11-26). Until an enemy is known, a spot is as good as its
            /// cover toward where the attackers will come from.
            /// </summary>
            private static float Post(TacticalActor actor, Vector3 pos)
            {
                if (!Stances.KnownEnemies(actor).Any())
                {
                    return DefenderCover(actor, pos);
                }

                return Stances.FiringPostTowardNearest(actor, pos, out _);
            }

            #endregion

            #region state

            /// <summary>
            /// A unit of the faction Phoenix has come to rescue that Phoenix doesn't control yet, or a haven defender with a
            /// gun (melee defenders keep charging in: Anu berserkers did the haven's best work with hammers, 2026-11-18).
            /// Cached per frame.
            /// </summary>
            internal static bool IsDefending(TacticalActor actor)
            {
                int frame = Time.frameCount;

                if (DefenderByFrame.TryGetValue(actor, out KeyValuePair<int, bool> cached) && cached.Key == frame)
                {
                    return cached.Value;
                }

                bool defending = false;
                string kind = null;
                TacticalFaction faction = actor.TacticalFaction;

                if (faction != null && !faction.IsControlledByPlayer && actor.IsAlive
                    && (actor.Status == null || !actor.Status.HasStatus<MindControlStatus>()))
                {
                    if (AlertState.IsAwaitingRescue(faction))
                    {
                        defending = true;
                        kind = "rescuee";
                    }
                    else if (AlertState.IsHavenDefenders(faction) && actor.Equipments != null && actor.Equipments.GetWeapons().Any(SuppressAI.CanFire))
                    {
                        defending = true;
                        kind = "haven defender";
                    }
                }

                DefenderByFrame[actor] = new KeyValuePair<int, bool>(frame, defending);

                if (defending && LoggedThisTurn.Add(actor))
                {
                    TFTVLogger.Always(kind == "rescuee"
                        ? $"TFTV AI defender: {actor.DisplayName} ({kind}) defends: no advance, moves within {DefendRadius:0}m of {Anchor(actor)} and no nearer the enemy"
                        : $"TFTV AI defender: {actor.DisplayName} ({kind}) defends: no advance, moves within {CloseInRadius:0}m of {Anchor(actor)}, nearer the enemy only behind cover");
                }

                return defending;
            }

            /// <summary>
            /// Cover toward the known enemies; with none known yet, toward the nearest deploy zones of the sides at war with
            /// it, so a defender gets behind something before the attackers show up. Haven defenders stood where they spawned,
            /// in the open, on turn 1 (2026-11-18).
            /// </summary>
            private static float DefenderCover(TacticalActor actor, Vector3 pos)
            {
                if (Stances.KnownEnemies(actor).Any())
                {
                    return Stances.CoverAt(actor, pos);
                }

                List<Vector3> zones = ThreatZones(actor);

                if (zones.Count == 0)
                {
                    return Stances.CoverAt(actor, pos);
                }

                return zones.OrderBy(z => (z - pos).sqrMagnitude).Take(ThreatZonesCounted).Average(z => Stances.CoverToward(actor, pos, z));
            }

            /// <summary>Deploy zones of the participants at war with the actor's side. Worked out once per side and turn.</summary>
            internal static List<Vector3> ThreatZones(TacticalActor actor)
            {
                TacticalFaction faction = actor.TacticalFaction;
                int turn = faction.TurnNumber;

                if (ThreatZonesByFaction.TryGetValue(faction, out KeyValuePair<int, List<Vector3>> cached) && cached.Key == turn)
                {
                    return cached.Value;
                }

                List<Vector3> zones = new List<Vector3>();

                try
                {
                    HashSet<TacMissionParticipant> enemies = new HashSet<TacMissionParticipant>(faction.TacticalLevel.Factions
                        .Where(f => f != faction && f.Faction?.FactionDef != null && !f.Faction.FactionDef.MatchesShortName("env")
                            && faction.GetRelationTo(f) == FactionRelation.Enemy)
                        .Select(f => f.ParticipantKind));

                    zones = actor.Map.GetActors<TacticalDeployZone>()
                        .Where(z => z != null && enemies.Contains(z.MissionParticipant))
                        .Select(z => z.Pos)
                        .ToList();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                ThreatZonesByFaction[faction] = new KeyValuePair<int, List<Vector3>>(turn, zones);
                return zones;
            }

            /// <summary>An enemy known (or its deploy zones), no position taken yet this turn, and no shot from where it stands.</summary>
            private static bool CanTakePosition(TacticalActor actor)
            {
                // With no enemy known yet it may still take cover toward where the attackers will come from.
                if (TookPositionThisTurn.Contains(actor) || !IsDefending(actor) || (!Stances.KnownEnemies(actor).Any() && ThreatZones(actor).Count == 0))
                {
                    return false;
                }

                // It already fired this turn: what is left is getting out of sight (fall back, return), not a post for a
                // shot it can't afford. An Anu priest stepped out of high cover to a post after its shot and the fall
                // back walked it straight back (playtest 2026-11-25).
                if (PeekAndFallBackAI.HasShotThisTurn(actor))
                {
                    return false;
                }

                // Closing in, a long shot it has from here (a shotgun at 30 m) doesn't hold it back.
                if (IsClosingIn(actor))
                {
                    return true;
                }

                Weapon weapon = actor.Equipments?.SelectedWeapon;
                return weapon == null || !Stances.HasShotFromHere(actor, weapon);
            }

            /// <summary>
            /// Shot after stepping off its starting spot, not yet back or fallen back out of sight, and not standing on a
            /// covered spot at least as good as the start (a move to a post to shoot from stays there).
            /// </summary>
            private static bool ShouldReturn(TacticalActor actor)
            {
                if (ReturnedThisTurn.Contains(actor) || !IsDefending(actor) || !PeekAndFallBackAI.HasShotThisTurn(actor)
                    || PeekAndFallBackAI.HasFallenBackThisTurn(actor) || IsStartSpot(actor, actor.Pos))
                {
                    return false;
                }

                if (IsExposed(actor, actor.Pos))
                {
                    return true;
                }

                // On a firing post it stays; otherwise it goes back if the start was better covered.
                return Post(actor, actor.Pos) < MinPost && DefenderCover(actor, actor.Pos) < DefenderCover(actor, Anchor(actor)) - 0.01f;
            }

            /// <summary>
            /// The watch from cover (Stances): a rescuee with no shot sets it once it has taken its position. A shot it can
            /// afford from here always comes first: a Synedrion Assault with 8.6 AP and an 8 AP shot at a Forsaken 26 m
            /// away picked the watch (5.07) over the peek shot (5.28) by the random pick, nobody walked into it, and the
            /// haven's defenders never fired in five turns (tester 2026-12-11). Only a shot worth taking counts, though: an
            /// Anu priest with 8 AP left and one enemy in line 33 m away, twice its gun's range, neither fired (the shot
            /// scored nothing) nor watched (playtest 2026-12-23).
            /// </summary>
            internal static bool ShouldWatch(TacticalActor actor)
            {
                if (!IsDefending(actor) || CanTakePosition(actor) || Stances.ShouldShootFirst(actor))
                {
                    return false;
                }

                Weapon weapon = actor.Equipments?.SelectedWeapon;
                return weapon == null || !HasWorthwhileShotFromHere(actor, weapon);
            }

            /// <summary>A shot it can afford from where it stands, at an enemy not hopelessly far for the gun.</summary>
            private static bool HasWorthwhileShotFromHere(TacticalActor actor, Weapon weapon)
            {
                if (!Stances.HasShotFromHere(actor, weapon))
                {
                    return false;
                }

                float range = weapon.WeaponDef != null ? weapon.WeaponDef.EffectiveRange : 0f;

                if (range <= 0f || float.IsInfinity(range))
                {
                    range = DefaultEffectiveRange;
                }

                return Stances.ShotTargetsFromHere(actor, weapon).Any(e => Stances.FlatDistance(actor.Pos, e.Pos) <= range * WorthwhileShotRanges);
            }

            internal static bool RecordMove(AIActionDef actionDef, TacticalActor actor, TacAITarget target)
            {
                if (ReturnActionDef != null && actionDef == ReturnActionDef)
                {
                    ReturnedThisTurn.Add(actor);
                    PeekAndFallBackAI.MarkFellBack(actor);
                    TFTVLogger.Always($"TFTV AI defender: {actor.DisplayName} goes back after its shot, moving {Vector3.Distance(actor.Pos, target.Pos):0.0}m to {target.Pos} " +
                        $"({(IsStartSpot(actor, target.Pos) ? "its starting spot" : "better cover")}), cover {DefenderCover(actor, actor.Pos):0.00} -> {DefenderCover(actor, target.Pos):0.00}");
                    return true;
                }

                if (TakePositionActionDef == null || actionDef != TakePositionActionDef)
                {
                    return false;
                }

                TookPositionThisTurn.Add(actor);
                bool enemyKnown = Stances.KnownEnemies(actor).Any();
                TFTVLogger.Always($"TFTV AI defender: {actor.DisplayName} takes position, moving {Vector3.Distance(actor.Pos, target.Pos):0.0}m to {target.Pos}, " +
                    $"post {Post(actor, target.Pos):0.00} ({(enemyKnown ? "toward the nearest enemy" : "no known enemy: cover toward their deploy zones")}), cover {DefenderCover(actor, target.Pos):0.00}" +
                    (enemyKnown ? $", shot from there this turn {HasShotFromSpot(actor, target.Pos, target.PathLength)}" : ""));

                return true;
            }

            private static Vector3 Anchor(TacticalActor actor)
            {
                int turn = actor.TacticalFaction.TurnNumber;

                if (!TurnStart.TryGetValue(actor, out KeyValuePair<int, Vector3> start) || start.Key != turn)
                {
                    start = new KeyValuePair<int, Vector3>(turn, actor.Pos);
                    TurnStart[actor] = start;
                }

                return start.Value;
            }

            // Rescuees start every mission alerted: AlertState (TFTVAIAlert.cs).

            internal static void ClearTurn()
            {
                DefenderByFrame.Clear();
                ThreatZonesByFaction.Clear();
                LoggedThisTurn.Clear();
                TookPositionThisTurn.Clear();
                ReturnedThisTurn.Clear();
                ClosingInByFrame.Clear();
                ClosingInLogged.Clear();
                LineOfFireByFrame.Clear();
            }

            #endregion
        }
    }
}
