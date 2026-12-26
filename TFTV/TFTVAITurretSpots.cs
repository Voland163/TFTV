using Base.AI;
using Base.Entities;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// Where the AI's technicians put their turrets (2026-12-24), and keeping them from leaping through them.
    ///
    /// Vanilla scores a spot by how many known enemies could see a turret there, from their eye level: nothing about what
    /// the turret could hit from its own, 0.7 m off the floor, and 0 when nobody sees the spot. So the Pure technicians went
    /// on Overwatch with their PDWs on the first turn, and on the second one put two turrets side by side with nothing in
    /// front of them (user, 2026-12-24). Here a spot is scored from the turret's muzzle:
    ///  - a clear line to an enemy where it stands;
    ///  - and to the places an enemy can come to on its way over: a turret doesn't fire on the turn it is put up.
    /// Far shots count for less, and so does a spot further back than where the technician stands: a turret thrown 9 m
    /// backward, with three enemies near the end of its range, had nobody left to fire at once they moved. Open ground with
    /// nobody in view was worth a little once; the turret put up on it never fired in twelve turns (both: playtest 2026-12-25).
    /// Short of a spot worth it the technician keeps the turret and walks toward one, near enough to throw it there this turn
    /// if it can (<see cref="WalksToSpot"/>), or just moves up (<see cref="KeepsTurret"/>).
    /// Next to another turret of the same side a spot is worth much less, and a line through one doesn't count.
    /// </summary>
    internal static class TFTVAITurretSpots
    {
        private const float TurretRange = 25f;
        private const float MuzzleHeight = 0.7f;

        /// <summary>How far an enemy is taken to come in its turn, at the most.</summary>
        private const float Approach = 12f;
        private const float ApproachStep = 4f;
        private const float SideStep = 3f;
        private const int EnemiesThatCount = 5;

        /// <summary>A shot from up to here counts in full, one from the end of the turret's range for half.</summary>
        private const float NearShot = 10f;
        private const float FarShot = 0.5f;

        /// <summary>
        /// How much the places an enemy can come to count for, next to where it stands now. With nobody in view they used to
        /// count for more, and Vortex's turret stood upstairs for three enemies who never came that way (user, 2026-12-25).
        /// </summary>
        private const float ComesShare = 0.4f;

        /// <summary>Full marks: about three enemies well covered. At two, spot after spot was worth the same.</summary>
        private const float FullFire = 2.5f;

        /// <summary>This much further from the nearest enemy than its technician, and not close to any.</summary>
        private const float FurtherBack = 1.5f;
        private const float FurtherBackFactor = 0.6f;
        private const float CloseEnemy = 12f;

        /// <summary>Not worth a turret below this.</summary>
        private const float WorthIt = 0.3f;

        /// <summary>Good enough not to look any further. A spot worth less gives way to one this much better further off.</summary>
        private const float GoodSpot = 0.6f;
        private const float MuchBetter = 1.4f;

        /// <summary>In a doorway it keeps the others from getting past.</summary>
        private const float InDoorway = 0.3f;

        /// <summary>
        /// Nearer than this to another turret is no spot at all. At a tenth of the score, Pulse put its second turret 2 m from
        /// the first with the AP it had left, rather than keep it for the next turn (playtest 2026-12-25).
        /// </summary>
        private const float SideBySide = 2.2f;
        private const float CloseTogether = 5f;
        private const float CloseTogetherFactor = 0.6f;

        /// <summary>How near a leap may pass or land to a turret of its own side.</summary>
        private const float LeapClearance = 0.95f;
        private const float LandingClearance = 1.6f;
        private const float TurretTop = 2.2f;

        private static readonly float[] BodyHeights = { 1.1f, 1.5f, 0.7f };

        private sealed class Threat
        {
            internal TacticalActorBase Enemy;
            internal readonly List<Vector3> Places = new List<Vector3>();
        }

        private static TacticalActor _actor;
        private static float _workedOutAt;
        private static readonly List<Threat> Threats = new List<Threat>();
        private static readonly List<Vector3> OwnTurrets = new List<Vector3>();
        private static readonly List<Vector3> Doors = new List<Vector3>();

        /// <summary>
        /// Doors standing open. The game switches their colliders off and shuts them again once nobody is in them: Vortex's
        /// turret had its field of fire through the door Pulse was standing in, and then looked at a shut one (user, 2026-12-25).
        /// </summary>
        private static readonly List<Bounds> OpenDoors = new List<Bounds>();

        private static ClassTagDef _turretTag;
        private static GameTagDef _turretItemTag;

        internal static bool IsTurret(TacticalActorBase actor)
        {
            _turretTag = _turretTag ?? TFTVMain.Main.DefCache.GetDef<ClassTagDef>("TechTurret_ClassTagDef");
            return actor != null && _turretTag != null && actor.HasGameTag(_turretTag);
        }

        private static IEnumerable<TacticalActor> TurretsOf(TacticalFaction faction)
        {
            return faction.TacticalActors.Where(a => a != null && a.IsAlive && IsTurret(a));
        }

        #region spots

        private static void WorkOut(TacticalActor actor, IEnumerable<TacticalActorBase> enemies)
        {
            // One decision takes a few frames; the next one works them out again.
            if (_actor == actor && Time.realtimeSinceStartup - _workedOutAt < 1f)
            {
                return;
            }

            _actor = actor;
            _workedOutAt = Time.realtimeSinceStartup;
            Threats.Clear();
            OwnTurrets.Clear();
            OwnTurrets.AddRange(TurretsOf(actor.TacticalFaction).Select(t => t.Pos));
            FindDoors(actor);

            foreach (TacticalActorBase enemy in enemies.Where(e => e != null && e.IsAlive)
                .OrderBy(e => (e.Pos - actor.Pos).sqrMagnitude).Take(EnemiesThatCount))
            {
                Threat threat = new Threat { Enemy = enemy };
                Threats.Add(threat);

                Vector3 way = actor.Pos - enemy.Pos;
                way.y = 0f;
                float distance = way.magnitude;

                if (distance < 1f || enemy.TacticalPerceptionBase == null)
                {
                    continue;
                }

                way /= distance;
                Vector3 side = new Vector3(-way.z, 0f, way.x);
                float reach = Mathf.Min(Approach, TFTVAILowThreatTargets.NextTurnReach(enemy));

                for (float ahead = ApproachStep; ahead <= reach + 0.1f && ahead < distance - 2f; ahead += ApproachStep)
                {
                    for (int s = -1; s <= 1; s++)
                    {
                        Vector3 place = enemy.Pos + way * ahead + side * (s * SideStep);
                        place.x = Mathf.Floor(place.x) + 0.5f;
                        place.z = Mathf.Floor(place.z) + 0.5f;

                        if (enemy.TacticalPerceptionBase.CanStandAt(place, null))
                        {
                            threat.Places.Add(place);
                        }
                    }
                }
            }
        }

        private static void FindDoors(TacticalActor actor)
        {
            Doors.Clear();
            OpenDoors.Clear();

            foreach (SlidingDoor door in actor.TacticalLevel.Map.GetActors<SlidingDoor>())
            {
                if (door == null || !door.gameObject.activeInHierarchy)
                {
                    continue;
                }

                Bounds bounds = default(Bounds);
                bool any = false;

                foreach (Renderer renderer in door.GetComponentsInChildren<Renderer>(true))
                {
                    if (any)
                    {
                        bounds.Encapsulate(renderer.bounds);
                    }
                    else
                    {
                        bounds = renderer.bounds;
                        any = true;
                    }
                }

                if (!any)
                {
                    continue;
                }

                Doors.Add(new Vector3(bounds.center.x, bounds.min.y, bounds.center.z));

                if (door.IsOpen)
                {
                    OpenDoors.Add(bounds);
                }
            }
        }

        private static bool IsDoorway(Vector3 place) => Doors.Any(d => Mathf.Abs(d.y - place.y) < 1.5f && Flat(d - place) < 1f);

        private static bool ThroughOpenDoor(Vector3 from, Vector3 to)
        {
            if (OpenDoors.Count == 0)
            {
                return false;
            }

            Ray ray = new Ray(from, to - from);
            float length = (to - from).magnitude;
            return OpenDoors.Any(d => d.IntersectRay(ray, out float distance) && distance <= length);
        }

        /// <summary>Nothing solid between the two points; glass doesn't stop a turret, a door does even if it is open now.</summary>
        private static bool IsClear(Vector3 from, Vector3 to)
        {
            if (ThroughOpenDoor(from, to))
            {
                return false;
            }

            for (int panes = 0; panes < 4; panes++)
            {
                Vector3 line = to - from;
                float length = line.magnitude;

                if (length < 0.05f || !Physics.Raycast(from, line / length, out RaycastHit hit, length, UnityLayers.BlockingAll))
                {
                    return true;
                }

                if (!hit.collider.CompareTag("WindowPane"))
                {
                    return false;
                }

                from = hit.point + line / length * 0.05f;
            }

            return false;
        }

        private static bool ThroughOwnTurret(Vector3 spot, Vector3 target)
        {
            Vector3 line = target - spot;
            line.y = 0f;
            float length = line.magnitude;

            if (length < 0.5f)
            {
                return false;
            }

            foreach (Vector3 turret in OwnTurrets)
            {
                Vector3 to = turret - spot;

                if (Mathf.Abs(to.y) > 1f)
                {
                    continue;
                }

                to.y = 0f;
                float along = Vector3.Dot(to, line) / length;

                if (along > 0.3f && along < length && (to - line / length * along).magnitude < 0.5f)
                {
                    return true;
                }
            }

            return false;
        }

        private static float Flat(Vector3 gap) => Mathf.Sqrt(gap.x * gap.x + gap.z * gap.z);

        private static bool InRange(Vector3 spot, Vector3 place) => (place - spot).sqrMagnitude <= TurretRange * TurretRange;

        /// <summary>0-1: how good a turret's field of fire would be there.</summary>
        private static float Rate(TacticalActor technician, Vector3 standing, Vector3 spot, out string why)
        {
            Vector3 muzzle = spot + Vector3.up * MuzzleHeight;
            float fire = 0f;
            int inView = 0, onTheWay = 0;

            foreach (Threat threat in Threats)
            {
                Vector3 enemy = threat.Enemy.Pos;
                float share = threat.Places.Count == 0 ? 0f : (float)threat.Places.Count(p => InRange(spot, p) && !ThroughOwnTurret(spot, p)
                    && IsClear(muzzle, p + Vector3.up * BodyHeights[0])) / threat.Places.Count;

                if (InRange(spot, enemy) && !ThroughOwnTurret(spot, enemy))
                {
                    int clear = BodyHeights.Count(h => IsClear(muzzle, enemy + Vector3.up * h));

                    if (clear > 0)
                    {
                        float now = (0.6f + 0.4f * clear / BodyHeights.Length)
                            * Mathf.Lerp(1f, FarShot, ((enemy - spot).magnitude - NearShot) / (TurretRange - NearShot));
                        fire += threat.Places.Count == 0 ? now : now * (1f - ComesShare) + share * ComesShare;
                        inView++;
                        continue;
                    }
                }

                if (share > 0f)
                {
                    fire += share * ComesShare;
                    onTheWay++;
                }
            }

            why = $"{inView} enemies in its line of fire, {onTheWay} on their way";
            float score = fire > 0f ? 0.2f + 0.8f * Mathf.Min(1f, fire / FullFire) : 0f;
            float nearestEnemy = Threats.Count == 0 ? 0f : Threats.Min(t => Flat(t.Enemy.Pos - spot));

            if (nearestEnemy > CloseEnemy && nearestEnemy > Threats.Min(t => Flat(t.Enemy.Pos - technician.Pos)) + FurtherBack)
            {
                score *= FurtherBackFactor;
                why += ", further back";
            }

            if (score < WorthIt)
            {
                return 0f;
            }

            float nearest = OwnTurrets.Count == 0 ? float.MaxValue : OwnTurrets.Min(t => (t - spot).magnitude);

            if (nearest < SideBySide)
            {
                why = $"{nearest:0.#} m from another turret";
                return 0f;
            }

            if (nearest < CloseTogether)
            {
                score *= CloseTogetherFactor;
                why += $", {nearest:0.#} m from another turret";
            }

            // The technician's own cover only settles near ties.
            return score * (0.85f + 0.15f * Mathf.Clamp01(TFTVAICombatAbilities.Stances.CoverAt(technician, standing)));
        }

        [HarmonyPatch(typeof(AIDeployTurretPositionConsideration), nameof(AIDeployTurretPositionConsideration.Evaluate))]
        internal static class AIDeployTurretPositionConsideration_Evaluate_patch
        {
            public static void Postfix(AIDeployTurretPositionConsideration __instance, IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    if (!(actor is TacticalActor technician) || !(target is TacAITarget tacTarget) || tacTarget.TacticalAbilityTarget == null)
                    {
                        return;
                    }

                    WorkOut(technician, technician.TacticalFaction.AIBlackboard.GetEnemies(__instance.Def.EnemyMask, true));
                    __result = Rate(technician, tacTarget.Pos, tacTarget.TacticalAbilityTarget.PositionToApply, out _);

                    if (__result > 0f)
                    {
                        bool sameLook = _hasSpot == technician && Time.realtimeSinceStartup - _hasSpotAt < 1f;
                        _spotWorth = sameLook ? Mathf.Max(_spotWorth, __result) : __result;
                        _hasSpot = technician;
                        _hasSpotAt = Time.realtimeSinceStartup;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>
        /// Works out a throw and its flight for every tile within 10 m. For the AI: every other tile, and none so near that
        /// the technician could as well put the turret there by hand.
        /// </summary>
        [HarmonyPatch(typeof(DeployTurretAbility), nameof(DeployTurretAbility.GetTargets),
            new Type[] { typeof(TacticalTargetData), typeof(TacticalActorBase), typeof(Vector3) })]
        internal static class DeployTurretAbility_GetTargets_Throws_patch
        {
            public static void Postfix(DeployTurretAbility __instance, Vector3 sourcePosition, ref IEnumerable<TacticalAbilityTarget> __result)
            {
                if (__instance is ThrowTurretAbility && __result != null && __instance.TacticalActor?.TacticalFaction?.IsControlledByPlayer == false)
                {
                    bool goes = Goals.TryGetValue(__instance.TacticalActor, out KeyValuePair<float, Vector3> goal);

                    __result = __result.Where(t => ((Mathf.FloorToInt(t.PositionToApply.x) + Mathf.FloorToInt(t.PositionToApply.z)) % 2 == 0
                            || (goes && (t.PositionToApply - goal.Value).magnitude < 0.6f))
                        && Flat(t.PositionToApply - sourcePosition) >= NearestThrow);
                }
            }
        }

        private const float NearestThrow = 3f;

        /// <summary>
        /// Holds a turret and has the action points of at least half a turn, to move up with it: with no spot worth it yet
        /// that is better than Overwatch.
        /// </summary>
        internal static bool KeepsTurret(TacticalActor actor)
        {
            _turretItemTag = _turretItemTag ?? TFTVMain.Main.DefCache.GetDef<GameTagDef>("TurretItem_TagDef");

            return actor?.Equipments != null && _turretItemTag != null
                && actor.CharacterStats.ActionPoints.Value.EndValue >= actor.CharacterStats.ActionPoints.Max * 0.5f
                && actor.Equipments.Equipments.Any(e => e != null && e.IsUsable && e.TacticalItemDef.Tags.Contains(_turretItemTag));
        }

        /// <summary>For the logs: what the chosen spot was good for.</summary>
        internal static void LogChoice(TacticalActor actor, AIScoredTarget result)
        {
            if (_actor == actor && result.Target is TacAITarget target && target.TacticalAbilityTarget != null)
            {
                Vector3 spot = target.TacticalAbilityTarget.PositionToApply;
                float score = Rate(actor, target.Pos, spot, out string why);
                TFTVLogger.Always($"[AI turret] {actor.DisplayName} {(result.Action.ActionDef.name.Contains("Throw") ? "throws" : "puts")} a turret up at {spot}: {why} (spot worth {score:0.00})");
            }
        }

        #endregion

        #region walking to a spot

        /// <summary>
        /// A technician with no spot for its turret this turn picks one it can use on the next and walks that way. It used to
        /// just move up: Vortex, in an upstairs corridor with 37 spots and nothing in view of any, climbed onto a roof with
        /// all of its AP (user, 2026-12-25).
        /// </summary>
        private sealed class Walk
        {
            internal bool Made;
            internal bool Found;
            internal bool Logged;
            internal Vector3 From;
            internal float ActionPoints;
            internal float MadeAt;
            internal Vector3 Goal;
            internal Vector3 Stop;

            /// <summary>From <see cref="Stop"/> it can still throw the turret there this turn.</summary>
            internal bool Throws;
            internal float Length;
            internal float Worth;
            internal string Why;
        }

        private const float WalkKept = 20f;
        private const float SearchRadius = 26f;
        private const int SearchStep = 3;
        private const int RatedInFull = 12;
        private const int WalksTried = 5;

        /// <summary>Somebody in the line of fire or on their way: open ground alone is no reason to walk there.</summary>
        private const float WorthTheWalk = 0.3f;
        private const float NearestToEnemy = 5f;
        private const float DeployShare = 0.25f;

        /// <summary>More than a turn of walking and the deployment away: worth this much of the same spot nearer by.</summary>
        private const float TwoTurnsAway = 0.4f;
        private const float ApartFromOthers = 4f;
        private const float StopFalloff = 8f;

        /// <summary>To throw from there it has to stop about there.</summary>
        private const float ThrowStopFalloff = 4f;

        /// <summary>Kept back from the throw's reach and from the action points, as it stops on a tile near the point.</summary>
        private const float ThrowMargin = 1.2f;

        private static readonly ConditionalWeakTable<TacticalActor, Walk> Walks = new ConditionalWeakTable<TacticalActor, Walk>();

        /// <summary>Where the others are walking to with theirs.</summary>
        private static readonly Dictionary<TacticalActor, KeyValuePair<float, Vector3>> Goals = new Dictionary<TacticalActor, KeyValuePair<float, Vector3>>();
        private const float GoalKept = 60f;

        private static TacticalActor _hasSpot;
        private static float _hasSpotAt;
        private static float _spotWorth;

        private static bool HasSpot(TacticalActor actor) => _hasSpot == actor && Time.realtimeSinceStartup - _hasSpotAt < 5f;

        internal static bool WalksToSpot(TacticalActor actor) => WalkOf(actor) != null;

        /// <summary>The spots in reach are poor and it knows a much better one to walk to.</summary>
        internal static bool RatherWalks(TacticalActor actor)
        {
            if (!HasSpot(actor) || _spotWorth >= GoodSpot)
            {
                return false;
            }

            Walk walk = WalkOf(actor);

            if (walk == null || walk.Worth < _spotWorth * MuchBetter)
            {
                return false;
            }

            TFTVLogger.Always($"[AI turret] {actor.DisplayName} has only a poor spot in reach (worth {_spotWorth:0.00})");
            return true;
        }

        /// <summary>For a plain advance: how near a tile is to where this turn's walk toward the spot ends.</summary>
        internal static bool TryScoreStop(TacticalActor actor, Vector3 pos, out float score)
        {
            Walk walk = WalkOf(actor);
            score = walk == null ? 0f : Mathf.Lerp(1f, 0.05f, ((pos - walk.Stop).magnitude - 1f) / (walk.Throws ? ThrowStopFalloff : StopFalloff))
                * (IsDoorway(pos) ? InDoorway : 1f);
            return walk != null;
        }

        internal static void LogWalk(TacticalActor actor)
        {
            Walk walk = WalkOf(actor);

            if (walk != null && !walk.Logged)
            {
                walk.Logged = true;
                TFTVLogger.Always($"[AI turret] {actor.DisplayName} walks toward a spot for its turret at {walk.Goal}, {walk.Length:0.#} m of walking away: " +
                    $"{walk.Why} (spot worth {walk.Worth:0.00}); {(walk.Throws ? "it can throw it from about" : "this turn as far as about")} {walk.Stop}");
            }
        }

        private static Walk WalkOf(TacticalActor actor)
        {
            if (actor == null || actor.IsControlledByPlayer || actor.AIActor == null || actor.TacticalFaction?.AIBlackboard == null)
            {
                return null;
            }

            Walk walk = Walks.GetOrCreateValue(actor);
            float actionPoints = actor.CharacterStats.ActionPoints;

            if (!walk.Made || (walk.From - actor.Pos).sqrMagnitude > 0.01f || Mathf.Abs(walk.ActionPoints - actionPoints) > 0.01f
                || Time.realtimeSinceStartup - walk.MadeAt > WalkKept)
            {
                if (!KeepsTurret(actor) || (HasSpot(actor) && _spotWorth >= GoodSpot))
                {
                    return null;
                }

                walk.Made = true;
                walk.Found = walk.Logged = false;
                walk.From = actor.Pos;
                walk.ActionPoints = actionPoints;
                walk.MadeAt = Time.realtimeSinceStartup;

                try
                {
                    FindWalk(actor, walk);
                }
                catch (Exception e)
                {
                    walk.Found = false;
                    TFTVLogger.Error(e);
                }
            }

            return walk.Found ? walk : null;
        }

        private static void FindWalk(TacticalActor actor, Walk walk)
        {
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            WorkOut(actor, TFTVAICombatAbilities.Stances.KnownEnemies(actor));

            if (Threats.Count == 0 || actor.TacticalPerceptionBase == null)
            {
                return;
            }

            float thisTurn = actor.MaxMoveRange;
            float nextTurn = (float)actor.CharacterStats.ActionPoints.Max * actor.TacticalNav.DistanceToAPFactor * (1f - DeployShare);
            float radius = Mathf.Min(SearchRadius, thisTurn + nextTurn);
            bool canThrow = TFTVAICombatAbilities.ClassSkillsAI.CanThrowTurret(actor, out float throwRange);
            float walkAndThrow = thisTurn - (float)actor.CharacterStats.ActionPoints.Max * actor.TacticalNav.DistanceToAPFactor * DeployShare - ThrowMargin;

            foreach (TacticalActor gone in Goals.Keys.Where(a => a == null || a == actor || Time.realtimeSinceStartup - Goals[a].Key > GoalKept).ToList())
            {
                Goals.Remove(gone);
            }

            // The floors somebody stands on.
            List<float> floors = new List<float>();

            foreach (float y in actor.TacticalFaction.TacticalActors.Where(a => a != null && a.IsAlive).OrderBy(a => a == actor ? 0 : 1).Select(a => a.Pos.y)
                .Concat(Threats.Select(t => t.Enemy.Pos.y)))
            {
                if (floors.Count < 4 && floors.All(f => Mathf.Abs(f - y) > 0.5f))
                {
                    floors.Add(y);
                }
            }

            List<KeyValuePair<float, Vector3>> spots = new List<KeyValuePair<float, Vector3>>();
            int steps = Mathf.FloorToInt(radius / SearchStep), looked = 0;

            for (int x = -steps; x <= steps; x++)
            {
                for (int z = -steps; z <= steps; z++)
                {
                    Vector3 place = actor.Pos + new Vector3(x * SearchStep, 0f, z * SearchStep);
                    float away = Flat(place - actor.Pos);

                    if (away > radius || Threats.Any(t => Flat(t.Enemy.Pos - place) < NearestToEnemy)
                        || Goals.Values.Any(g => (g.Value - place).magnitude < ApartFromOthers))
                    {
                        continue;
                    }

                    foreach (float floor in floors)
                    {
                        place.y = floor;

                        if (!actor.TacticalPerceptionBase.CanStandAt(place, null) || OwnTurrets.Any(t => (t - place).magnitude < SideBySide))
                        {
                            continue;
                        }

                        looked++;
                        float glance = Glance(place);

                        if (glance > 0f)
                        {
                            spots.Add(new KeyValuePair<float, Vector3>(glance * (1f - 0.5f * away / radius), place));
                        }
                    }
                }
            }

            var rated = spots.OrderByDescending(s => s.Key).Take(RatedInFull)
                .Select(s => new { Spot = s.Value, Worth = Rate(actor, s.Value, s.Value, out string why), Why = why })
                .Where(s => s.Worth >= WorthTheWalk)
                .OrderByDescending(s => s.Worth * (1f - 0.5f * Flat(s.Spot - actor.Pos) / radius))
                .Take(WalksTried).ToList();

            float best = 0f;

            foreach (var spot in rated)
            {
                TacticalPathRequest request = actor.TacticalLevel.GetAiPathRequest(actor, Mathf.Max(actor.AIActor.MaxPathLength, 2f * radius));
                request.Src = actor.Pos;
                request.Dst = spot.Spot;
                request.UseAStar = true;
                request.DestinationRadius = 1.2f;
                request.Calculate();

                if (request.Status != Base.Levels.PathStatus.Complete || request.Path == null || request.Path.Count == 0 || request.Length < 2f)
                {
                    continue;
                }

                float length = request.Length;
                Vector3 throwFrom = Vector3.zero;
                bool throws = canThrow && ThrowPoint(actor.Pos, request.Path.Select(n => n.Position), walkAndThrow, spot.Spot, throwRange - ThrowMargin, out throwFrom);
                float worth = spot.Worth * (throws ? 1f : length <= thisTurn + nextTurn ? 1f - 0.3f * length / (thisTurn + nextTurn) : TwoTurnsAway);

                if (worth > best)
                {
                    best = worth;
                    walk.Found = true;
                    walk.Goal = spot.Spot;
                    walk.Length = length;
                    walk.Worth = spot.Worth;
                    walk.Why = spot.Why;
                    walk.Throws = throws;
                    walk.Stop = throws ? throwFrom : PointAlong(actor.Pos, request.Path.Select(n => n.Position), thisTurn);
                }
            }

            if (walk.Found)
            {
                Goals[actor] = new KeyValuePair<float, Vector3>(Time.realtimeSinceStartup, walk.Goal);
            }

            TFTVLogger.Always($"[AI turret] {actor.DisplayName} looks further off for a turret spot: {looked} places, {spots.Count} with a view, " +
                $"{rated.Count} good, {(walk.Found ? "one to walk to" : "none to walk to")} ({watch.ElapsedMilliseconds} ms)");
        }

        /// <summary>A quick look at what a turret there would have to fire at: a line to each enemy's chest, else to a few of the places on its way.</summary>
        private static float Glance(Vector3 spot)
        {
            Vector3 muzzle = spot + Vector3.up * MuzzleHeight;
            float fire = 0f;

            foreach (Threat threat in Threats)
            {
                Vector3 chest = threat.Enemy.Pos + Vector3.up * BodyHeights[0];

                if (InRange(spot, threat.Enemy.Pos) && IsClear(muzzle, chest))
                {
                    fire += 1f;
                    continue;
                }

                for (int i = 0; i < threat.Places.Count; i += 3)
                {
                    if (InRange(spot, threat.Places[i]) && IsClear(muzzle, threat.Places[i] + Vector3.up * BodyHeights[0]))
                    {
                        fire += 0.2f;
                    }
                }
            }

            return Mathf.Min(2f, fire);
        }

        /// <summary>The first point along the path with a throw to the spot, no further than that.</summary>
        private static bool ThrowPoint(Vector3 start, IEnumerable<Vector3> path, float furthest, Vector3 spot, float range, out Vector3 from)
        {
            List<Vector3> points = path.ToList();
            from = start;

            for (float walked = 1f; walked <= furthest; walked += 1f)
            {
                from = PointAlong(start, points, walked);

                if (IsDoorway(from))
                {
                    continue;
                }

                float away = Flat(spot - from);

                // Over the middle, as it flies in an arc, and in plain view.
                Vector3 hand = from + Vector3.up * 1.6f, landing = spot + Vector3.up * MuzzleHeight, top = (hand + landing) / 2f + Vector3.up * (0.2f * away);

                if (away >= NearestThrow && (spot - from).magnitude <= range && IsClear(hand, landing) && IsClear(hand, top) && IsClear(top, landing))
                {
                    return true;
                }
            }

            return false;
        }

        private static Vector3 PointAlong(Vector3 start, IEnumerable<Vector3> path, float distance)
        {
            Vector3 last = start;

            foreach (Vector3 point in path)
            {
                float length = (point - last).magnitude;

                if (length >= distance)
                {
                    return length < 0.001f ? point : Vector3.Lerp(last, point, distance / length);
                }

                distance -= length;
                last = point;
            }

            return last;
        }

        #endregion

        #region leaps

        /// <summary>
        /// A technician leapt over the two turrets just put up, landed beside them and they were gone (user, 2026-12-24).
        /// An AI unit's leap keeps clear of its side's turrets, in the air and where it lands.
        /// </summary>
        [HarmonyPatch(typeof(JetJumpAbility), "CanJumpTo")]
        internal static class JetJumpAbility_CanJumpTo_OwnTurrets_Patch
        {
            private static void Postfix(JetJumpAbility __instance, Vector3 target, ref bool __result)
            {
                if (!__result)
                {
                    return;
                }

                try
                {
                    TacticalActor actor = __instance.TacticalActor;
                    TacticalFaction faction = actor?.TacticalFaction;

                    if (faction == null || faction.IsControlledByPlayer)
                    {
                        return;
                    }

                    List<Vector3> path = null;

                    foreach (TacticalActor turret in TurretsOf(faction))
                    {
                        Vector3 pos = turret.Pos;

                        if (Within(pos, target, LandingClearance, 1.5f))
                        {
                            __result = false;
                            return;
                        }

                        path = path ?? __instance.GetPathPointsTo(target);

                        if (path != null && Crosses(path, pos, actor.Pos))
                        {
                            __result = false;
                            return;
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static bool Within(Vector3 turret, Vector3 point, float distance, float height)
        {
            Vector3 gap = point - turret;
            return Mathf.Abs(gap.y) < height && gap.x * gap.x + gap.z * gap.z < distance * distance;
        }

        /// <summary>The flight goes through the turret or just over it. Its first half metre doesn't count: the unit may stand next to one.</summary>
        private static bool Crosses(List<Vector3> path, Vector3 turret, Vector3 start)
        {
            for (int i = 1; i < path.Count; i++)
            {
                int steps = Mathf.Max(1, Mathf.CeilToInt((path[i] - path[i - 1]).magnitude / 0.4f));

                for (int s = 1; s <= steps; s++)
                {
                    Vector3 point = Vector3.Lerp(path[i - 1], path[i], (float)s / steps);

                    if ((point - start).sqrMagnitude > 0.25f && Within(turret, point, LeapClearance, TurretTop))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        #endregion

        /// <summary>For the logs: a turret going down left no trace before.</summary>
        [HarmonyPatch(typeof(TacticalLevelController), nameof(TacticalLevelController.ActorDied))]
        internal static class TacticalLevelController_ActorDied_Turret_Patch
        {
            private static void Postfix(DeathReport deathReport)
            {
                try
                {
                    if (deathReport?.Actor != null && IsTurret(deathReport.Actor))
                    {
                        TFTVLogger.Always($"[AI turret] {deathReport.Actor.DisplayName} of {deathReport.Actor.TacticalFaction?.Faction?.FactionDef?.name} " +
                            $"at {deathReport.Actor.Pos} is destroyed, by {deathReport.Killer?.DisplayName ?? "nobody"}");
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
