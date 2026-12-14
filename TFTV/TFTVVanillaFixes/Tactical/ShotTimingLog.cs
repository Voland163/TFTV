using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Animations;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Diagnostic for slow shots (playtest 2026-12-13: a Forsaken berserker's poison spike arm paused for seconds
    /// before every shot; its step-out took 2.54 s where soldiers take about 1.4 s).
    ///
    /// Vanilla TacticalLevelController.FireWeaponAtTargetCrt marks each phase of a shot with
    /// TacticalActorBase.SetDebugInfoState("FireWeaponAtTargetCrt() started [STEPPING_OUT]", true) and the like.
    /// STEPPING_OUT is TacticalNav.NavigateAndWaitUntilFinished to the shot's ShootFromPos, animated by the step
    /// clips of the weapon's TacActorShootAnimActionDef; STEPPING_IN is the walk back.
    ///
    /// Logged:
    /// - one "[ShotTiming]" line per shot: weapon, ability, each phase's seconds, and the time since the same
    ///   unit's previous shot ended;
    /// - for a step-out or step-in slower than SlowStepSeconds, the weapon's step clips (name and length) and
    ///   samples every SampleSeconds: distance moved, facing, navigating, animator clip and its progress.
    /// Nothing changes how shots play. Remove once the cause is found.
    /// </summary>
    internal static class ShotTimingLog
    {
        internal static bool Enabled = true;

        private const float SlowStepSeconds = 1.8f;
        private const float SampleSeconds = 0.1f;
        private const int MaxSamples = 60;
        private const float RecentShotSeconds = 15f;

        private const string Prefix = "FireWeaponAtTargetCrt() ";

        private class Shot
        {
            internal TacticalActorBase Actor;
            internal Weapon Weapon;
            internal ShootAbility Ability;
            internal Vector3 ShootFromPos;
            internal float StartedAt;
            internal float? SincePrevious;
            internal readonly List<KeyValuePair<string, float>> Phases = new List<KeyValuePair<string, float>>();
            internal readonly Dictionary<string, float> Open = new Dictionary<string, float>();

            // step sampling
            internal string StepPhase;
            internal float StepStartedAt;
            internal Vector3 StepStartPos;
            internal float NextSample;
            internal readonly List<string> Samples = new List<string>();
        }

        private static readonly Dictionary<TacticalActorBase, Shot> Shots = new Dictionary<TacticalActorBase, Shot>();
        private static readonly Dictionary<TacticalActorBase, float> LastShotEnded = new Dictionary<TacticalActorBase, float>();
        private static bool _hookSeen;

        private static float Now => Time.realtimeSinceStartup;

        [HarmonyPatch(typeof(TacticalLevelController), nameof(TacticalLevelController.FireWeaponAtTargetCrt))]
        internal static class TacticalLevelController_FireWeaponAtTargetCrt_ShotTiming_Patch
        {
            private static void Prefix(Weapon weapon, TacticalAbilityTarget abilityTarget, ShootAbility shootAbility)
            {
                try
                {
                    TacticalActorBase actor = shootAbility?.TacticalActor ?? weapon?.TacticalActor;

                    if (!Enabled || actor == null)
                    {
                        return;
                    }

                    Shot shot = new Shot
                    {
                        Actor = actor,
                        Weapon = weapon,
                        Ability = shootAbility,
                        ShootFromPos = abilityTarget != null ? abilityTarget.ShootFromPos : actor.Pos,
                        StartedAt = Now,
                    };

                    if (LastShotEnded.TryGetValue(actor, out float ended) && Now - ended < RecentShotSeconds)
                    {
                        shot.SincePrevious = Now - ended;
                    }

                    Shots[actor] = shot;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(TacticalActorBase), nameof(TacticalActorBase.SetDebugInfoState))]
        internal static class TacticalActorBase_SetDebugInfoState_ShotTiming_Patch
        {
            private static void Postfix(TacticalActorBase __instance, string __0)
            {
                try
                {
                    string state = __0;

                    if (!Enabled || state == null || !state.StartsWith(Prefix, StringComparison.Ordinal))
                    {
                        return;
                    }

                    if (!_hookSeen)
                    {
                        _hookSeen = true;
                        TFTVLogger.Always("[ShotTiming] shot phase hook is live");
                    }

                    if (!Shots.TryGetValue(__instance, out Shot shot))
                    {
                        return;
                    }

                    OnState(shot, state.Substring(Prefix.Length));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(TacticalView), "Update")]
        internal static class TacticalView_Update_ShotTiming_Patch
        {
            private static void Postfix()
            {
                try
                {
                    if (!Enabled || Shots.Count == 0)
                    {
                        return;
                    }

                    // A unit removed mid-shot (killed, evacuated, level unloaded) never reports "finished".
                    foreach (TacticalActorBase gone in Shots.Keys.Where(a => a == null).ToList())
                    {
                        Shots.Remove(gone);
                    }

                    foreach (Shot shot in Shots.Values)
                    {
                        if (shot.StepPhase != null && Now >= shot.NextSample && shot.Samples.Count < MaxSamples)
                        {
                            shot.NextSample = Now + SampleSeconds;
                            shot.Samples.Add(Sample(shot));
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    Shots.Clear();
                }
            }
        }

        /// <summary>"started [X]" / "wait while [X]" open a phase, "finished [X]" / "wait ended [X]" close it, bare "finished" ends the shot.</summary>
        private static void OnState(Shot shot, string rest)
        {
            int open = rest.IndexOf('[');
            string phase = open >= 0 ? rest.Substring(open + 1).TrimEnd(']', ' ') : null;
            string verb = (open >= 0 ? rest.Substring(0, open) : rest).Trim();

            if (phase == null)
            {
                if (verb == "finished")
                {
                    EndShot(shot);
                }

                return;
            }

            if (verb == "started" || verb == "wait while")
            {
                shot.Open[phase] = Now;

                if (phase == "STEPPING_OUT" || phase == "STEPPING_IN")
                {
                    shot.StepPhase = phase;
                    shot.StepStartedAt = Now;
                    shot.StepStartPos = shot.Actor.Pos;
                    shot.NextSample = 0f;
                    shot.Samples.Clear();
                }
            }
            else if ((verb == "finished" || verb == "wait ended") && shot.Open.TryGetValue(phase, out float since))
            {
                shot.Open.Remove(phase);
                float seconds = Now - since;
                shot.Phases.Add(new KeyValuePair<string, float>(phase, seconds));

                if (phase == shot.StepPhase)
                {
                    if (seconds >= SlowStepSeconds)
                    {
                        LogSlowStep(shot, phase, seconds);
                    }

                    shot.StepPhase = null;
                    shot.Samples.Clear();
                }
            }
        }

        private static void EndShot(Shot shot)
        {
            Shots.Remove(shot.Actor);
            LastShotEnded[shot.Actor] = Now;

            string phases = string.Join(", ", shot.Phases
                .Where(p => p.Value >= 0.05f)
                .Select(p => $"{p.Key} {F(p.Value)}"));

            TFTVLogger.Always($"[ShotTiming] {Name(shot.Actor)} {shot.Weapon?.WeaponDef?.name ?? "?"} " +
                $"({shot.Ability?.TacticalAbilityDef?.name ?? "?"}): {F(Now - shot.StartedAt)} s" +
                (shot.SincePrevious.HasValue ? $", {F(shot.SincePrevious.Value)} s after its previous shot ended" : "") +
                $"; {(phases.Length > 0 ? phases : "no phase over 0.05 s")}");
        }

        private static void LogSlowStep(Shot shot, string phase, float seconds)
        {
            StringBuilder sb = new StringBuilder();
            float moved = Flat(shot.Actor.Pos - shot.StepStartPos).magnitude;
            float planned = Flat(shot.ShootFromPos - shot.StepStartPos).magnitude;

            sb.Append($"[ShotTiming] {Name(shot.Actor)} slow {phase}: {F(seconds)} s, moved {F(moved)} m");

            if (phase == "STEPPING_OUT")
            {
                sb.Append($" (shoot-from spot {F(planned)} m away)");
            }

            sb.Append($"; step clips: {StepClips(shot)}");

            if (shot.Actor.Animator != null)
            {
                sb.Append($"; animator speed {F(shot.Actor.Animator.speed)}");
            }

            TFTVLogger.Always(sb.ToString());

            foreach (string sample in shot.Samples)
            {
                TFTVLogger.Always("    " + sample);
            }
        }

        private static string StepClips(Shot shot)
        {
            try
            {
                TacActorStepInOutClips clips = shot.Actor.ActorAnimActions?.GetWeaponStepInOutAnimations(shot.Weapon);

                if (clips == null)
                {
                    return "none";
                }

                return $"out L {Clip(clips.StepOutLeft)}, out R {Clip(clips.StepOutRight)}, in L {Clip(clips.StepInLeft)}, in R {Clip(clips.StepInRight)}";
            }
            catch (Exception e)
            {
                return "unreadable (" + e.GetType().Name + ")";
            }
        }

        private static string Clip(AnimationClip clip)
        {
            return clip == null ? "-" : $"{clip.name} {F(clip.length)} s";
        }

        private static string Sample(Shot shot)
        {
            TacticalActorBase actor = shot.Actor;
            StringBuilder sb = new StringBuilder();

            sb.Append($"+{F(Now - shot.StepStartedAt)} s: moved {F(Flat(actor.Pos - shot.StepStartPos).magnitude)} m, " +
                $"facing {actor.transform.eulerAngles.y:0}");

            if (actor is TacticalActor tacticalActor && tacticalActor.TacticalNav != null)
            {
                sb.Append($", navigating {tacticalActor.TacticalNav.IsNavigating}");
            }

            Animator animator = actor.Animator;

            if (animator != null && animator.isActiveAndEnabled)
            {
                AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);
                sb.Append($", state {state.shortNameHash} at {F(state.normalizedTime)} of {F(state.length)} s");

                AnimatorClipInfo[] clips = animator.GetCurrentAnimatorClipInfo(0);

                if (clips.Length > 0)
                {
                    sb.Append(" [").Append(string.Join(", ", clips.Where(c => c.clip != null).Select(c => $"{c.clip.name} w{F(c.weight)}"))).Append("]");
                }

                if (animator.IsInTransition(0))
                {
                    sb.Append(" (in transition)");
                }
            }

            return sb.ToString();
        }

        private static Vector3 Flat(Vector3 v)
        {
            return new Vector3(v.x, 0f, v.z);
        }

        private static string F(float value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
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
