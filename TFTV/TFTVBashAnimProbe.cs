using Base.Entities.Animations;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Animations;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Entities.Statuses;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// DIAGNOSTIC (2026-11-25): why a bash riposte can play no animation.
    ///
    /// Playtest: Ophira's ElectricTentacleAttack (Watcher torso riposte, return fire against the Armadillo) stayed in
    /// LL_IdleAlert_P; ActionDo, ShootShot and ActionEnd all timed out (3 x 7.5 s, a 25 s shot).
    ///
    /// How a bash animates (BashAbility.BashCrt): GetAnimActionContext(target) -> ActorAnimActions.GetAnimAction
    /// &lt;TacActorAimingAbilityAnimActionDef&gt;(context) -> AnimatorOverrides[DefaultActionClip] = that action's Clip ->
    /// face the target -> DoActionAnimation(false) = Animator.SetInteger("ActionType", AnimType) + SetTrigger("Action")
    /// -> wait for the clip's ActionDo / ShootShot / ActionEnd events.
    ///
    /// Every bash (melee strikes too, to compare with ones that work) logs, tagged [BashProbe] in TFTV.log and
    /// Player.log: the context, the anim action picked and its clip and events, every candidate action for that ability
    /// and whether it matches, the actor's state; then, for up to 12 s, every change of the Animator (state, clip,
    /// transition, ActionType, Action trigger), the anim events received, and hurt reactions or idle refreshes that
    /// land meanwhile. Remove once the riposte is understood.
    /// </summary>
    internal static class TFTVBashAnimProbe
    {
        private const string Tag = "[BashProbe] ";
        private const float TraceSeconds = 12f;

        private sealed class Trace
        {
            internal TacticalActor Actor;
            internal string Ability;
            internal float Start;
            internal float EndAt = float.MaxValue;
            internal string Last;
        }

        private static readonly Dictionary<TacticalActor, Trace> Traces = new Dictionary<TacticalActor, Trace>();
        private static readonly MethodInfo ContextMethod = AccessTools.Method(typeof(BashAbility), "GetAnimActionContext");
        private static readonly MethodInfo BashEquipmentGetter = AccessTools.PropertyGetter(typeof(BashAbility), "BashEquipment");

        private static void Log(string message)
        {
            TFTVLogger.Always(Tag + message);
            Debug.Log(Tag + message);
        }

        private static string Name(TacticalActorBase actor)
        {
            return actor == null ? "null" : actor.DisplayName + " (" + actor.name + ")";
        }

        private static string Elapsed(Trace trace)
        {
            return "+" + (Time.realtimeSinceStartup - trace.Start).ToString("0.00") + "s";
        }

        #region Activation

        [HarmonyPatch(typeof(BashAbility), nameof(BashAbility.Activate))]
        internal static class BashAbility_Activate_Probe
        {
            private static void Prefix(BashAbility __instance, object parameter)
            {
                try
                {
                    Begin(__instance, parameter as TacticalAbilityTarget);
                }
                catch (Exception e)
                {
                    Log("activation log failed: " + e);
                }
            }
        }

        private static void Begin(BashAbility ability, TacticalAbilityTarget target)
        {
            TacticalActor actor = ability?.TacticalActor;
            if (actor == null)
            {
                return;
            }

            StringBuilder sb = new StringBuilder();
            sb.Append(Name(actor)).Append(" ").Append(ability.AbilityDef?.name)
                .Append(" AnimType ").Append(ability.TacticalAbilityDef?.AnimType)
                .Append(", attack ").Append(target?.AttackType)
                .Append(" at ").Append(Name(target?.GetTargetActor()));
            if (target?.GetTargetActor() != null)
            {
                sb.Append(" ").Append(Vector3.Distance(actor.Pos, target.GetTargetActor().Pos).ToString("0.0")).Append("m");
            }

            sb.Append("; source ").Append((ability.Source as TacticalItem)?.ItemDef?.name ?? ability.Source?.ToString())
                .Append(", bash equipment ").Append((BashEquipmentGetter?.Invoke(ability, null) as Equipment)?.ItemDef?.name ?? "none")
                .Append(", selected ").Append(actor.Equipments?.SelectedEquipment?.ItemDef?.name ?? "none");
            Log("BASH " + sb);

            Log("  actor: alive " + actor.IsAlive + ", timing x" + (actor.Timing?.CumulativeScale.ToString("0.00") ?? "?")
                + ", idle executing " + (actor.IdleAbility?.IsExecuting.ToString() ?? "no idle")
                + ", executing [" + string.Join(", ", actor.ExecutingAbilities?.Where(a => a != null).Select(a => a.AbilityDef?.name) ?? Enumerable.Empty<string>()) + "]"
                + ", hurt reacting " + TFTVTacticalTempo.HurtReactions.IsReacting(actor));
            Log("  statuses: " + string.Join(", ", actor.Status?.GetStatuses<TacStatus>().Select(s => s.Def?.name ?? s.ToString()) ?? Enumerable.Empty<string>()));

            LogAnimActions(ability, actor, target);
            Log("  animator at start: " + Snapshot(actor.Animator, true));

            Traces[actor] = new Trace
            {
                Actor = actor,
                Ability = ability.AbilityDef?.name,
                Start = Time.realtimeSinceStartup,
                Last = Signature(actor.Animator)
            };
        }

        private static void LogAnimActions(BashAbility ability, TacticalActor actor, TacticalAbilityTarget target)
        {
            TacActorAnimActions animActions = actor.ActorAnimActions;
            if (animActions == null)
            {
                Log("  no ActorAnimActions");
                return;
            }

            TacActorAimingAbilityAnimActionDef.AimingAbilityContext context = null;
            if (ContextMethod != null && target != null)
            {
                context = ContextMethod.Invoke(ability, new object[] { target }) as TacActorAimingAbilityAnimActionDef.AimingAbilityContext;
            }

            if (context != null)
            {
                Log("  context: ability " + context.Ability?.name + ", equipment " + context.Equipment?.ItemDef?.name
                    + ", sub items [" + string.Join(", ", context.SubItems?.Select(i => i?.name) ?? Enumerable.Empty<string>())
                    + "], target height " + context.TargetHeight.ToString("0.00"));

                TacActorAimingAbilityAnimActionDef picked = animActions.TryGetAnimAction<TacActorAimingAbilityAnimActionDef>(context);
                Log("  picked: " + Describe(picked, null));
            }
            else
            {
                Log("  context: none");
            }

            TacActorAnimActionsDef def = animActions.TacActorAnimActionsDef;
            Log("  anim actions def " + def?.name + (animActions.TacActorAnimActionsDefOverride != null ? " (override " + animActions.TacActorAnimActionsDefOverride.name + ")" : "")
                + ", default action clip " + def?.DefaultActionClip?.name
                + ", animator controller " + actor.Animator?.runtimeAnimatorController?.name);

            int depth = 0;
            int candidates = 0;
            while (def != null && depth < 8)
            {
                foreach (TacActorAimingAbilityAnimActionDef action in def.AnimActions?.OfType<TacActorAimingAbilityAnimActionDef>() ?? Enumerable.Empty<TacActorAimingAbilityAnimActionDef>())
                {
                    if (action.AbilityDefs == null || !action.AbilityDefs.Contains(ability.AbilityDef))
                    {
                        continue;
                    }

                    candidates++;
                    Log("  candidate in " + def.name + ": " + Describe(action, context));
                }

                def = def.BaseAnimActions;
                depth++;
            }

            if (candidates == 0)
            {
                Log("  no anim action lists " + ability.AbilityDef?.name + " in this actor's anim actions (or their bases)");
            }
        }

        private static string Describe(TacActorAimingAbilityAnimActionDef action, TacActorAimingAbilityAnimActionDef.AimingAbilityContext context)
        {
            if (action == null)
            {
                return "none";
            }

            StringBuilder sb = new StringBuilder(action.name);
            AnimationClip clip = action.Clip;
            sb.Append(", clip ").Append(clip != null ? clip.name + " " + clip.length.ToString("0.00") + "s" : "NULL");
            if (clip != null)
            {
                sb.Append(" events [").Append(string.Join(", ", clip.events.Select(e => e.functionName + ":" + e.stringParameter + "@" + e.time.ToString("0.00")))).Append("]");
            }

            sb.Append(", hands ").Append(action.NumberOfHands)
                .Append(", height ").Append(action.TargetHeight.Min.ToString("0.00")).Append("..").Append(action.TargetHeight.Max.ToString("0.00"))
                .Append(", sub items [").Append(string.Join(", ", action.SubItems?.Select(i => i?.name) ?? Enumerable.Empty<string>())).Append("]")
                .Append(", sub anim param ").Append(action.SubAnimParam?.name ?? "none");

            if (context != null)
            {
                bool match;
                try
                {
                    match = action.Match(context);
                }
                catch (Exception e)
                {
                    sb.Append(", match threw ").Append(e.GetType().Name);
                    return sb.ToString();
                }

                sb.Append(", matches ").Append(match);
            }

            return sb.ToString();
        }

        #endregion

        #region Animator trace

        private static string Signature(Animator animator)
        {
            return Snapshot(animator, false);
        }

        private static string Snapshot(Animator animator, bool full)
        {
            if (animator == null)
            {
                return "no animator";
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("enabled ").Append(animator.isActiveAndEnabled).Append(", speed ").Append(animator.speed.ToString("0.00"));
            if (full)
            {
                sb.Append(", culling ").Append(animator.cullingMode).Append(", update ").Append(animator.updateMode);
            }

            foreach (AnimatorControllerParameter p in animator.parameters)
            {
                if (p.name == "ActionType" && p.type == AnimatorControllerParameterType.Int)
                {
                    sb.Append(", ActionType ").Append(animator.GetInteger(p.nameHash));
                }
                else if ((p.name == "Action" || p.name == "Reaction") && p.type == AnimatorControllerParameterType.Trigger)
                {
                    sb.Append(", ").Append(p.name).Append(" trigger ").Append(animator.GetBool(p.nameHash) ? "SET" : "off");
                }
                else if (full)
                {
                    sb.Append(", ").Append(p.name).Append("=");
                    switch (p.type)
                    {
                        case AnimatorControllerParameterType.Int: sb.Append(animator.GetInteger(p.nameHash)); break;
                        case AnimatorControllerParameterType.Float: sb.Append(animator.GetFloat(p.nameHash).ToString("0.##")); break;
                        default: sb.Append(animator.GetBool(p.nameHash)); break;
                    }
                }
            }

            for (int layer = 0; layer < animator.layerCount; layer++)
            {
                float weight = layer == 0 ? 1f : animator.GetLayerWeight(layer);
                if (!full && weight <= 0f)
                {
                    continue;
                }

                AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(layer);
                sb.Append(" | L").Append(layer).Append(" ").Append(animator.GetLayerName(layer)).Append(" w").Append(weight.ToString("0.##"))
                    .Append(" state ").Append(state.shortNameHash).Append(" [").Append(Clips(animator.GetCurrentAnimatorClipInfo(layer))).Append("]");
                if (full)
                {
                    sb.Append(" t").Append(state.normalizedTime.ToString("0.00")).Append(state.loop ? " loop" : "");
                }

                if (animator.IsInTransition(layer))
                {
                    sb.Append(" -> ").Append(animator.GetNextAnimatorStateInfo(layer).shortNameHash)
                        .Append(" [").Append(Clips(animator.GetNextAnimatorClipInfo(layer))).Append("]");
                }
            }

            return sb.ToString();
        }

        private static string Clips(AnimatorClipInfo[] infos)
        {
            return infos == null ? "" : string.Join(",", infos.Where(i => i.clip != null).Select(i => i.clip.name));
        }

        /// <summary>Per frame, from TacticalView.Update (Tactical Tempo's tick).</summary>
        internal static void Tick()
        {
            if (Traces.Count == 0)
            {
                return;
            }

            List<TacticalActor> done = null;
            foreach (Trace trace in Traces.Values)
            {
                TacticalActor actor = trace.Actor;
                if (actor == null || actor.IsDead || Time.realtimeSinceStartup - trace.Start > TraceSeconds || Time.realtimeSinceStartup > trace.EndAt)
                {
                    Log(Name(actor) + " " + trace.Ability + " trace ends " + Elapsed(trace) + (actor == null ? " (gone)" : actor.IsDead ? " (dead)" : Time.realtimeSinceStartup > trace.EndAt ? " (action ended)" : " (time)")
                        + ": " + (actor != null ? Snapshot(actor.Animator, true) : ""));
                    (done ?? (done = new List<TacticalActor>())).Add(actor);
                    continue;
                }

                string now = Signature(actor.Animator);
                if (now != trace.Last)
                {
                    trace.Last = now;
                    Log(Name(actor) + " " + Elapsed(trace) + " " + now);
                }
            }

            if (done != null)
            {
                foreach (TacticalActor actor in done)
                {
                    if (actor != null)
                    {
                        Traces.Remove(actor);
                    }
                }

                if (Traces.Keys.Any(k => k == null))
                {
                    Traces.Clear();
                }
            }
        }

        internal static void Clear()
        {
            Traces.Clear();
        }

        private static Trace FindTrace(TacticalActorBase actor)
        {
            return actor is TacticalActor tacticalActor && Traces.TryGetValue(tacticalActor, out Trace trace) ? trace : null;
        }

        #endregion

        #region What lands on a traced actor

        [HarmonyPatch(typeof(AnimEventReceiver), nameof(AnimEventReceiver.OnAnimEvent))]
        internal static class AnimEventReceiver_OnAnimEvent_Probe
        {
            private static void Prefix(AnimEventReceiver __instance, AnimationEvent __0)
            {
                if (Traces.Count == 0)
                {
                    return;
                }

                try
                {
                    foreach (Trace trace in Traces.Values)
                    {
                        if (trace.Actor != null && trace.Actor.AnimEvents == __instance)
                        {
                            Log(Name(trace.Actor) + " " + Elapsed(trace) + " anim event " + AnimEventReceiver.GetEventName(__0)
                                + " (" + __0?.functionName + ":" + __0?.stringParameter + ", clip " + __0?.animatorClipInfo.clip?.name + ")");
                            if (AnimEventReceiver.GetEventName(__0) == "ActionEnd")
                            {
                                trace.EndAt = Time.realtimeSinceStartup + 1f; // one more second of trace, then stop
                            }

                            return;
                        }
                    }
                }
                catch (Exception e)
                {
                    Log("anim event log failed: " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(TacticalAbility), nameof(TacticalAbility.StartActionAnimation))]
        internal static class TacticalAbility_StartActionAnimation_Probe
        {
            private static void Postfix(TacticalAbility __instance)
            {
                if (Traces.Count == 0)
                {
                    return;
                }

                try
                {
                    Trace trace = FindTrace(__instance?.TacticalActor);
                    if (trace != null)
                    {
                        Log(Name(trace.Actor) + " " + Elapsed(trace) + " StartActionAnimation by " + __instance.AbilityDef?.name
                            + " (AnimType " + __instance.TacticalAbilityDef?.AnimType + "): " + Snapshot(trace.Actor.Animator, false));
                    }
                }
                catch (Exception e)
                {
                    Log("action start log failed: " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.PlayReactionAnimation))]
        internal static class TacticalActor_PlayReactionAnimation_Probe
        {
            private static void Prefix(TacticalActor __instance, string __0)
            {
                if (Traces.Count == 0)
                {
                    return;
                }

                Trace trace = FindTrace(__instance);
                if (trace != null)
                {
                    Log(Name(__instance) + " " + Elapsed(trace) + " reaction animation '" + __0 + "' played during the bash");
                }
            }
        }

        [HarmonyPatch(typeof(IdleAbility), nameof(IdleAbility.Activate))]
        internal static class IdleAbility_Activate_Probe
        {
            private static void Prefix(IdleAbility __instance)
            {
                if (Traces.Count == 0)
                {
                    return;
                }

                Trace trace = FindTrace(__instance?.TacticalActor);
                if (trace != null)
                {
                    Log(Name(trace.Actor) + " " + Elapsed(trace) + " idle ability activated during the bash");
                }
            }
        }

        [HarmonyPatch(typeof(IdleAbility), nameof(IdleAbility.ForceRefresh))]
        internal static class IdleAbility_ForceRefresh_Probe
        {
            private static void Prefix(IdleAbility __instance)
            {
                if (Traces.Count == 0)
                {
                    return;
                }

                Trace trace = FindTrace(__instance?.TacticalActor);
                if (trace != null)
                {
                    Log(Name(trace.Actor) + " " + Elapsed(trace) + " idle force-refreshed during the bash");
                }
            }
        }

        #endregion
    }
}
