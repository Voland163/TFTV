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
    /// (speed 0). Leaving the state restores the saved speed (updated if the game re-synced it meanwhile), so the idles carry on
    /// from that same first frame: the pose when the shot lands no longer depends on when the player clicked.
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
        }

        private static readonly Dictionary<TacticalActor, Frozen> FrozenActors = new Dictionary<TacticalActor, Frozen>();

        private static readonly Type ShootStateType = AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateShoot");
        private static readonly Type AbilitySelectedStateType = AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateAbilitySelected");
        private static readonly FieldInfo SelectedAbilityField =
            AbilitySelectedStateType != null ? AccessTools.Field(AbilitySelectedStateType, "_selectedAbility") : null;

        internal static bool Active => FrozenActors.Count > 0;

        private static bool _freezing;

        /// <summary>Per frame (TacticalView.Update).</summary>
        internal static void Tick(TacticalView view)
        {
            bool want = TacticalTempoMain.Settings.FreezeIdleWhileAiming && view != null && IsAttackTargeting(CurrentState(view));
            if (!want)
            {
                if (_freezing || FrozenActors.Count > 0)
                {
                    Release("left attack targeting");
                }

                return;
            }

            // Hold the frozen ones: something may have re-synced an animator's speed (a timing scale change), and a
            // unit that started moving or died must be let go.
            List<TacticalActor> release = null;
            foreach (Frozen frozen in FrozenActors.Values)
            {
                if (frozen.Actor == null || frozen.Animator == null || frozen.Actor.IsDead || IsMoving(frozen.Actor))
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
                    if (actor != null && FrozenActors.TryGetValue(actor, out Frozen frozen))
                    {
                        Unfreeze(frozen);
                    }

                    FrozenActors.Remove(actor);
                }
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
                if (actor == null || actor == aiming || FrozenActors.ContainsKey(actor) || actor.IsDead || IsMoving(actor) || WaitForReaction(actor))
                {
                    continue;
                }

                try
                {
                    Animator animator = actor.Animator;
                    // Speed 0 already means the game paused this unit (a status, a cutscene): leave it as it is.
                    if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null
                        || animator.speed == 0f || !IsIdling(actor, animator))
                    {
                        continue;
                    }

                    SnapToStateStart(animator);
                    FrozenActors[actor] = new Frozen { Actor = actor, Animator = animator, SavedSpeed = animator.speed };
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
            IdleAbility idle = actor.IdleAbility;
            if (idle != null && !idle.IsExecuting)
            {
                return false;
            }

            for (int layer = 0; layer < animator.layerCount; layer++)
            {
                if (layer > 0 && animator.GetLayerWeight(layer) <= 0f)
                {
                    continue;
                }

                if (animator.IsInTransition(layer) || !animator.GetCurrentAnimatorStateInfo(layer).loop)
                {
                    return false;
                }
            }

            return true;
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
            _freezing = false;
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
