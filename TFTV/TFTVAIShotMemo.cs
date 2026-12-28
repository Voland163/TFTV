using Base.AI;
using Base.Defs;
using HarmonyLib;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.StructuralTargets;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.Mist;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TFTV.TFTVTacticalTempo;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// What the AI has worked out about lines of fire, kept from one decision to the next (agent battles 2026-12-26: scoring
    /// shots took 78 s of 303 s of AI computing in ten battles, seeing whether a spot is out of sight another 35 s).
    ///
    /// The game keeps "which parts of X can this gun hit from this tile" for a single decision only and then throws it away,
    /// so every unit, after every shot of its own and of the others, traces the same lines again. Here the answer is kept
    /// for as long as nothing changed near the line: who moved, died, changed its pose, lost health or raised a shield is
    /// looked up before every decision, and answers whose line passes near an old or new place of theirs are dropped. The
    /// damage is worked out afresh every time. Breaking scenery and spreading Mist drop everything.
    ///
    /// One in <see cref="CompareEvery"/> kept answers is also worked out the game's way and compared: [AI memo] in the log.
    /// </summary>
    internal static class TFTVAIShotMemo
    {
        private const int CompareEvery = 50;
        private const int MaxKept = 80000;
        private const int MaxDifferenceLogs = 12;

        /// <summary>A line this near something that changed is traced again (metres, to which a big unit's size is added).</summary>
        private const float Near = 2.2f;

        private struct Line : IEquatable<Line>
        {
            internal WeaponDef Weapon;
            internal BaseDef Body;
            internal TacticalActorBase Target;
            internal int X, Y, Z;

            public bool Equals(Line o) => X == o.X && Z == o.Z && Y == o.Y && ReferenceEquals(Target, o.Target) && ReferenceEquals(Weapon, o.Weapon) && ReferenceEquals(Body, o.Body);

            public override bool Equals(object obj) => obj is Line o && Equals(o);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = X * 73856093 ^ Y * 19349663 ^ Z * 83492791;
                    hash = hash * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Target);
                    return hash * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Weapon);
                }
            }
        }

        private sealed class Answer
        {
            internal TacticalActorBase Shooter;
            internal Vector3 From;
            internal Vector3 To;
            internal TacticalAbilityTarget[] Parts;

            /// <summary>Worked out while somebody walked: good for this decision only.</summary>
            internal bool Passing;
        }

        private struct Seen
        {
            internal Vector3 Pos;
            internal int Look;
        }

        private struct Change
        {
            internal TacticalActorBase Who;
            internal Vector3 Pos;
            internal float Reach;
        }

        private struct Spot : IEquatable<Spot>
        {
            internal BaseDef Check;
            internal BaseDef Body;
            internal int Enemies;
            internal int X, Y, Z;

            public bool Equals(Spot o) => X == o.X && Z == o.Z && Y == o.Y && Enemies == o.Enemies && ReferenceEquals(Check, o.Check) && ReferenceEquals(Body, o.Body);

            public override bool Equals(object obj) => obj is Spot o && Equals(o);

            public override int GetHashCode()
            {
                unchecked
                {
                    return ((X * 73856093 ^ Y * 19349663 ^ Z * 83492791) * 31 + Enemies) * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Check);
                }
            }
        }

        private static readonly Dictionary<Line, Answer> Kept = new Dictionary<Line, Answer>();
        private static readonly Dictionary<Spot, float> Sights = new Dictionary<Spot, float>();
        private static readonly Dictionary<Spot, float> Strategics = new Dictionary<Spot, float>();
        private static readonly Dictionary<TacticalActorBase, Seen> Last = new Dictionary<TacticalActorBase, Seen>();
        private static readonly Dictionary<TacticalActorBase, float> Weights = new Dictionary<TacticalActorBase, float>();
        private static readonly Dictionary<BaseDef, int> EnemySets = new Dictionary<BaseDef, int>();
        private static readonly List<Change> Changes = new List<Change>();
        private static readonly List<Line> Gone = new List<Line>();

        private static bool _deciding;

        /// <summary>A unit is deciding: nothing it asks about changes until it has.</summary>
        internal static bool Deciding => _deciding;

        private static bool _comparing;
        private static int _asked, _answered, _none, _compared, _different, _sightAsked, _sightAnswered, _sightCompared, _sightDifferent, _dropped, _droppedPassing, _droppedTarget, _cleared, _otherShooter;
        private static long _freshTicks, _keptTicks, _lookTicks;
        private static int _differenceLogs;

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        private static int Q(float v) => Mathf.RoundToInt(v * 50f);

        /// <summary>Everything that was traced is out of date: scenery broke, Mist spread, a new turn.</summary>
        internal static void Clear()
        {
            if (Kept.Count + Sights.Count > 0)
            {
                _cleared++;
            }

            Kept.Clear();
            Sights.Clear();
            EnemySets.Clear();
        }

        internal static void Forget()
        {
            Clear();
            Last.Clear();
            Weights.Clear();
            _deciding = false;
        }

        internal static void LogTurn(string faction)
        {
            if (_asked + _sightAsked > 0)
            {
                TFTVLogger.Always($"[AI memo] {faction}: lines of fire asked {_asked}, already known {_answered} ({_otherShooter} from another unit, {_none} of them no line); " +
                    $"traced in {Ms(_freshTicks):0} ms, known in {Ms(_keptTicks):0} ms, changes looked up in {Ms(_lookTicks):0} ms; {_dropped} dropped ({_droppedPassing} for a walker in the way, {_droppedTarget} for the target), emptied {_cleared} times; " +
                    $"{_compared} compared, {_different} different. Out of sight asked {_sightAsked}, known {_sightAnswered}, {_sightCompared} compared, {_sightDifferent} different");
            }

            _asked = _answered = _none = _compared = _different = _sightAsked = _sightAnswered = _sightCompared = _sightDifferent = _dropped = _droppedPassing = _droppedTarget = _cleared = _otherShooter = 0;
            _freshTicks = _keptTicks = _lookTicks = 0;
            Forget();
        }

        /// <summary>Who changed since the last decision, and which answers that puts in doubt.</summary>
        private static void Look(TacticalLevelController level)
        {
            Changes.Clear();

            foreach (TacticalActorBase actor in level.Map.GetActors<TacticalActorBase>(null))
            {
                if (actor == null)
                {
                    continue;
                }

                Seen now = new Seen { Pos = actor.Pos, Look = LookOf(actor) };
                bool known = Last.TryGetValue(actor, out Seen before);

                if (known && before.Look == now.Look && (before.Pos - now.Pos).sqrMagnitude < 0.0004f)
                {
                    continue;
                }

                float reach = Near + ReachOf(actor);
                Changes.Add(new Change { Who = actor, Pos = now.Pos, Reach = reach });

                if (known && (before.Pos - now.Pos).sqrMagnitude > 0.01f)
                {
                    Changes.Add(new Change { Who = actor, Pos = before.Pos, Reach = reach });
                }

                Last[actor] = now;
            }

            Gone.Clear();

            foreach (KeyValuePair<Line, Answer> kept in Kept)
            {
                if (kept.Value.Passing || InDoubt(kept.Key, kept.Value))
                {
                    _droppedPassing += kept.Value.Passing ? 1 : 0;
                    Gone.Add(kept.Key);
                }
            }

            foreach (Line line in Gone)
            {
                Kept.Remove(line);
            }

            _dropped += Gone.Count;
        }

        private static bool InDoubt(Line line, Answer answer)
        {
            for (int i = 0; i < Changes.Count; i++)
            {
                Change change = Changes[i];

                // The one who asked doesn't stand in its own way; anybody else checks where it is now (Answers).
                if (!ReferenceEquals(change.Who, answer.Shooter)
                    && (ReferenceEquals(change.Who, line.Target) || Passes(answer.From, answer.To, change.Pos, change.Reach)))
                {
                    _droppedTarget += ReferenceEquals(change.Who, line.Target) ? 1 : 0;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Somebody walking now stands in the line, or is the target. Any other line worked out while units walk is as good as
        /// one worked out while they stand: dropping them all left next to nothing to reuse (playtest 2026-12-26).
        /// </summary>
        private static bool WalkerNear(Vector3 from, TacticalActorBase target)
        {
            foreach (TacticalActor walker in AIMoves.StillWalking)
            {
                if (ReferenceEquals(walker, target) || Passes(from, target.Pos, walker.Pos, Near + ReachOf(walker)))
                {
                    return true;
                }
            }

            return false;
        }

        private static float ReachOf(TacticalActorBase actor) => actor is TacticalActor walker && walker.TacticalNav != null ? walker.TacticalNav.AgentNavSettings.AgentRadius : 1f;

        /// <summary>What about a unit changes what can be hit of it, or what it covers.</summary>
        private static int LookOf(TacticalActorBase actor)
        {
            unchecked
            {
                int look = actor.IsAlive ? 1 : 0;
                look = look * 31 + (actor.Status?.Statuses?.Count() ?? 0);
                look = look * 31 + Mathf.RoundToInt(actor.transform.eulerAngles.y / 15f) % 24;
                look = look * 31 + (actor is TacticalActor soldier ? Mathf.RoundToInt((float)soldier.CharacterStats.Health * 4f) : 0);
                return look * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode((actor as TacticalActor)?.Equipments?.SelectedEquipment);
            }
        }

        private static bool Passes(Vector3 from, Vector3 to, Vector3 point, float reach)
        {
            float x = to.x - from.x, z = to.z - from.z, px = point.x - from.x, pz = point.z - from.z;
            float length = x * x + z * z;
            float t = length < 0.0001f ? 0f : Mathf.Clamp01((px * x + pz * z) / length);
            float dx = px - t * x, dz = pz - t * z;
            return dx * dx + dz * dz < reach * reach;
        }

        /// <summary>Whether what one unit found holds for another: each ignores its own body, not the other's.</summary>
        private static bool Answers(Answer answer, TacticalActorBase shooter)
        {
            return ReferenceEquals(answer.Shooter, shooter)
                || answer.Shooter != null && !Passes(answer.From, answer.To, answer.Shooter.Pos, 1.2f + ReachOf(answer.Shooter))
                && !Passes(answer.From, answer.To, shooter.Pos, 1.2f + ReachOf(shooter));
        }

        private static List<KeyValuePair<TacticalAbilityTarget, float>> Scored(Weapon weapon, TacticalAbilityTarget[] parts)
        {
            List<KeyValuePair<TacticalAbilityTarget, float>> scored = new List<KeyValuePair<TacticalAbilityTarget, float>>(parts.Length);

            foreach (TacticalAbilityTarget part in parts)
            {
                TacticalAbilityTarget copy = new TacticalAbilityTarget(part);
                DamageResult result = default;
                weapon.GetDamagePayload().CalculateDamageResultForAiTarget(copy.Actor, (IDamageReceiver)copy.TacticalItem ?? copy.Actor, ref result);
                scored.Add(new KeyValuePair<TacticalAbilityTarget, float>(copy, result.HealthDamage + result.ArmorDamage));
            }

            scored.Sort((a, b) => b.Value.CompareTo(a.Value));
            return scored;
        }

        private static string Describe(IEnumerable<TacticalAbilityTarget> parts) =>
            string.Join(",", parts.Select(p => (p.TacticalItem != null ? p.TacticalItem.ItemDef.name : "body")).OrderBy(n => n));

        [HarmonyPatch(typeof(AIUtil), nameof(AIUtil.GetShootTargetsWithScores))]
        private static class Lines
        {
            // Ahead of the Renderforge mod's own version of the search, or nothing kept is ever used.
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(Weapon __0, TacticalAbilityTarget __1, Vector3 __2, ref List<KeyValuePair<TacticalAbilityTarget, float>> __result, out long __state)
            {
                __state = 0;

                if (!_deciding || _comparing || !(__0?.TacticalActor is TacticalActor shooter) || __1?.Actor == null)
                {
                    return true;
                }

                __state = Stopwatch.GetTimestamp();

                try
                {
                    _asked++;

                    if (!Kept.TryGetValue(KeyOf(__0, shooter, __1.Actor, __2), out Answer answer) || !Answers(answer, shooter))
                    {
                        return true;
                    }

                    _answered++;

                    if (!ReferenceEquals(answer.Shooter, shooter))
                    {
                        _otherShooter++;
                    }

                    if (answer.Parts.Length == 0)
                    {
                        _none++;
                    }

                    __result = Scored(__0, answer.Parts);
                    _keptTicks += Stopwatch.GetTimestamp() - __state;

                    if (_answered % CompareEvery == 0)
                    {
                        Compare(__0, shooter, __1, __2, answer, ref __result);
                    }

                    __state = 0;
                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    __state = 0;
                    return true;
                }
            }

            [HarmonyPriority(Priority.First)]
            private static void Postfix(Weapon __0, TacticalAbilityTarget __1, Vector3 __2, List<KeyValuePair<TacticalAbilityTarget, float>> __result, long __state)
            {
                if (__state == 0 || __result == null)
                {
                    return;
                }

                _freshTicks += Stopwatch.GetTimestamp() - __state;

                if (Kept.Count > MaxKept)
                {
                    Clear();
                }

                Kept[KeyOf(__0, __0.TacticalActor, __1.Actor, __2)] = new Answer
                {
                    Shooter = __0.TacticalActor,
                    From = __2,
                    To = __1.Actor.Pos,
                    Parts = __result.Select(r => new TacticalAbilityTarget(r.Key)).ToArray(),
                    Passing = WalkerNear(__2, __1.Actor)
                };
            }

            private static Line KeyOf(Weapon weapon, TacticalActor shooter, TacticalActorBase target, Vector3 pos) =>
                new Line { Weapon = weapon.WeaponDef, Body = shooter.TacticalActorDef, Target = target, X = Q(pos.x), Y = Q(pos.y), Z = Q(pos.z) };

            private static void Compare(Weapon weapon, TacticalActor shooter, TacticalAbilityTarget target, Vector3 pos, Answer answer, ref List<KeyValuePair<TacticalAbilityTarget, float>> result)
            {
                _comparing = true;

                try
                {
                    List<KeyValuePair<TacticalAbilityTarget, float>> game = AIUtil.GetShootTargetsWithScores(weapon, target, pos);
                    string kept = Describe(answer.Parts), fresh = Describe(game.Select(g => g.Key));
                    _compared++;

                    if (kept != fresh || Mathf.Abs(game.Sum(g => g.Value) - result.Sum(r => r.Value)) > 0.5f)
                    {
                        _different++;

                        if (_differenceLogs++ < MaxDifferenceLogs)
                        {
                            TFTVLogger.Always($"[AI memo] {shooter.DisplayName} at {target.Actor.DisplayName} from {pos} with {weapon.WeaponDef.name}: kept [{kept}] {result.Sum(r => r.Value):0}, " +
                                $"now [{fresh}] {game.Sum(g => g.Value):0}; found by {answer.Shooter?.DisplayName}{(answer.Passing ? ", somebody was walking" : "")}{(AIMoves.AnyWalking ? ", somebody is walking" : "")}");
                        }

                        result = game;
                    }
                }
                finally
                {
                    _comparing = false;
                }
            }
        }

        /// <summary>"How much of the enemies would see me there": the same for everybody of the same build while no enemy changes.</summary>
        [HarmonyPatch(typeof(AILineOfSightToEnemiesConsideration), nameof(AILineOfSightToEnemiesConsideration.Evaluate))]
        private static class OutOfSight
        {
            private static bool Prefix(AILineOfSightToEnemiesConsideration __instance, IAIActor __0, IAITarget __1, ref float __result, out Spot __state)
            {
                __state = default;

                if (!_deciding || !(__0 is TacticalActor actor) || !(__1 is TacAITarget target))
                {
                    return true;
                }

                _sightAsked++;
                Spot spot = new Spot
                {
                    Check = __instance.BaseDef,
                    Body = actor.TacticalActorDef,
                    Enemies = EnemiesOf(__instance, actor),
                    X = Q(target.Pos.x),
                    Y = Q(target.Pos.y),
                    Z = Q(target.Pos.z)
                };

                if (Sights.TryGetValue(spot, out float known))
                {
                    _sightAnswered++;

                    if (_sightAnswered % CompareEvery != 0)
                    {
                        __result = known;
                        return false;
                    }

                    _sightCompared++;
                }

                __state = spot;
                return true;
            }

            [HarmonyPriority(Priority.First)]
            private static void Postfix(float __result, Spot __state)
            {
                if (__state.Check == null)
                {
                    return;
                }

                if (Sights.TryGetValue(__state, out float known) && Mathf.Abs(known - __result) > 0.001f)
                {
                    _sightDifferent++;
                }

                Sights[__state] = __result;
            }

            /// <summary>The known enemies and their places as one number, worked out once a decision.</summary>
            private static int EnemiesOf(AILineOfSightToEnemiesConsideration check, TacticalActor actor)
            {
                if (EnemySets.TryGetValue(check.BaseDef, out int set))
                {
                    return set;
                }

                AILineOfSightToEnemiesConsiderationDef def = (AILineOfSightToEnemiesConsiderationDef)check.BaseDef;

                unchecked
                {
                    set = 17;

                    foreach (TacticalActorBase enemy in actor.TacticalFaction.AIBlackboard.GetEnemies(actor.AIActor.GetEnemyMask(def.EnemyMask), true))
                    {
                        // Added up, so that the order they come in doesn't matter.
                        int one = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(enemy) * 397;
                        one = (one ^ Q(enemy.Pos.x)) * 397;
                        one = (one ^ Q(enemy.Pos.y)) * 397;
                        one = (one ^ Q(enemy.Pos.z)) * 397;
                        set += one ^ LookOf(enemy);
                    }
                }

                return EnemySets[check.BaseDef] = set;
            }
        }

        /// <summary>
        /// How far from friends and enemies a tile is: every action that moves asks it of the same tiles. Good for one
        /// decision, as a unit's task changes what the enemies are worth to it.
        /// </summary>
        [HarmonyPatch(typeof(AIStrategicPositionConsideration), nameof(AIStrategicPositionConsideration.Evaluate))]
        private static class Strategic
        {
            private static bool Prefix(AIStrategicPositionConsideration __instance, IAITarget __1, ref float __result, out Spot __state)
            {
                __state = default;

                if (!_deciding || !(__1 is TacAITarget target))
                {
                    return true;
                }

                Spot spot = new Spot { Check = __instance.BaseDef, X = Q(target.Pos.x), Y = Q(target.Pos.y), Z = Q(target.Pos.z) };

                if (Strategics.TryGetValue(spot, out __result))
                {
                    return false;
                }

                __state = spot;
                return true;
            }

            [HarmonyPriority(Priority.First)]
            private static void Postfix(float __result, Spot __state)
            {
                if (__state.Check != null)
                {
                    Strategics[__state] = __result;
                }
            }
        }

        /// <summary>Asked for every enemy at every tile, and the same all through a decision.</summary>
        [HarmonyPatch(typeof(AIUtil), nameof(AIUtil.GetEnemyWeight))]
        private static class EnemyWeight
        {
            private static bool Prefix(TacticalActorBase enemy, ref float __result, out bool __state)
            {
                __state = _deciding && enemy != null;

                if (__state && Weights.TryGetValue(enemy, out float known))
                {
                    __result = known;
                    __state = false;
                    return false;
                }

                return true;
            }

            [HarmonyPriority(Priority.First)]
            private static void Postfix(TacticalActorBase enemy, float __result, bool __state)
            {
                if (__state)
                {
                    Weights[enemy] = __result;
                }
            }
        }

        /// <summary>
        /// Haven attackers considered shooting every structure from every tile they could reach, which took half the thinking of
        /// a turn (2.7 of 5.3 s, agent battles 2026-12-26). A structure doesn't run away: only from near where the unit stands,
        /// unless it has nobody left to look for.
        /// </summary>
        [HarmonyPatch(typeof(AIAttackPositionConsideration), "EvaluateWithShootAbility")]
        private static class StructuresFromNearby
        {
            private const float Nearby = 4f;

            [HarmonyPriority(Priority.First)]
            private static bool Prefix(IAIActor __0, IAITarget __1, ref float __result)
            {
                if (__1 is TacAITarget target && target.Actor is StructuralTarget && __0 is TacticalActor actor && (target.Pos - actor.Pos).sqrMagnitude > Nearby * Nearby
                    && !TFTVAISquadPlanner.Scouting.RaidTargets(actor).Contains(target.Actor))
                {
                    __result = 0f;
                    return false;
                }

                return true;
            }
        }

        [HarmonyPatch(typeof(AIBlackboard), nameof(AIBlackboard.BeforeAIActorEvaluation))]
        private static class DecisionStarts
        {
            [HarmonyPriority(Priority.First)]
            private static void Prefix(TacAIActor aiActor)
            {
                try
                {
                    Weights.Clear();
                    Strategics.Clear();
                    EnemySets.Clear();
                    TFTVAIHitChance.DecisionStarts();
                    TacticalLevelController level = (aiActor?.TacticalActor)?.TacticalLevel;
                    _deciding = level != null;

                    if (_deciding)
                    {
                        long started = Stopwatch.GetTimestamp();
                        Look(level);
                        _lookTicks += Stopwatch.GetTimestamp() - started;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    Forget();
                }
            }
        }

        [HarmonyPatch(typeof(AIBlackboard), nameof(AIBlackboard.AfterAIActorEvaluation))]
        private static class DecisionEnds
        {
            private static void Postfix() => _deciding = false;
        }

        [HarmonyPatch(typeof(TacticalVoxelMatrix), "UpdateVoxelMatrix")]
        private static class MistChanged
        {
            private static void Postfix() => Clear();
        }
    }
}
