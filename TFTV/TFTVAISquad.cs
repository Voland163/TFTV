using Base.AI;
using Base.Cameras;
using Base.Defs;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.AI.Considerations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Eventus;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using UnityEngine;
using static TFTV.TFTVSuppression;

namespace TFTV
{
    /// <summary>
    /// Squad planning: a look at the whole AI side before anyone moves, so actors act on what their team mates are
    /// about to do instead of each one deciding alone.
    ///
    /// Runs once per AI faction turn, from the GetSortedAIActors postfix (TFTVHarmonyTactical), after Art of Crab has
    /// set the turn order. Each pass reads a shared <see cref="SquadContext"/> and writes into one <see cref="SquadPlan"/>:
    /// - <see cref="SquadOrder"/>: one actor told to do one thing to one target, for the benefit of others. The order
    ///   is acted on through the actor's own AI actions (a pass that adds a new kind of order also adds the action, or
    ///   the scoring hook, that carries it out), announced to the player when the actor attacks that target, and dropped as
    ///   soon as it no longer makes sense.
    /// - <see cref="TargetWeight"/>: multiplies every attack score of an actor (or the whole side) against a target,
    ///   through the attack-position considerations (0 is a veto in TFTVAICombatAbilities' prefixes, anything else
    ///   a postfix below). Weights only ever lower a score: the scores are clamped to 1, so a boost would vanish.
    /// - Tasks (TFTVAISquadTasks.cs): what each unit is to do this turn, and the order they act in.
    ///
    /// Every alerted unit plans (user, 2026-12-24); it used to be only those near a leader (human leaders and lieutenants,
    /// Sirens, Scyllas), who now only decide who calls the orders out. Passes marked NeedsSmartActors are skipped above
    /// <see cref="MaxAIActors"/> actors, so big base defences and Pandoran waves keep their turn time. One tile is taken
    /// as 1 m (a metre of path costs about one AP).
    ///
    /// Passes, in order:
    /// 1. Mind control hold (every turn, whole side): nobody attacks the soldier a mind controller is about to take.
    /// 2. Suppression: pin down overwatch that covers a smart attacker's approach, and soldiers who could shoot it
    ///    where it ends up.
    /// 3. Protect: attacks go first to the soldiers who can hit a leader or a sniper (TFTVAISquadProtect.cs).
    /// 4. Tasks: everything the other passes left free is shared out between the enemies and the wounded, and made again
    ///    whenever something it rests on changes (TFTVAISquadTasks.cs).
    /// </summary>
    internal static partial class TFTVAISquadPlanner
    {
        /// <summary>
        /// Above this many AI actors the stage doesn't run. Evaluation measured at 80-330 ms per actor decision with
        /// turn time dominated by animation; the planning itself logs its cost on every run so this can be tuned.
        /// </summary>
        internal const int MaxAIActors = 16;

        internal enum OrderKind
        {
            Suppress,

            /// <summary>Announcement only: the plan's focus weights do the work.</summary>
            FocusFire,
        }

        internal sealed class SquadOrder
        {
            internal OrderKind Kind;
            internal TacticalActor Executor;

            /// <summary>Who gave the order: the executor's leader, the executor itself (a leader acting on its own call), or null.</summary>
            internal TacticalActor Issuer;
            internal TacticalActorBase Target;
            internal readonly List<TacticalActor> Beneficiaries = new List<TacticalActor>();
            internal string Reason;
            internal bool Announced;
            internal bool Done;

            /// <summary>A suppress order against overwatch, done once the target is off overwatch; otherwise against a soldier who could shoot the beneficiaries.</summary>
            internal bool OverwatchOnly;
        }

        internal sealed class TargetWeight
        {
            /// <summary>Null for every actor of the planning faction.</summary>
            internal TacticalActor Executor;

            /// <summary>An actor the weight doesn't apply to (the mind controller itself).</summary>
            internal TacticalActor Exempt;
            internal TacticalActorBase Target;
            internal float Multiplier;
            internal string Reason;

            /// <summary>Which pass wrote it, so a pass can replace its own weights.</summary>
            internal string Source;

            /// <summary>Checked on every use; the weight stops counting once it returns false. Null = whole turn.</summary>
            internal Func<bool> StillApplies;
        }

        internal sealed class SquadContext
        {
            internal TacticalFaction Faction;
            internal List<TacticalActor> Actors;

            /// <summary>Revealed enemy actors.</summary>
            internal List<TacticalActor> Enemies;

            /// <summary>
            /// Every smart actor, mapped to the leader whose influence it is under: itself for a leader, null for an
            /// actor that is smart on its own (a Triton out of every leader's range).
            /// </summary>
            internal Dictionary<TacticalActor, TacticalActor> Commander;

            /// <summary>
            /// Takes part in the plan: any alerted unit. One that has noticed nobody has no soldier in any target list, so
            /// it gets no suppress order or task. Asked live, so a unit alerted earlier in the turn joins at the next replan.
            /// </summary>
            internal bool IsSmart(TacticalActor actor)
            {
                return actor != null && TFTVAICombatAbilities.AlertState.FightsCombatants(actor);
            }
        }

        internal sealed class SquadPlan
        {
            internal readonly TacticalFaction Faction;
            internal readonly List<SquadOrder> Orders = new List<SquadOrder>();
            internal readonly List<TargetWeight> Weights = new List<TargetWeight>();

            /// <summary>Extra worth of a target for the task pass (protect: it threatens a leader or sniper).</summary>
            internal readonly Dictionary<TacticalActorBase, float> TargetWorth = new Dictionary<TacticalActorBase, float>();
            internal SquadContext Context;

            /// <summary>Nobody in sight: these go looking first. Empty once there is somebody to plan against.</summary>
            internal readonly List<TacticalActor> Scouts = new List<TacticalActor>();

            /// <summary>The turn loop has yet to share out the tasks.</summary>
            internal bool TasksPending;

            /// <summary>The turn loop asks a unit again if its task can't be done, so units may be kept to their tasks.</summary>
            internal bool CanDecideAgain;

            internal SquadPlan(TacticalFaction faction)
            {
                Faction = faction;
            }

            /// <summary>Scales attacks on <paramref name="target"/> by <paramref name="multiplier"/> (0-1), for one actor or (null) the whole side.</summary>
            internal void AddWeight(TacticalActor executor, TacticalActorBase target, float multiplier, string reason,
                string source, TacticalActor exempt = null, Func<bool> stillApplies = null, bool log = true)
            {
                Weights.Add(new TargetWeight
                {
                    Executor = executor,
                    Exempt = exempt,
                    Target = target,
                    Multiplier = Mathf.Clamp01(multiplier),
                    Reason = reason,
                    Source = source,
                    StillApplies = stillApplies
                });

                if (log)
                {
                    TFTVLogger.Always($"[AI squad] weight x{multiplier:0.##} on {target?.DisplayName} for {executor?.DisplayName ?? "everyone"}" +
                        $"{(exempt != null ? " but " + exempt.DisplayName : "")}: {reason}");
                }
            }

            internal void RemoveWeights(string source)
            {
                Weights.RemoveAll(w => w.Source == source);
            }
        }

        internal interface ISquadPass
        {
            string Name { get; }
            bool IsEnabled { get; }

            /// <summary>Only runs with a smart actor on the side and at most MaxAIActors actors.</summary>
            bool NeedsSmartActors { get; }

            void Plan(SquadContext context, SquadPlan plan);
        }

        private static readonly ISquadPass[] Passes =
        {
            new MindControlHoldPass(),
            new SuppressionPass(),
            new ProtectPass(),
            Tasks,
        };

        private static SquadPlan _plan;

        /// <summary>The actor whose evaluations are running; a change means the next actor has started.</summary>
        private static TacticalActor _actingActor;

        #region leaders

        private static GameTagDef _sirenTag;
        private static GameTagDef _scyllaTag;
        private static GameTagDef _tritonTag;
        private static GameTagDef _humanTag;

        private static void ResolveTags()
        {
            if (_sirenTag == null)
            {
                DefCache defCache = TFTVMain.Main.DefCache;
                _sirenTag = defCache.GetDef<GameTagDef>("Siren_ClassTagDef");
                _scyllaTag = defCache.GetDef<GameTagDef>("Queen_ClassTagDef");
                _tritonTag = defCache.GetDef<GameTagDef>("Fishman_ClassTagDef");
                _humanTag = defCache.GetDef<GameTagDef>("Human_TagDef");
            }
        }

        /// <summary>Influence range in metres, 0 for an actor that is no leader.</summary>
        private static float LeaderRange(TacticalActor actor)
        {
            if (actor == null || !actor.IsAlive || actor.IsDisabled || actor.GameTags == null)
            {
                return 0f;
            }

            if (_scyllaTag != null && actor.GameTags.Contains(_scyllaTag))
            {
                return 25f;
            }

            if (TFTVHumanEnemies.HumanEnemyTier1GameTag != null && actor.GameTags.Contains(TFTVHumanEnemies.HumanEnemyTier1GameTag))
            {
                return 15f;
            }

            if (_sirenTag != null && actor.GameTags.Contains(_sirenTag))
            {
                return 15f;
            }

            if (TFTVHumanEnemies.HumanEnemyTier2GameTag != null && actor.GameTags.Contains(TFTVHumanEnemies.HumanEnemyTier2GameTag))
            {
                return 10f;
            }

            return 0f;
        }

        internal static bool IsHuman(TacticalActor actor)
        {
            ResolveTags();
            return actor?.GameTags != null && _humanTag != null && actor.GameTags.Contains(_humanTag);
        }

        private static Dictionary<TacticalActor, TacticalActor> FindSmartActors(List<TacticalActor> actors)
        {
            Dictionary<TacticalActor, TacticalActor> commander = new Dictionary<TacticalActor, TacticalActor>();
            List<KeyValuePair<TacticalActor, float>> leaders = new List<KeyValuePair<TacticalActor, float>>();

            foreach (TacticalActor actor in actors)
            {
                float range = LeaderRange(actor);

                if (range > 0f)
                {
                    leaders.Add(new KeyValuePair<TacticalActor, float>(actor, range));
                }
            }

            foreach (TacticalActor actor in actors)
            {
                if (actor == null || !actor.IsAlive)
                {
                    continue;
                }

                if (leaders.Any(l => l.Key == actor))
                {
                    commander[actor] = actor;
                    continue;
                }

                // The widest influence wins; between equals, the nearest leader.
                TacticalActor best = null;
                float bestRange = 0f;
                float bestDistance = float.MaxValue;

                foreach (KeyValuePair<TacticalActor, float> leader in leaders)
                {
                    float distance = Vector3.Distance(actor.Pos, leader.Key.Pos);

                    if (distance > leader.Value)
                    {
                        continue;
                    }

                    if (leader.Value > bestRange || (Mathf.Approximately(leader.Value, bestRange) && distance < bestDistance))
                    {
                        best = leader.Key;
                        bestRange = leader.Value;
                        bestDistance = distance;
                    }
                }

                if (best != null)
                {
                    commander[actor] = best;
                }
                else if (_tritonTag != null && actor.GameTags != null && actor.GameTags.Contains(_tritonTag))
                {
                    commander[actor] = null;
                }
            }

            return commander;
        }

        #endregion

        #region planning

        /// <summary>Called once per AI faction turn with the actors in the order they will act; may reorder the list.</summary>
        internal static void PlanTurn(TacticalFaction faction, List<TacticalActor> sortedActors)
        {
            Clear();

            try
            {
                if (faction == null || faction.IsControlledByPlayer || sortedActors == null || sortedActors.Count == 0)
                {
                    return;
                }

                BuildPlan(faction, sortedActors, LoopMakesPlan);
                OrderRemaining(sortedActors, 0);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static readonly AccessTools.FieldRef<AIBlackboard, List<TacticalActorBase>> BlackboardEnemies =
            AccessTools.FieldRefAccess<AIBlackboard, List<TacticalActorBase>>("_enemies");
        private static readonly MethodInfo CollectEnemies = AccessTools.Method(typeof(AIBlackboard), "GetEnemies", new Type[0]);
        private static readonly FieldInfo BlackboardShots = AccessTools.Field(typeof(AIBlackboard), "_targetables");

        /// <summary>
        /// The game only fills the side's list of known enemies when a unit starts deciding, so a plan made before that saw
        /// last turn's: two snipers about to back off from soldiers 8 m away were given attacks (playtest 2026-12-24).
        /// </summary>
        private static void RefreshBlackboard(TacticalFaction faction)
        {
            AIBlackboard blackboard = faction?.AIBlackboard;

            if (blackboard == null)
            {
                return;
            }

            List<TacticalActorBase> now = ((IEnumerable<TacticalActorBase>)CollectEnemies.Invoke(blackboard, null)).ToList();
            List<TacticalActorBase> enemies = BlackboardEnemies(blackboard);
            enemies.Clear();
            enemies.AddRange(now);
            (BlackboardShots.GetValue(blackboard) as System.Collections.IDictionary)?.Clear();
        }

        /// <summary>
        /// The enemies the side can see. Paralysed ones it wants alive are none of its business, nor is one that can hardly
        /// act while there are others. With nobody else in sight, so are the drones, worms and civilians it is looking past.
        /// </summary>
        private static List<TacticalActor> KnownEnemies(TacticalFaction faction)
        {
            return Scouting.LookPast(faction, faction.Vision.GetKnownActors(KnownState.Revealed, FactionRelation.Enemy, false)
                .OfType<TacticalActor>()
                .Where(a => a.IsAlive && a.Status != null && !TFTVArtOfCrab.TargetCulling.BadTargets.ParalysedCaptureTargets.IgnoresParalysed(faction, a)
                    && !TFTVAILowThreatTargets.LeftAlone(faction, a))
                .ToList());
        }

        /// <summary>
        /// Runs the passes over <paramref name="actors"/> and makes the result the current plan. With
        /// <paramref name="spread"/> the task pass is left for the turn loop, which does it over several frames.
        /// </summary>
        private static void BuildPlan(TacticalFaction faction, List<TacticalActor> actors, bool spread)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            TFTVAICombatAbilities.AlertState.AlertVehicles(faction, actors);
            RefreshBlackboard(faction);
            ResolveTags();

            SquadContext context = new SquadContext
            {
                Faction = faction,
                Actors = actors,
                Enemies = KnownEnemies(faction),
                Commander = FindSmartActors(actors)
            };

            Scouting.NoteEnemies(faction, context.Enemies);

            bool overCap = actors.Count > MaxAIActors;
            bool smartPasses = !overCap && context.Enemies.Count > 0;

            if (overCap)
            {
                TFTVLogger.Always($"[AI squad] {faction.Faction?.FactionDef?.name}: {actors.Count} actors, over {MaxAIActors}; no suppression orders");
            }

            // Live while the passes run, so a later pass sees an earlier one's orders and weights.
            SquadPlan plan = new SquadPlan(faction) { Context = context, TasksPending = spread && context.Enemies.Count > 0 && !PlanningOff };
            _plan = plan;

            foreach (ISquadPass pass in Passes)
            {
                if (!pass.IsEnabled || (pass.NeedsSmartActors && !smartPasses))
                {
                    continue;
                }

                try
                {
                    pass.Plan(context, plan);
                }
                catch (Exception e)
                {
                    TFTVLogger.Always($"[AI squad] pass {pass.Name} failed");
                    TFTVLogger.Error(e);
                }
            }

            stopwatch.Stop();
            TFTVLogger.Always($"[AI squad] {faction.Faction?.FactionDef?.name}: {actors.Count} actors, {context.Commander.Count} under a leader, " +
                $"{context.Enemies.Count} enemies seen; {plan.Orders.Count} orders, {plan.Weights.Count} target weights; took {stopwatch.Elapsed.TotalMilliseconds:0.0} ms");
        }

        /// <summary>A flamethrower with fuel left.</summary>
        internal static bool IsLoadedFlamethrower(Weapon weapon) => WeaponRoles.IsFlamethrower(weapon);


        internal static void Clear()
        {
            ClearMindControlFirst();
            _plan = null;
            _actingActor = null;
            StepsTaken.Clear();
            Struck.Clear();
            MadeMoves.Clear();
            Barred.Clear();
            Tasks.Clear();
        }

        #endregion

        #region queries from the AI

        /// <summary>
        /// Told to end this soldier's Overwatch, which it is still on: the limit on attacks doesn't hold. The limit ruled the
        /// sniper out for the very unit sent to pin it, which then fired at somebody else (playtest 2026-12-25). At most two
        /// units get such an order, and it ends with the Overwatch.
        /// </summary>
        internal static bool IsClearingOverwatch(TacticalActor actor, TacticalActorBase target)
        {
            SquadOrder order = GetSuppressOrder(actor);
            return order != null && order.OverwatchOnly && order.Target == target;
        }

        /// <summary>The live suppress order <paramref name="actor"/> is carrying out, if any.</summary>
        internal static SquadOrder GetSuppressOrder(TacticalActor actor)
        {
            if (_plan == null || actor == null || actor.TacticalFaction != _plan.Faction)
            {
                return null;
            }

            foreach (SquadOrder order in _plan.Orders)
            {
                if (order.Kind == OrderKind.Suppress && order.Executor == actor && IsLive(order))
                {
                    return order;
                }
            }

            return null;
        }

        /// <summary>Product of the plan's weights for this actor against this target; 1 when there are none.</summary>
        internal static float TargetMultiplier(TacticalActor actor, TacticalActorBase target)
        {
            if (_plan == null || _plan.Weights.Count == 0 || actor == null || target == null || actor.TacticalFaction != _plan.Faction)
            {
                return 1f;
            }

            float multiplier = 1f;

            foreach (TargetWeight weight in _plan.Weights)
            {
                if (weight.Target == target && (weight.Executor == null || weight.Executor == actor) && weight.Exempt != actor
                    && (weight.StillApplies == null || weight.StillApplies()))
                {
                    multiplier *= weight.Multiplier;
                }
            }

            return multiplier;
        }

        private static bool IsLive(SquadOrder order)
        {
            if (order.Done)
            {
                return false;
            }

            string why = null;

            if (order.Executor == null || !order.Executor.IsAlive || order.Executor.IsDisabled)
            {
                why = "the executor can't act";
            }
            else if (order.Target == null || !order.Target.IsAlive)
            {
                why = "the target is down";
            }
            else if (order.Kind == OrderKind.Suppress)
            {
                TacticalActor target = order.Target as TacticalActor;

                if (target == null || SuppressionRuntime.BlocksReactionFire(target))
                {
                    why = "the target is pinned down";
                }
                else if (order.OverwatchOnly && !target.Status.HasStatus<OverwatchStatus>())
                {
                    why = "the target is off overwatch";
                }
                else if (!order.OverwatchOnly && Tasks.WillBeParalysed(target, order.Executor))
                {
                    why = "somebody is about to paralyse the target";
                }
                else if (!order.OverwatchOnly && order.Beneficiaries.All(b => b == null || !b.IsAlive || b.IsDisabled))
                {
                    why = "nobody left to cover";
                }
            }
            else if (order.Kind == OrderKind.FocusFire && !IsFocusAssignment(order.Executor, order.Target))
            {
                why = "the plan has moved on";
            }

            if (why == null)
            {
                return true;
            }

            order.Done = true;
            TFTVLogger.Always($"[AI squad] order done: {order.Executor?.DisplayName} {order.Kind} {order.Target?.DisplayName} ({why})");
            return false;
        }

        #endregion

        #region showing the player

        /// <summary>Line keys are TFTV_SQUAD_{kind}_{ORDER|REPLY|SELF}_{0-2}.</summary>
        private static string HumanKey(OrderKind kind, string part, int line)
        {
            return $"TFTV_SQUAD_{(kind == OrderKind.FocusFire ? "FOCUS" : "SUPPRESS")}_{part}_{line}";
        }

        private const int HumanLines = 3;
        private const string PandoranCallKey = "TFTV_SQUAD_PANDORAN_CALL";
        private const string PandoranReplyKey = "TFTV_SQUAD_PANDORAN_REPLY";

        private const float ReplyDelay = 0.8f;

        private static TacticalEventDef _callVoice;
        private static TacticalEventDef _replyVoice;

        /// <summary>Before each of an actor's AI evaluations: bring the plan up to date.</summary>
        internal static void OnBeforeActorEvaluation(TacticalActor actor)
        {
            if (_plan == null || actor == null || actor.TacticalFaction != _plan.Faction)
            {
                return;
            }

            if (actor != _actingActor)
            {
                _actingActor = actor;

                // Mind control holds first: the tasks have to see who is off limits.
                MindControlHoldPass.Refresh(_plan);
            }

            _narrowed = null;
            _shortlisted = null;
            Tasks.Refresh(_plan);
        }

        /// <summary>
        /// An AI unit is about to carry out what it has decided: calls out the attack if there is something to call out, and
        /// returns how long to hold it, so that the words come before the shots. They used to go with the first shot, and the
        /// answer 1.5 s later was heard when the burst was over (user, 2026-12-25).
        /// </summary>
        internal static float CallOut(TacticalActor actor, AIScoredTarget result)
        {
            try
            {
                if (!(result?.Action?.ActionDef is AIActionMoveAndAttackDef) || !(result.Target is TacAITarget target)
                    || !CallOutAttack(actor, target.Actor, out bool answered))
                {
                    return 0f;
                }

                // It is heard on the way as well.
                return Mathf.Max(0f, (answered ? ReplyDelay : 0f) + CallTime - (target.Pos - actor.Pos).magnitude / WalkSpeed);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return 0f;
            }
        }

        private const float CallTime = 1f;
        private const float WalkSpeed = 4f;

        /// <summary>
        /// An AI shot or strike is starting (ShootAbility.Activate): the call, if it wasn't made when the unit decided on it
        /// (<see cref="CallOut"/>), as when the game's own turn loop runs.
        /// </summary>
        internal static void OnAttack(TacticalActor attacker, TacticalAbilityTarget abilityTarget)
        {
            if (abilityTarget != null)
            {
                CallOutAttack(attacker, abilityTarget.GetTargetActor() ?? abilityTarget.Actor, out _);
            }
        }

        /// <summary>
        /// A focus target is called out by the first of its assigned attackers to actually attack it; that attacker's leader
        /// gives the call. Suppression is called out when the unit told to do it goes for the soldier it is meant to pin: said
        /// before the unit had decided anything, it promised covering fire, found no shot at the Overwatch and fired at
        /// somebody else (user, 2026-12-25). And only when that soldier is on Overwatch: covering fire on one who just might
        /// shoot looks like any other shot, and the unit it was for often did something else in the end.
        /// </summary>
        private static bool CallOutAttack(TacticalActor attacker, TacticalActorBase target, out bool answered)
        {
            answered = false;

            if (_plan == null || attacker == null || target == null || attacker.TacticalFaction != _plan.Faction
                || !attacker.TacticalFaction.IsPlayingTurn)
            {
                return false;
            }

            foreach (SquadOrder order in _plan.Orders)
            {
                if (order.Kind == OrderKind.Suppress && order.Executor == attacker && order.Target == target && !order.Announced && IsLive(order))
                {
                    order.Announced = true;
                    return order.OverwatchOnly && Announce(order, out answered);
                }
            }

            if (!IsFocusAssignment(attacker, target))
            {
                return false;
            }

            foreach (SquadOrder order in _plan.Orders)
            {
                if (order.Kind == OrderKind.FocusFire && order.Target == target && !order.Announced)
                {
                    order.Announced = true;

                    if (order.Executor != attacker)
                    {
                        order.Beneficiaries.Remove(attacker);
                        order.Beneficiaries.Add(order.Executor);
                        order.Executor = attacker;
                        _plan.Context.Commander.TryGetValue(attacker, out order.Issuer);
                    }

                    return IsLive(order) && Announce(order, out answered);
                }
            }

            return false;
        }

        /// <summary>
        /// The issuer calls, the executor answers: floating text over each (words for humans, a described sound for
        /// Pandorans) and the creature's own voice. Only what the player can see is shown.
        /// </summary>
        private static bool Announce(SquadOrder order, out bool answered)
        {
            TacticalActor executor = order.Executor;
            TacticalActor issuer = order.Issuer;
            TacticalFaction player = executor.TacticalLevel?.Factions?.FirstOrDefault(f => f.IsControlledByPlayer);
            answered = false;

            bool Seen(TacticalActor actor)
            {
                return actor != null && actor.IsAlive && player != null && player.Vision.IsRevealed(actor);
            }

            // Words with nobody left to do their part, or from a leader about a shot the player doesn't see, make no sense.
            bool said = Seen(executor) && order.Beneficiaries.Any(b => b != null && b.IsAlive && !b.IsDisabled && !b.HasEndedTurn);

            if (said)
            {
                int line = UnityEngine.Random.Range(0, HumanLines);
                answered = issuer != null && issuer != executor && Seen(issuer);

                // The game's camera only goes there with the shot.
                executor.CameraDirector?.Hint(CameraHint.ChaseTarget, new CameraChaseParams
                {
                    ChaseVector = executor.Pos,
                    ChaseTransform = null,
                    ChaseCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f),
                    LockCameraMovement = false,
                    Instant = false,
                    ChaseOnlyOutsideFrame = true,
                    SnapToFloorHeight = true
                });

                if (answered)
                {
                    Say(issuer, IsHuman(issuer) ? HumanKey(order.Kind, "ORDER", line) : PandoranCallKey, 0f, call: true);
                    Say(executor, IsHuman(executor) ? HumanKey(order.Kind, "REPLY", line) : PandoranReplyKey, ReplyDelay, call: false);
                }
                else
                {
                    Say(executor, IsHuman(executor) ? HumanKey(order.Kind, issuer != null && issuer != executor ? "REPLY" : "SELF", line) : PandoranCallKey, 0f, call: true);
                }
            }

            TFTVLogger.Always($"[AI squad] {(said ? "announcing" : "not announced")}: {issuer?.DisplayName ?? "(no issuer)"} -> {executor.DisplayName}: {order.Reason}; " +
                $"issuer seen {Seen(issuer)}, executor seen {Seen(executor)}");
            return said;
        }

        private static void Say(TacticalActor actor, string key, float delay, bool call)
        {
            void Show()
            {
                try
                {
                    if (actor == null || !actor.IsAlive)
                    {
                        return;
                    }

                    TFTVTauntsAndQuips.FloatingTextManager.ShowFloatingText(actor, TFTVCommonMethods.ConvertKeyToString(key), Color.white);
                    RaiseVoice(actor, call);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            if (delay <= 0f)
            {
                Show();
            }
            else
            {
                TFTVNJQuestline.DelayedInvoker.Run(delay, Show);
            }
        }

        /// <summary>Generic voice events: each creature plays its own sound for them, if its voice set has one.</summary>
        private static void RaiseVoice(TacticalActor actor, bool call)
        {
            if (_callVoice == null)
            {
                _callVoice = TFTVMain.Main.DefCache.GetDef<TacticalEventDef>("RallyVoice_EventDef");
                _replyVoice = TFTVMain.Main.DefCache.GetDef<TacticalEventDef>("GruntVoice_EventDef");
            }

            TacticalEventDef voice = call ? _callVoice : _replyVoice;

            if (voice != null && actor.TacActorEventusComponent != null)
            {
                actor.TacActorEventusComponent.RaiseEvent(voice, false, null);
            }
        }

        #endregion

        #region pass: suppression

        /// <summary>
        /// Overwatch in the way of an attack: a smart actor that has to close in (a melee fighter, or a mind controller
        /// with a predicted target out of reach) would cross a soldier's overwatch cone on its way. One or two smart
        /// gunners who between them can pin that soldier down (Moderate suppression ends its overwatch) are told to,
        /// and act before the attacker.
        ///
        /// Cost: approaches x overwatching soldiers cone tests (point-in-cone along the path, a line-of-sight ray only
        /// for a point inside), then gunners x blockers cached shot checks. A handful of each per turn.
        /// </summary>
        private sealed class SuppressionPass : ISquadPass
        {
            private const float MeleeStopDistance = 1.5f;
            private const float SampleSpacing = 1.5f;
            private const int MaxSamples = 24;
            private const int MaxSightChecks = 3;
            private const int MaxSuppressorsPerBlocker = 2;

            /// <summary>Soldiers off overwatch pinned for the approaches per turn, the most dangerous first.</summary>
            private const int MaxThreatsPinned = 2;

            /// <summary>Within this of the end of an approach a soldier counts as a threat without a line of sight: it can step into one.</summary>
            private const float ThreatWalkInDistance = 8f;
            private const int MaxThreatSightChecks = 12;

            /// <summary>Expected points have to cover this share of what is needed, or nobody is sent.</summary>
            private const float MinCoverOfNeed = 0.9f;

            /// <summary>A gunner that would have to move first is expected to fire one burst fewer and counts for less.</summary>
            private const float MustMovePenalty = 0.7f;

            public string Name => "suppression";

            public bool IsEnabled => SuppressionRuntime.IsSuppressionEnabled;

            public bool NeedsSmartActors => true;

            private sealed class Approach
            {
                internal TacticalActor Actor;
                internal TacticalActorBase Target;
                internal Vector3 From;
                internal Vector3 To;

                /// <summary>It burns the target from a distance: only Overwatch on the way is worth clearing for it.</summary>
                internal bool Flames;
            }

            public void Plan(SquadContext context, SquadPlan plan)
            {
                List<KeyValuePair<TacticalActor, TacticalActorBase>> mindControl = TFTVAICombatAbilities.MindControlReservations.Pending();
                List<Approach> approaches = FindApproaches(context, mindControl);

                if (approaches.Count == 0)
                {
                    return;
                }

                List<TacticalActor> blockers = context.Enemies.Where(TFTVAICombatAbilities.SuppressAI.IsOverwatchToPin).ToList();

                // Which soldier's overwatch covers which approach.
                Dictionary<TacticalActor, List<Approach>> covered = new Dictionary<TacticalActor, List<Approach>>();

                foreach (TacticalActor blocker in blockers)
                {
                    OverwatchStatus overwatch = blocker.Status.GetStatus<OverwatchStatus>();

                    foreach (Approach approach in approaches)
                    {
                        if (CrossesOverwatch(blocker, overwatch, approach))
                        {
                            if (!covered.TryGetValue(blocker, out List<Approach> list))
                            {
                                covered[blocker] = list = new List<Approach>();
                            }

                            list.Add(approach);
                        }
                    }
                }

                // Soldiers not on overwatch who could shoot an attacker where its approach ends: on their turn, or
                // as return fire. Moderate suppression takes both away and a quarter of their next turn's AP.
                Dictionary<TacticalActor, List<Approach>> threats = FindThreats(context, approaches, covered, mindControl);

                if (covered.Count == 0 && threats.Count == 0)
                {
                    TFTVLogger.Always($"[AI squad] suppression: {approaches.Count} approaches ({string.Join(", ", approaches.Select(a => a.Actor.DisplayName))}), " +
                        $"{blockers.Count} soldiers on overwatch, none in the way, nobody else to pin");
                    return;
                }

                HashSet<TacticalActor> busy = new HashSet<TacticalActor>(approaches.Select(a => a.Actor));
                busy.UnionWith(mindControl.Select(r => r.Key));

                foreach (KeyValuePair<TacticalActor, List<Approach>> entry in covered.OrderByDescending(e => e.Value.Count))
                {
                    // Bursts would hurt a soldier a mind controller is about to take over, and the reservation
                    // vetoes shooting it anyway.
                    if (mindControl.Any(r => r.Value == entry.Key))
                    {
                        TFTVLogger.Always($"[AI squad] suppression: {entry.Key.DisplayName}'s overwatch is in the way, but it is reserved for mind control");
                        continue;
                    }

                    AssignSuppressors(context, plan, entry.Key, entry.Value, busy, overwatch: true);
                }

                foreach (KeyValuePair<TacticalActor, List<Approach>> entry in threats
                    .OrderByDescending(e => e.Value.Count)
                    .ThenBy(e => e.Value.Min(a => Vector3.Distance(e.Key.Pos, a.To)))
                    .Take(MaxThreatsPinned))
                {
                    AssignSuppressors(context, plan, entry.Key, entry.Value, busy, overwatch: false);
                }
            }

            /// <summary>
            /// Revealed soldiers with a gun, off overwatch, that could shoot an attacker at the end of its approach:
            /// within their gun's effective range of that spot, with a line of sight to it (or close enough to walk
            /// into one). Soldiers suppression can't pin, and mind control targets, are left out.
            /// </summary>
            private static Dictionary<TacticalActor, List<Approach>> FindThreats(SquadContext context, List<Approach> approaches,
                Dictionary<TacticalActor, List<Approach>> covered, List<KeyValuePair<TacticalActor, TacticalActorBase>> mindControl)
            {
                Dictionary<TacticalActor, List<Approach>> threats = new Dictionary<TacticalActor, List<Approach>>();
                int sightChecks = 0;

                foreach (TacticalActor enemy in context.Enemies)
                {
                    if (enemy == null || !enemy.IsAlive || covered.ContainsKey(enemy) || mindControl.Any(r => r.Value == enemy)
                        || SuppressionRuntime.IsSuppressionExcluded(enemy) || SuppressionRuntime.BlocksReactionFire(enemy))
                    {
                        continue;
                    }

                    float reach = 0f;

                    foreach (Weapon weapon in enemy.Equipments.GetWeapons())
                    {
                        if (weapon?.WeaponDef != null && weapon.IsUsable && TFTVAICombatAbilities.PeekAndFallBackAI.IsGun(weapon))
                        {
                            reach = Mathf.Max(reach, weapon.WeaponDef.EffectiveRange);
                        }
                    }

                    if (reach <= 0f)
                    {
                        continue;
                    }

                    foreach (Approach approach in approaches)
                    {
                        // Three of the Pure spent their turn pinning down the two snipers a flamethrower was about to burn,
                        // and it only came fourth (playtest 2026-12-24).
                        // Worms and drones go first and don't live to be shot at; only Overwatch is in their way.
                        if (approach.Flames || TFTVArtOfCrab.TurnOrder.Explodes(approach.Actor))
                        {
                            continue;
                        }

                        float distance = Vector3.Distance(enemy.Pos, approach.To);

                        if (distance > reach)
                        {
                            continue;
                        }

                        bool threat = distance <= ThreatWalkInDistance;

                        if (!threat && sightChecks < MaxThreatSightChecks)
                        {
                            sightChecks++;
                            threat = TacticalFactionVision.CheckVisibleLineBetweenActors(enemy, enemy.Pos, approach.Actor, false, approach.To);
                        }

                        if (threat)
                        {
                            if (!threats.TryGetValue(enemy, out List<Approach> list))
                            {
                                threats[enemy] = list = new List<Approach>();
                            }

                            list.Add(approach);
                        }
                    }
                }

                return threats;
            }

            private static List<Approach> FindApproaches(SquadContext context, List<KeyValuePair<TacticalActor, TacticalActorBase>> mindControl)
            {
                List<Approach> approaches = new List<Approach>();
                List<string> notInReach = new List<string>();

                foreach (TacticalActor actor in context.Actors)
                {
                    // Stance holders (TFTVAIStances) stay put: they won't be crossing anyone's overwatch.
                    // Nor do a haven's civilians: a heavy emptied its machine gun at 8 % so that one "can get through" (2026-12-26).
                    if (!context.IsSmart(actor) || !actor.IsAlive || actor.IsDisabled || SuppressionRuntime.IsSuppressionExcluded(actor)
                        || actor.HasGameTag(TFTVMain.Shared.SharedGameTags.CivilianTag)
                        || TFTVAICombatAbilities.Stances.HoldsPosition(actor))
                    {
                        continue;
                    }

                    TacticalActorBase target = null;
                    float stopDistance = MeleeStopDistance;
                    bool flames = false;
                    KeyValuePair<TacticalActor, TacticalActorBase> reservation = mindControl.FirstOrDefault(r => r.Key == actor);

                    if (reservation.Key != null)
                    {
                        MindControlAbility mindControlAbility = actor.GetAbility<MindControlAbility>();
                        target = reservation.Value;
                        stopDistance = mindControlAbility != null ? Mathf.Max(MeleeStopDistance, mindControlAbility.OriginTargetData.Range) : MeleeStopDistance;
                    }
                    // Leaders (Sirens, Scyllas) only count as closing in when they go for a mind control.
                    else if (LeaderRange(actor) <= 0f && actor.MaxMoveRange > 1f
                        && !actor.Equipments.GetWeapons().Any(TFTVAICombatAbilities.SuppressAI.CanFire))
                    {
                        float flameRange = WeaponRoles.FlameRange(actor);
                        flames = flameRange > 0f;

                        if (flames)
                        {
                            stopDistance = Mathf.Max(MeleeStopDistance, flameRange * 0.9f);
                        }

                        target = NearestInReach(actor, context.Enemies, stopDistance, flames, notInReach);
                    }

                    if (target == null)
                    {
                        continue;
                    }

                    Vector3 offset = actor.Pos - target.Pos;

                    if (offset.magnitude <= stopDistance)
                    {
                        continue;
                    }

                    approaches.Add(new Approach
                    {
                        Actor = actor,
                        Target = target,
                        From = actor.Pos,
                        To = target.Pos + offset.normalized * stopDistance,
                        Flames = flames
                    });
                }

                if (notInReach.Count > 0)
                {
                    TFTVLogger.Always($"[AI squad] suppression: no cover for {string.Join(", ", notInReach)}: too far to attack this turn");
                }

                return approaches;
            }

            /// <summary>Nearest enemies whose way there is looked up for one attacker.</summary>
            private const int MaxWaysChecked = 4;

            /// <summary>
            /// The nearest enemy it can get to and attack this turn. By the straight line alone, a Triton spent its turn firing
            /// at 37 m so that an Arthron could "get through" to a drone it had no way of reaching (tester log 2026-12-28).
            /// </summary>
            private static TacticalActor NearestInReach(TacticalActor actor, List<TacticalActor> enemies, float stopDistance, bool flames, List<string> notInReach)
            {
                List<TacticalActor> near = enemies
                    .Where(e => e != null && e.IsAlive && Vector3.Distance(actor.Pos, e.Pos) <= actor.MaxMoveRange + stopDistance)
                    .OrderBy(e => (e.Pos - actor.Pos).sqrMagnitude)
                    .Take(MaxWaysChecked)
                    .ToList();

                TacticalActor target = near.FirstOrDefault(e => CanGetToAndAttack(actor, e, stopDistance, flames));

                if (target == null && near.Count > 0)
                {
                    notInReach.Add($"{actor.DisplayName} -> {near[0].DisplayName}");
                }

                return target;
            }

            private static bool CanGetToAndAttack(TacticalActor actor, TacticalActor enemy, float stopDistance, bool flames)
            {
                float ap = actor.CharacterStats.ActionPoints;
                float cost;

                if (flames)
                {
                    cost = actor.Equipments.GetWeapons().Where(WeaponRoles.IsFlamethrower).Min(w => actor.Equipments.GetAPToUseEquipment(w));
                }
                else
                {
                    List<Weapon> melee = actor.Equipments.GetWeapons().Where(TFTVAICombatAbilities.MeleeReach.IsMelee).ToList();
                    BashAbility bash = TFTVAICombatAbilities.BashAI.GetBashAbility(actor);

                    if (melee.Count > 0)
                    {
                        cost = melee.Min(w => actor.Equipments.GetAPToUseEquipment(w));
                    }
                    // Worms and drones go off when they get there.
                    else if (TFTVAIBlastDanger.Explodes(actor))
                    {
                        cost = 0f;
                    }
                    else if (bash != null)
                    {
                        cost = bash.ActionPointCost;
                    }
                    else
                    {
                        return false;
                    }
                }

                if (ap < cost)
                {
                    return false;
                }

                // PathCost goes up to striking distance; flames reach further.
                float shorter = flames ? stopDistance - MeleeStopDistance : 0f;

                if (TFTVAICombatAbilities.MeleeReach.PathCost(actor, enemy) - shorter <= ap - cost)
                {
                    return true;
                }

                if (!flames && actor.GetAbilities<RepositionAbility>().Any(d => d.TacticalAbilityDef?.name == "Dash_AbilityDef"
                        && d.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsFilter))
                    && TFTVAICombatAbilities.DashUse.ReachesWithDash(actor, enemy, cost))
                {
                    return true;
                }

                // Over whatever is in the way.
                float distance = Vector3.Distance(actor.Pos, enemy.Pos);

                return actor.GetAbilities<JetJumpAbility>().Any(j => j.IsEnabled(IgnoredAbilityDisabledStatesFilter.IgnoreNoValidTargetsFilter)
                    && ap >= j.ActionPointCost + cost && distance <= j.OriginTargetData.Range + stopDistance);
            }

            /// <summary>Whether the straight line of the approach passes through the cone where the soldier can see it.</summary>
            private static bool CrossesOverwatch(TacticalActor blocker, OverwatchStatus overwatch, Approach approach)
            {
                if (overwatch == null)
                {
                    return false;
                }

                Base.Utils.Maths.Cone cone = overwatch.GetCone();
                Vector3 path = approach.To - approach.From;
                int samples = Mathf.Clamp(Mathf.CeilToInt(path.magnitude / SampleSpacing), 1, MaxSamples);
                int sightChecks = 0;

                for (int i = 0; i <= samples; i++)
                {
                    Vector3 point = approach.From + path * ((float)i / samples);

                    if (!cone.Contains(point + Vector3.up))
                    {
                        continue;
                    }

                    if (TacticalFactionVision.CheckVisibleLineBetweenActors(blocker, blocker.Pos, approach.Actor, false, point))
                    {
                        return true;
                    }

                    if (++sightChecks >= MaxSightChecks)
                    {
                        return false;
                    }
                }

                return false;
            }

            private static void AssignSuppressors(SquadContext context, SquadPlan plan, TacticalActor blocker, List<Approach> approaches,
                HashSet<TacticalActor> busy, bool overwatch)
            {
                float need = SuppressionRuntime.PointsToModerate(blocker);

                if (need <= 0f || float.IsInfinity(need))
                {
                    return;
                }

                List<KeyValuePair<TacticalActor, float>> candidates = new List<KeyValuePair<TacticalActor, float>>();

                foreach (TacticalActor gunner in context.Actors)
                {
                    if (busy.Contains(gunner) || !context.IsSmart(gunner) || !gunner.IsAlive || gunner.IsDisabled)
                    {
                        continue;
                    }

                    float expected = ExpectedSuppression(gunner, blocker);

                    if (expected > 0f)
                    {
                        candidates.Add(new KeyValuePair<TacticalActor, float>(gunner, expected));
                    }
                }

                List<KeyValuePair<TacticalActor, float>> chosen = new List<KeyValuePair<TacticalActor, float>>();
                float total = 0f;

                foreach (KeyValuePair<TacticalActor, float> candidate in candidates.OrderByDescending(c => c.Value))
                {
                    if (total >= need || chosen.Count >= MaxSuppressorsPerBlocker)
                    {
                        break;
                    }

                    chosen.Add(candidate);
                    total += candidate.Value;
                }

                string attackers = string.Join(", ", approaches.Select(a => $"{a.Actor.DisplayName} -> {a.Target.DisplayName}"));

                if (chosen.Count == 0 || total < need * MinCoverOfNeed)
                {
                    TFTVLogger.Always($"[AI squad] suppression: {blocker.DisplayName}{(overwatch ? "'s overwatch covers" : " can shoot")} {attackers}, but nobody can pin it " +
                        $"(needs {need:0.#} points, best {total:0.#} from {chosen.Count} gunners of {candidates.Count})");
                    return;
                }

                foreach (KeyValuePair<TacticalActor, float> pick in chosen)
                {
                    TacticalActor gunner = pick.Key;
                    context.Commander.TryGetValue(gunner, out TacticalActor leader);

                    SquadOrder order = new SquadOrder
                    {
                        Kind = OrderKind.Suppress,
                        Executor = gunner,
                        Issuer = leader,
                        Target = blocker,
                        OverwatchOnly = overwatch,
                        Reason = $"suppress {blocker.DisplayName} ({(overwatch ? "overwatch" : "can shoot them")}) so {attackers} can get through; " +
                            $"expects {pick.Value:0.#} of {need:0.#} points"
                    };

                    order.Beneficiaries.AddRange(approaches.Select(a => a.Actor));

                    // Only units under a leader (or Tritons) call their orders out.
                    order.Announced = !context.Commander.ContainsKey(gunner);

                    plan.Orders.Add(order);
                    busy.Add(gunner);

                    TFTVLogger.Always($"[AI squad] {leader?.DisplayName ?? "(own call)"} -> {gunner.DisplayName}: {order.Reason}");
                }
            }

            /// <summary>
            /// Points the gunner's best gun should land on the blocker this turn, or 0 when it can't fire or can't get
            /// to a shot. With no shot from where it stands, it has to be within move-and-shoot reach.
            /// </summary>
            private static float ExpectedSuppression(TacticalActor gunner, TacticalActor blocker)
            {
                float best = 0f;
                float distance = Vector3.Distance(gunner.Pos, blocker.Pos);

                foreach (Weapon weapon in gunner.Equipments.GetWeapons())
                {
                    // Burst weapons only: single shots barely add up to a pin.
                    if (!TFTVAICombatAbilities.SuppressAI.CanFire(weapon) || weapon.WeaponDef.DamagePayload.AutoFireShotCount < 2)
                    {
                        continue;
                    }

                    int bursts = TFTVAICombatAbilities.SuppressAI.AffordableBursts(gunner, weapon, gunner.CharacterStats.ActionPoints);

                    if (bursts == 0)
                    {
                        continue;
                    }

                    float factor = 1f;

                    if (!TFTVAICombatAbilities.SuppressAI.HasShot(gunner, weapon, blocker, gunner.Pos))
                    {
                        if (distance > weapon.WeaponDef.EffectiveRange + gunner.MaxMoveRange * 0.5f)
                        {
                            continue;
                        }

                        bursts = Mathf.Max(1, bursts - 1);
                        factor = MustMovePenalty;
                    }

                    best = Mathf.Max(best, TFTVAICombatAbilities.SuppressAI.ExpectedPointsPerBurst(weapon) * bursts * factor);
                }

                return best;
            }
        }

        #endregion

        #region patches

        /// <summary>The considerations of the mind control action (built once): its own attack scores are left alone.</summary>
        private static HashSet<BaseDef> _mindControlConsiderations;

        /// <summary>A mind controller with a target reserved scores its other attacks this much lower.</summary>
        private const float SaveForMindControl = 0.5f;

        private static readonly HashSet<TacticalActor> SavingLogged = new HashSet<TacticalActor>();

        /// <summary>
        /// A controller with a reserved target uses its mind control rather than a shot: a priest picked a peek-and-shoot
        /// on the heavy (93.3) over taking him (92.7), spent its AP, and its mind control was gone (2026-12-16 log).
        /// </summary>
        private static float MindControlFirst(TacticalActor actor, AIConsideration consideration)
        {
            if (!TFTVAICombatAbilities.MindControlReservations.IsPendingController(actor))
            {
                return 1f;
            }

            if (_mindControlConsiderations == null)
            {
                _mindControlConsiderations = new HashSet<BaseDef>();

                foreach (string name in new[] { "Siren_MoveAndDoMindControl_AIActionDef" })
                {
                    Base.AI.Defs.AIActionDef def = TFTVMain.Main.DefCache.GetDef<Base.AI.Defs.AIActionDef>(name);

                    foreach (Base.AI.Defs.AITargetEvaluation evaluation in def?.Evaluations ?? new Base.AI.Defs.AITargetEvaluation[0])
                    {
                        foreach (Base.AI.Defs.AIAdjustedConsideration adjusted in evaluation.Considerations ?? new Base.AI.Defs.AIAdjustedConsideration[0])
                        {
                            if (adjusted?.Consideration != null)
                            {
                                _mindControlConsiderations.Add(adjusted.Consideration);
                            }
                        }
                    }
                }
            }

            if (consideration?.BaseDef != null && _mindControlConsiderations.Contains(consideration.BaseDef))
            {
                return 1f;
            }

            if (SavingLogged.Add(actor))
            {
                TFTVLogger.Always($"[AI squad] {actor.DisplayName} saves its turn for mind control: its other attacks scored x{SaveForMindControl}");
            }

            return SaveForMindControl;
        }

        internal static void ClearMindControlFirst()
        {
            SavingLogged.Clear();
        }

        /// <summary>Applies the plan's target weights to every attack score, after any custom scoring.</summary>
        [HarmonyPatch(typeof(AIAttackPositionConsideration), nameof(AIAttackPositionConsideration.Evaluate))]
        internal static class TFTV_AIAttackPositionConsideration_Evaluate_SquadWeights_patch
        {
            public static void Postfix(AIAttackPositionConsideration __instance, IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    if (__result > 0f && _plan != null && _plan.Weights.Count > 0
                        && actor is TacticalActor tacticalActor && target is TacAITarget tacAITarget)
                    {
                        __result *= TargetMultiplier(tacticalActor, tacAITarget.Actor);
                    }

                    if (__result > 0f && actor is TacticalActor controller)
                    {
                        __result *= MindControlFirst(controller, __instance);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>
        /// After everything that raises or lowers an attack's score: the game throws out the whole action if one spot scores
        /// above 1. A flamethrower 6 m from a sniper got 0.72 times 1.5 for being right next to it, and couldn't use its
        /// flames at all that turn (playtest 2026-12-25).
        /// </summary>
        [HarmonyPatch(typeof(AIAttackPositionConsideration), nameof(AIAttackPositionConsideration.Evaluate))]
        internal static class AIAttackPositionConsideration_Evaluate_AtMostOne_patch
        {
            [HarmonyPriority(Priority.Last)]
            public static void Postfix(ref float __result)
            {
                __result = float.IsNaN(__result) ? 0f : Mathf.Min(__result, 1f);
            }
        }

        [HarmonyPatch(typeof(AINonHealthDamageAttackPositionConsideration), nameof(AINonHealthDamageAttackPositionConsideration.Evaluate))]
        internal static class AINonHealthDamageAttackPositionConsideration_Evaluate_AtMostOne_patch
        {
            [HarmonyPriority(Priority.Last)]
            public static void Postfix(ref float __result)
            {
                __result = float.IsNaN(__result) ? 0f : Mathf.Min(__result, 1f);
            }
        }

        /// <summary>The plan's target weights for paralysing and goo weapons, which score through their own consideration.</summary>
        [HarmonyPatch(typeof(AINonHealthDamageAttackPositionConsideration), nameof(AINonHealthDamageAttackPositionConsideration.Evaluate))]
        internal static class TFTV_AINonHealthDamageAttackPositionConsideration_Evaluate_SquadWeights_patch
        {
            public static void Postfix(AINonHealthDamageAttackPositionConsideration __instance, IAIActor actor, IAITarget target, ref float __result)
            {
                try
                {
                    if (__result > 0f && _plan != null && _plan.Weights.Count > 0
                        && actor is TacticalActor tacticalActor && target is TacAITarget tacAITarget)
                    {
                        __result *= TargetMultiplier(tacticalActor, tacAITarget.Actor);
                    }

                    if (__result > 0f && actor is TacticalActor controller)
                    {
                        __result *= MindControlFirst(controller, __instance);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(AIBlackboard), nameof(AIBlackboard.BeforeAIActorEvaluation))]
        internal static class TFTV_AIBlackboard_BeforeAIActorEvaluation_Squad_patch
        {
            public static void Prefix(TacAIActor aiActor)
            {
                try
                {
                    SortMarks(aiActor?.TacticalActor);
                    OnBeforeActorEvaluation(aiActor?.TacticalActor);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        #endregion
    }
}
