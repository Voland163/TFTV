using Base.UI;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.UI;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// Lets the player give move orders while other soldiers are still walking.
    ///
    /// Vanilla never runs two of the player's actions at once only because the view switches to
    /// UIStateWaiting after every order (TacticalViewState.ActivateAbility). Abilities queue per actor, so the
    /// engine itself runs several moves side by side. For a plain player move this mod activates the ability
    /// and stays in the character-selected state instead, then tracks the walker until it arrives.
    ///
    /// What still assumes one actor at a time, and how it is handled here:
    /// - Overwatch keeps a single OverwatchTarget and ignores triggers while one is set, so a second walker
    ///   could slip through a cone. Every other walker is frozen (TimingScale) while an overwatch resolves.
    /// - A walker's destination is not an obstacle yet, so two soldiers could be sent to the same tile.
    ///   Orders onto another walker's destination are refused.
    /// - Every order other than a plain move waits (inside vanilla UIStateWaiting) until all walkers arrive.
    ///   A walker ignores new orders, and the inventory, options menu and quick save wait for everyone.
    /// End Turn needs nothing: the faction turn loop already waits for executing abilities.
    /// </summary>
    internal static class ConcurrentMoves
    {
        private sealed class Walker
        {
            internal TacticalActor Actor;
            internal TacticalAbility Ability;
            internal Vector3 Destination;
            internal float Radius;
            internal bool Frozen;
            internal float StartedAt;
            internal bool SeenRunning;
        }

        private const float FreezeScale = 0.0001f;
        private const float NeverStartedSeconds = 3f;
        private const float WalkerTimeoutSeconds = 60f;

        private static readonly List<Walker> Walkers = new List<Walker>();
        private static readonly object FreezeSource = new object();

        private static readonly MethodInfo ActivateAbilityMethod =
            AccessTools.Method(typeof(TacticalViewState), "ActivateAbility");
        private static readonly MethodInfo SwitchToStateMethod =
            AccessTools.Method(typeof(TacticalViewState), "SwitchToState");
        private static readonly MethodInfo StopDrawingMethod =
            AccessTools.Method(typeof(SceneViewElement), "StopDrawing");
        private static readonly FieldInfo SceneViewElementAbilityField =
            AccessTools.Field(typeof(SceneViewElement), "Ability");
        private static readonly MethodInfo ContextGetter =
            AccessTools.PropertyGetter(typeof(TacticalViewState), "Context");
        private static readonly MethodInfo WaitingForAbilitiesMethod =
            AccessTools.Method(typeof(TacticalView), "IsWaitingForActiveAndQueuedAbilitiesAndMapUpdate");

        /// <summary>UIStateCharacterSelected is internal to the game assembly, so it is only known by name.</summary>
        internal static readonly Type CharacterSelectedType =
            AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateCharacterSelected");

        internal static bool IsCharacterSelected(TacticalViewState state) =>
            state != null && CharacterSelectedType != null && CharacterSelectedType.IsInstanceOfType(state);

        private static readonly MethodInfo CloseContextualMenuMethod =
            CharacterSelectedType != null ? AccessTools.Method(CharacterSelectedType, "CloseContextualMenu") : null;

        internal static TacticalView ViewOf(TacticalViewState state)
        {
            TacticalViewContext context = state != null ? ContextGetter?.Invoke(state, null) as TacticalViewContext : null;
            return context?.View;
        }

        /// <summary>True while a deferred order is being replayed through vanilla ActivateAbility.</summary>
        internal static bool ReplayingDeferredOrder;

        internal static bool AnyWalking => Walkers.Count > 0;

        internal static bool IsWalking(TacticalActorBase actor)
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

        private static TacticalActor _startingWalker;

        internal static bool AnyWalkingOrStarting => Walkers.Count > 0 || _startingWalker != null;

        /// <summary>A simultaneous walker, or the actor whose walk is being started right now.</summary>
        internal static bool IsWalkingOrStarting(TacticalActorBase actor)
        {
            return actor != null && (actor == _startingWalker || IsWalking(actor));
        }

        internal static bool IsWalkerElement(SceneViewElement element)
        {
            if (Walkers.Count == 0 || element == null || SceneViewElementAbilityField == null)
            {
                return false;
            }

            TacticalAbility ability = SceneViewElementAbilityField.GetValue(element) as TacticalAbility;
            return ability != null && IsWalking(ability.TacticalActor);
        }

        /// <summary>
        /// Prefix body for TacticalViewState.ActivateAbility. Returns false when the order was handled here.
        /// </summary>
        internal static bool OnActivateAbility(
            TacticalViewState state,
            TacticalAbility ability,
            TacticalAbilityTarget target,
            StateStackAction stackAction,
            Func<TacticalAbility, bool> onFinished)
        {
            if (ReplayingDeferredOrder || ability == null || state == null)
            {
                return true;
            }

            // A hurt reaction still playing: the attack waits, so it can't be timed for the reaction pose.
            if (TacticalTempoMain.Settings.LetHurtReactionsFinish && TacticalTempoMain.Settings.FreezeIdleWhileAiming
                && IdleFreeze.IsAttack(ability) && ability.TacticalActor?.TacticalFaction?.IsControlledByPlayer == true
                && HurtReactions.AnyReacting(out TacticalActor reacting))
            {
                Log.Debug("attack held: " + Name(reacting) + " is still playing its hurt reaction");
                return false;
            }

            TacticalActor actor = ability.TacticalActor;
            TacticalView view = ViewOf(state);
            if (view == null)
            {
                return true;
            }

            if (Walkers.Count > 0)
            {
                if (actor != null && IsWalking(actor))
                {
                    Log.Debug("refused " + ability.GetType().Name + " for " + Name(actor) + ": still walking");
                    return false;
                }

                if (ability is MoveAbility && target != null && IsReservedByAnotherWalker(actor, target.PositionToApply))
                {
                    Log.Debug("refused move for " + Name(actor) + ": destination taken by a walking soldier");
                    return false;
                }
            }

            bool plainPlayerMove = IsPlainPlayerMove(state, view, ability, target, onFinished);

            if (plainPlayerMove && Walkers.Count == 0 && ActionCam.TryStartMoveShot(view, actor, ability, target))
            {
                // The follow camera plays this move the vanilla way: the view waits for it.
                return true;
            }

            if (plainPlayerMove && TacticalTempoMain.Settings.SimultaneousMoves && !LevelBusy(view))
            {
                StartWalker(state, view, actor, ability, target);
                return false;
            }

            if (Walkers.Count > 0)
            {
                DeferUntilWalkersArrive(state, ability, target, stackAction, onFinished);
                return false;
            }

            return true;
        }

        private static bool IsPlainPlayerMove(
            TacticalViewState state,
            TacticalView view,
            TacticalAbility ability,
            TacticalAbilityTarget target,
            Func<TacticalAbility, bool> onFinished)
        {
            if (!(ability is MoveAbility) || !IsCharacterSelected(state))
            {
                return false;
            }

            if (onFinished != null || target == null || target.FollowupAbility != null)
            {
                return false;
            }

            TacticalActor actor = ability.TacticalActor;
            TacticalFaction faction = actor?.TacticalFaction;
            return faction != null
                && faction == view.ViewerFaction
                && faction.IsControlledByPlayer
                && faction.IsPlayingTurn;
        }

        /// <summary>Situations where vanilla's waiting state is the safe choice for this order.</summary>
        private static bool LevelBusy(TacticalView view)
        {
            TacticalLevelController level = view.TacticalLevel;
            if (level == null)
            {
                return true;
            }

            return OverwatchHold.Holding(level, out _)
                || level.AnyGlobalEffectExecuting
                || level.IsGameOver
                || !level.TurnIsPlaying
                || (view.Map != null && view.Map.IsMapUpdateInProgress);
        }

        private static void StartWalker(TacticalViewState state, TacticalView view, TacticalActor actor, TacticalAbility ability, TacticalAbilityTarget target)
        {
            // A move is ordered in two clicks: the first opens the MOVE menu over the tile, the second (or a click
            // on the menu) confirms. Vanilla closes the menu by leaving the state; a simultaneous move stays in it.
            CloseMoveMenu(state);

            // The camera director may pick its move-chase camera inside Activate, before the walker is listed.
            _startingWalker = actor;
            try
            {
                ability.Activate(target);
            }
            finally
            {
                _startingWalker = null;
            }

            view.UpdateSquadMembersActionAndWillPoints();

            // MoveAbility.Activate goes through PlayAction; if the action only starts a frame later, the walker
            // is still tracked and Tick treats "never started within NeverStartedSeconds" as arrived.
            Walker walker = new Walker
            {
                Actor = actor,
                Ability = ability,
                Destination = target.PositionToApply,
                Radius = FootprintRadius(actor),
                StartedAt = Time.realtimeSinceStartup,
                SeenRunning = ability.IsExecuting || ability.IsEnqueued
            };
            Walkers.Add(walker);

            if (actor == view.SelectedActor)
            {
                StopDrawingMoveArea(ability);
            }

            ClearMoveHints(view);

            Log.Debug("walking: " + Name(actor) + " -> " + walker.Destination + " (" + Walkers.Count + " walking)");
        }

        /// <summary>
        /// A vanilla move order leaves UIStateCharacterSelected for UIStateWaiting, and ExitState hides the ability
        /// confirmation banner (the hovered ability's name and AP cost) and resets the action bar's AP prediction.
        /// A simultaneous move stays in the state, so they are cleared here; while the selected soldier is still
        /// walking, Tick keeps the banner down (the hover logic would bring the move banner back).
        /// </summary>
        private static void ClearMoveHints(TacticalView view)
        {
            try
            {
                TacticalModulesData modules = view?.TacticalModules;
                if (modules == null)
                {
                    return;
                }

                if (modules.AbilityConfirmationButtonModule != null && modules.AbilityConfirmationButtonModule.gameObject.activeSelf)
                {
                    modules.AbilityConfirmationButtonModule.HideModule();
                }

                modules.ActionBarModule?.ResetPrediction();
            }
            catch (Exception e)
            {
                Log.Error("could not clear the move hints", e);
            }
        }

        private static void CloseMoveMenu(TacticalViewState state)
        {
            try
            {
                if (IsCharacterSelected(state) && CloseContextualMenuMethod != null)
                {
                    CloseContextualMenuMethod.Invoke(state, new object[] { false });
                }
            }
            catch (Exception e)
            {
                Log.Error("could not close the move menu", e);
            }
        }

        /// <summary>
        /// Nothing left for vanilla's waiting state to wait for: no ability running or queued, no map update, the
        /// camera director idle. Then the selection can be rebuilt in place, without the HUD going away for a frame.
        /// </summary>
        private static bool CanRefreshInPlace(TacticalView view)
        {
            try
            {
                if (LevelBusy(view) || WaitingForAbilitiesMethod == null)
                {
                    return false;
                }

                if (view.CameraDirector != null && view.CameraDirector.Busy)
                {
                    return false;
                }

                return !(bool)WaitingForAbilitiesMethod.Invoke(view, null);
            }
            catch (Exception e)
            {
                Log.Error("could not check whether the view is busy", e);
                return false;
            }
        }

        private static void StopDrawingMoveArea(TacticalAbility ability)
        {
            try
            {
                SceneViewElement element = ability.SceneViewElement;
                if (element != null && StopDrawingMethod != null)
                {
                    StopDrawingMethod.Invoke(element, null);
                }
            }
            catch (Exception e)
            {
                Log.Error("could not clear the move area", e);
            }
        }

        private static void DeferUntilWalkersArrive(
            TacticalViewState state,
            TacticalAbility ability,
            TacticalAbilityTarget target,
            StateStackAction stackAction,
            Func<TacticalAbility, bool> onFinished)
        {
            Log.Debug("deferred " + ability.GetType().Name + " for " + Name(ability.TacticalActor) + " until " + Walkers.Count + " walker(s) arrive");

            // UIStateWaiting waits for every actor's executing abilities, the camera and map updates, then calls
            // the handler. Returning true from it keeps vanilla from switching to UIStateInitial.
            UIStateWaiting waiting = new UIStateWaiting(() => ReplayOrder(state, ability, target, stackAction, onFinished));
            SwitchToStateMethod.Invoke(state, new object[] { waiting, stackAction });
        }

        private static bool ReplayOrder(
            TacticalViewState state,
            TacticalAbility ability,
            TacticalAbilityTarget target,
            StateStackAction stackAction,
            Func<TacticalAbility, bool> onFinished)
        {
            ReplayingDeferredOrder = true;
            try
            {
                TacticalActor actor = ability.TacticalActor;
                if (actor != null && actor.IsDead)
                {
                    Log.Debug("dropped deferred " + ability.GetType().Name + ": no longer possible");
                    return false;
                }

                ActivateAbilityMethod.Invoke(state, new object[] { ability, target, stackAction, onFinished });
                return true;
            }
            catch (Exception e)
            {
                Log.Error("deferred order failed", e);
                return false;
            }
            finally
            {
                ReplayingDeferredOrder = false;
            }
        }

        private static bool IsReservedByAnotherWalker(TacticalActor actor, Vector3 position)
        {
            float radius = FootprintRadius(actor);
            for (int i = 0; i < Walkers.Count; i++)
            {
                Walker walker = Walkers[i];
                if (walker.Actor == actor)
                {
                    continue;
                }

                Vector3 delta = position - walker.Destination;
                if (Mathf.Abs(delta.y) > 1.6f)
                {
                    continue;
                }

                delta.y = 0f;
                if (delta.magnitude < radius + walker.Radius)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Half the unit's horizontal size, at least half a tile. Big vehicles reserve more.</summary>
        private static float FootprintRadius(TacticalActor actor)
        {
            const float min = 0.5f;
            if (actor == null)
            {
                return min;
            }

            try
            {
                bool any = false;
                Bounds bounds = default;
                foreach (Collider collider in actor.GetComponentsInChildren<Collider>())
                {
                    if (collider == null || collider.isTrigger)
                    {
                        continue;
                    }

                    if (any)
                    {
                        bounds.Encapsulate(collider.bounds);
                    }
                    else
                    {
                        bounds = collider.bounds;
                        any = true;
                    }
                }

                return any ? Mathf.Clamp(Mathf.Max(bounds.extents.x, bounds.extents.z), min, 2.5f) : min;
            }
            catch
            {
                return min;
            }
        }

        /// <summary>Called every frame from TacticalView.Update.</summary>
        internal static void Tick(TacticalView view)
        {
            if (Walkers.Count == 0 || view == null)
            {
                return;
            }

            TacticalLevelController level = view.TacticalLevel;
            bool holding = OverwatchHold.Holding(level, out TacticalActor overwatchTarget);
            float now = Time.realtimeSinceStartup;

            if (IsWalking(view.SelectedActor))
            {
                ClearMoveHints(view);
            }

            for (int i = Walkers.Count - 1; i >= 0; i--)
            {
                Walker walker = Walkers[i];
                bool gone = walker.Actor == null || walker.Ability == null || walker.Actor.IsDead;
                bool running = !gone && (walker.Ability.IsExecuting || walker.Ability.IsEnqueued);
                if (running)
                {
                    walker.SeenRunning = true;
                }

                bool arrived = !gone && !running && (walker.SeenRunning || now - walker.StartedAt > NeverStartedSeconds);
                bool stuck = !gone && !arrived && now - walker.StartedAt > WalkerTimeoutSeconds;

                if (gone || arrived || stuck)
                {
                    SetFrozen(walker, false);
                    Walkers.RemoveAt(i);
                    if (stuck)
                    {
                        Log.Info("stopped tracking " + Name(walker.Actor) + " after " + WalkerTimeoutSeconds + " s");
                    }
                    else
                    {
                        Log.Debug((gone ? "lost walker " : "arrived: ") + Name(walker.Actor) + " (" + Walkers.Count + " still walking)");
                    }

                    OnWalkerFinished(view, walker);
                    continue;
                }

                // Overwatch resolves one target at a time; everyone else holds still until its shots have played.
                SetFrozen(walker, holding && overwatchTarget != walker.Actor);
            }
        }

        private static void SetFrozen(Walker walker, bool frozen)
        {
            if (walker.Frozen == frozen || walker.Actor == null)
            {
                return;
            }

            try
            {
                if (frozen)
                {
                    walker.Actor.TimingScale?.AddScale(FreezeScale, FreezeSource);
                }
                else
                {
                    walker.Actor.TimingScale?.RemoveScale(FreezeSource);
                }

                walker.Frozen = frozen;
                Log.Debug((frozen ? "holding " : "releasing ") + Name(walker.Actor) + " during overwatch");
            }
            catch (Exception e)
            {
                Log.Error("could not change walker timing", e);
            }
        }

        private static void OnWalkerFinished(TacticalView view, Walker walker)
        {
            try
            {
                // The game empties its situation cache (move areas among it) when an ability starts, not when one
                // ends. Anything that re-selected the walker mid-walk could cache its move area then: a hint popup
                // closed during a climb that an enemy sighting cut short left the berserker on the roof with no move
                // area until another soldier moved (tester, Overrun, 2026-12-18). The area is worked out afresh.
                if (walker.Actor != null && !walker.Actor.IsDead)
                {
                    view.TacticalLevel?.SituationCache?.Invalidate();
                }

                view.UpdateSquadMembersActionAndWillPoints();

                TacticalViewState current = view.CurrentState;
                if (current == null)
                {
                    return;
                }

                TacticalLevelController level = view.TacticalLevel;
                if (level != null && level.IsGameOver)
                {
                    // UIStateWaiting is where vanilla notices the mission is over.
                    if (!(current is UIStateWaiting))
                    {
                        SwitchToStateMethod.Invoke(current, new object[] { new UIStateWaiting(null), StateStackAction.ClearStackAndPush });
                    }

                    return;
                }

                if (!IsCharacterSelected(current) || walker.Actor != view.SelectedActor)
                {
                    return;
                }

                if (Walkers.Count == 0 && !CanRefreshInPlace(view))
                {
                    // Something is still running (a reaction shot, a map update): the vanilla way, wait for it, then
                    // UIStateInitial re-selects. Waiting hides the HUD, so it is only used when needed.
                    Log.Debug("view waits after " + Name(walker.Actor) + "'s move: something is still running");
                    SwitchToStateMethod.Invoke(current, new object[] { new UIStateWaiting(null), StateStackAction.ClearStackAndPush });
                }
                else
                {
                    // Nothing to wait for, or others are still walking: rebuild the selection in place (no camera
                    // chase, the HUD stays up).
                    view.ResetCharacterSelectedState();
                }
            }
            catch (Exception e)
            {
                Log.Error("could not refresh the view after a move", e);
            }
        }

        internal static void Reset(string reason)
        {
            if (Walkers.Count == 0)
            {
                return;
            }

            foreach (Walker walker in Walkers)
            {
                SetFrozen(walker, false);
            }

            Log.Debug("cleared " + Walkers.Count + " walker(s): " + reason);
            Walkers.Clear();
        }

        internal static string Name(TacticalActorBase actor)
        {
            if (actor == null)
            {
                return "<none>";
            }

            try
            {
                return actor.DisplayName ?? actor.name;
            }
            catch
            {
                return actor.name;
            }
        }
    }
}
