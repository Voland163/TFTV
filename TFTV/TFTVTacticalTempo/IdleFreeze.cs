using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// Freezes idle animations while the player aims an attack, so a shot can't be timed for an enemy's idle sway.
    ///
    /// Idles are plain Animator states: IdleAbility.RefreshIdle sets the idle parameters and starts the loop at a
    /// random time (Animator.Update(random x clip length)). Hit detection runs against the live, animated
    /// colliders. While an attack targeting state is on top of the view (UIStateShoot and its free-aim subclasses,
    /// or UIStateAbilitySelected with a shot, melee bash, damage effect or psychic scream), every unit except the
    /// one aiming has each Animator layer snapped to the start of its current state and its Animator stopped
    /// (speed 0). Confirming the attack keeps them frozen while it plays out (the view waits in UIStateWaiting and the
    /// attacker runs a non-idle ability); a unit that is hit, dies or starts an action of its own (return fire) is let
    /// go at once. When the attack is over, or the targeting is cancelled, the saved speed is restored (updated if the
    /// game re-synced it meanwhile), so the idles carry on from that same first frame: the pose when the shot lands no
    /// longer depends on when the player clicked, and nobody starts moving as the shooting begins.
    ///
    /// Units that are moving (simultaneous walkers included) are left alone.
    /// </summary>
    internal static class IdleFreeze
    {
        private sealed class Frozen
        {
            internal TacticalActor Actor;
            internal Animator Animator;
            internal float SavedSpeed;
            internal List<Behaviour> PausedAimDrivers;
        }

        /// <summary>Unit kinds whose aim drivers were reported this mission (diagnostic).</summary>
        private static readonly HashSet<string> ReportedAimDrivers = new HashSet<string>();

        /// <summary>
        /// The game's aim drivers keep a frozen unit's upper body turning (playtest 2026-12-18: a Hoplite's torso kept
        /// rotating during free aim, and frozen units' hit boxes kept being rebuilt). AimIKCharacterAiming sets the AimIK
        /// axis from the aim bone's current rotation every LateUpdate, after the IK may have turned that bone, so with the
        /// animation held still the correction feeds on itself. SetAimIKWeight sets the IK weight every Update. Both only
        /// write IK settings, so switching them off holds the last settings without a jump in the pose; they are switched
        /// back on at release.
        /// </summary>
        private static List<Behaviour> PauseAimDrivers(TacticalActor actor)
        {
            List<Behaviour> paused = null;
            List<string> found = null;

            foreach (Behaviour driver in actor.GetComponentsInChildren<Base.Utils.AimIKCharacterAiming>(false))
            {
                Pause(driver, ref paused, ref found);
            }

            foreach (Behaviour driver in actor.GetComponentsInChildren<UnityTools.SetAimIKWeight>(false))
            {
                Pause(driver, ref paused, ref found);
            }

            string kind = actor.TacticalActorDef != null ? actor.TacticalActorDef.name : actor.name;
            if (ReportedAimDrivers.Add(kind))
            {
                List<string> ik = new List<string>();
                foreach (RootMotion.FinalIK.IK component in actor.GetComponentsInChildren<RootMotion.FinalIK.IK>(false))
                {
                    RootMotion.FinalIK.IKSolver solver = component.GetIKSolver();
                    ik.Add(component.GetType().Name + (component.enabled ? "" : " (off)") + (solver != null ? " weight " + solver.IKPositionWeight.ToString("0.##") : ""));
                }

                Log.Info("idle freeze aim drivers on " + kind + ": " + (found != null ? "paused " + string.Join(", ", found) : "none to pause")
                    + "; IK: " + (ik.Count > 0 ? string.Join(", ", ik) : "none"));
            }

            return paused;
        }

        private static void Pause(Behaviour driver, ref List<Behaviour> paused, ref List<string> found)
        {
            if (driver == null || !driver.enabled)
            {
                return;
            }

            driver.enabled = false;
            (paused ?? (paused = new List<Behaviour>())).Add(driver);
            (found ?? (found = new List<string>())).Add(driver.GetType().Name + " on " + driver.name);
        }

        private static readonly Dictionary<TacticalActor, Frozen> FrozenActors = new Dictionary<TacticalActor, Frozen>();

        private static readonly Type ShootStateType = AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateShoot");
        private static readonly Type AbilitySelectedStateType = AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateAbilitySelected");
        private static readonly FieldInfo SelectedAbilityField =
            AbilitySelectedStateType != null ? AccessTools.Field(AbilitySelectedStateType, "_selectedAbility") : null;

        internal static bool Active => FrozenActors.Count > 0;

        /// <summary>Whether the unit's idle is held still right now (its pose won't change until released).</summary>
        internal static bool IsFrozen(TacticalActor actor) => actor != null && FrozenActors.ContainsKey(actor);

        /// <summary>After the attack is confirmed: how long the view may take to start it, and the longest hold.</summary>
        private const float AttackStartGraceSeconds = 0.5f;
        private const float MaxAttackHoldSeconds = 20f;

        private static readonly Type WaitingStateType = AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateWaiting");

        private static bool _freezing;

        /// <summary>Units already reported as not frozen during this aiming (diagnostic, see <see cref="ReportSkip"/>).</summary>
        private static readonly HashSet<TacticalActor> ReportedSkips = new HashSet<TacticalActor>();

        /// <summary>The unit that was aiming; while its attack plays out the others stay frozen.</summary>
        private static TacticalActor _attacker;
        private static bool _holdingAttack;
        private static bool _attackSeen;
        private static float _attackConfirmedAt;

        /// <summary>Per frame (TacticalView.Update).</summary>
        internal static void Tick(TacticalView view)
        {
            TacticalViewState state = view != null ? CurrentState(view) : null;
            bool targeting = TacticalTempoMain.Settings.FreezeIdleWhileAiming && view != null && IsAttackTargeting(state);

            if (targeting)
            {
                _attacker = view.SelectedActor;
                _holdingAttack = false;
            }
            else if (FrozenActors.Count > 0 && !HoldThroughAttack(state))
            {
                Release(_holdingAttack ? "attack over" : "left attack targeting");
                return;
            }
            else if (FrozenActors.Count == 0)
            {
                if (_freezing)
                {
                    Release("left attack targeting");
                }

                return;
            }

            // Hold the frozen ones: something may have re-synced an animator's speed (a timing scale change), and a
            // unit that started moving, died, was hit or started an action (return fire) must be let go.
            List<TacticalActor> release = null;
            foreach (Frozen frozen in FrozenActors.Values)
            {
                if (frozen.Actor == null || frozen.Animator == null || frozen.Actor.IsDead || IsMoving(frozen.Actor)
                    || (_holdingAttack && (HurtReactions.IsReacting(frozen.Actor) || IsActing(frozen.Actor))))
                {
                    (release ?? (release = new List<TacticalActor>())).Add(frozen.Actor);
                    continue;
                }

                if (frozen.Animator.speed != 0f)
                {
                    frozen.SavedSpeed = frozen.Animator.speed;
                    frozen.Animator.speed = 0f;
                }
            }

            if (release != null)
            {
                foreach (TacticalActor actor in release)
                {
                    LetGo(actor);
                }
            }

            if (!targeting)
            {
                return;
            }

            // Freeze whoever is idling and not yet frozen. Units still playing a hit reaction (the follow-up shot
            // state comes back right after a shot) or turning are picked up once they settle into their idle.
            int added = FreezeIdlers(view);
            if (!_freezing || added > 0)
            {
                Log.Debug("idles frozen for aiming: " + added + " more units, " + FrozenActors.Count + " held");
            }

            _freezing = true;
        }

        /// <summary>
        /// The idles stay frozen while the confirmed attack plays out, so nobody starts moving the moment the shooting
        /// begins (playtest 2026-11-25: Tritons coming to life as the Armadillo opened fire). The view goes to
        /// UIStateWaiting while the attack runs; cancelling the targeting goes anywhere else and lets go at once.
        /// </summary>
        private static bool HoldThroughAttack(TacticalViewState state)
        {
            if (_attacker == null || WaitingStateType == null || state == null || !WaitingStateType.IsInstanceOfType(state))
            {
                return false;
            }

            float now = Time.realtimeSinceStartup;
            if (!_holdingAttack)
            {
                _holdingAttack = true;
                _attackSeen = false;
                _attackConfirmedAt = now;
                Log.Debug("idles held through " + ConcurrentMoves.Name(_attacker) + "'s attack: " + FrozenActors.Count + " units");
            }

            if (now - _attackConfirmedAt > MaxAttackHoldSeconds)
            {
                return false;
            }

            if (IsActing(_attacker))
            {
                _attackSeen = true;
                return true;
            }

            // Not started yet (the first frame or two), or over.
            return !_attackSeen && now - _attackConfirmedAt < AttackStartGraceSeconds;
        }

        /// <summary>Running an ability other than its idle: an attack, return fire, a reaction.</summary>
        private static bool IsActing(TacticalActor actor)
        {
            List<TacticalAbility> executing = actor?.ExecutingAbilities;
            if (executing == null)
            {
                return false;
            }

            foreach (TacticalAbility ability in executing)
            {
                if (ability != null && !(ability is IdleAbility))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>A hit lands on a frozen unit: let it go now so its hurt reaction plays.</summary>
        internal static void OnHurt(TacticalActor actor)
        {
            if (actor != null && FrozenActors.ContainsKey(actor))
            {
                LetGo(actor);
            }
        }

        private static void LetGo(TacticalActor actor)
        {
            if (actor != null && FrozenActors.TryGetValue(actor, out Frozen frozen))
            {
                Unfreeze(frozen);
            }

            FrozenActors.Remove(actor);
        }

        /// <summary>TacticalView.CurrentState throws while the level is still loading (no state stack yet).</summary>
        private static TacticalViewState CurrentState(TacticalView view)
        {
            try
            {
                return view.CurrentState;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsAttackTargeting(TacticalViewState state)
        {
            if (state == null)
            {
                return false;
            }

            if (ShootStateType != null && ShootStateType.IsInstanceOfType(state))
            {
                return true;
            }

            if (AbilitySelectedStateType != null && AbilitySelectedStateType.IsInstanceOfType(state) && SelectedAbilityField != null)
            {
                return IsAttack(SelectedAbilityField.GetValue(state) as TacticalAbility);
            }

            return false;
        }

        internal static bool IsAttack(TacticalAbility ability)
        {
            return ability is ShootAbility
                || ability is BashAbility
                || ability is ApplyDamageEffectAbility
                || ability is PsychicScreamAbility;
        }

        /// <summary>Let hurt reactions play out first: the unit is frozen once it is back in its idle.</summary>
        private static bool WaitForReaction(TacticalActor actor)
        {
            return TacticalTempoMain.Settings.LetHurtReactionsFinish && HurtReactions.IsReacting(actor);
        }

        private static int FreezeIdlers(TacticalView view)
        {
            TacticalMap map = view.TacticalLevel?.Map;
            if (map == null)
            {
                return 0;
            }

            TacticalActor aiming = view.SelectedActor;
            int count = 0;
            foreach (TacticalActor actor in map.GetActors<TacticalActor>(null))
            {
                if (actor == null || actor == aiming || FrozenActors.ContainsKey(actor) || actor.IsDead || IsMoving(actor))
                {
                    continue;
                }

                if (WaitForReaction(actor))
                {
                    ReportSkip(actor, "playing a hurt reaction");
                    continue;
                }

                try
                {
                    Animator animator = actor.Animator;
                    // Speed 0 already means the game paused this unit (a status, a cutscene): leave it as it is.
                    if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null || animator.speed == 0f)
                    {
                        ReportSkip(actor, animator == null ? "no animator" : !animator.isActiveAndEnabled ? "animator off"
                            : animator.runtimeAnimatorController == null ? "no animator controller" : "animator already paused (speed 0)");
                        continue;
                    }

                    string notIdling = IdleProblem(actor, animator);
                    if (notIdling != null)
                    {
                        ReportSkip(actor, notIdling);
                        continue;
                    }

                    SnapToStateStart(animator);
                    FrozenActors[actor] = new Frozen { Actor = actor, Animator = animator, SavedSpeed = animator.speed, PausedAimDrivers = PauseAimDrivers(actor) };
                    animator.speed = 0f;
                    count++;
                }
                catch (Exception e)
                {
                    Log.Error("could not freeze " + ConcurrentMoves.Name(actor), e);
                }
            }

            return count;
        }

        /// <summary>
        /// Settled in an idle: the idle ability's action is the one playing (it loops for as long as the unit idles;
        /// any other action replaces it), and every weighted Animator layer sits in a looping state, not in a
        /// transition. Hit reactions, deaths and turns are one-shot states, so a unit playing one is skipped.
        /// </summary>
        private static bool IsIdling(TacticalActor actor, Animator animator)
        {
            return IdleProblem(actor, animator) == null;
        }

        /// <summary>Why the unit is not settled in an idle, or null if it is.</summary>
        private static string IdleProblem(TacticalActor actor, Animator animator)
        {
            // Hovering Myrmidons idle with their idle ability not running (playtest 2026-12-01: never frozen). A unit
            // running no other ability counts as idling too, as long as its animation layers loop (checked below).
            IdleAbility idle = actor.IdleAbility;
            if (idle != null && !idle.IsExecuting && IsActing(actor))
            {
                return "it is running another ability";
            }

            for (int layer = 0; layer < animator.layerCount; layer++)
            {
                if (layer > 0 && animator.GetLayerWeight(layer) <= 0f)
                {
                    continue;
                }

                if (animator.IsInTransition(layer))
                {
                    return "layer " + layer + " (" + animator.GetLayerName(layer) + ") is in a transition";
                }

                AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(layer);
                if (!state.loop)
                {
                    return "layer " + layer + " (" + animator.GetLayerName(layer) + ", weight " + animator.GetLayerWeight(layer).ToString("0.##")
                        + ") plays a non-looping state " + state.fullPathHash + " at " + state.normalizedTime.ToString("0.##");
                }
            }

            return null;
        }

        /// <summary>
        /// Diagnostic, once per unit per aiming: why an idling-looking unit was not frozen (playtest 2026-12-01: a Scylla
        /// kept moving while a sniper aimed at it).
        /// </summary>
        private static void ReportSkip(TacticalActor actor, string why)
        {
            if (ReportedSkips.Add(actor))
            {
                Log.Info("idle freeze skipped " + ConcurrentMoves.Name(actor) + ": " + why);
            }
        }

        /// <summary>Every layer back to the first frame of the state it is in (or heading into).</summary>
        private static void SnapToStateStart(Animator animator)
        {
            for (int layer = 0; layer < animator.layerCount; layer++)
            {
                AnimatorStateInfo state = animator.IsInTransition(layer)
                    ? animator.GetNextAnimatorStateInfo(layer)
                    : animator.GetCurrentAnimatorStateInfo(layer);
                animator.Play(state.fullPathHash, layer, 0f);
            }

            animator.Update(0f);
        }

        private static bool IsMoving(TacticalActor actor)
        {
            try
            {
                return ConcurrentMoves.IsWalking(actor)
                    || AIMoves.IsWalker(actor)
                    || actor.TacticalNav.IsNavigating;
            }
            catch
            {
                return true;
            }
        }

        internal static void Release(string reason)
        {
            ReportedSkips.Clear();
            _freezing = false;
            _holdingAttack = false;
            _attacker = null;
            if (FrozenActors.Count == 0)
            {
                return;
            }

            foreach (Frozen frozen in FrozenActors.Values)
            {
                Unfreeze(frozen);
            }

            Log.Debug("idles released (" + reason + "): " + FrozenActors.Count + " units");
            FrozenActors.Clear();
        }

        private static void Unfreeze(Frozen frozen)
        {
            if (frozen.PausedAimDrivers != null)
            {
                foreach (Behaviour driver in frozen.PausedAimDrivers)
                {
                    if (driver != null)
                    {
                        driver.enabled = true;
                    }
                }

                frozen.PausedAimDrivers = null;
            }

            if (frozen.Animator == null)
            {
                return;
            }

            // Only touch it if it is still held by this freeze.
            if (frozen.Animator.speed == 0f)
            {
                frozen.Animator.speed = frozen.SavedSpeed;
            }
        }
    }
}
