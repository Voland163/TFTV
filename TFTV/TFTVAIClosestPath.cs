using Base.AI;
using Base.AI.Defs;
using Base.Utils.Maths;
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
    /// Cheaper "closest enemy by path" scoring (AIClosestEnemyConsideration with DistanceType.PathLength).
    ///
    /// Vanilla runs one A* from the scored tile to every known enemy. Dash scores every tile in its move zone this
    /// way (TFTV swapped its straight-line check for Worm_ClosestPathToEnemy), so a few hundred tiles against eight
    /// soldiers meant thousands of pathfinds per evaluation.
    ///
    /// A walk is never shorter than the straight line, so enemies are tried nearest first by straight line, and the
    /// search stops as soon as the next one's straight-line distance can't beat the best walk found (or is past
    /// MaxDistance, where the score is 0 anyway). The score is the same as vanilla's with one exception: vanilla
    /// counts an enemy it finds no path to as 8 m away, and a skipped far enemy can't get that phantom 8 m.
    ///
    /// Only defs that weigh enemies equally and don't set the enemy as the target take this route; the rest stay
    /// vanilla.
    ///
    /// It also gives melee units walking distance on the plain advances (see <see cref="PlainAdvances"/>).
    /// </summary>
    internal static class TFTVAIClosestPath
    {
        /// <summary>Path length vanilla's GetPathLength returns when it finds no path.</summary>
        private const float NoPathLength = 8f;

        /// <summary>
        /// Margin under the straight line: a path runs between tile centres, so its start and end can sit a little
        /// closer together than the scored position and the enemy.
        /// </summary>
        private const float Slack = 1f;

        private static readonly List<KeyValuePair<float, TacticalActorBase>> Enemies = new List<KeyValuePair<float, TacticalActorBase>>();
        private static readonly Comparison<KeyValuePair<float, TacticalActorBase>> ByBound = (a, b) => a.Key.CompareTo(b.Key);

        private static int _tiles;
        private static int _paths;
        private static int _vanillaPaths;
        private static int _underBound;
        private static int _mapBusy;

        /// <summary>
        /// Plain advances that measure the distance to the nearest enemy in a straight line. Within 7 m every spot
        /// scores the same, so a melee unit on an upper floor above the fight has nowhere better to go and never
        /// looks for the stairs (tester log 2026-11-14: an Arthron shuffled along a third floor for four turns).
        /// Their check becomes a walking-distance clone; units with a gun they can fire keep the straight line,
        /// since they only need to get within range, and it costs no pathfinding.
        /// </summary>
        private static readonly string[] PlainAdvances =
        {
            "Crabman_Advance_Normal_WithoutShield_AIActionDef",
            "Advance_Normal_AIActionDef",
            "Advance_Normal_WithoutShield_AIActionDef",
            "Advance_UnderCover_AIActionDef",
            "Fishman_Advance_Normal_AIActionDef",
            "Siren_Advance_AIActionDef"
        };

        /// <summary>Straight-line check => GUID of its walking clone.</summary>
        private static readonly Dictionary<string, string> WalkingCloneGuids = new Dictionary<string, string>
        {
            { "Crabman_ClosestLineToEnemy_AIConsiderationDef", "b0999fd7-5dbf-4fff-97ab-3b08348ad54d" },
            { "ClosestLineToEnemy_AIConsiderationDef", "da3defea-658f-42fa-a4c4-ba28bebd653e" },
            { "Fishman_ClosestLineToEnemy_AIConsiderationDef", "cc447475-2581-4709-a13c-77f569e99e01" },
            { "Siren_ClosestEnemy_AIConsiderationDef", "725cffd4-92c8-4e97-9abb-310c2bd9cea8" }
        };

        /// <summary>Walks are longer than straight lines: the far end of the score scale stretches by this much.</summary>
        private const float WalkingMaxDistanceFactor = 1.5f;

        /// <summary>Reach of the stock walking checks (ClosestPathToEnemy and friends).</summary>
        private const float WalkingDestinationRadius = 1.7f;

        /// <summary>Walking clone => the straight-line check it replaced, for units that aren't melee only.</summary>
        private static readonly Dictionary<AIClosestEnemyConsiderationDef, AIClosestEnemyConsiderationDef> LineFor =
            new Dictionary<AIClosestEnemyConsiderationDef, AIClosestEnemyConsiderationDef>();

        private static readonly Dictionary<TacticalActor, KeyValuePair<int, bool>> MeleeOnlyByFrame = new Dictionary<TacticalActor, KeyValuePair<int, bool>>();

        /// <summary>Swaps the plain advances' straight-line check for a walking one. Called once, after the other AI defs are made.</summary>
        internal static void CreateDefs()
        {
            try
            {
                Dictionary<AIClosestEnemyConsiderationDef, AIClosestEnemyConsiderationDef> clones =
                    new Dictionary<AIClosestEnemyConsiderationDef, AIClosestEnemyConsiderationDef>();
                List<string> swapped = new List<string>();

                DefCache defCache = TFTVMain.Main.DefCache;

                foreach (string name in PlainAdvances)
                {
                    AIActionDef action = defCache.GetDef<AIActionDef>(name);

                    if (action?.Evaluations == null)
                    {
                        TFTVLogger.Always($"TFTV AI walking advance: {name} not found");
                        continue;
                    }

                    foreach (AITargetEvaluation evaluation in action.Evaluations)
                    {
                        if (evaluation?.Considerations == null)
                        {
                            continue;
                        }

                        for (int i = 0; i < evaluation.Considerations.Length; i++)
                        {
                            AIAdjustedConsideration adjusted = evaluation.Considerations[i];

                            if (!(adjusted?.Consideration is AIClosestEnemyConsiderationDef line) || line.DistanceType != DistanceType.Line
                                || !WalkingCloneGuids.TryGetValue(line.name, out string guid))
                            {
                                continue;
                            }

                            if (!clones.TryGetValue(line, out AIClosestEnemyConsiderationDef walking))
                            {
                                walking = Helper.CreateDefFromClone(line, guid, "TFTV_Walking_" + line.name);
                                walking.DistanceType = DistanceType.PathLength;
                                walking.DestinationRadius = WalkingDestinationRadius;
                                walking.MaxDistance = line.MaxDistance * WalkingMaxDistanceFactor;
                                clones[line] = walking;
                                LineFor[walking] = line;
                            }

                            // A new array and a new entry: other actions cloned from this one may share either.
                            AIAdjustedConsideration[] considerations = evaluation.Considerations.ToArray();
                            considerations[i] = new AIAdjustedConsideration { Consideration = walking, ScoreCurve = adjusted.ScoreCurve };
                            evaluation.Considerations = considerations;
                            swapped.Add(name);
                        }
                    }
                }

                TFTVLogger.Always($"TFTV AI walking advance: melee units measure by walking distance on {string.Join(", ", swapped.Distinct())}");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>No gun it can fire, and a melee weapon. Cached per frame.</summary>
        private static bool IsMeleeOnly(TacticalActor actor)
        {
            int frame = Time.frameCount;

            if (MeleeOnlyByFrame.TryGetValue(actor, out KeyValuePair<int, bool> cached) && cached.Key == frame)
            {
                return cached.Value;
            }

            bool meleeOnly = actor.Equipments != null
                && !actor.Equipments.GetWeapons().Any(TFTVAICombatAbilities.SuppressAI.CanFire)
                && actor.Equipments.GetWeapons().Any(TFTVAICombatAbilities.MeleeReach.IsMelee);

            MeleeOnlyByFrame[actor] = new KeyValuePair<int, bool>(frame, meleeOnly);
            return meleeOnly;
        }

        /// <summary>Highest far score: under the 0.1 floor vanilla gives any spot with an enemy inside MaxDistance.</summary>
        private const float FarScoreTop = 0.09f;

        /// <summary>
        /// Score for a spot when every known enemy is past the check's MaxDistance. Vanilla scores such a spot 0
        /// (NoEnemiesValue, 0 in every stock def; MaxDistance is 32 m in all of them but the Guardian's 28 m), so a unit
        /// that can't get within 32 m of anyone this turn has no move worth making and ends its turn on the spot.
        /// Scavenging reinforcements arriving 45-60 m from the squad stood still with full AP turn after turn (tester
        /// log 2026-12-08: a Triton for two turns, two Mindfraggers). Here the score falls with the straight-line
        /// distance to the nearest known enemy, from just under 0.1 at MaxDistance, so any spot in range still beats
        /// any spot out of range. False if no enemy is known (vanilla's NoEnemiesValue stands) or one is in range.
        /// Walking checks pass outOfRangeOnFoot: their walks found nobody in range, whatever the straight line says.
        /// </summary>
        internal static bool TryFarScore(AIClosestEnemyConsiderationDef def, TacticalActor actor, Vector3 pos, out float score, bool outOfRangeOnFoot = false)
        {
            score = 0f;

            if (def == null || def.MaxDistance <= 0f || def.NoEnemiesValue > 0f || actor?.TacticalFaction?.AIBlackboard == null || actor.AIActor == null)
            {
                return false;
            }

            float nearest = NearestByLine(def, actor, pos);

            if (float.IsInfinity(nearest) || (nearest <= def.MaxDistance && !outOfRangeOnFoot))
            {
                return false;
            }

            float gain = NearestByLine(def, actor, actor.Pos) - nearest;

            // A second move in a turn has to bring it closer, as for the walking advances.
            if (MovedThisTurn(actor) && gain < MinAdvanceGain)
            {
                return true;
            }

            // By how much of its move brings it closer. Divided by the distance, 50 m scored two thirds of what 33 m did, and the
            // cover each spot has, which multiplies this, decided the rest: units 45 m from everybody went back and forth
            // between good spots (playtest 2026-12-25).
            float share = Mathf.Clamp01(gain / Mathf.Max(1f, actor.MaxMoveRange));
            score = FarScoreTop * (gain < 0f ? FarAwayShare : Mathf.Lerp(FarHereShare, 1f, share));
            return true;
        }

        /// <summary>Of the best far score: a spot no nearer to anybody, and one further away.</summary>
        private const float FarHereShare = 0.2f;
        private const float FarAwayShare = 0.05f;

        /// <summary>
        /// A gunner closes in on those about as near as the nearest. Any enemy would do before, so Theia, with the Pure 19 m
        /// away, ran past them at the player's squad (user, 2026-12-25).
        /// </summary>
        private const float AboutAsNear = 10f;

        private static readonly Dictionary<KeyValuePair<TacticalActor, AIClosestEnemyConsiderationDef>, List<TacticalActorBase>> ToNearByFrame =
            new Dictionary<KeyValuePair<TacticalActor, AIClosestEnemyConsiderationDef>, List<TacticalActorBase>>();
        private static int _toNearFrame;

        /// <summary>
        /// The enemies the unit has a reason to get closer to: not those its side leaves alone (unless there are no others) and,
        /// for a gunner, only those about as near as the nearest. Worked out once a frame.
        /// </summary>
        private static List<TacticalActorBase> EnemiesToNear(AIClosestEnemyConsiderationDef def, TacticalActor actor)
        {
            if (_toNearFrame != Time.frameCount)
            {
                _toNearFrame = Time.frameCount;
                ToNearByFrame.Clear();
            }

            KeyValuePair<TacticalActor, AIClosestEnemyConsiderationDef> key = new KeyValuePair<TacticalActor, AIClosestEnemyConsiderationDef>(actor, def);

            if (ToNearByFrame.TryGetValue(key, out List<TacticalActorBase> enemies))
            {
                return enemies;
            }

            enemies = actor.TacticalFaction.AIBlackboard.GetEnemies(actor.AIActor.GetEnemyMask(def.EnemyMask), true).Where(e => e != null).ToList();
            List<TacticalActorBase> worth = enemies.Where(e => TFTVAILowThreatTargets.WorthNearing(actor, e)).ToList();

            if (worth.Count > 0)
            {
                enemies = worth;
            }

            if (enemies.Count > 1 && !IsMeleeOnly(actor))
            {
                float nearest = enemies.Min(e => (e.Pos - actor.Pos).magnitude);
                enemies = enemies.Where(e => (e.Pos - actor.Pos).magnitude <= nearest + AboutAsNear).ToList();
            }

            ToNearByFrame[key] = enemies;
            return enemies;
        }

        private static float NearestByLine(AIClosestEnemyConsiderationDef def, TacticalActor actor, Vector3 pos)
        {
            float nearest = float.PositiveInfinity;

            foreach (TacticalActorBase enemy in EnemiesToNear(def, actor))
            {
                nearest = Mathf.Min(nearest, (pos - enemy.Pos).magnitude);
            }

            return nearest;
        }

        /// <summary>Vanilla's straight-line score, with the replaced check's numbers.</summary>
        private static float ScoreByLine(AIClosestEnemyConsiderationDef def, TacticalActor actor, TacAITarget target)
        {
            float best = 0f;
            bool found = false;

            foreach (TacticalActorBase enemy in EnemiesToNear(def, actor))
            {
                float distance = (target.Pos - enemy.Pos).magnitude;
                float score = 1f - (Mathf.Clamp(distance, def.MinDistance, def.MaxDistance) - def.MinDistance) / (def.MaxDistance - def.MinDistance);

                if (def.ConsiderEnemyWeight)
                {
                    score *= AIUtil.GetEnemyWeight(actor.TacticalFaction.AIBlackboard, enemy);
                }

                if (score > best)
                {
                    best = score;
                    found = true;
                }
            }

            if (!found)
            {
                return TryFarScore(def, actor, target.Pos, out float far) ? far : def.NoEnemiesValue;
            }

            best = Mathf.Clamp(best, 0f, 1f);
            return Utl.Equals(best, 0f, 0.01f) ? 0.1f : best;
        }

        /// <summary>Scores the consideration if it qualifies; false leaves it to vanilla.</summary>
        internal static bool TryScore(AIClosestEnemyConsideration consideration, IAIActor actor, IAITarget target, ref float result)
        {
            AIClosestEnemyConsiderationDef def = consideration?.BaseDef as AIClosestEnemyConsiderationDef;

            if (def != null && LineFor.TryGetValue(def, out AIClosestEnemyConsiderationDef lineDef)
                && actor is TacticalActor gunner && target is TacAITarget gunnerTarget
                && gunner.TacticalFaction?.AIBlackboard != null && gunner.AIActor != null && !IsMeleeOnly(gunner))
            {
                result = Revisits(gunner, gunnerTarget.Pos) || TFTVAICombatAbilities.PeekAndFallBackAI.AdvancesForNothing(gunner, gunnerTarget.Pos)
                    ? 0f
                    : TFTVAITurretSpots.TryScoreStop(gunner, gunnerTarget.Pos, out float stop) ? stop : ScoreByLine(lineDef, gunner, gunnerTarget);
                return true;
            }

            bool plainAdvance = def != null && LineFor.ContainsKey(def);

            if (def == null || def.DistanceType != DistanceType.PathLength || def.ConsiderEnemyWeight || def.SetEnemyAsTarget
                || def.MaxDistance <= def.MinDistance || !(actor is TacticalActor tacticalActor) || !(target is TacAITarget tacAITarget)
                || tacticalActor.TacticalFaction?.AIBlackboard == null || tacticalActor.AIActor == null)
            {
                return false;
            }

            Vector3 from = tacAITarget.Pos;

            if (plainAdvance && Revisits(tacticalActor, from))
            {
                result = 0f;
                return true;
            }

            float bestLength = BestWalk(def, tacticalActor, from, out float best, out bool found);
            bool spotEstimated = _bestWasEstimate;

            _tiles++;

            if (found && IsMeleeOnly(tacticalActor))
            {
                HereWalk(def, tacticalActor);
                BudgetFor(tacticalActor).SpotWalks[from] = new KeyValuePair<float, bool>(bestLength, spotEstimated);
            }

            if (!found)
            {
                result = TryFarScore(def, tacticalActor, from, out float far, true) ? far : def.NoEnemiesValue;
                return true;
            }

            // Once it has moved this turn, another plain advance has to bring it closer on foot. The walks are partly
            // estimated, and an Arthron spent a whole turn stepping between the same few tiles 6 m from a priest it
            // couldn't reach, each spot looking a little closer from the last (playtest 2026-11-25).
            if (plainAdvance && MovedThisTurn(tacticalActor) && bestLength > HereWalk(def, tacticalActor) - MinAdvanceGain)
            {
                result = 0f;
                return true;
            }

            // Its first plain advance may go sideways but never further away on foot. The closeness score is nearly
            // flat this near (full within MinDistance, then 2-3% a metre), so cover-seeking checks won over it: a
            // melee-only scavenger 8.5 AP of walking from the soldier it was after stepped 3.8 AP away to a hidden
            // spot, about 2 m further from her (Zig Zig Zog's log, 2026-12-12). Only where both walks were measured: past
            // the walk cap they are estimated from straight lines, which can misjudge a detour round a wall.
            if (plainAdvance && !spotEstimated && !MovedThisTurn(tacticalActor)
                && bestLength > HereWalk(def, tacticalActor, out bool hereEstimated) + MaxFirstStepLoss && !hereEstimated)
            {
                result = 0f;
                return true;
            }

            best = Mathf.Clamp(best, 0f, 1f);
            result = Utl.Equals(best, 0f, 0.01f) ? 0.1f : best;

            if (plainAdvance && TFTVAIVehicleTargets.IsVehicle(tacticalActor))
            {
                result *= StrikeNextTurn(tacticalActor, bestLength, spotEstimated);
            }

            return true;
        }

        /// <summary>
        /// Whether a melee soldier ending its turn on the spot could walk up to somebody and strike next turn. Goes by the walk
        /// its closeness check has just measured from there (<see cref="WalkBudget.SpotWalks"/>), so it costs no pathfinding.
        /// False with <paramref name="possible"/> false when no spot can do it: even its whole AP now leaves it too far.
        /// </summary>
        internal static bool StrikesNextTurnFrom(TacticalActor actor, Vector3 pos, out bool possible)
        {
            possible = false;
            WalkBudget budget = BudgetFor(actor);

            if (!budget.SpotWalks.TryGetValue(pos, out KeyValuePair<float, bool> walk))
            {
                return false;
            }

            float reach = StrikeReachNextTurn(actor, walk.Value);

            if (reach <= 0f)
            {
                return false;
            }

            // The walk from where it stands less all it can walk now: beyond that no spot brings a strike within reach.
            possible = budget.HereLengths.Count > 0 && budget.HereLengths.Values.Min() - actor.CharacterStats.ActionPoints <= reach;
            return walk.Key <= reach;
        }

        /// <summary>At the edge of what it can walk and still strike next turn, and past it; right next to somebody scores 1.</summary>
        private const float StrikeEdgeScore = 0.7f;
        private const float NoStrikeScore = 0.35f;

        /// <summary>AP kept back: the walk is measured to a little over striking distance, and may be an estimate.</summary>
        private const float StrikeMargin = 1f;
        private const float EstimatedStrikeMargin = 2.5f;

        private static readonly HashSet<TacticalActor> LoggedStrikers = new HashSet<TacticalActor>();

        /// <summary>
        /// Where a melee vehicle that can't strike this turn should stop: within reach of somebody next turn, the nearer the
        /// better. The check above gives full marks to any spot within 7 m, so an Aspida stopped behind a planter a few AP
        /// short of its strike, and the turn after walked past the soldier it was after (playtest 2026-12-25).
        /// </summary>
        private static float StrikeNextTurn(TacticalActor actor, float walk, bool estimated)
        {
            float reach = StrikeReachNextTurn(actor, estimated);
            return reach > 0f && walk <= reach ? Mathf.Lerp(1f, StrikeEdgeScore, Mathf.Clamp01(walk / reach)) : NoStrikeScore;
        }

        /// <summary>The AP of walking its next turn leaves room for before its cheapest strike.</summary>
        private static float StrikeReachNextTurn(TacticalActor actor, bool estimated)
        {
            float full = actor.CharacterStats.ActionPoints.Max;
            float strike = float.PositiveInfinity;

            foreach (Weapon weapon in actor.Equipments.GetWeapons().Where(TFTVAICombatAbilities.MeleeReach.IsMelee))
            {
                strike = Mathf.Min(strike, actor.Equipments.GetAPToUseEquipment(weapon));
            }

            float reach = full - strike - (estimated ? EstimatedStrikeMargin : StrikeMargin);

            if (LoggedStrikers.Add(actor))
            {
                TFTVLogger.Always($"[AI strike] {actor.DisplayName} can't strike yet: it looks for a spot at most {reach:0.#} AP of walking from " +
                    $"somebody, to strike next turn ({full:0.#} AP, {strike:0.#} for the strike)");
            }

            return reach;
        }

        /// <summary>A second plain advance in a turn must shorten the walk to the nearest enemy by at least this much.</summary>
        private const float MinAdvanceGain = 1f;

        /// <summary>How much longer the walk to the nearest enemy a first plain advance in a turn may leave.</summary>
        private const float MaxFirstStepLoss = 0.5f;

        /// <summary>Within this of a spot the unit already stood on this turn counts as going back there.</summary>
        private const float RevisitRadius = 0.6f;

        /// <summary>Spots each unit has decided from this turn, the first being where its turn began.</summary>
        private static readonly Dictionary<TacticalActor, List<Vector3>> TurnSpots = new Dictionary<TacticalActor, List<Vector3>>();

        private static List<Vector3> SpotsOf(TacticalActor actor)
        {
            if (!TurnSpots.TryGetValue(actor, out List<Vector3> spots))
            {
                spots = new List<Vector3>();
                TurnSpots[actor] = spots;
            }

            Vector3 here = actor.Pos;
            if (!spots.Any(s => (s - here).sqrMagnitude < 0.09f))
            {
                spots.Add(here);
            }

            return spots;
        }

        private static bool MovedThisTurn(TacticalActor actor)
        {
            List<Vector3> spots = SpotsOf(actor);
            return spots.Count > 1 || (spots[0] - actor.Pos).sqrMagnitude > 0.09f;
        }

        /// <summary>A plain advance back onto a spot the unit already left this turn: never worth the AP.</summary>
        private static bool Revisits(TacticalActor actor, Vector3 pos)
        {
            if (Flat(pos, actor.Pos) <= RevisitRadius)
            {
                return false;
            }

            foreach (Vector3 spot in SpotsOf(actor))
            {
                if (Flat(pos, spot) <= RevisitRadius && Mathf.Abs(pos.y - spot.y) < 1f)
                {
                    return true;
                }
            }

            return false;
        }

        private static float Flat(Vector3 a, Vector3 b)
        {
            a.y = 0f;
            b.y = 0f;
            return Vector3.Distance(a, b);
        }

        /// <summary>The walk to the nearest enemy from where the unit stands, worked out once per decision.</summary>
        private static float HereWalk(AIClosestEnemyConsiderationDef def, TacticalActor actor)
        {
            return HereWalk(def, actor, out _);
        }

        /// <summary>As above; <paramref name="estimated"/> when that walk was estimated rather than measured.</summary>
        private static float HereWalk(AIClosestEnemyConsiderationDef def, TacticalActor actor, out bool estimated)
        {
            WalkBudget budget = BudgetFor(actor);

            if (!budget.HereLengths.TryGetValue(def, out float length))
            {
                length = BestWalk(def, actor, actor.Pos, out _, out bool found);
                length = found ? length : float.MaxValue;
                budget.HereLengths[def] = length;
                budget.HereEstimated[def] = _bestWasEstimate;
            }

            estimated = budget.HereEstimated.TryGetValue(def, out bool wasEstimated) && wasEstimated;
            return length;
        }

        /// <summary>Whether the best walk the last <see cref="BestWalk"/> call returned was estimated (or a straight line) rather than measured.</summary>
        [ThreadStatic]
        private static bool _bestWasEstimate;

        /// <summary>
        /// The shortest walk to a known enemy from <paramref name="from"/> (float.MaxValue with none found) and its score.
        /// </summary>
        private static float BestWalk(AIClosestEnemyConsiderationDef def, TacticalActor tacticalActor, Vector3 from, out float best, out bool found)
        {
            float ownRadius = TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, tacticalActor);

            Enemies.Clear();

            foreach (TacticalActorBase enemy in EnemiesToNear(def, tacticalActor))
            {
                float radius = ownRadius + TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, enemy) + def.DestinationRadius;
                Enemies.Add(new KeyValuePair<float, TacticalActorBase>((from - enemy.Pos).magnitude - radius, enemy));
            }

            Enemies.Sort(ByBound);

            best = 0f;
            float bestLength = float.MaxValue;
            found = false;
            _bestWasEstimate = false;

            foreach (KeyValuePair<float, TacticalActorBase> entry in Enemies)
            {
                float bound = entry.Key - Slack;

                // Nobody further on can score above 0 (past MaxDistance) or beat the best walk (a walk >= its bound).
                if (bound >= def.MaxDistance || (found && bound >= bestLength))
                {
                    break;
                }

                TacticalActorBase enemy = entry.Value;
                float radius = ownRadius + TacticalNavigationComponent.ExtendRangeWithNavAgentRadius(0f, enemy) + def.DestinationRadius;
                float length;
                bool estimated = false;

                if (TryEstimate(tacticalActor, enemy, entry.Key + radius, radius, out float estimate))
                {
                    length = estimate;
                    estimated = true;
                }
                else
                {
                    try
                    {
                        long started = System.Diagnostics.Stopwatch.GetTimestamp();
                        length = AIUtil.GetPathLength(tacticalActor, from, enemy.Pos, true, radius);
                        _paths++;
                        BudgetFor(tacticalActor).WalkSeconds += (float)(System.Diagnostics.Stopwatch.GetTimestamp() - started) / System.Diagnostics.Stopwatch.Frequency;
                        RecordWalk(tacticalActor, enemy, entry.Key + radius, radius, length);
                        length = Unphantom(length, entry.Key);
                    }
                    catch (InvalidOperationException e)
                    {
                        // "Map is updating, cannot calculate path!": with Tactical Tempo the AI decides while other units
                        // walk, and a walker breaking a window starts a navmesh update mid-decision (playtest
                        // 2026-11-28, Bcr5: the exception ended the whole Anu turn). Straight-line distance this time.
                        length = entry.Key + radius;
                        estimated = true;
                        if (_mapBusy++ == 0)
                        {
                            TFTVLogger.Always($"TFTV AI closest path: no path for {tacticalActor.DisplayName} to {enemy.DisplayName} ({e.Message.Split('!')[0]}); using straight distances while it lasts (counted in the turn summary)");
                        }
                    }
                }

                if (length < bound && length != NoPathLength)
                {
                    _underBound++;
                }

                float score = 1f - (Mathf.Clamp(length, def.MinDistance, def.MaxDistance) - def.MinDistance) / (def.MaxDistance - def.MinDistance);

                if (score > best)
                {
                    best = score;
                    bestLength = length;
                    found = true;
                    _bestWasEstimate = estimated;

                    // Already at the top score: nothing can beat it.
                    if (length <= def.MinDistance)
                    {
                        break;
                    }
                }
            }

            _vanillaPaths += Enemies.Count;
            Enemies.Clear();
            return bestLength;
        }

        /// <summary>
        /// Walks worked out for one decision of one unit (its position and AP) before the rest are estimated. A Triton that
        /// lost its rifle went melee-only and scored its whole 23 AP move zone by walking distance: 1638 spots, 3082
        /// pathfinds, 36.6 s of thinking (tester 2026-11-19). About 12 ms a walk, so this caps a decision near 3-4 s.
        /// </summary>
        private const int MaxWalksPerDecision = 300;

        /// <summary>
        /// Seconds of walks one decision may spend before the rest are estimated. Walks to a far enemy cost about 12 ms
        /// each, so 300 of them took 3.8 s of one 12 s decision of a melee-only Triton 28 m from anyone (playtest
        /// 2026-12-02); near enemies make walks cheap and this never comes into play.
        /// </summary>
        private const float MaxWalkSecondsPerDecision = 1f;

        /// <summary>
        /// Walks for a vehicle, which has to know where it can strike from. The Aspida's 300 took 0.15 s and left two spots in
        /// three estimated (playtest 2026-12-25); the seconds above still apply.
        /// </summary>
        private const int MaxVehicleWalksPerDecision = 1200;

        /// <summary>Detour (walk / straight line) assumed for an enemy before any walk to it was measured.</summary>
        private const float DefaultDetour = 1.3f;

        private sealed class WalkBudget
        {
            internal Vector3 Pos;
            internal float ActionPoints;
            internal int Walks;
            internal int Estimates;
            internal float WalkSeconds;
            internal readonly Dictionary<TacticalActorBase, KeyValuePair<float, int>> Detours = new Dictionary<TacticalActorBase, KeyValuePair<float, int>>();
            internal readonly Dictionary<AIClosestEnemyConsiderationDef, float> HereLengths = new Dictionary<AIClosestEnemyConsiderationDef, float>();
            internal readonly Dictionary<AIClosestEnemyConsiderationDef, bool> HereEstimated = new Dictionary<AIClosestEnemyConsiderationDef, bool>();
            internal readonly Dictionary<TacticalActorBase, int> NoPaths = new Dictionary<TacticalActorBase, int>();

            /// <summary>Melee only: the walk to the nearest enemy from each spot scored, and whether it was estimated.</summary>
            internal readonly Dictionary<Vector3, KeyValuePair<float, bool>> SpotWalks = new Dictionary<Vector3, KeyValuePair<float, bool>>();
        }

        private static readonly Dictionary<TacticalActor, WalkBudget> Budgets = new Dictionary<TacticalActor, WalkBudget>();
        private static int _estimates;

        /// <summary>The unit's budget for its current decision: a new one when it has moved or spent AP.</summary>
        private static WalkBudget BudgetFor(TacticalActor actor)
        {
            float ap = actor.CharacterStats.ActionPoints;

            if (!Budgets.TryGetValue(actor, out WalkBudget budget) || (budget.Pos - actor.Pos).sqrMagnitude > 0.01f || Mathf.Abs(budget.ActionPoints - ap) > 0.01f)
            {
                if (budget != null && budget.Estimates > 0)
                {
                    TFTVLogger.Always($"TFTV AI closest path: {actor.DisplayName} hit the cap ({budget.Walks} walks, {budget.WalkSeconds:0.00} s of walking) in one decision; {budget.Estimates} estimated from measured detours");
                }

                budget = new WalkBudget { Pos = actor.Pos, ActionPoints = ap };
                Budgets[actor] = budget;
            }

            return budget;
        }

        /// <summary>Over the budget: the straight line times the detour measured to this enemy so far (or a default).</summary>
        private static bool TryEstimate(TacticalActor actor, TacticalActorBase enemy, float straight, float radius, out float length)
        {
            length = 0f;
            WalkBudget budget = BudgetFor(actor);

            if (budget.Walks < (TFTVAIVehicleTargets.IsVehicle(actor) ? MaxVehicleWalksPerDecision : MaxWalksPerDecision) && budget.WalkSeconds < MaxWalkSecondsPerDecision)
            {
                return false;
            }

            bool measured = budget.Detours.TryGetValue(enemy, out KeyValuePair<float, int> d) && d.Value > 0;
            budget.NoPaths.TryGetValue(enemy, out int noPaths);

            // Mostly no way through to this enemy: no measured detour to go by, so the same value a measured walk with no
            // path gets (vanilla's 8 m where that could be real, else the straight line times the default detour), and
            // estimated spots score like measured ones.
            if (noPaths > (measured ? d.Value : 0))
            {
                length = Unphantom(NoPathLength, straight - radius);
            }
            else
            {
                float detour = measured ? d.Key / d.Value : DefaultDetour;
                length = Mathf.Max(0f, straight * detour - radius);
            }

            budget.Estimates++;
            _estimates++;
            return true;
        }

        private static void RecordWalk(TacticalActor actor, TacticalActorBase enemy, float straight, float radius, float length)
        {
            WalkBudget budget = BudgetFor(actor);
            budget.Walks++;

            if (length == NoPathLength)
            {
                budget.NoPaths.TryGetValue(enemy, out int noPaths);
                budget.NoPaths[enemy] = noPaths + 1;
                return;
            }

            if (straight <= 1f)
            {
                return;
            }

            float detour = Mathf.Max(1f, (length + radius) / straight);
            budget.Detours.TryGetValue(enemy, out KeyValuePair<float, int> d);
            budget.Detours[enemy] = new KeyValuePair<float, int>(d.Key + detour, d.Value + 1);
        }

        private static int _phantomWalks;

        /// <summary>
        /// AIUtil.GetPathLength for checks that score every spot by its walk to a target, without vanilla's phantom
        /// 8 m. Vanilla caps an AI path at about the straight line to the farthest actor the unit knows of (at least
        /// its move range) and returns 8 m for any path that doesn't complete, so from a spot further away the walk runs
        /// over the cap and the spot reads as 8 m from the target: better than a nearer spot that measures its real
        /// 17 m. An Umbra walked away from the only soldier it could attack and back again, then ended its turn with
        /// 21 AP (tester log 2026-12-16, Synedrion haven defence). Where the straight line alone is longer than 8 m,
        /// the 8 m can't be a real walk, and the straight line times the usual detour stands in for it.
        /// </summary>
        internal static float WalkLength(TacticalActor actor, Vector3 from, Vector3 to, float radius)
        {
            return Unphantom(AIUtil.GetPathLength(actor, from, to, true, radius), Vector3.Distance(from, to) - radius);
        }

        /// <summary>
        /// A walk vanilla gave as 8 m with <paramref name="straight"/> (the straight line less the reach radius) too long
        /// for that: the straight line times the usual detour instead. Also used for Dash and the walking advances (BestWalk)
        /// and for walks estimated over the cap: a Triton Umbra and the walking checks alike preferred far spots whose walks
        /// overflowed the cap. A target there is no way through to at all also gets the straight-line estimate, so spots
        /// nearer it in a straight line score better; the 1 m gain rule for second moves keeps that from becoming a shuffle.
        /// </summary>
        private static float Unphantom(float length, float straight)
        {
            if (length != NoPathLength || straight <= NoPathLength + Slack)
            {
                return length;
            }

            _phantomWalks++;
            return straight * DefaultDetour;
        }

        /// <summary>Logs what the last turn saved and starts counting afresh. Called at the start of every faction's turn.</summary>
        internal static void ClearTurn()
        {
            if (_tiles > 0)
            {
                TFTVLogger.Always($"TFTV AI closest path: {_tiles} positions scored with {_paths} pathfinds instead of {_vanillaPaths}" +
                    $"{(_estimates > 0 ? $", {_estimates} walks estimated over the cap" : "")}" +
                    $"{(_underBound > 0 ? $"; {_underBound} walks came out shorter than their straight-line bound" : "")}" +
                    $"{(_mapBusy > 0 ? $"; {_mapBusy} walks taken as straight lines while the map was updating" : "")}");
            }

            foreach (KeyValuePair<TacticalActor, WalkBudget> entry in Budgets)
            {
                if (entry.Value.Estimates > 0 && entry.Key != null)
                {
                    TFTVLogger.Always($"TFTV AI closest path: {entry.Key.DisplayName} hit the cap ({entry.Value.Walks} walks, {entry.Value.WalkSeconds:0.00} s of walking) in one decision; {entry.Value.Estimates} estimated from measured detours");
                }
            }

            if (_phantomWalks > 0)
            {
                TFTVLogger.Always($"TFTV AI closest path: {_phantomWalks} walks over the AI's path cap (or with no way through) estimated from straight lines instead of vanilla's 8 m");
                _phantomWalks = 0;
            }

            Budgets.Clear();
            TurnSpots.Clear();
            _tiles = 0;
            _paths = 0;
            _vanillaPaths = 0;
            _underBound = 0;
            _mapBusy = 0;
            _estimates = 0;
            MeleeOnlyByFrame.Clear();
            LoggedStrikers.Clear();
        }
    }
}
