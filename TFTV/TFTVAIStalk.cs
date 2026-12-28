using Base.AI.Defs;
using Base.Defs;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.AI.TargetGenerators;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV
{
    internal partial class TFTVAICombatAbilities
    {
        /// <summary>
        /// Melee reach by the real path: whether a melee fighter can walk up to a target and still have the AP to
        /// strike. Straight lines lied: berserkers 17 m from a civilian were planned to kill it, couldn't get there,
        /// and ran into the open instead. Path lengths are in AP (TacAITarget.PathLength is subtracted from AP).
        /// </summary>
        internal static class MeleeReach
        {
            /// <summary>Distance from the target at which a strike lands.</summary>
            internal const float StrikeReach = 1.5f;

            /// <summary>Nearest targets checked by path per actor; the rest are further by straight line.</summary>
            private const int MaxPathChecks = 4;

            private static GameTagDef _meleeTag;

            /// <summary>
            /// Walk costs by unit and target, kept while neither has moved. Until 2026-12-02 they were kept for one frame
            /// only, and a decision spread over 264 frames (the AI thinks 10 ms a frame while others walk) worked out the
            /// same 33 AP walk 264 times (playtest 2026-12-02, a melee-only Triton 28 m from anyone: a 12 s decision).
            /// </summary>
            private static readonly Dictionary<KeyValuePair<TacticalActor, TacticalActorBase>, PathMemo> Paths =
                new Dictionary<KeyValuePair<TacticalActor, TacticalActorBase>, PathMemo>();

            private struct PathMemo
            {
                internal Vector3 From;
                internal Vector3 To;
                internal float Cost;
            }

            internal static bool IsMelee(Weapon weapon)
            {
                if (_meleeTag == null)
                {
                    _meleeTag = DefCache.GetDef<GameTagDef>("MeleeWeapon_TagDef");
                }

                return weapon?.WeaponDef != null && weapon.IsUsable && _meleeTag != null && weapon.WeaponDef.Tags.Contains(_meleeTag);
            }

            /// <summary>
            /// Striking distance from the target's centre: the strike reach plus the target's own size. Measured to the
            /// centre alone, a vehicle (the Armadillo's centre is inside its nav obstacle) never had a path, so melee
            /// stalkers thought they could strike no one and kept sneaking around it (playtest 2026-11-28, Bcr5).
            /// The attacker's own size counts as well: an Aspida, three tiles wide, never had a path (playtest 2026-12-24).
            /// </summary>
            private static float ReachOf(TacticalActor actor, TacticalActorBase target)
            {
                try
                {
                    return StrikeReach + TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, target)
                        + TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, actor);
                }
                catch
                {
                    return StrikeReach;
                }
            }

            private const float WhileMapBusy = 1.2f;
            private static int _mapBusyLogged = -1;

            internal static bool NextTo(TacticalActor actor, TacticalActorBase target) => Vector3.Distance(actor.Pos, target.Pos) <= ReachOf(actor, target) + 0.3f;

            /// <summary>
            /// AIUtil.GetPathLength with a cap of our own. Vanilla sets a unit's cap when that unit starts to think, so when
            /// a turn is planned it is still zero or last turn's: "no way" to an enemy 6 m away, and no melee task for
            /// anybody at the start of a turn (user log 2026-12-26, haven battle of 2026-12-27).
            /// </summary>
            private static float Walk(TacticalActor actor, TacticalActorBase target, float reach)
            {
                float cap = Mathf.Max(actor.AIActor?.MaxPathLength ?? 0f, actor.MaxMoveRange + reach, Vector3.Distance(actor.Pos, target.Pos) * 1.5f + 2f);
                TacticalPathRequest request = actor.TacticalLevel.GetAiPathRequest(actor, cap);
                request.Src = actor.Pos;
                request.Dst = target.Pos;
                request.UseAStar = true;
                request.DestinationRadius = reach;
                request.Calculate();
                return request.Status == Base.Levels.PathStatus.Complete ? request.Length : float.PositiveInfinity;
            }

            /// <summary>AP the walk to striking distance of the target costs, by path; infinity if there's no way.</summary>
            internal static float PathCost(TacticalActor actor, TacticalActorBase target)
            {
                float reach = ReachOf(actor, target);

                if (Vector3.Distance(actor.Pos, target.Pos) <= reach)
                {
                    return 0f;
                }

                KeyValuePair<TacticalActor, TacticalActorBase> key = new KeyValuePair<TacticalActor, TacticalActorBase>(actor, target);

                if (Paths.TryGetValue(key, out PathMemo cached)
                    && (cached.From - actor.Pos).sqrMagnitude < 0.01f && (cached.To - target.Pos).sqrMagnitude < 0.01f)
                {
                    return cached.Cost;
                }

                float cost;

                try
                {
                    cost = Walk(actor, target, reach);
                }
                catch (System.InvalidOperationException)
                {
                    // The map is being updated after something broke. "No way" stood for the rest of the turn then: about the
                    // way there for now, and looked up when somebody asks again.
                    if (_mapBusyLogged != UnityEngine.Time.frameCount / 60)
                    {
                        _mapBusyLogged = UnityEngine.Time.frameCount / 60;
                        TFTVLogger.Always($"[AI plan] the map is being updated: {actor.DisplayName}'s way to {target.DisplayName} is taken as a straight line for now");
                    }

                    return (Vector3.Distance(actor.Pos, target.Pos) - reach) * WhileMapBusy;
                }
                catch
                {
                    cost = float.PositiveInfinity;
                }

                if (cost <= 0f && Vector3.Distance(actor.Pos, target.Pos) > reach + 0.5f)
                {
                    // No path found reads as 0 in some cases: treat as out of reach.
                    cost = float.PositiveInfinity;
                }

                Paths[key] = new PathMemo { From = actor.Pos, To = target.Pos, Cost = cost };
                return cost;
            }

            /// <summary>Strikes the actor can land on the target this turn with this weapon, walking there first: 0 if out of reach.</summary>
            internal static int StrikesThisTurn(TacticalActor actor, Weapon weapon, TacticalActorBase target, float actionPoints)
            {
                float strikeCost = actor.Equipments.GetAPToUseEquipment(weapon);

                if (strikeCost <= 0f || actionPoints < strikeCost)
                {
                    return 0;
                }

                // Cheap bound first: a straight line can't be longer than the path.
                if (Vector3.Distance(actor.Pos, target.Pos) > actor.MaxMoveRange + ReachOf(actor, target) + 0.5f)
                {
                    return 0;
                }

                float path = PathCost(actor, target);

                if (float.IsInfinity(path) || path > actionPoints - strikeCost)
                {
                    return 0;
                }

                return Mathf.Max(1, Mathf.FloorToInt((actionPoints - path + 0.001f) / strikeCost));
            }

            /// <summary>A revealed enemy it can walk up to and strike this turn with any melee weapon.</summary>
            internal static bool CanStrikeThisTurn(TacticalActor actor, out string why)
            {
                List<Weapon> melee = actor.Equipments.GetWeapons().Where(IsMelee).ToList();
                float ap = actor.CharacterStats.ActionPoints;

                List<TacticalActorBase> enemies = actor.TacticalFaction.Vision
                    .GetKnownActors(KnownState.Revealed, FactionRelation.Enemy, false)
                    .Where(e => e != null && e.IsAlive && e is TacticalActor soldier && !TFTVArtOfCrab.TargetCulling.BadTargets.ParalysedCaptureTargets.IgnoresParalysed(actor.TacticalFaction, soldier))
                    .OrderBy(e => (e.Pos - actor.Pos).sqrMagnitude)
                    .Take(MaxPathChecks)
                    .ToList();

                if (melee.Count == 0 || enemies.Count == 0)
                {
                    why = melee.Count == 0 ? "no melee weapon" : "no revealed enemy";
                    return false;
                }

                foreach (TacticalActorBase enemy in enemies)
                {
                    foreach (Weapon weapon in melee)
                    {
                        if (StrikesThisTurn(actor, weapon, enemy, ap) > 0)
                        {
                            why = $"can reach {enemy.DisplayName}";
                            return true;
                        }
                    }
                }

                TacticalActorBase nearest = enemies[0];
                float path = PathCost(actor, nearest);
                why = $"nearest revealed enemy {nearest.DisplayName} {Vector3.Distance(actor.Pos, nearest.Pos):0.0}m, " +
                    $"path {(float.IsInfinity(path) ? "none" : path.ToString("0.#") + " AP")}, has {ap:0.#} AP, strike {actor.Equipments.GetAPToUseEquipment(melee[0]):0.#} AP";
                return false;
            }

            internal static void ClearTurn()
            {
                Paths.Clear();
            }
        }

        /// <summary>
        /// A gunner with no shot from where it stands, and a known enemy near enough to matter, advances toward a
        /// spot from which it has a line of fire on that enemy. Tester report (2026-11-10): a Triton sniper 5 m
        /// from a soldier behind a wall spent the whole mission shuffling a tile back and forth and ending its turn
        /// with 14 of 15 AP. Its shot costs 11 AP, so no move-and-shoot was ever on offer, and Advance_Normal
        /// counts every spot within 7 m of an enemy as equally good. Done with a position score on Advance_Normal:
        /// a spot with a line of fire (Stances.HasLineOfFire, the step-out rules included) scores 1, any other
        /// <see cref="NoLineScore"/>.
        /// </summary>
        internal static class FiringLine
        {
            private const float NoLineScore = 0.35f;

            private static AIRoofAboveConsiderationDef _lineDef;

            private static readonly TFTVAIDecisionMemo<TacticalActorBase> BlindTargets = new TFTVAIDecisionMemo<TacticalActorBase>();
            private static readonly HashSet<TacticalActor> LoggedThisTurn = new HashSet<TacticalActor>();

            internal static void CreateDefs()
            {
                try
                {
                    _lineDef = Helper.CreateDefFromClone(DefCache.GetDef<AIRoofAboveConsiderationDef>("RoofAbove_AIConsiderationDef"),
                        "7e2d41c9-a05b-4f36-8d71-c4b9e3f0a258", "TFTV_AdvanceToFiringLine_AIConsiderationDef");

                    AIActionDef advance = DefCache.GetDef<AIActionDef>("Advance_Normal_AIActionDef");
                    AITargetEvaluation positions = advance?.Evaluations?.FirstOrDefault(e =>
                        e.TargetGeneratorDef is AIActorMovementZoneTargetGeneratorDef || e.TargetGeneratorDef is AIActorRangeZoneTargetGeneratorDef);

                    if (positions == null)
                    {
                        TFTVLogger.Always("TFTV AI: no position evaluation in Advance_Normal_AIActionDef; no advance to a firing line");
                        return;
                    }

                    positions.Considerations = positions.Considerations.AddToArray(new AIAdjustedConsideration
                    {
                        Consideration = _lineDef,
                        ScoreCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f)
                    });
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            internal static bool TryScorePosition(BaseDef def, TacticalActor actor, TacAITarget target, out float score)
            {
                score = 1f;

                if (_lineDef == null || def != _lineDef || actor == null || target == null)
                {
                    return false;
                }

                // A technician on its way to a turret spot goes by that alone.
                TacticalActorBase enemy = TFTVAITurretSpots.WalksToSpot(actor) ? null : BlindTarget(actor);

                if (enemy != null)
                {
                    score = Stances.HasLineOfFire(actor, target.Pos, enemy.Pos) && CanStillShoot(actor, target) ? 1f : NoLineScore;
                }
                else if (HasSomebodyInRange(actor) && !CanStillShoot(actor, target))
                {
                    score = NoLineScore;
                }

                if (IsTooClose(actor, target))
                {
                    score *= TooCloseScore;
                }

                // Advancing to where it stands is no advance: once the spots in the open were scored 0, a unit low on AP
                // picked its own tile, "moved" nowhere and decided again (2026-12-16 log).
                if ((target.Pos - actor.Pos).sqrMagnitude < 0.01f)
                {
                    score = 0f;
                }

                // A spot the Art of Crab would refuse at the last moment (low AP, no cover): the unit picked it, stood
                // still and had to decide again. Scored 0, so a covered spot or another action wins instead.
                if (score > 0f && TFTVArtOfCrab.StepOutOfCoverFix.WouldHoldInPlace(actor, target))
                {
                    score = 0f;
                    HeldSpots++;
                }

                return true;
            }

            /// <summary>
            /// A gunner's advance shouldn't end right next to an enemy: it gets there with its AP spent and stands in
            /// the open for the enemy's turn. Tester log (2026-11-14): The Puppeteer ran to 3 m from a Kaos Buggy with
            /// 0.3 AP left, and the buggy killed it. Advance_Normal scores every spot within 7 m of an enemy the same.
            /// </summary>
            private const float TooCloseRange = 3.5f;
            private const float TooCloseScore = 0.25f;

            /// <summary>Kept beyond the flames of a flamethrower when there is no AP left for a shot.</summary>
            private const float FlameMargin = 1f;

            private static readonly TFTVAIDecisionMemo<bool> InRange = new TFTVAIDecisionMemo<bool>();

            /// <summary>
            /// A gunner with the AP for a shot and an enemy it can hurt within its gun's range: not the time to spend all of it on
            /// walking. Theia, 22 m from Infinity, ran 22 AP to a spot 6 m from its flamethrower and had nothing left to fire with
            /// (playtest 2026-12-25).
            /// </summary>
            private static bool HasSomebodyInRange(TacticalActor actor)
            {
                Weapon weapon = actor.Equipments?.SelectedWeapon;

                if (weapon == null || actor.IsControlledByPlayer || TFTVAISquadPlanner.IsLoadedFlamethrower(weapon) || TFTVAITurretSpots.WalksToSpot(actor))
                {
                    return false;
                }

                if (!InRange.TryGet(actor, weapon, out bool somebody))
                {
                    somebody = SuppressAI.CanFire(weapon)
                        && actor.CharacterStats.ActionPoints >= actor.Equipments.GetAPToUseEquipment(weapon)
                        && Stances.KnownEnemies(actor).Any(e => Vector3.Distance(actor.Pos, e.Pos) <= weapon.WeaponDef.EffectiveRange
                            && TFTVAILowThreatTargets.WorthNearing(actor, e) && ShotDamage(weapon, e) >= MinShotDamage);
                    InRange.Set(actor, weapon, somebody);
                }

                return somebody;
            }

            /// <summary>Per shot, after armour: below this the gun barely scratches the target and isn't worth closing in for.</summary>
            private const float MinShotDamage = 10f;

            private static readonly Dictionary<TacticalActor, KeyValuePair<int, List<KeyValuePair<Vector3, float>>>> GunnerEnemiesByFrame =
                new Dictionary<TacticalActor, KeyValuePair<int, List<KeyValuePair<Vector3, float>>>>();

            /// <summary>A gunner (a gun it can fire) on a spot within <see cref="TooCloseRange"/> of a known enemy, or in its flames.</summary>
            private static bool IsTooClose(TacticalActor actor, TacAITarget target)
            {
                Vector3 pos = target.Pos;
                int frame = Time.frameCount;

                if (!GunnerEnemiesByFrame.TryGetValue(actor, out KeyValuePair<int, List<KeyValuePair<Vector3, float>>> cached) || cached.Key != frame)
                {
                    bool burnsThem = TFTVAISquadPlanner.FlameRangeOf(actor) > 0f;
                    List<KeyValuePair<Vector3, float>> enemies = !actor.IsControlledByPlayer && actor.Equipments != null && actor.Equipments.GetWeapons().Any(SuppressAI.CanFire)
                        ? Stances.KnownEnemies(actor).Select(e => new KeyValuePair<Vector3, float>(e.Pos, burnsThem ? 0f : TFTVAISquadPlanner.FlameRangeOf(e as TacticalActor))).ToList()
                        : new List<KeyValuePair<Vector3, float>>();

                    cached = new KeyValuePair<int, List<KeyValuePair<Vector3, float>>>(frame, enemies);
                    GunnerEnemiesByFrame[actor] = cached;
                }

                foreach (KeyValuePair<Vector3, float> enemy in cached.Value)
                {
                    float distance = (enemy.Key - pos).magnitude;

                    if (distance < TooCloseRange || (enemy.Value > 0f && distance < enemy.Value + FlameMargin && !CanStillShoot(actor, target)))
                    {
                        return true;
                    }
                }

                return false;
            }

            /// <summary>
            /// What one shot of the weapon does to the target's health on the body part it hurts most, which is how the AI
            /// picks the part it shoots at (AIUtil.GetShootTarget). Passing the actor itself as the receiver would take its
            /// thickest armour: on 2026-12-14 that read 0 per shot for Gauss and laser rifles against an Armadillo (front
            /// armour 60), so the gunners sought no firing line, while the same rifles hit its sides and turret for 20-26.
            /// Parts with no health left (the Armadillo's front lights, which the AI can't target) don't count.
            /// </summary>
            private static float ShotDamage(Weapon weapon, TacticalActorBase target)
            {
                float best = TFTVAIVehicleTargets.BestPartDamagePerRound(weapon.GetDamagePayload(), target);
                DamagePayload defPayload = weapon.WeaponDef.DamagePayload;
                return best * Mathf.Max(1, defPayload.AutoFireShotCount) * Mathf.Max(1, defPayload.ProjectilesPerShot);
            }

            /// <summary>
            /// The enemy a gunner with no shot from here should get a line on: the nearest one its gun can hurt. Null if
            /// it has a shot, or nobody it can hurt is near. Kept for the decision.
            /// </summary>
            private static TacticalActorBase BlindTarget(TacticalActor actor)
            {
                Weapon weapon = actor.Equipments?.SelectedWeapon;

                if (weapon == null || actor.IsControlledByPlayer)
                {
                    return null;
                }

                if (BlindTargets.TryGet(actor, weapon, out TacticalActorBase known))
                {
                    return known;
                }

                TacticalActorBase enemy = null;

                if (SuppressAI.CanFire(weapon)
                    && actor.CharacterStats.ActionPoints >= actor.Equipments.GetAPToUseEquipment(weapon)
                    && !Stances.HasShotFromHere(actor, weapon))
                {
                    float reach = weapon.WeaponDef.EffectiveRange * 1.5f + actor.MaxMoveRange;

                    List<TacticalActorBase> near = Stances.KnownEnemies(actor)
                        .Where(e => Vector3.Distance(actor.Pos, e.Pos) <= reach && TFTVAILowThreatTargets.WorthNearing(actor, e))
                        .OrderBy(e => (e.Pos - actor.Pos).sqrMagnitude)
                        .ToList();

                    enemy = near.FirstOrDefault(e => ShotDamage(weapon, e) >= MinShotDamage);

                    if (LoggedThisTurn.Add(actor))
                    {
                        if (enemy != null)
                        {
                            TFTVLogger.Always($"TFTV AI: {actor.DisplayName} has no shot from where it stands; its advance looks for a line of fire on " +
                                $"{enemy.DisplayName} {Vector3.Distance(actor.Pos, enemy.Pos):0.0}m away");
                        }
                        else if (near.Count > 0)
                        {
                            TFTVLogger.Always($"TFTV AI: {actor.DisplayName} has no shot from where it stands, and its {weapon.WeaponDef.name} can't hurt " +
                                $"anyone near ({string.Join(", ", near.Select(e => $"{e.DisplayName} {ShotDamage(weapon, e):0}"))} per shot): no firing line sought");
                        }
                    }
                }

                BlindTargets.Set(actor, weapon, enemy);
                return enemy;
            }

            /// <summary>
            /// A firing line only counts if the shot is still affordable once there: a shotgun Assault with no shot from
            /// where it stood spent all 21 AP running to a spot 3-4 m from the enemy with a line of fire, and had no AP
            /// left to fire (2026-12-16 log; its best move-and-shoot spot was taken by an ally that turn).
            /// </summary>
            private static bool CanStillShoot(TacticalActor actor, TacAITarget target)
            {
                Weapon weapon = actor.Equipments?.SelectedWeapon;
                PhoenixPoint.Tactical.Entities.Abilities.ShootAbility shoot = weapon?.DefaultShootAbility;

                if (shoot == null)
                {
                    return true;
                }

                float walk = target.IsPathLengthValid ? target.PathLength : Vector3.Distance(actor.Pos, target.Pos);
                bool affordable = walk <= actor.GetMaxMoveAndActRange(shoot) + 0.1f;

                if (!affordable)
                {
                    TooFarForShot++;
                }

                return affordable;
            }

            /// <summary>Advance spots with a line of fire but no AP left for the shot once there, this turn.</summary>
            internal static int TooFarForShot;

            /// <summary>Advance spots scored 0 this turn because the Art of Crab would hold the move in place.</summary>
            internal static int HeldSpots;

            internal static void ClearTurn()
            {
                if (HeldSpots > 0)
                {
                    TFTVLogger.Always($"TFTV AI advance: {HeldSpots} spots in the open skipped for units low on AP (the move would have been cancelled)");
                }

                if (TooFarForShot > 0)
                {
                    TFTV.TFTVLogger.Always($"TFTV AI advance: {TooFarForShot} spots with a line of fire not counted as one, no AP left there for the shot");
                }

                HeldSpots = 0;
                TooFarForShot = 0;
                BlindTargets.Clear();
                LoggedThisTurn.Clear();
                GunnerEnemiesByFrame.Clear();
            }
        }

        /// <summary>
        /// Stalking. A melee fighter (no gun it can fire) that can't reach anyone to strike this turn closes in only
        /// by spots no known enemy can see, so it ends its turn hidden within a charge of its prey instead of in the
        /// open next to it. Done with a position score on the plain moves (Advance_Normal and Dash): a spot an
        /// enemy sees scores <see cref="SeenSpotScore"/>, a hidden one 1. Strikes are untouched: as soon as a target
        /// is in reach, MoveAndStrike takes it.
        /// </summary>
        internal static class Stalking
        {
            private const float SeenSpotScore = 0.15f;

            /// <summary>
            /// Where a strike next turn is possible, the spot has to allow it: hidden and within reach scores 1, in view and within
            /// reach <see cref="SeenStrikeScore"/>, anywhere out of reach x<see cref="NoStrikeScore"/>. Hiding alone decided before:
            /// a berserker 18.4 AP of walking from its prey walked 11.7 of the 18 AP it had to a hidden spot 10 AP away from it, one
            /// AP too far for the strike, and two of them went five turns without striking anybody (tester 2026-12-27).
            /// </summary>
            private const float SeenStrikeScore = 0.6f;
            private const float NoStrikeScore = 0.35f;

            private static AIRoofAboveConsiderationDef _hiddenDef;

            /// <summary>Kept while the unit hasn't moved or spent AP (re-checked every couple of seconds for newly seen enemies).</summary>
            private static readonly Dictionary<TacticalActor, StalkerMemo> Stalkers = new Dictionary<TacticalActor, StalkerMemo>();

            private const double StalkerMemoSeconds = 2.0;

            private struct StalkerMemo
            {
                internal Vector3 Pos;
                internal float ActionPoints;
                internal long Stamp;
                internal bool Value;
                /// <summary>Melee only and nobody in reach this turn, whether it hides, rushes or has run out of patience.</summary>
                internal bool ClosesIn;
                internal TacticalActorBase RushTarget;
            }

            /// <summary>
            /// Rush (user design 2026-12-12, after Zig Zig Zog's report): two melee-only scavengers shadowed a lone
            /// assault for four turns, always a few AP short of a strike, hiding or stopping 7-12 m away, so she walked
            /// on untroubled. Hiding is still the rule, since rushing in the open too often gets melee units shot; but a
            /// melee unit that can't strike this turn and could reach a target by next turn (path no longer than its AP
            /// now plus its full AP next turn, less a strike) rushes it, scoring spots by nearness to it rather than by
            /// cover, when there is a good chance to overwhelm it:
            /// - the target is weakened: bleeding, below <see cref="InjuredShare"/> of its HP, stunned, paralysed, or
            ///   carrying paralysis of a quarter of its threshold or more (the first Action Points it takes); or
            /// - its side brings twice the numbers: melee units of its faction that could reach the target by next turn
            ///   (itself included) are at least twice the target and the enemies within <see cref="GroupRadius"/> of it.
            /// </summary>
            private const float InjuredShare = 0.6f;
            private const float ParalysisStep = 0.25f;
            private const float GroupRadius = 8f;
            private const int MaxRushTargets = 4;

            /// <summary>Distance beyond striking reach at which a rush spot scores as low as a seen one.</summary>
            private const float RushFalloff = 12f;

            private static readonly HashSet<TacticalActor> RushLoggedThisTurn = new HashSet<TacticalActor>();

            private static bool MeleeOnly(TacticalActor actor)
            {
                return actor != null && actor.IsAlive && !actor.IsEvacuated && actor.Equipments != null && !TFTVAIVehicleTargets.IsVehicle(actor)
                    && !actor.Equipments.GetWeapons().Any(SuppressAI.CanFire)
                    && actor.Equipments.GetWeapons().Any(MeleeReach.IsMelee)
                    && (actor.Status == null || !actor.Status.HasStatus<PanicStatus>());
            }

            /// <summary>Whether the unit can walk up to the target and strike it by the end of its next turn.</summary>
            private static bool ReachesByNextTurn(TacticalActor actor, TacticalActorBase target, out float path)
            {
                path = float.PositiveInfinity;
                List<Weapon> melee = actor.Equipments.GetWeapons().Where(MeleeReach.IsMelee).ToList();

                if (melee.Count == 0)
                {
                    return false;
                }

                float strike = melee.Min(w => actor.Equipments.GetAPToUseEquipment(w));
                float budget = (float)actor.CharacterStats.ActionPoints + actor.CharacterStats.ActionPoints.Max - strike;

                // Cheap bound first: two turns of movement in a straight line.
                if (Vector3.Distance(actor.Pos, target.Pos) > actor.MaxMoveRange * 2.5f + 3f)
                {
                    return false;
                }

                path = MeleeReach.PathCost(actor, target);
                return !float.IsInfinity(path) && path <= budget;
            }

            private static bool Weakened(TacticalActorBase target, out string why)
            {
                why = null;

                if (!(target is TacticalActor actor) || actor.Status == null)
                {
                    return false;
                }

                if (actor.Status.HasStatus<BleedStatus>())
                {
                    why = "bleeding";
                    return true;
                }

                float max = actor.CharacterStats.Health.Max;
                float health = actor.CharacterStats.Health;

                if (max > 0f && health < InjuredShare * max)
                {
                    why = $"injured, {health:0} of {max:0} HP";
                    return true;
                }

                if (actor.Status.HasStatus<ParalysedStatus>())
                {
                    why = "paralysed";
                    return true;
                }

                ParalysisDamageOverTimeStatus paralysis = actor.Status.GetStatus<ParalysisDamageOverTimeStatus>();

                if (paralysis != null)
                {
                    float threshold = TFTV.TFTVUI.Tactical.StatusForecast.GetParalysisThreshold(paralysis);

                    if (threshold > 0f && paralysis.FullDamageValue / threshold >= ParalysisStep)
                    {
                        why = $"paralysis {paralysis.FullDamageValue:0}/{threshold:0}";
                        return true;
                    }
                }

                if (actor.Status.GetStatuses<StunStatus>().Any())
                {
                    why = "stunned";
                    return true;
                }

                return false;
            }

            /// <summary>The enemy worth rushing, if any (see <see cref="StalkerMemo"/>'s notes above the constants).</summary>
            private static TacticalActorBase RushTarget(TacticalActor actor, out string why)
            {
                why = null;

                List<TacticalActorBase> enemies = actor.TacticalFaction.Vision
                    .GetKnownActors(KnownState.Revealed, FactionRelation.Enemy, false)
                    .Where(e => e != null && e.IsAlive && e is TacticalActor soldier && !TFTVArtOfCrab.TargetCulling.BadTargets.ParalysedCaptureTargets.IgnoresParalysed(actor.TacticalFaction, soldier)
                        && !TFTVAIBlastDanger.Explodes(soldier))
                    .ToList();

                foreach (TacticalActorBase target in enemies.OrderBy(e => (e.Pos - actor.Pos).sqrMagnitude).Take(MaxRushTargets))
                {
                    if (!ReachesByNextTurn(actor, target, out float path))
                    {
                        continue;
                    }

                    if (Weakened(target, out string weak))
                    {
                        why = $"{weak}; path {path:0.#} AP";
                        return target;
                    }

                    int group = enemies.Count(e => (e.Pos - target.Pos).sqrMagnitude <= GroupRadius * GroupRadius);

                    List<TacticalActor> pack = actor.TacticalFaction.TacticalActors
                        .Where(a => a == actor || (!a.IsControlledByPlayer && MeleeOnly(a) && ReachesByNextTurn(a, target, out _)))
                        .ToList();

                    if (pack.Count >= 2 * group)
                    {
                        why = $"{pack.Count} melee ({string.Join(", ", pack.Select(a => a.DisplayName))}) against {group}; path {path:0.#} AP";
                        return target;
                    }
                }

                return null;
            }
            private static readonly HashSet<TacticalActor> LoggedThisTurn = new HashSet<TacticalActor>();

            /// <summary>
            /// Turns in a row a unit may start out of reach and keep to hidden spots; after that it advances like any
            /// other melee unit. A bandit boss with an axe spent four turns behind a rock 13-15 AP of walking from the
            /// squad, needing 10 AP left for a strike: every spot that brought it in reach was in view, so it moved a
            /// tile and ended its turns with 17-18 of 20 AP (tester log 2026-12-09, "bubbling" behind the rock).
            /// </summary>
            private const int PatienceTurns = 2;

            /// <summary>Unit => (faction turn it last started out of reach, turns in a row it has). Kept across turns.</summary>
            private static readonly Dictionary<TacticalActor, KeyValuePair<int, int>> StalkStreaks = new Dictionary<TacticalActor, KeyValuePair<int, int>>();

            /// <summary>Units whose first check of the turn has been counted.</summary>
            private static readonly HashSet<TacticalActor> CountedThisTurn = new HashSet<TacticalActor>();

            /// <summary>
            /// Counts the turns in a row the unit started out of reach (only its first check of a turn counts, so a unit
            /// that struck and then ran out of reach doesn't count as waiting) and says whether its patience is spent.
            /// </summary>
            private static bool PatienceSpent(TacticalActor actor, bool outOfReach, out int streak)
            {
                int turn = actor.TacticalFaction?.TurnNumber ?? 0;
                streak = 0;

                if (CountedThisTurn.Add(actor))
                {
                    if (!outOfReach)
                    {
                        StalkStreaks.Remove(actor);
                        return false;
                    }

                    streak = 1;

                    if (StalkStreaks.TryGetValue(actor, out KeyValuePair<int, int> last) && last.Key == turn - 1)
                    {
                        streak = last.Value + 1;
                    }

                    // Units from earlier missions are destroyed objects by now.
                    foreach (TacticalActor gone in StalkStreaks.Keys.Where(a => a == null).ToList())
                    {
                        StalkStreaks.Remove(gone);
                    }

                    StalkStreaks[actor] = new KeyValuePair<int, int>(turn, streak);
                }
                else if (StalkStreaks.TryGetValue(actor, out KeyValuePair<int, int> now) && now.Key == turn)
                {
                    streak = now.Value;
                }

                return streak > PatienceTurns;
            }

            internal static void CreateDefs()
            {
                try
                {
                    _hiddenDef = Helper.CreateDefFromClone(DefCache.GetDef<AIRoofAboveConsiderationDef>("RoofAbove_AIConsiderationDef"),
                        "c3a95e1f-7b24-4d86-9f02-5e8b1a6d4c73", "TFTV_StalkHidden_AIConsiderationDef");

                    int added = 0;

                    foreach (string name in new[] { "Advance_Normal_AIActionDef", "Dash_AIActionDef" })
                    {
                        AIActionDef move = DefCache.GetDef<AIActionDef>(name);
                        AITargetEvaluation positions = move?.Evaluations?.FirstOrDefault(e =>
                            e.TargetGeneratorDef is AIActorMovementZoneTargetGeneratorDef || e.TargetGeneratorDef is AIActorRangeZoneTargetGeneratorDef);

                        if (positions == null)
                        {
                            TFTVLogger.Always($"TFTV AI: no position evaluation in {name}; no stalking on it");
                            continue;
                        }

                        positions.Considerations = positions.Considerations.AddToArray(new AIAdjustedConsideration
                        {
                            Consideration = _hiddenDef,
                            ScoreCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f)
                        });

                        added++;
                    }

                    TFTVLogger.Always($"TFTV AI: stalking added to {added} plain moves");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            internal static bool TryScorePosition(BaseDef def, TacticalActor actor, TacAITarget target, out float score)
            {
                score = 1f;

                if (_hiddenDef == null || def != _hiddenDef || actor == null || target == null)
                {
                    return false;
                }

                bool stalker = IsStalker(actor, out TacticalActorBase rushTarget, out bool closesIn);

                if (!closesIn)
                {
                    return true;
                }

                bool strikes = TFTVAIClosestPath.StrikesNextTurnFrom(actor, target.Pos, out bool strikePossible);
                float strikeFactor = strikes || !strikePossible ? 1f : NoStrikeScore;

                if (!stalker)
                {
                    score = strikeFactor;
                    return true;
                }

                if (rushTarget != null)
                {
                    Vector3 flat = target.Pos - rushTarget.Pos;
                    flat.y = 0f;
                    float beyond = Mathf.Max(0f, flat.magnitude - MeleeReach.StrikeReach);
                    score = Mathf.Lerp(1f, SeenSpotScore, Mathf.Clamp01(beyond / RushFalloff)) * strikeFactor;
                    return true;
                }

                bool seen = Stances.KnownEnemies(actor).Any(e => Stances.CanSee(e, actor, target.Pos));
                score = (seen ? (strikes ? SeenStrikeScore : SeenSpotScore) : 1f) * strikeFactor;
                return true;
            }

            /// <summary>
            /// Melee only, and nobody in reach this turn. Cached while the unit stays put (see <see cref="Stalkers"/>).
            /// <paramref name="rushTarget"/> is set when it rushes that enemy instead of hiding.
            /// </summary>
            private static bool IsStalker(TacticalActor actor, out TacticalActorBase rushTarget, out bool closesIn)
            {
                rushTarget = null;

                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                float ap = actor.CharacterStats?.ActionPoints ?? 0f;

                if (Stalkers.TryGetValue(actor, out StalkerMemo cached)
                    && (cached.Pos - actor.Pos).sqrMagnitude < 0.01f && Mathf.Abs(cached.ActionPoints - ap) < 0.01f
                    && (now - cached.Stamp) < StalkerMemoSeconds * System.Diagnostics.Stopwatch.Frequency
                    && (cached.RushTarget == null || cached.RushTarget.IsAlive))
                {
                    rushTarget = cached.RushTarget;
                    closesIn = cached.ClosesIn;
                    return cached.Value;
                }

                bool stalker = false;
                closesIn = false;
                string why = null;

                // A vehicle doesn't sneak: too big to hide, armoured, and it is no use away from the enemy. An Aspida went
                // sideways by hidden spots for two turns while it was shot at from afar (user, 2026-12-24).
                if (!actor.IsControlledByPlayer && actor.Equipments != null && !TFTVAIVehicleTargets.IsVehicle(actor)
                    && !actor.Equipments.GetWeapons().Any(SuppressAI.CanFire)
                    && actor.Equipments.GetWeapons().Any(MeleeReach.IsMelee)
                    && (actor.Status == null || !actor.Status.HasStatus<PhoenixPoint.Tactical.Entities.Statuses.PanicStatus>()))
                {
                    stalker = !MeleeReach.CanStrikeThisTurn(actor, out why);
                    closesIn = stalker;

                    if (stalker)
                    {
                        rushTarget = RushTarget(actor, out string rushWhy);

                        if (rushTarget != null && RushLoggedThisTurn.Add(actor))
                        {
                            TFTVLogger.Always($"TFTV AI rush: {actor.DisplayName} can't strike anyone this turn ({why}) but rushes " +
                                $"{rushTarget.DisplayName} in the open ({rushWhy})");
                        }
                    }

                    if (rushTarget != null)
                    {
                        PatienceSpent(actor, true, out _);
                    }
                    else if (PatienceSpent(actor, stalker, out int streak))
                    {
                        stalker = false;

                        if (LoggedThisTurn.Add(actor))
                        {
                            TFTVLogger.Always($"TFTV AI stalk: {actor.DisplayName} can't strike anyone this turn ({why}), turn {streak} in a row; " +
                                "it stops hiding and advances in the open");
                        }
                    }
                }

                if (stalker && rushTarget == null && LoggedThisTurn.Add(actor))
                {
                    TFTVLogger.Always($"TFTV AI stalk: {actor.DisplayName} can't strike anyone this turn ({why}); it closes in by hidden spots");
                }

                Stalkers[actor] = new StalkerMemo { Pos = actor.Pos, ActionPoints = ap, Stamp = now, Value = stalker, ClosesIn = closesIn, RushTarget = rushTarget };
                return stalker;
            }

            internal static void ClearTurn()
            {
                Stalkers.Clear();
                LoggedThisTurn.Clear();
                RushLoggedThisTurn.Clear();
                CountedThisTurn.Clear();
                MeleeReach.ClearTurn();
                DashUse.ClearTurn();
            }
        }

        /// <summary>
        /// When a plain Dash is worth it. Dash costs a quarter of the unit's AP and covers up to half its movement, so it
        /// always beats walking the same way, but its score only rewards getting nearer an enemy. A Forsaken berserker
        /// (Skorn, 7.9 of 9 AP) with a pistol shot at a soldier 9 m away dashed 3.6 m (Dash 4.1 against the shot 0.87),
        /// walked 2.8 m, could not reach her for a blade strike and fired one shot instead of three (playtest 2026-12-12).
        ///
        /// Early exit on Dash_AIActionDef:
        /// - no Dash if it can already walk up and strike this turn (the strike actions do that);
        /// - Dash if a strike comes within reach only with it: the path to striking distance is no longer than the Dash
        ///   plus what it can still walk after paying for the Dash and the strike;
        /// - otherwise no Dash if it has a shot to take from where it stands;
        /// - otherwise Dash, to close in.
        /// </summary>
        internal static class DashUse
        {
            /// <summary>Share of max AP a Dash costs, and share of the movement it covers (Dash_AbilityDef, read from play logs).</summary>
            private const float DashCostShare = 0.25f;
            private const float DashRangeShare = 0.5f;

            /// <summary>Nearest revealed enemies checked for a strike after a Dash.</summary>
            private const int MaxStrikeChecks = 4;

            private const float DefaultEffectiveRange = 20f;

            private static AIHasEquipmentConsiderationDef _dashWorthDef;

            private static readonly Dictionary<TacticalActor, KeyValuePair<int, bool>> ByFrame = new Dictionary<TacticalActor, KeyValuePair<int, bool>>();
            private static readonly HashSet<TacticalActor> LoggedThisTurn = new HashSet<TacticalActor>();

            internal static void CreateDefs()
            {
                try
                {
                    _dashWorthDef = Helper.CreateDefFromClone(DefCache.GetDef<AIHasEquipmentConsiderationDef>("HasGun_AIConsiderationDef"),
                        "c6ff30d7-edf7-44b3-8081-245f5bb310e3", "TFTV_DashWorthIt_AIConsiderationDef");

                    PeekAndFallBackAI.AddEarlyExit(DefCache.GetDef<AIActionDef>("Dash_AIActionDef"), _dashWorthDef);
                    TFTVLogger.Always("TFTV AI: Dash only when it leads to a strike or there is no shot to take");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            internal static bool TryScoreGate(BaseDef def, TacticalActor actor, out float score)
            {
                score = 1f;

                if (def == null || _dashWorthDef == null || def != _dashWorthDef)
                {
                    return false;
                }

                try
                {
                    score = actor == null || WorthIt(actor) ? 1f : 0f;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    score = 1f;
                }

                return true;
            }

            private static bool WorthIt(TacticalActor actor)
            {
                int frame = Time.frameCount;

                if (ByFrame.TryGetValue(actor, out KeyValuePair<int, bool> cached) && cached.Key == frame)
                {
                    return cached.Value;
                }

                bool worth = Decide(actor, out string why);
                ByFrame[actor] = new KeyValuePair<int, bool>(frame, worth);

                if (!worth && LoggedThisTurn.Add(actor))
                {
                    TFTVLogger.Always($"TFTV AI dash: {actor.DisplayName} won't dash: {why}");
                }

                return worth;
            }

            private static bool Decide(TacticalActor actor, out string why)
            {
                if (actor.Equipments == null)
                {
                    why = null;
                    return true;
                }

                if (MeleeReach.CanStrikeThisTurn(actor, out string reach))
                {
                    why = $"it can walk up and strike ({reach})";
                    return false;
                }

                if (StrikeWithDash(actor))
                {
                    why = null;
                    return true;
                }

                string shot = ShotFromHere(actor);

                if (shot != null)
                {
                    why = $"no strike in reach even with a Dash, and it has a shot from here ({shot})";
                    return false;
                }

                why = null;
                return true;
            }

            /// <summary>A revealed enemy within striking distance after a Dash and a walk with what AP is left.</summary>
            private static bool StrikeWithDash(TacticalActor actor)
            {
                List<Weapon> melee = actor.Equipments.GetWeapons().Where(MeleeReach.IsMelee).ToList();

                if (melee.Count == 0)
                {
                    return false;
                }

                float max = actor.CharacterStats.ActionPoints.Max;
                float ap = actor.CharacterStats.ActionPoints;
                float dashCost = DashCostShare * max;
                float dashRange = DashRangeShare * max;

                IEnumerable<TacticalActorBase> enemies = actor.TacticalFaction.Vision
                    .GetKnownActors(KnownState.Revealed, FactionRelation.Enemy, false)
                    .Where(e => e != null && e.IsAlive && e is TacticalActor soldier && !TFTVArtOfCrab.TargetCulling.BadTargets.ParalysedCaptureTargets.IgnoresParalysed(actor.TacticalFaction, soldier))
                    .OrderBy(e => (e.Pos - actor.Pos).sqrMagnitude)
                    .Take(MaxStrikeChecks);

                foreach (TacticalActorBase enemy in enemies)
                {
                    foreach (Weapon weapon in melee)
                    {
                        float walkAfter = ap - dashCost - actor.Equipments.GetAPToUseEquipment(weapon);

                        if (walkAfter < 0f)
                        {
                            continue;
                        }

                        if (Vector3.Distance(actor.Pos, enemy.Pos) > dashRange + walkAfter + 3f)
                        {
                            continue;
                        }

                        float path = MeleeReach.PathCost(actor, enemy);

                        if (!float.IsInfinity(path) && path <= dashRange + walkAfter)
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            /// <summary>A gun it can fire now with the AP for it, and a known enemy within its effective range in its line of fire; null if none.</summary>
            private static string ShotFromHere(TacticalActor actor)
            {
                float ap = actor.CharacterStats.ActionPoints;

                foreach (Weapon weapon in actor.Equipments.GetWeapons().Where(SuppressAI.CanFire))
                {
                    if (ap < actor.Equipments.GetAPToUseEquipment(weapon))
                    {
                        continue;
                    }

                    if (Stances.HasShotFromHere(actor, weapon))
                    {
                        return weapon.WeaponDef.name;
                    }

                    float range = weapon.WeaponDef.EffectiveRange;
                    range = range > 0f && !float.IsInfinity(range) ? range : DefaultEffectiveRange;

                    TacticalActorBase target = Stances.KnownEnemies(actor)
                        .Where(e => Vector3.Distance(actor.Pos, e.Pos) <= range)
                        .OrderBy(e => (e.Pos - actor.Pos).sqrMagnitude)
                        .FirstOrDefault(e => Stances.HasLineOfFire(actor, actor.Pos, e.Pos));

                    if (target != null)
                    {
                        return $"{weapon.WeaponDef.name} at {target.DisplayName} {Vector3.Distance(actor.Pos, target.Pos):0.0}m";
                    }
                }

                return null;
            }

            internal static void ClearTurn()
            {
                ByFrame.Clear();
                LoggedThisTurn.Clear();
            }
        }
    }
}
