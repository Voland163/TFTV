using Base.Core;
using Base.Entities;
using HarmonyLib;
using PhoenixPoint.Tactical.Animations;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// A bionic (Juggernaut) shield still out after it was lowered: Orion walked and Zyron stood on Overwatch with it half
    /// raised across the torso (playtest 2026-12-24).
    ///
    /// The shield isn't an item that is taken off, it is part of the body's animation: the clip HL_RemoveShield folds it,
    /// and the clip's last event (ResetAnimator.RefreshAnimatorDefaults) sets the weapon's clips again, which makes the pose
    /// of that moment the one the animator falls back on for whatever the other clips don't move. Unity doesn't move the
    /// bones of a unit that isn't drawn, so when an enemy lowered its shield out of sight the shield stayed up, and up became
    /// its resting place. The AI taking its gun with the shield still raised does the same.
    ///
    /// So the unit is animated even if it isn't drawn until the clip is through; out of the player's sight the shield is
    /// folded at once; an AI unit in sight waits for the clip before it does anything else; and if anything cuts the clip
    /// short (the next action, a new idle pose) the shield is put in its folded pose there and then.
    /// </summary>
    internal static class BionicShieldRetract
    {
        private const string ShieldDefName = "NJ_Jugg_BIO_Shield_EquipmentDef";
        private const string FoldState = "Base Layer.Shield Idle.UndeployShield";
        private const float AlmostOver = 0.99f;
        private const float LongestFold = 4f;

        private static readonly int FoldHash = Animator.StringToHash(FoldState);

        private sealed class Folding
        {
            internal AnimatorCullingMode Culling;
            internal float Since;
            internal bool Seen;
            internal bool OutOfSight;
        }

        private static readonly Dictionary<TacticalActor, Folding> Pending = new Dictionary<TacticalActor, Folding>();
        private static int _logs;

        private static void Log(TacticalActor actor, string what)
        {
            if (_logs < 40)
            {
                _logs++;
                TFTVLogger.Always($"[Bionic shield] {actor.DisplayName}: {what}");
            }
        }

        private static void Drop(TacticalActor actor)
        {
            if (Pending.TryGetValue(actor, out Folding folding))
            {
                Pending.Remove(actor);

                if (actor != null && actor.Animator != null)
                {
                    actor.Animator.cullingMode = folding.Culling;
                }
            }
        }

        private static bool IsSeen(TacticalActor actor)
        {
            try
            {
                return actor.TacticalLevel.Factions.Any(f => f != null && f.IsControlledByPlayer
                    && (f == actor.TacticalFaction || (f.Vision != null && f.Vision.IsRevealed(actor))));
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return false;
            }
        }

        /// <summary>Puts the shield in the pose the clip ends in, makes that its resting pose, and goes back to what the unit was doing.</summary>
        private static void Fold(TacticalActor actor, string why)
        {
            Animator animator = actor.Animator;

            if (!actor.IsAlive || animator == null || !animator.HasState(0, FoldHash))
            {
                Drop(actor);
                return;
            }

            AnimatorStateInfo state = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
            bool inShieldState = state.fullPathHash == FoldHash
                || state.IsName("Base Layer.Shield Idle.IdleShield") || state.IsName("Base Layer.Shield Idle.DeployShield");

            Transform[] bones = animator.GetComponentsInChildren<Transform>(true);
            Quaternion[] before = bones.Select(b => b.localRotation).ToArray();

            animator.Play(FoldHash, 0, AlmostOver);
            animator.Update(0f);

            int moved = 0;

            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] != null && Quaternion.Angle(bones[i].localRotation, before[i]) > 1f)
                {
                    moved++;
                }
            }

            actor.RefreshAnimations();

            if (!inShieldState)
            {
                animator.Play(state.fullPathHash, 0, state.normalizedTime);
                animator.Update(0f);
            }

            Drop(actor);
            Log(actor, $"shield folded at once ({why}; {moved} of {bones.Length} bones moved)");
        }

        /// <summary>Until the clip is through; folds the shield if it was cut short.</summary>
        private static IEnumerator<NextUpdate> Watch(TacticalActor actor, Folding folding)
        {
            while (actor != null && Pending.TryGetValue(actor, out Folding current) && current == folding)
            {
                try
                {
                    Animator animator = actor.Animator;

                    if (!actor.IsAlive || animator == null)
                    {
                        Drop(actor);
                        yield break;
                    }

                    if (folding.OutOfSight)
                    {
                        Fold(actor, "out of sight");
                        yield break;
                    }

                    // Held still while the player aims (IdleFreeze): it goes on afterwards.
                    if (animator.speed > 0f)
                    {
                        bool inFold = animator.GetCurrentAnimatorStateInfo(0).fullPathHash == FoldHash
                            || (animator.IsInTransition(0) && animator.GetNextAnimatorStateInfo(0).fullPathHash == FoldHash);
                        folding.Seen |= inFold;

                        if ((folding.Seen && !inFold) || Time.realtimeSinceStartup - folding.Since > LongestFold)
                        {
                            Fold(actor, folding.Seen ? "its lowering was cut short" : "its lowering never played");
                            yield break;
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    Drop(actor);
                    yield break;
                }

                yield return NextUpdate.NextFrame;
            }
        }

        [HarmonyPatch(typeof(ShieldDeployedStatus), nameof(ShieldDeployedStatus.OnUnapply))]
        internal static class ShieldDeployedStatus_OnUnapply_Fold_Patch
        {
            private static void Postfix(ShieldDeployedStatus __instance, TacticalItem ____sourceEquipment)
            {
                try
                {
                    TacticalActor actor = __instance.TacticalActor;

                    if (actor == null || !actor.IsAlive || actor.Animator == null || actor.TacticalLevel == null || actor.TacticalLevel.IsLoadingSavedGame
                        || ____sourceEquipment?.TacticalItemDef?.name != ShieldDefName)
                    {
                        return;
                    }

                    Drop(actor);

                    foreach (TacticalActor gone in Pending.Keys.Where(a => a == null).ToList())
                    {
                        Pending.Remove(gone);
                    }

                    Folding folding = new Folding { Culling = actor.Animator.cullingMode, Since = Time.realtimeSinceStartup };
                    Pending[actor] = folding;
                    actor.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    actor.Timing.Start(Watch(actor, folding));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(ShieldDeployedStatus), nameof(ShieldDeployedStatus.OnApply))]
        internal static class ShieldDeployedStatus_OnApply_Fold_Patch
        {
            /// <summary>
            /// Raised again before it was down. The status doesn't know its unit until OnApply has run: asking it before threw,
            /// no shield could be raised any more and each try held the enemy's turn up for 45 s (playtest 2026-12-24).
            /// </summary>
            private static void Postfix(ShieldDeployedStatus __instance)
            {
                try
                {
                    if (Pending.Count > 0 && __instance.Applied && __instance.TacticalActor is TacticalActor actor)
                    {
                        Drop(actor);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>The clip's last event: the shield is folded and that is its resting pose now.</summary>
        [HarmonyPatch(typeof(ResetAnimator), "RefreshAnimatorDefaults")]
        internal static class ResetAnimator_RefreshAnimatorDefaults_Patch
        {
            private static void Postfix(ResetAnimator __instance)
            {
                try
                {
                    TacticalActor actor = Pending.Count > 0 ? __instance.GetComponentInParent<TacticalActor>() : null;

                    if (actor != null && Pending.ContainsKey(actor))
                    {
                        Drop(actor);
                        Log(actor, "shield lowered, the clip played to its end");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static int _activatedFrame = -1;

        [HarmonyPatch(typeof(RetrieveShieldAbility), nameof(RetrieveShieldAbility.Activate))]
        internal static class RetrieveShieldAbility_Activate_Fold_Patch
        {
            private static void Prefix()
            {
                _activatedFrame = Time.frameCount;
            }
        }

        [HarmonyPatch(typeof(RetrieveShieldAbility), "RetrieveShield")]
        internal static class RetrieveShieldAbility_RetrieveShield_Fold_Patch
        {
            private static void Postfix(RetrieveShieldAbility __instance, ref IEnumerator<NextUpdate> __result)
            {
                if (__result != null)
                {
                    __result = ThenFold(__result, __instance.TacticalActor);
                }
            }

            private static IEnumerator<NextUpdate> ThenFold(IEnumerator<NextUpdate> retrieve, TacticalActor actor)
            {
                while (retrieve.MoveNext())
                {
                    yield return retrieve.Current;
                }

                if (actor == null || actor.TacticalFaction == null || actor.TacticalFaction.IsControlledByPlayer || !Pending.ContainsKey(actor))
                {
                    yield break;
                }

                if (!IsSeen(actor))
                {
                    // Watch folds it in the next frame, once the animator has taken in that it is to move the bones, drawn or not.
                    Pending[actor].OutOfSight = true;
                    yield break;
                }

                // The ability goes with the status. Unless the turn loop is already waiting for it, it has to end here: still
                // running when Activate returns, it was asked for a monitor it no longer has a clock for, and that threw
                // (Voidwalker out of sight, playtest 2026-12-24).
                if (_activatedFrame == Time.frameCount)
                {
                    yield break;
                }

                // Watch ends it; the limit is in case it doesn't.
                float until = Time.realtimeSinceStartup + LongestFold + 1f;

                while (actor != null && Pending.ContainsKey(actor) && Time.realtimeSinceStartup < until)
                {
                    yield return NextUpdate.NextFrame;
                }
            }
        }

        /// <summary>The unit does something else before its shield is down.</summary>
        [HarmonyPatch(typeof(TacticalAbility), "StartPlayingAction")]
        internal static class TacticalAbility_StartPlayingAction_Fold_Patch
        {
            private static void Prefix(TacticalAbility __instance)
            {
                if (Pending.Count == 0 || __instance is IdleAbility || __instance is RetrieveShieldAbility || __instance is DeployShieldAbility)
                {
                    return;
                }

                TacticalActor actor = __instance.TacticalActor;

                if (actor == null || !Pending.ContainsKey(actor))
                {
                    return;
                }

                try
                {
                    Fold(actor, $"it goes on to {__instance.TacticalAbilityDef?.name}");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    Drop(actor);
                }
            }
        }
    }
}
