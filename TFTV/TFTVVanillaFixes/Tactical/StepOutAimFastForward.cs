using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// A shot that needs a step-out (TacticalLevelController.FireWeaponAtTargetCrt, phase STEPPING_OUT) walks to
    /// the shoot-from spot with TacticalNav.NavigateAndWaitUntilFinished, and the navigation only ends when the aim
    /// animation that follows the step clip has played to its end. Most aim clips are short. The Forsaken
    /// berserker's poison spike arm aims with HL_ShootAim, 1.90 s long: it arrived 0.64 s into the step-out and
    /// then stood still for about 1.9 s more before every shot (playtest 2026-12-14, [ShotTiming]: 5.58 s per shot
    /// with a step-out, 1.92 s without).
    ///
    /// So during a step-out, once the actor is in an aim state ("ShootAim" clip) longer than LongAimSeconds and
    /// not blending, the state is jumped ahead so that only RemainingSeconds of it are left. The end of the aim
    /// pose is the aimed pose, so the shot looks the same; it just comes sooner. Short aim clips are left alone.
    /// </summary>
    internal static class StepOutAimFastForward
    {
        internal static bool Enabled = true;

        private const float LongAimSeconds = 1.0f;
        private const float RemainingSeconds = 0.3f;
        private const string AimClipMarker = "ShootAim";

        private const string SteppingOutStarted = "FireWeaponAtTargetCrt() started [STEPPING_OUT]";
        private const string SteppingOutFinished = "FireWeaponAtTargetCrt() finished [STEPPING_OUT]";

        /// <summary>Actors stepping out, and whether their aim was already skipped this step.</summary>
        private static readonly Dictionary<TacticalActorBase, bool> SteppingOut = new Dictionary<TacticalActorBase, bool>();

        [HarmonyPatch(typeof(TacticalActorBase), nameof(TacticalActorBase.SetDebugInfoState))]
        internal static class TacticalActorBase_SetDebugInfoState_StepOutAim_Patch
        {
            private static void Postfix(TacticalActorBase __instance, string __0)
            {
                try
                {
                    if (!Enabled || __0 == null)
                    {
                        return;
                    }

                    if (__0 == SteppingOutStarted)
                    {
                        SteppingOut[__instance] = false;
                    }
                    else if (__0 == SteppingOutFinished)
                    {
                        SteppingOut.Remove(__instance);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(TacticalView), "Update")]
        internal static class TacticalView_Update_StepOutAim_Patch
        {
            private static void Postfix()
            {
                try
                {
                    if (!Enabled || SteppingOut.Count == 0)
                    {
                        return;
                    }

                    foreach (TacticalActorBase actor in SteppingOut.Keys.ToList())
                    {
                        if (actor == null || !actor.IsAlive)
                        {
                            SteppingOut.Remove(actor);
                            continue;
                        }

                        if (!SteppingOut[actor] && TrySkipAim(actor))
                        {
                            SteppingOut[actor] = true;
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    SteppingOut.Clear();
                }
            }
        }

        private static bool TrySkipAim(TacticalActorBase actor)
        {
            Animator animator = actor.Animator;

            if (animator == null || !animator.isActiveAndEnabled || animator.IsInTransition(0))
            {
                return false;
            }

            AnimatorClipInfo[] clips = animator.GetCurrentAnimatorClipInfo(0);
            AnimationClip aim = clips.Select(c => c.clip).FirstOrDefault(c => c != null && c.name.Contains(AimClipMarker));

            if (aim == null)
            {
                return false;
            }

            AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);

            // Seconds of the state at the animator's own speed (state.length already includes the state's speed).
            float speed = Mathf.Max(0.01f, Mathf.Abs(animator.speed));
            float stateSeconds = state.length / speed;

            if (aim.length < LongAimSeconds || stateSeconds <= RemainingSeconds)
            {
                return true; // a short aim: nothing to skip, and don't look at it again this step
            }

            float from = state.normalizedTime % 1f;
            float to = 1f - RemainingSeconds / stateSeconds;

            if (from >= to)
            {
                return true;
            }

            animator.Play(state.fullPathHash, 0, to);
            TFTVLogger.Always($"[StepOutAim] {Name(actor)}: {aim.name} ({aim.length.ToString("0.00", CultureInfo.InvariantCulture)} s) " +
                $"skipped from {from.ToString("0.00", CultureInfo.InvariantCulture)} to {to.ToString("0.00", CultureInfo.InvariantCulture)}, " +
                $"saving {((to - from) * stateSeconds).ToString("0.00", CultureInfo.InvariantCulture)} s");
            return true;
        }

        private static string Name(TacticalActorBase actor)
        {
            try
            {
                return actor.DisplayName;
            }
            catch
            {
                return actor.name;
            }
        }
    }
}
