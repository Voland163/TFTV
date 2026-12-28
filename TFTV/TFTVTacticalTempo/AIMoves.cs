using Base.AI;
using Base.Core;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Levels.Missions;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.AI.Actions;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// Simultaneous AI moves. Replaces TacticalFaction.AIUpdateCrt with a copy of its loop that doesn't wait for a
    /// plain move (AIActionMoveToPosition) to finish before the next unit decides.
    ///
    /// Vanilla, per unit until it ends its turn: wait for the whole view to settle, evaluate, Execute (which waits
    /// for the ability), wait again. Here:
    ///  - Units are still evaluated one at a time, with the same AIFaction.
    ///  - A plain move is started as its own coroutine and the loop goes on to the next unit. The walker's
    ///    destination is reserved: move and shoot-from positions near it are removed from other units' candidates.
    ///  - When a walker arrives it is the next to be evaluated, as in vanilla where a unit acts until its turn ends.
    ///  - Any other action (a shot, an ability, a move-and-attack) waits for every walker to arrive and is then
    ///    evaluated again, since the world it was chosen in has changed.
    ///  - While an overwatch shot resolves, every other walker is held in place (the game handles one overwatch
    ///    target at a time).
    ///  - The camera keeps chasing the first walker it picked up; later walkers don't drag it around.
    /// </summary>
    internal static class AIMoves
    {
        private const float WalkerTimeoutSeconds = 45f;

        /// <summary>How long the loop waits for a started move to get going before treating it as a no-op.</summary>
        private const float MoveStartSeconds = 1f;

        /// <summary>
        /// Evaluations in a row that leave a unit's position and AP unchanged before the loop stops asking it. Vanilla
        /// has no such guard; it is a backstop against a decision loop that never ends the turn.
        /// </summary>
        private const int MaxStalls = 4;

        /// <summary>Hard cap on decisions per unit per turn, for the same reason.</summary>
        private const int MaxDecisionsPerActor = 60;

        private sealed class Progress
        {
            internal Vector3 Pos;
            internal float AP;
            internal int Stalls;
            internal int Decisions;
        }

        private static readonly Dictionary<TacticalActor, Progress> TurnProgress = new Dictionary<TacticalActor, Progress>();
        private const float FreezeScale = 0.0001f;

        private sealed class Walker
        {
            internal TacticalActor Actor;
            internal IUpdateable Execution;
            internal Vector3 Destination;
            internal float Radius;
            internal float StartedAt;
            internal bool Frozen;
            internal bool Done;
        }

        private static readonly List<Walker> Walkers = new List<Walker>();

        /// <summary>Units the watchdog stopped this turn: they aren't asked again until the next turn.</summary>
        private static readonly HashSet<TacticalActor> Benched = new HashSet<TacticalActor>();
        private static TacticalActor _cameraOwner;
        private static TacticalActor _starting;

        /// <summary>True while the loop asks the view whether anything other than the walkers is still busy.</summary>
        internal static bool IgnoringWalkers;

        private static readonly AccessTools.FieldRef<TacticalFaction, AIFaction> AIFactionRef =
            SafeFieldRef<AIFaction>("_aiFaction");

        private static readonly AccessTools.FieldRef<TacticalFaction, bool> EndTurnRequestedRef =
            SafeFieldRef<bool>("_endTurnRequested");

        private static readonly Func<TacticalFaction, TacticalActor, bool> KillActorIfOffNav =
            SafeDelegate<Func<TacticalFaction, TacticalActor, bool>>("KillActorIfOffNav");

        private static readonly Action<TacticalFaction, bool> SetIsAIActing =
            SafeDelegate<Action<TacticalFaction, bool>>("set_IsAIActing");

        private static readonly Func<TacticalFaction, bool> ShouldBecomeEnemyToEnvironment =
            SafeDelegate<Func<TacticalFaction, bool>>("ShouldBecomeEnemyToEnvironment");

        /// <summary>Everything the copied loop needs from TacticalFaction could be bound.</summary>
        internal static bool Available =>
            AIFactionRef != null && EndTurnRequestedRef != null && KillActorIfOffNav != null && SetIsAIActing != null && ShouldBecomeEnemyToEnvironment != null;

        internal static bool AnyWalking => Walkers.Count > 0;

        /// <summary>Where those still walking are going.</summary>
        internal static IEnumerable<Vector3> Destinations => Walkers.Where(w => !w.Done).Select(w => w.Destination);

        internal static Vector3? DestinationOf(TacticalActor actor) => Walkers.FirstOrDefault(w => !w.Done && w.Actor == actor)?.Destination;

        internal static IEnumerable<TacticalActor> StillWalking => Walkers.Where(w => !w.Done && w.Actor != null).Select(w => w.Actor);

        internal static AIFaction AIFactionOf(TacticalFaction faction)
        {
            return AIFactionRef != null && faction != null ? AIFactionRef(faction) : null;
        }

        internal static bool IsWalker(TacticalActorBase actor)
        {
            if (actor == null)
            {
                return false;
            }

            for (int i = 0; i < Walkers.Count; i++)
            {
                if (Walkers[i].Actor == actor)
                {
                    return true;
                }
            }

            return false;
        }

        // ------------------------------------------------------------------ the turn loop

        internal static IEnumerator<NextUpdate> AIUpdate(TacticalFaction faction)
        {
            TacticalLevelController level = faction.TacticalLevel;
            TacticalView view = level.View;
            Timing timing = level.Timing;
            Reset("AI turn start");
            StaySteppedOut.TurnStarted(faction);
            ClearTurnMemory();
            TurnProgress.Clear();
            Benched.Clear();
            TFTVAISquadPlanner.TurnStarted();
            TFTVVanillaFixes.Tactical.PhysicsCastCost.AITurnStarted(faction);
            TFTVVanillaFixes.Tactical.MeshHitboxesTacticalVanillaFixes.LogTurnCost("before " + faction.TacticalFactionDef.name + "'s AI turn (player turn, loading)");
            TFTVVanillaFixes.Tactical.AimPreviewCost.LogTurn("before " + faction.TacticalFactionDef.name + "'s AI turn (player turn)");
            TFTVVanillaFixes.Tactical.SlowFrameRecorder.LogTurn("before " + faction.TacticalFactionDef.name + "'s AI turn (player turn)");
            float turnStartedAt = Time.realtimeSinceStartup;
            _turnWalkSeconds = 0f;
            _turnParallelMoves = 0;
            float waitedOnWalkers = 0f;
            float waitStart;

            while (view.IsWaitingForActiveAndQueuedAbilitiesAndMapUpdate())
            {
                yield return NextUpdate.NextFrame;
            }

            yield return timing.Call(view.WaitUntilHintsAreConfirmed(), null);

            BecomeEnemyToEnvironmentIfNeeded(faction, level);

            // The squad's plan is made below, over several frames, rather than while the order is worked out.
            List<TacticalActor> queue;
            TFTVAISquadPlanner.LoopMakesPlan = true;
            try
            {
                queue = new List<TacticalActor>(faction.GetSortedAIActors());
            }
            finally
            {
                TFTVAISquadPlanner.LoopMakesPlan = false;
            }

            HashSet<TacticalActor> reported = new HashSet<TacticalActor>();
            List<TacticalActor> resume = new List<TacticalActor>();
            int nextIndex = 0;

            while (!level.IsGameOver && !EndTurnRequestedRef(faction))
            {
                CollectArrivals(faction, resume);

                // Arrived walkers act next, then the next unit in the faction's order.
                TacticalActor actor = null;
                if (resume.Count > 0)
                {
                    actor = resume[0];
                    resume.RemoveAt(0);
                }
                else
                {
                    // With nobody in sight the scouts go first and the others wait to hear from them.
                    if (TFTVAISquadPlanner.NeedsPlanning)
                    {
                        yield return timing.Call(TFTVAISquadPlanner.PlanOverFrames(queue, nextIndex), null);
                    }
                    else if (Walkers.Count > 0 && TFTVAISquadPlanner.WaitsForScouts(queue, nextIndex))
                    {
                        waitStart = Time.realtimeSinceStartup;
                        yield return NextUpdate.NextFrame;
                        waitedOnWalkers += Time.realtimeSinceStartup - waitStart;
                        continue;
                    }

                    TFTVAISquadPlanner.Scouting.ChooseNext(queue, nextIndex);

                    if (TFTVAISquadPlanner.ReorderRemaining(queue, nextIndex))
                    {
                        yield return timing.Call(TFTVAISquadPlanner.FinishReorder(queue, nextIndex), null);
                    }

                    // Nobody but drones or civilians in sight, and nobody left with an attack on them: the search goes on, once whoever is
                    // on its way to one has had its go.
                    if (TFTVAISquadPlanner.Scouting.NobodySoughtInSight(queue, nextIndex))
                    {
                        if (Walkers.Count > 0)
                        {
                            waitStart = Time.realtimeSinceStartup;
                            yield return NextUpdate.NextFrame;
                            waitedOnWalkers += Time.realtimeSinceStartup - waitStart;
                            continue;
                        }

                        TFTVAISquadPlanner.Scouting.GoPast(queue, nextIndex);
                    }

                    while (nextIndex < queue.Count && actor == null)
                    {
                        TacticalActor candidate = queue[nextIndex++];
                        if (!SafeKillIfOffNav(faction, candidate))
                        {
                            actor = candidate;
                            TFTVAISquadPlanner.TakesItsTurn(actor);
                        }
                    }
                }

                if (actor == null)
                {
                    if (Walkers.Count == 0)
                    {
                        break;
                    }

                    waitStart = Time.realtimeSinceStartup;
                    yield return NextUpdate.NextFrame;
                    waitedOnWalkers += Time.realtimeSinceStartup - waitStart;
                    continue;
                }

                if (!StillActing(actor))
                {
                    yield return timing.Call(StaySteppedOut.ReturnIfPending(timing, actor, null), null);
                    FinishActor(faction, actor);
                    continue;
                }

                if (GivingUp(actor))
                {
                    yield return timing.Call(StaySteppedOut.ReturnIfPending(timing, actor, null), null);
                    FinishActor(faction, actor);
                    continue;
                }

                SetIsAIActing(faction, true);
                if (reported.Add(actor))
                {
                    TryShowName(actor);
                    Debug.Log("[EVALUATE AI ACTOR] " + actor.name + " (Tactical Tempo loop)", actor);
                }

                // Settle like vanilla, ignoring units that are only walking.
                while (BusyIgnoringWalkers(view, level))
                {
                    yield return NextUpdate.NextFrame;
                }

                AIScoredTarget result = null;
                AIRedecideProbe probe = null;
                float redecideStartedAt = 0f;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    yield return timing.Call(AIFactionRef(faction).EvaluateActionsAsync(new IAIActor[] { actor }, faction, null), null);
                    result = level.IsGameOver ? null : AIFactionRef(faction).EvaluationResult;

                    // A unit kept to its task in the squad's plan that finds it can't do it decides again among everything, and
                    // one that then has nothing to do to the likeliest enemies looks at the others. Asking only once, Theia ran
                    // 21 m at the player's squad having looked at three of eleven enemies (user, 2026-12-25).
                    for (int again = 0; again < 2 && !level.IsGameOver && TFTVAISquadPlanner.ShouldDecideAgain(actor, result); again++)
                    {
                        yield return timing.Call(AIFactionRef(faction).EvaluateActionsAsync(new IAIActor[] { actor }, faction, null), null);
                        result = level.IsGameOver ? null : AIFactionRef(faction).EvaluationResult;
                    }

                    if (probe != null)
                    {
                        probe.Compare(result, redecideStartedAt);
                        probe = null;
                    }

                    // A plain move runs alongside the walkers; ending the turn doesn't depend on where they end up, nor
                    // does raising or lowering a shield (a Hoplite waited 7 s to lower its shields, playtest 2026-12-18).
                    if (result == null || Walkers.Count == 0 || IsPlainMove(result) || IsEndTurn(result) || IsShieldAction(result))
                    {
                        break;
                    }

                    // Anything but a plain move waits for the walkers, then is decided again from where they ended,
                    // unless nothing that matters to it changed meanwhile.
                    Log.Debug("AI " + Name(actor) + " wants " + ActionName(result) + "; waiting for " + Walkers.Count + " walking");
                    probe = AIRedecideProbe.Take(actor, result, Walkers.Select(w => w.Actor).ToList());
                    AIScoredTarget first = result;
                    waitStart = Time.realtimeSinceStartup;
                    while (Walkers.Count > 0 && !level.IsGameOver)
                    {
                        CollectArrivals(faction, resume);
                        yield return NextUpdate.NextFrame;
                    }

                    while (view.IsWaitingForActiveAndQueuedAbilitiesAndMapUpdate())
                    {
                        yield return NextUpdate.NextFrame;
                    }

                    waitedOnWalkers += Time.realtimeSinceStartup - waitStart;

                    result = null;
                    if (!StillActing(actor))
                    {
                        probe = null;
                        break;
                    }

                    if (probe != null && probe.NothingChanged())
                    {
                        // No other unit was evaluated during the wait, so the faction's result is still this one.
                        result = first;
                        probe = null;
                        break;
                    }

                    redecideStartedAt = probe?.WaitEnded() ?? Time.realtimeSinceStartup;
                }

                // A unit left stepped out after its last shot (StaySteppedOut) goes back behind cover first,
                // unless it is about to fire again from where it stands.
                yield return timing.Call(StaySteppedOut.ReturnIfPending(timing, actor, level.IsGameOver ? null : result), null);

                if (result == null || level.IsGameOver)
                {
                    FinishActor(faction, actor);
                    continue;
                }

                if (TFTVAISquadPlanner.CannotSupport(actor, result))
                {
                    nextIndex = BackToQueue(queue, nextIndex, actor);
                    continue;
                }

                Debug.Log("[EXECUTE AI ACTION] '" + actor.name + "': " + ActionName(result) + " (Tactical Tempo loop)");
                RaiseActivatedOnce(actor, result);
                TFTVAISquadPlanner.NoteAttack(actor, result);

                // What it calls out is heard before the shots.
                float callEnds = Time.realtimeSinceStartup + TFTVAISquadPlanner.CallOut(actor, result);
                while (Time.realtimeSinceStartup < callEnds && !level.IsGameOver)
                {
                    yield return NextUpdate.NextFrame;
                }

                if (IsPlainMove(result) && TacticalTempoMain.Settings.AISimultaneousMoves && !OverwatchHold.Holding(level, out _))
                {
                    Vector3 from = actor.Pos;
                    Walker walker = StartWalker(timing, actor, result);

                    // A move can end at once without moving: TFTV's Art of Crab keeps a unit low on AP in place when
                    // the spot has no cover, and vanilla's Execute then marks the action invalid for the NEXT
                    // evaluation only. Vanilla always evaluates the same unit next, so it picks something else (often
                    // ending its turn). Here another unit would be evaluated in between and use up that mark, and the
                    // two would pick the same no-op moves forever. So: wait for the move to get going, and if it ended
                    // without moving, take it back and evaluate this unit again straight away.
                    float startWait = Time.realtimeSinceStartup;
                    while (!walker.Done && !actor.TacticalNav.IsNavigating && !level.IsGameOver
                        && Time.realtimeSinceStartup - startWait < MoveStartSeconds)
                    {
                        yield return NextUpdate.NextFrame;
                    }

                    if (walker.Done && !actor.TacticalNav.IsNavigating && (actor.Pos - from).sqrMagnitude < 0.01f)
                    {
                        Walkers.Remove(walker);
                        _turnParallelMoves--;
                        if (actor == _cameraOwner)
                        {
                            _cameraOwner = null;
                        }

                        Log.Debug("AI " + Name(actor) + ": " + ActionName(result) + " ended without moving; deciding again");
                        if (StillActing(actor))
                        {
                            resume.Insert(0, actor);
                        }
                        else
                        {
                            FinishActor(faction, actor);
                        }
                    }

                    continue;
                }

                // Run under watch (AIWatchdog): an action whose ability coroutine broke would otherwise hold the turn
                // forever. Started rather than called, so an exception inside it can't break this loop either.
                // A finished coroutine isn't reliably marked Stopped (walkers use the same Done flag), so the wrapper
                // flags the end itself.
                Walker executed = new Walker { Actor = actor };
                IUpdateable execution = timing.Start(RunAndFlag(timing, result.Action.Execute(result), executed), null);
                AIWatchdog.Progress progress = new AIWatchdog.Progress(level);
                bool aborted = false;
                while (!executed.Done && execution != null && !execution.Stopped && !level.IsGameOver)
                {
                    yield return NextUpdate.NextFrame;
                    if (progress.Stalled())
                    {
                        AIWatchdog.AbortAction(actor, execution, ActionName(result));
                        Benched.Add(actor);
                        aborted = true;
                        break;
                    }
                }

                yield return NextUpdate.NextFrame;
                AIWatchdog.Progress settle = new AIWatchdog.Progress(level);
                bool alongside = IsShieldAction(result) && Walkers.Count > 0;
                while ((alongside ? BusyIgnoringWalkers(view, level) : view.IsWaitingForActiveAndQueuedAbilitiesAndMapUpdate())
                    || actor.TacticalNav.IsExecutingFacing
                    || actor.TacticalNav.IsNavigating)
                {
                    yield return NextUpdate.NextFrame;
                    if (settle.Stalled())
                    {
                        AIWatchdog.AbortSettle(level, Name(actor) + "'s " + ActionName(result));
                        Benched.Add(actor);
                        break;
                    }
                }

                TFTVAISquadPlanner.TakeBackAttack(actor, result);

                if (aborted)
                {
                    FinishActor(faction, actor);
                    continue;
                }

                yield return timing.Call(view.WaitUntilHintsAreConfirmed(), null);

                bool supported = TFTVAISquadPlanner.HasSupported(actor, result);

                if (supported && nextIndex < queue.Count && StillActing(actor))
                {
                    nextIndex = BackToQueue(queue, nextIndex, actor);
                }
                else if (StillActing(actor))
                {
                    resume.Insert(0, actor);
                }
                else
                {
                    FinishActor(faction, actor);
                }
            }

            // End of turn: let every walker arrive, then settle like vanilla.
            waitStart = Time.realtimeSinceStartup;
            while (Walkers.Count > 0 && !level.IsGameOver)
            {
                CollectArrivals(faction, resume);
                yield return NextUpdate.NextFrame;
            }

            waitedOnWalkers += Time.realtimeSinceStartup - waitStart;
            LogTimeSaved(faction, Time.realtimeSinceStartup - turnStartedAt, waitedOnWalkers);

            foreach (TacticalActor actor in StaySteppedOut.OutActors)
            {
                yield return timing.Call(StaySteppedOut.ReturnIfPending(timing, actor, null), null);
            }

            foreach (TacticalActor actor in resume)
            {
                SafeKillIfOffNav(faction, actor);
            }

            Reset("AI turn end");
            SetIsAIActing(faction, false);
            Debug.Log("AI faction " + faction.TacticalFactionDef.name + " turn done (Tactical Tempo loop)");

            while (view.IsWaitingForActiveAndQueuedAbilitiesAndMapUpdate())
            {
                yield return NextUpdate.NextFrame;
            }
        }

        /// <summary>
        /// Counts decisions per unit and how many in a row left it where it was with the same AP. True when the loop
        /// should stop asking this unit for the rest of the turn.
        /// </summary>
        private static bool GivingUp(TacticalActor actor)
        {
            float ap = actor.CharacterStats?.ActionPoints != null ? (float)actor.CharacterStats.ActionPoints : 0f;
            if (!TurnProgress.TryGetValue(actor, out Progress progress))
            {
                TurnProgress[actor] = new Progress { Pos = actor.Pos, AP = ap, Decisions = 1 };
                return false;
            }

            progress.Decisions++;
            bool unchanged = (actor.Pos - progress.Pos).sqrMagnitude < 0.01f && Mathf.Abs(ap - progress.AP) < 0.001f;
            progress.Stalls = unchanged ? progress.Stalls + 1 : 0;
            progress.Pos = actor.Pos;
            progress.AP = ap;

            if (progress.Stalls >= MaxStalls || progress.Decisions > MaxDecisionsPerActor)
            {
                Log.Info("AI " + Name(actor) + ": stopped deciding for this turn (" + progress.Decisions + " decisions, "
                    + progress.Stalls + " in a row changed nothing)");
                return true;
            }

            return false;
        }

        /// <summary>The unit waits for the rest of its turn; the squad's plan puts it in its place. Returns the next index.</summary>
        private static int BackToQueue(List<TacticalActor> queue, int nextIndex, TacticalActor actor)
        {
            int at = queue.IndexOf(actor);

            if (at >= 0 && at < nextIndex)
            {
                queue.RemoveAt(at);
                nextIndex--;
            }

            queue.Add(actor);
            return nextIndex;
        }

        /// <summary>Shield deploy or retrieve: nothing on the map depends on it, so it doesn't wait for walkers.</summary>
        private static bool IsShieldAction(AIScoredTarget result)
        {
            return result?.Action is AIActionDeployShield
                || (result?.Action?.ActionDef?.name?.IndexOf("RetrieveShield", StringComparison.Ordinal) ?? -1) >= 0;
        }

        private static bool IsEndTurn(AIScoredTarget result)
        {
            return result?.Action is AIActionEndCharacterTurn;
        }

        private static bool StillActing(TacticalActor actor)
        {
            if (actor == null || !actor.IsActive || Benched.Contains(actor))
            {
                return false;
            }

            EndTurnAbility endTurn = actor.GetAbility<EndTurnAbility>();
            return endTurn == null || endTurn.UsesThisTurn == 0;
        }

        private static void FinishActor(TacticalFaction faction, TacticalActor actor)
        {
            SafeKillIfOffNav(faction, actor);
            if (Walkers.Count == 0)
            {
                SetIsAIActing(faction, false);
            }
        }

        private static bool IsPlainMove(AIScoredTarget result)
        {
            // Exactly the plain move class: move-and-attack, escape, heal and the rest do something on arrival.
            return result?.Action != null && result.Action.GetType() == typeof(AIActionMoveToPosition)
                && !(result.Target is TFTVAISquadPlanner.Scouting.ScoutTarget scout && scout.Means != TFTVAISquadPlanner.Scouting.Means.Walk);
        }

        /// <summary>Vanilla's settle check, with walking units treated as idle.</summary>
        private static bool BusyIgnoringWalkers(TacticalView view, TacticalLevelController level)
        {
            if (OverwatchHold.Holding(level, out _))
            {
                return true;
            }

            IgnoringWalkers = true;
            try
            {
                return view.IsWaitingForActiveAndQueuedAbilitiesAndMapUpdate();
            }
            finally
            {
                IgnoringWalkers = false;
            }
        }

        // ------------------------------------------------------------------ walkers

        private static Walker StartWalker(Timing timing, TacticalActor actor, AIScoredTarget result)
        {
            Vector3 destination = (result.Target as TacAITarget)?.Pos ?? actor.Pos;
            Walker walker = new Walker
            {
                Actor = actor,
                Destination = destination,
                Radius = FootprintRadius(actor),
                StartedAt = Time.realtimeSinceStartup
            };

            Walkers.Add(walker);
            _turnParallelMoves++;
            _starting = actor;
            try
            {
                walker.Execution = timing.Start(RunAndFlag(timing, result.Action.Execute(result), walker), null);
            }
            finally
            {
                _starting = null;
            }

            Log.Debug("AI walking: " + Name(actor) + " -> " + destination + " (" + Walkers.Count + " walking)");
            return walker;
        }

        private static IEnumerator<NextUpdate> RunAndFlag(Timing timing, IEnumerator<NextUpdate> execute, Walker walker)
        {
            yield return timing.Call(execute, null);
            walker.Done = true;
        }

        private static void CollectArrivals(TacticalFaction faction, List<TacticalActor> resume)
        {
            float now = Time.realtimeSinceStartup;
            for (int i = Walkers.Count - 1; i >= 0; i--)
            {
                Walker walker = Walkers[i];
                TacticalActor actor = walker.Actor;
                bool gone = actor == null || actor.IsDead;
                bool executing = !walker.Done && walker.Execution != null && !walker.Execution.Stopped;
                bool moving = !gone && (actor.TacticalNav.IsNavigating || actor.TacticalNav.IsExecutingFacing);
                bool stuck = now - walker.StartedAt > WalkerTimeoutSeconds;
                if (!gone && !stuck && (executing || moving))
                {
                    continue;
                }

                Unfreeze(walker);
                Walkers.RemoveAt(i);
                _turnWalkSeconds += now - walker.StartedAt;
                if (actor == _cameraOwner)
                {
                    _cameraOwner = null;
                }

                if (stuck)
                {
                    // Like the watchdog in the main loop: stopping the wrapper alone could leave the move ability
                    // marked as executing, and the next settle check would wait on this unit forever.
                    Log.Info("AI walker " + Name(actor) + " timed out; treating it as arrived");
                    if (!gone)
                    {
                        AIWatchdog.AbortAction(actor, walker.Execution, "move");
                        Benched.Add(actor);
                    }
                    else
                    {
                        walker.Execution?.Stop(null);
                    }
                }

                Log.Debug("AI arrived: " + Name(actor) + (gone ? " (dead)" : "") + " (" + Walkers.Count + " walking)");
                if (!gone && StillActing(actor))
                {
                    resume.Add(actor);
                }
                else if (!gone)
                {
                    SafeKillIfOffNav(faction, actor);
                }
            }
        }

        /// <summary>
        /// A walker that is really still on its way this frame. Arrivals are only collected between decisions, so
        /// <see cref="AnyWalking"/> stays true through a long evaluation after the walker has stopped: in a playtest
        /// (2026-11-27, StoryNJ2) a Triton arrived after 4.5 s, the next Triton's decision kept the stock 10 ms budget
        /// for the 26 s after that and hit the game's 30 s evaluation cap.
        /// </summary>
        internal static bool AnyStillWalking
        {
            get
            {
                foreach (Walker walker in Walkers)
                {
                    TacticalActor actor = walker.Actor;
                    if (actor == null || actor.IsDead)
                    {
                        continue;
                    }

                    bool executing = !walker.Done && walker.Execution != null && !walker.Execution.Stopped;
                    bool moving = actor.TacticalNav != null && (actor.TacticalNav.IsNavigating || actor.TacticalNav.IsExecutingFacing);
                    if (executing || moving)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>
        /// Per frame (TacticalView.Update): hold every other AI walker while overwatch resolves and until its shots have
        /// played (see <see cref="OverwatchHold"/>).
        /// </summary>
        internal static void Tick(TacticalView view)
        {
            if (Walkers.Count == 0)
            {
                return;
            }

            bool holding = OverwatchHold.Holding(view?.TacticalLevel, out TacticalActor overwatchTarget);
            foreach (Walker walker in Walkers)
            {
                bool hold = holding && walker.Actor != overwatchTarget;
                if (hold && !walker.Frozen)
                {
                    walker.Actor?.TimingScale?.AddScale(FreezeScale, walker);
                    walker.Frozen = true;
                }
                else if (!hold && walker.Frozen)
                {
                    Unfreeze(walker);
                }
            }
        }

        private static void Unfreeze(Walker walker)
        {
            if (walker.Frozen)
            {
                walker.Actor?.TimingScale?.RemoveScale(walker);
                walker.Frozen = false;
            }
        }

        internal static void Reset(string reason)
        {
            if (Walkers.Count > 0)
            {
                Log.Debug("AI walkers cleared: " + reason);
            }

            foreach (Walker walker in Walkers)
            {
                Unfreeze(walker);
            }

            Walkers.Clear();
            _cameraOwner = null;
            _starting = null;
            IgnoringWalkers = false;
            StaySteppedOut.TurnEnded();
        }

        private static float _turnWalkSeconds;
        private static int _turnParallelMoves;

        /// <summary>
        /// Vanilla waits out every move before the next decision, so each walk costs its full length. Here the loop
        /// only waits on walkers when it has nothing else to do, when an action other than a move must wait for
        /// them, and at the end of the turn. Saving = total walking time - time the loop spent waiting on walkers.
        /// It is an estimate: vanilla's settle after each move and the frame or two between steps aren't counted.
        /// </summary>
        private static void LogTimeSaved(TacticalFaction faction, float turnSeconds, float waitedOnWalkers)
        {
            if (_turnParallelMoves > 0)
            {
                float saved = Mathf.Max(0f, _turnWalkSeconds - waitedOnWalkers);
                float vanilla = turnSeconds + saved;
                Log.Info("AI turn " + faction.TacticalFactionDef.name + ": " + _turnParallelMoves + " moves started without waiting, "
                    + _turnWalkSeconds.ToString("0.0") + " s of walking, " + waitedOnWalkers.ToString("0.0") + " s spent waiting on walkers. "
                    + "Turn took " + turnSeconds.ToString("0.0") + " s; estimated " + saved.ToString("0.0") + " s saved ("
                    + (vanilla > 0f ? (100f * saved / vanilla).ToString("0") : "0") + "% of an estimated " + vanilla.ToString("0.0") + " s unmodded turn)");
            }

            // Profiler and redecide summaries come even for a turn with no simultaneous moves (one where every unit
            // panicked first used to leave no turn summary at all).
            AIRedecideProbe.LogTurn(faction.TacticalFactionDef.name);
            TFTVAIProfiler.LogTurn(faction.TacticalFactionDef.name, turnSeconds);
            TFTVVanillaFixes.Tactical.PhysicsCastCost.AITurnEnded(faction, turnSeconds);
            TFTVVanillaFixes.Tactical.MeshHitboxesTacticalVanillaFixes.LogTurnCost("AI turn " + faction.TacticalFactionDef.name + " " + faction.TurnNumber);
            TFTVVanillaFixes.Tactical.AimPreviewCost.LogTurn("AI turn " + faction.TacticalFactionDef.name + " " + faction.TurnNumber);
            TFTVVanillaFixes.Tactical.SlowFrameRecorder.LogTurn("AI turn " + faction.TacticalFactionDef.name + " " + faction.TurnNumber);
        }

        // ------------------------------------------------------------------ hooks used by patches

        /// <summary>
        /// The camera follows one AI walker at a time: the first chased one keeps it until it arrives, and later
        /// walkers' chases are dropped so the view doesn't jump between them.
        /// </summary>
        internal static bool ShouldDropChase(TacticalActorBase chased)
        {
            TacticalActor actor = chased as TacticalActor;
            bool walker = actor != null && (actor == _starting || IsWalker(actor));
            if (!walker)
            {
                return false;
            }

            if (_cameraOwner == null || !IsWalker(_cameraOwner))
            {
                _cameraOwner = actor;
                return false;
            }

            return _cameraOwner != actor;
        }

        /// <summary>
        /// AIFaction.FilterTargets prefix (the scored candidates of one action): for actions that move the unit, drop spots that a
        /// walking unit is heading for.
        /// </summary>
        internal static void FilterReservedTargets(AIAction action, IAIActor evaluated, IList<AIScoredTarget> targets)
        {
            if (Walkers.Count == 0 || targets == null || targets.Count == 0 || action == null || !MovesTheUnit(action))
            {
                return;
            }

            TacticalActor self = evaluated as TacticalActor;
            float selfRadius = self != null ? FootprintRadius(self) : 0.5f;
            int removed = 0;
            for (int i = targets.Count - 1; i >= 0; i--)
            {
                TacAITarget target = targets[i]?.Target as TacAITarget;
                if (target == null || !target.IsPosValid)
                {
                    continue;
                }

                foreach (Walker walker in Walkers)
                {
                    if (walker.Actor == self)
                    {
                        continue;
                    }

                    Vector3 a = target.Pos;
                    Vector3 b = walker.Destination;
                    if (Mathf.Abs(a.y - b.y) > 1.6f)
                    {
                        continue;
                    }

                    a.y = 0f;
                    b.y = 0f;
                    if (Vector3.Distance(a, b) < selfRadius + walker.Radius)
                    {
                        targets.RemoveAt(i);
                        removed++;
                        break;
                    }
                }
            }

            if (removed > 0)
            {
                Log.Debug("AI " + Name(self) + " " + action.ActionDef?.name + ": " + removed + " spots reserved by walkers");
            }
        }

        private static bool MovesTheUnit(AIAction action)
        {
            return action is AIActionMoveToPosition
                || action is AIActionMoveAndAttack
                || action is AIActionMoveAndExecuteAbility
                || action is AIActionMoveAndHeal
                || action is AIActionMoveAndMindControl
                || action is AIActionMoveAndEscape
                || action is AIActionOverwatch;
        }

        // ------------------------------------------------------------------ helpers

        private static void BecomeEnemyToEnvironmentIfNeeded(TacticalFaction faction, TacticalLevelController level)
        {
            if (!ShouldBecomeEnemyToEnvironment(faction))
            {
                return;
            }

            // Same values as vanilla AIUpdateCrt: participant 5, relation 1.
            TacticalFaction environment = level.GetTacticalFaction((TacMissionParticipant)5);
            TacticalFaction.SetMutualRelation(faction, environment, (FactionRelation)1);
            Debug.Log(faction.TacticalFactionDef.GetName() + " became enemy with " + environment?.TacticalFactionDef?.GetName());
        }

        private static void RaiseActivatedOnce(TacticalActor actor, AIScoredTarget result)
        {
            if (result.Action is AIActionEndCharacterTurn || ActivatedRaised.Contains(actor))
            {
                return;
            }

            ActivatedRaised.Add(actor);
            try
            {
                actor.TacActorEventusComponent.RaiseEvent(SharedData.GetSharedDataFromGame(false).SharedSoundEvents.ActorActivated, false, null);
            }
            catch (Exception e)
            {
                Log.Error("could not raise the activation sound", e);
            }
        }

        private static readonly HashSet<TacticalActor> ActivatedRaised = new HashSet<TacticalActor>();

        internal static void ClearTurnMemory()
        {
            ActivatedRaised.Clear();
        }

        private static void TryShowName(TacticalActor actor)
        {
            try
            {
                actor.TacticalActorView?.ShowNameNotification();
            }
            catch (Exception e)
            {
                Log.Error("could not show the name notification", e);
            }
        }

        private static bool SafeKillIfOffNav(TacticalFaction faction, TacticalActor actor)
        {
            try
            {
                return actor != null && KillActorIfOffNav(faction, actor);
            }
            catch (Exception e)
            {
                Log.Error("KillActorIfOffNav failed", e);
                return false;
            }
        }

        private static string ActionName(AIScoredTarget result)
        {
            return result?.Action?.ActionDef != null ? result.Action.ActionDef.name : "?";
        }

        private static string Name(TacticalActorBase actor)
        {
            return actor == null ? "(none)" : ConcurrentMoves.Name(actor);
        }

        private static float FootprintRadius(TacticalActorBase actor)
        {
            float radius = 0.5f;
            try
            {
                foreach (Collider collider in actor.GetComponentsInChildren<Collider>())
                {
                    if (collider == null || !collider.enabled || collider.isTrigger)
                    {
                        continue;
                    }

                    Vector3 extents = collider.bounds.extents;
                    radius = Mathf.Max(radius, Mathf.Max(extents.x, extents.z));
                }
            }
            catch
            {
            }

            return Mathf.Clamp(radius, 0.5f, 2.5f);
        }

        private static AccessTools.FieldRef<TacticalFaction, T> SafeFieldRef<T>(string name)
        {
            try
            {
                return AccessTools.FieldRefAccess<TacticalFaction, T>(name);
            }
            catch (Exception e)
            {
                Log.Error("TacticalFaction." + name + " not found; simultaneous AI moves are off", e);
                return null;
            }
        }

        private static T SafeDelegate<T>(string name) where T : Delegate
        {
            try
            {
                return AccessTools.MethodDelegate<T>(AccessTools.Method(typeof(TacticalFaction), name));
            }
            catch (Exception e)
            {
                Log.Error("TacticalFaction." + name + " not found; simultaneous AI moves are off", e);
                return null;
            }
        }
    }
}
