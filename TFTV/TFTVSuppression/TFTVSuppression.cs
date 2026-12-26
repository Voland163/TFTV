using Base.Entities;
using Base.Entities.Statuses;
using Base.Levels;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Tactical;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Effects.DamageTypes;
using PhoenixPoint.Tactical.Entities.Statuses;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace TFTV
{
    internal class TFTVSuppression
    {
        private static DefCache DefCache = TFTVMain.Main.DefCache;

        /// <summary>
        /// Indicates the intensity of suppression accumulated by a tactical actor.
        /// </summary>
        public enum SuppressionLevel
        {
            None = 0,
            Light,
            Moderate,
            Heavy
        }

        /// <summary>
        /// Represents the action point penalty that should be applied at the start of an actor's turn.
        /// </summary>
        public readonly struct SuppressionPenalty
        {
            public static readonly SuppressionPenalty None = new SuppressionPenalty(SuppressionLevel.None, 0f);

            public SuppressionPenalty(SuppressionLevel level, float penaltyFraction)
            {
                Level = level;
                PenaltyFraction = penaltyFraction;
            }

            /// <summary>
            /// Gets the suppression level associated with the penalty.
            /// </summary>
            public SuppressionLevel Level { get; }

            /// <summary>
            /// Gets the fraction of the actor's action points that should be removed.
            /// </summary>
            public float PenaltyFraction { get; }

            /// <summary>
            /// True when the penalty actually reduces action points.
            /// </summary>
            public bool HasPenalty => Level != SuppressionLevel.None && PenaltyFraction > 0f;
        }

        /// <summary>
        /// Provides runtime helpers and Harmony patches for the suppression system so that the base game code can remain untouched.
        /// </summary>
        public static class SuppressionRuntime
        {
            private static readonly GameTagDef UmbraClassTag = DefCache.GetDef<GameTagDef>("Umbra_ClassTagDef");

            private sealed class ActorSuppressionState
            {
                public readonly SuppressionTracker Tracker = new SuppressionTracker();
                public SuppressionLevel CurrentLevel = SuppressionLevel.None;
                public SuppressionLevel DisplayedLevel = SuppressionLevel.None;
                public CoverPose? ForcedPose;
            }

            private static readonly ConditionalWeakTable<TacticalActor, ActorSuppressionState> ActorStates = new ConditionalWeakTable<TacticalActor, ActorSuppressionState>();

            private static readonly object StatusSource = new object();

            internal static bool IsSuppressionEnabled => TFTVMain.Main?.Config?.TFTVSuppression ?? true;

            /// <summary>
            /// Suppression points still needed, on top of what landed since the actor's last turn, to pin it down
            /// (Moderate). 0 when it already is; infinity when it can't be suppressed at all.
            /// </summary>
            internal static float PointsToModerate(TacticalActor actor)
            {
                if (actor == null || IsSuppressionExcluded(actor))
                {
                    return float.PositiveInfinity;
                }

                float threshold = SuppressionSettings.ModerateSuppressionThreshold * SuppressionSettings.GetThresholdMultiplierFor(actor);
                float pending = ActorStates.TryGetValue(actor, out ActorSuppressionState state) ? state.Tracker.PendingSuppression : 0f;

                return Mathf.Max(0f, threshold - pending);
            }

            /// <summary>Points landed since the actor's last turn, on the scale of a normal-sized soldier's thresholds; -1 when it can't be suppressed.</summary>
            internal static float PendingPoints(TacticalActor actor)
            {
                if (!IsSuppressionEnabled || actor == null || IsSuppressionExcluded(actor))
                {
                    return -1f;
                }

                return ActorStates.TryGetValue(actor, out ActorSuppressionState state)
                    ? state.Tracker.PendingSuppression / SuppressionSettings.GetThresholdMultiplierFor(actor) : 0f;
            }

            private static ActorSuppressionState GetActorState(TacticalActor actor)
            {
                return ActorStates.GetValue(actor, _ => new ActorSuppressionState());
            }

            /// <summary>
            /// Registers a suppression event for the supplied actor and weapon combination.
            /// </summary>
            public static void RegisterSuppressionEvent(TacticalActor actor, Weapon weapon, float weight = 1f, string how = "hit")
            {
                if (actor == null || !actor.IsAlive || weapon == null || weapon.WeaponDef == null || !weapon.WeaponDef.Tags.Contains(DefCache.GetDef<GameTagDef>("GunWeapon_TagDef")))
                {
                    return;
                }

                if (IsSuppressionExcluded(actor))
                {
                    ClearSuppression(actor);
                    return;
                }

                TacticalActor shooter = weapon.TacticalActor;
                if (shooter != null && shooter == actor)
                {
                    return;
                }


                ActorSuppressionState state = GetActorState(actor);
                float before = state.Tracker.PendingSuppression;
                state.Tracker.RegisterEvent(actor, weapon, weight);

                // Diagnostic for tuning the AI's Suppress estimate: one line per point (or pellet share) received.
                TFTVLogger.Always($"[Suppression] {actor.DisplayName} +{state.Tracker.PendingSuppression - before:0.##} ({how}) from " +
                    $"{shooter?.DisplayName} {weapon.WeaponDef.name}: {state.Tracker.PendingSuppression:0.#} of " +
                    $"{SuppressionSettings.ModerateSuppressionThreshold * SuppressionSettings.GetThresholdMultiplierFor(actor):0} for Moderate");

                if (ShouldApplyImmediatePenalty(actor))
                {
                    SuppressionPenalty pendingPenalty = SuppressionSettings.GetPenaltyFor(state.Tracker.PendingSuppression, actor);
                    if (pendingPenalty.HasPenalty)
                    {
                        SuppressionLevel desiredLevel = (SuppressionLevel)Mathf.Max((int)state.CurrentLevel, (int)pendingPenalty.Level);
                        float previousFraction = SuppressionSettings.GetPenaltyFraction(state.CurrentLevel);
                        float desiredFraction = SuppressionSettings.GetPenaltyFraction(desiredLevel);
                        float fractionDelta = desiredFraction - previousFraction;

                        state.CurrentLevel = desiredLevel;

                        if (fractionDelta > 0f && actor.IsAlive)
                        {
                            float apToRemove = actor.CharacterStats.ActionPoints.Max * fractionDelta;
                            if (apToRemove > 0f)
                            {
                                actor.CharacterStats.ActionPoints.Subtract(apToRemove);
                            }
                        }
                    }
                }

                UpdateSuppressionStatus(actor, state);
                CancelReactionsIfPinned(actor, state);
            }

            /// <summary>
            /// Moderate suppression or worse taken since the actor's last turn: it keeps its head down until that turn,
            /// so it neither holds overwatch nor returns fire. What counts is the suppression that landed since its last
            /// turn (pending), so the actor can set overwatch again on its own turn.
            /// </summary>
            public static bool BlocksReactionFire(TacticalActor actor)
            {
                if (!IsSuppressionEnabled || actor == null || IsSuppressionExcluded(actor) || !ActorStates.TryGetValue(actor, out ActorSuppressionState state))
                {
                    return false;
                }

                return SuppressionSettings.GetPenaltyFor(state.Tracker.PendingSuppression, actor).Level >= SuppressionLevel.Moderate;
            }

            private static void CancelReactionsIfPinned(TacticalActor actor, ActorSuppressionState state)
            {
                if (!actor.IsAlive || actor.Status == null
                    || SuppressionSettings.GetPenaltyFor(state.Tracker.PendingSuppression, actor).Level < SuppressionLevel.Moderate)
                {
                    return;
                }

                foreach (OverwatchStatus overwatch in actor.Status.GetStatuses<OverwatchStatus>().ToList())
                {
                    actor.Status.UnapplyStatus(overwatch);
                    TFTVLogger.Always($"[Suppression] {actor.DisplayName} is pinned down (moderate suppression): overwatch cancelled, no return fire until its turn");
                }
            }

            /// <summary>
            /// Applies any pending suppression penalty to the actor's action points and returns the consumed penalty information.
            /// </summary>
            public static SuppressionPenalty ApplySuppressionPenalty(TacticalActor actor)
            {
                if (actor == null)
                {
                    return SuppressionPenalty.None;
                }

                if (IsSuppressionExcluded(actor))
                {
                    ClearSuppression(actor);
                    return SuppressionPenalty.None;
                }

                ActorSuppressionState state = GetActorState(actor);
                SuppressionPenalty penalty = state.Tracker.ConsumePendingPenalty(actor);
                state.CurrentLevel = penalty.Level;

                // TacticalActor.StartTurn has just put action points back to max, so the whole
                // penalty for the new level is charged here. Measuring it as a delta against last
                // turn's level would let an actor suppressed to the same level two turns running
                // keep a full turn the second time.
                //
                // Charged as a share of max rather than as a ceiling on the actor's current action
                // points, so it stacks with stun and paralysis the way StunStatus.ReduceActionPoints
                // does - those run earlier in StartTurn, and a ceiling would let them swallow the
                // suppression penalty whole. CurrentLevel, set just above, is the record of how much
                // suppression has been charged since the refill; RegisterSuppressionEvent bills the
                // difference against it if more suppression lands during the actor's own turn.
                float penaltyFraction = SuppressionSettings.GetPenaltyFraction(state.CurrentLevel);

                if (actor.IsAlive && penalty.HasPenalty && penaltyFraction > 0f)
                {
                    float apToRemove = actor.CharacterStats.ActionPoints.Max * penaltyFraction;
                    if (apToRemove > 0f)
                    {
                        actor.CharacterStats.ActionPoints.Subtract(apToRemove);
                    }
                }

                UpdateSuppressionStatus(actor, state);
                return penalty;
            }

            /// <summary>
            /// Fraction of maximum action points the actor will lose when its next turn begins.
            /// Mirrors what <see cref="ApplySuppressionPenalty"/> is going to subtract, so UI that
            /// predicts an enemy's next turn agrees with what the enemy actually gets.
            /// </summary>
            public static float GetNextTurnActionPointLossFraction(TacticalActor actor)
            {
                if (!IsSuppressionEnabled || actor == null || IsSuppressionExcluded(actor))
                {
                    return 0f;
                }

                if (!ActorStates.TryGetValue(actor, out ActorSuppressionState state))
                {
                    return 0f;
                }

                SuppressionPenalty penalty = SuppressionSettings.GetPenaltyFor(state.Tracker.PendingSuppression, actor);
                if (!penalty.HasPenalty)
                {
                    return 0f;
                }

                return SuppressionSettings.GetPenaltyFraction(penalty.Level);
            }

            /// <summary>
            /// Returns the current suppression level recorded for the actor.
            /// </summary>
            public static SuppressionLevel GetCurrentSuppressionLevel(TacticalActor actor)
            {
                if (actor == null)
                {
                    return SuppressionLevel.None;
                }

                ActorSuppressionState state;
                if (ActorStates.TryGetValue(actor, out state))
                {
                    return state.CurrentLevel;
                }

                return SuppressionLevel.None;
            }

            /// <summary>
            /// Returns the suppression tracker associated with the actor, creating one if necessary.
            /// </summary>
            public static SuppressionTracker GetTracker(TacticalActor actor)
            {
                if (actor == null)
                {
                    return null;
                }

                return GetActorState(actor).Tracker;
            }

            /// <summary>
            /// Clears the accumulated suppression for the specified actor.
            /// </summary>
            public static void ClearSuppression(TacticalActor actor)
            {
                if (actor == null)
                {
                    return;
                }

                if (!ActorStates.TryGetValue(actor, out ActorSuppressionState state))
                {
                    return;
                }

              //  TFTVLogger.Always($"clearing suppression for {actor?.DisplayName}");

                state.Tracker.Clear();
                state.CurrentLevel = SuppressionLevel.None;
                UpdateSuppressionStatus(actor, state);
            }

            private static readonly AccessTools.FieldRef<ProjectileLogic, DamageAccumulation> DamageAccumRef =
                AccessTools.FieldRefAccess<ProjectileLogic, DamageAccumulation>("_damageAccum");

            private static readonly AccessTools.FieldRef<DamageAccumulation, List<DamageAccumulation.TargetData>> TargetsDataRef =
                AccessTools.FieldRefAccess<DamageAccumulation, List<DamageAccumulation.TargetData>>("_targetsData");

            private static GameTagDef _gunTag;
            private static GameTagDef GunTag => _gunTag ?? (_gunTag = DefCache.GetDef<GameTagDef>("GunWeapon_TagDef"));

            /// <summary>
            /// Every gun projectile, hit or miss, suppresses each enemy of the shooter whose body its path passed within
            /// NearMissRadius of, along the whole flight: a burst over someone's head into the far wall counts, not only
            /// an impact next to them. Actors it hit are left out (the hit itself suppresses them), and so are the
            /// shooter's friends, or every shot past a team mate would pin him down.
            /// </summary>
            private static List<TacticalActor> RegisterPassBySuppression(ProjectileLogic logic, CastHit lastHit)
            {
                if (logic == null || logic.IsSimulation || logic.Trajectory == null)
                {
                    return null;
                }

                TacticalActor shooter = logic.TacticalActor;
                Weapon weapon = logic.Weapon;

                if (shooter == null || weapon?.WeaponDef == null || !weapon.WeaponDef.Tags.Contains(GunTag) || shooter.TacticalLevel?.Map == null)
                {
                    return null;
                }

                logic.Trajectory.Sample(0f, out Vector3 from, out _);
                Vector3 to;

                if (lastHit.Collider != null)
                {
                    to = lastHit.Point;
                }
                else
                {
                    logic.Trajectory.Sample(logic.Trajectory.Length, out to, out _);
                }

                HashSet<TacticalActorBase> hit = new HashSet<TacticalActorBase>();
                DamageAccumulation accumulation = DamageAccumRef(logic);
                List<DamageAccumulation.TargetData> targets = accumulation != null ? TargetsDataRef(accumulation) : null;

                if (targets != null)
                {
                    foreach (DamageAccumulation.TargetData data in targets)
                    {
                        TacticalActorBase target = data?.Target?.GetActor();

                        if (target != null)
                        {
                            hit.Add(target);
                        }
                    }
                }

                TacticalActorBase struck = lastHit.Collider != null ? lastHit.Collider.GetComponentInParent<TacticalActorBase>() : null;

                if (struck != null)
                {
                    hit.Add(struck);
                }

                foreach (TacticalActor actor in shooter.TacticalLevel.Map.GetActors<TacticalActor>(a => a.IsAlive && a != shooter))
                {
                    if (hit.Contains(actor) || actor.RelationTo(shooter) != FactionRelation.Enemy)
                    {
                        continue;
                    }

                    float agentRadius = actor.NavigationComponent != null ? actor.NavigationComponent.AgentNavSettings.AgentRadius : 0.5f;
                    float reach = SuppressionSettings.NearMissRadius + Mathf.Max(0f, agentRadius - 0.5f);
                    Vector3 feet = actor.Pos;
                    Vector3 head = feet + Vector3.up * Mathf.Max(1.8f, agentRadius * 2f);

                    float distanceSqr = SegmentDistanceSqr(from, to, feet, head);

                    if (distanceSqr <= reach * reach)
                    {
                        RegisterSuppressionEvent(actor, weapon, 1f, $"near miss {Mathf.Sqrt(distanceSqr):0.0}m");
                    }
                }

                return hit.OfType<TacticalActor>().ToList();
            }

            /// <summary>
            /// Whom a projectile hit, and who of them took damage from it. A round that strikes what a soldier holds damages
            /// the item, not the soldier, and it was no near miss either: 3 of 12 rounds at Ruth went into their rifle and
            /// counted for nothing (user, 2026-12-25).
            /// </summary>
            private sealed class Impact
            {
                internal List<TacticalActor> Hit;
                internal readonly HashSet<TacticalActor> Counted = new HashSet<TacticalActor>();
                internal Impact Outer;
            }

            private static Impact _impact;

            /// <summary>Squared shortest distance between segments p1-q1 and p2-q2.</summary>
            private static float SegmentDistanceSqr(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
            {
                Vector3 d1 = q1 - p1;
                Vector3 d2 = q2 - p2;
                Vector3 r = p1 - p2;
                float a = Vector3.Dot(d1, d1);
                float e = Vector3.Dot(d2, d2);
                float f = Vector3.Dot(d2, r);
                float s;
                float t;

                if (a <= 1e-6f && e <= 1e-6f)
                {
                    return r.sqrMagnitude;
                }

                if (a <= 1e-6f)
                {
                    s = 0f;
                    t = Mathf.Clamp01(f / e);
                }
                else
                {
                    float c = Vector3.Dot(d1, r);

                    if (e <= 1e-6f)
                    {
                        t = 0f;
                        s = Mathf.Clamp01(-c / a);
                    }
                    else
                    {
                        float b = Vector3.Dot(d1, d2);
                        float denom = a * e - b * b;
                        s = denom > 1e-6f ? Mathf.Clamp01((b * f - c * e) / denom) : 0f;
                        t = (b * s + f) / e;

                        if (t < 0f)
                        {
                            t = 0f;
                            s = Mathf.Clamp01(-c / a);
                        }
                        else if (t > 1f)
                        {
                            t = 1f;
                            s = Mathf.Clamp01((b - c) / a);
                        }
                    }
                }

                return ((p1 + d1 * s) - (p2 + d2 * t)).sqrMagnitude;
            }

            private static bool ShouldApplyImmediatePenalty(TacticalActor actor)
            {
                TacticalLevelController level = actor?.TacticalLevel;
                if (level == null)
                {
                    return false;
                }

                TacticalFaction currentFaction = level.CurrentFaction;
                if (currentFaction == null || currentFaction != actor.TacticalFaction)
                {
                    return false;
                }

                if (!level.TurnIsPlaying || !currentFaction.IsPlayingTurn)
                {
                    return false;
                }

                return true;
            }

            private static void UpdateSuppressionStatus(TacticalActor actor, ActorSuppressionState state)
            {
                if (actor == null)
                {
                    return;
                }

                SuppressionLevel pendingLevel = SuppressionSettings.GetPenaltyFor(state.Tracker.PendingSuppression, actor).Level;
                SuppressionLevel desiredLevel = (SuppressionLevel)Mathf.Max((int)pendingLevel, (int)state.CurrentLevel);

                MaintainSuppressionPose(actor, state, desiredLevel);

                StatusComponent statusComponent = actor.Status;
                if (statusComponent == null)
                {
                    state.DisplayedLevel = SuppressionLevel.None;
                    return;
                }

                if (state.DisplayedLevel != SuppressionLevel.None)
                {
                    TacStatusDef cachedDef = SuppressionStatuses.GetStatusDef(state.DisplayedLevel);
                    if (cachedDef != null && !statusComponent.HasStatus(cachedDef))
                    {
                        state.DisplayedLevel = SuppressionLevel.None;
                    }
                }

                if (state.DisplayedLevel == desiredLevel)
                {
                    return;
                }

                if (state.DisplayedLevel != SuppressionLevel.None)
                {
                    TacStatusDef previousDef = SuppressionStatuses.GetStatusDef(state.DisplayedLevel);
                    if (previousDef != null)
                    {
                        TacStatus previousStatus = statusComponent.GetStatus<TacStatus>(previousDef);
                        if (previousStatus != null)
                        {
                            statusComponent.UnapplyStatus(previousStatus);
                        }
                    }
                }

                if (desiredLevel != SuppressionLevel.None)
                {
                    TacStatusDef desiredDef = SuppressionStatuses.GetStatusDef(desiredLevel);
                    if (desiredDef != null)
                    {
                        statusComponent.ApplyStatus(desiredDef, StatusSource);
                    }
                }

                state.DisplayedLevel = desiredLevel;
            }

            private static void MaintainSuppressionPose(TacticalActor actor, ActorSuppressionState state, SuppressionLevel desiredLevel)
            {
                if (actor == null || !actor.IsAlive)
                {
                    state.ForcedPose = null;
                    return;
                }

                IdleAbility idleAbility = actor.IdleAbility;
                if (idleAbility == null)
                {
                    state.ForcedPose = null;
                    return;
                }

                bool shouldKneel = desiredLevel != SuppressionLevel.None;
                if (shouldKneel)
                {
                    CoverPose pose;
                    if (!state.ForcedPose.HasValue || NeedsPoseRefresh(actor, state.ForcedPose.Value))
                    {
                        pose = CreateSuppressionPose(actor);
                        state.ForcedPose = pose;
                    }
                    else
                    {
                        pose = state.ForcedPose.Value;
                    }

                    idleAbility.ForceRefresh(false, pose);
                }
                else if (state.ForcedPose.HasValue)
                {
                    state.ForcedPose = null;
                    idleAbility.ForceRefresh(false, null);
                }
            }

            private static bool NeedsPoseRefresh(TacticalActor actor, CoverPose pose)
            {
                Vector3 actorPos = actor.Pos;
                Vector3 diff = actorPos - pose.GridPos;
                diff.y = 0f;
                if (diff.sqrMagnitude > 0.01f)
                {
                    return true;
                }

                Vector3 currentForward = GetActorForward(actor);
                if (currentForward.sqrMagnitude < 0.0001f)
                {
                    return false;
                }

                return Vector3.Dot(currentForward, pose.FaceDir) < 0.99f;
            }

            private static CoverPose CreateSuppressionPose(TacticalActor actor)
            {
                Vector3 forward = GetActorForward(actor);
                if (forward.sqrMagnitude < 0.0001f)
                {
                    forward = Vector3.forward;
                }
                forward.Normalize();

                CoverInfo coverInfo = CoverInfo.NoCover;
                coverInfo.CoverType = CoverType.Low;
                coverInfo.DirectionFromSource = -forward;

                return new CoverPose
                {
                    CoverInfo = coverInfo,
                    FaceDir = forward,
                    GridPos = actor.Pos,
                    LookAtTarget = null,
                    LookAtUsedWeapon = null
                };
            }

            private static Vector3 GetActorForward(TacticalActor actor)
            {
                Vector3 forward = Vector3.forward;
                Transform transform = actor?.transform;
                if (transform != null)
                {
                    forward = transform.forward;
                }

                forward.y = 0f;
                if (forward.sqrMagnitude < 1E-06f)
                {
                    forward = Vector3.forward;
                }

                return forward.normalized;
            }

            private static void RegisterDirectHitSuppression(TacticalActor actor, DamageResult damageResult)
            {
                Weapon weapon = TacUtil.GetSourceOfType<Weapon>(damageResult.Source);
                RegisterSuppressionEvent(actor, weapon, 1f);
                _impact?.Counted.Add(actor);
            }

            internal static bool IsSuppressionExcluded(TacticalActor actor)
            {
                if (actor == null)
                {
                    return true;
                }

                if (actor.ActorDef?.name == "Oilcrab_ActorDef" || actor.ActorDef?.name == "Oilfish_ActorDef")
                {
                    return true;
                }

                return UmbraClassTag != null && actor.GameTags != null && actor.GameTags.Contains(UmbraClassTag);
            }

            [HarmonyPatch]
            private static class Patches
            {
                [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.StartTurn))]
                private static class TacticalActor_StartTurn_Patch
                {
                    private static void Postfix(TacticalActor __instance)
                    {
                        if (!IsSuppressionEnabled) return;
                        ApplySuppressionPenalty(__instance);
                    }
                }

                [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.ForceRestartTurn))]
                private static class TacticalActor_ForceRestartTurn_Patch
                {
                    private static void Postfix(TacticalActor __instance)
                    {
                        if (!IsSuppressionEnabled) return;
                        ApplySuppressionPenalty(__instance);
                    }
                }

                [HarmonyPatch(typeof(TacticalActor), "ApplyDamageInternal")] //VERIFIED
                private static class TacticalActor_ApplyDamageInternal_Patch
                {
                    private static void Postfix(TacticalActor __instance, DamageResult damageResult)
                    {
                        if (!IsSuppressionEnabled) return;
                        RegisterDirectHitSuppression(__instance, damageResult);
                    }
                }

                // A prefix: OnTrajectoryEnd applies the damage and then clears the accumulation that says whom it hit.
                [HarmonyPatch(typeof(ProjectileLogic), "OnTrajectoryEnd")]
                private static class ProjectileLogic_OnTrajectoryEnd_Patch
                {
                    private static void Prefix(ProjectileLogic __instance, CastHit lastHit, ref Impact __state)
                    {
                        try
                        {
                            if (!IsSuppressionEnabled) return;
                            List<TacticalActor> hit = RegisterPassBySuppression(__instance, lastHit);

                            if (hit != null && hit.Count > 0)
                            {
                                __state = new Impact { Hit = hit, Outer = _impact };
                                _impact = __state;
                            }
                        }
                        catch (Exception e)
                        {
                            TFTVLogger.Error(e);
                        }
                    }

                    private static void Postfix(ProjectileLogic __instance, Impact __state)
                    {
                        if (__state == null)
                        {
                            return;
                        }

                        _impact = __state.Outer;

                        try
                        {
                            foreach (TacticalActor actor in __state.Hit.Where(a => !__state.Counted.Contains(a)))
                            {
                                RegisterSuppressionEvent(actor, __instance.Weapon, 1f, "hit on what it holds");
                            }
                        }
                        catch (Exception e)
                        {
                            TFTVLogger.Error(e);
                        }
                    }
                }

                [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.EndTurn))]
                private static class TacticalActor_EndTurn_Patch
                {
                    private static void Postfix(TacticalActor __instance)
                    {
                        if (!IsSuppressionEnabled) return;
                        ClearSuppression(__instance);
                    }
                }
            }
        }

        /// <summary>
        /// Static configuration used by the suppression system.
        /// </summary>
        public static class SuppressionSettings
        {
            public const float LightSuppressionThreshold = 5f;
            public const float ModerateSuppressionThreshold = 10f;
            public const float HeavySuppressionThreshold = 15f;

            public const float LightSuppressionPenalty = 0.125f;
            public const float ModerateSuppressionPenalty = 0.25f;
            public const float HeavySuppressionPenalty = 0.375f;

            public const float MaxSuppressionPoints = HeavySuppressionThreshold;

            /// <summary>
            /// How close (world units) a projectile's path must pass to an enemy's body to suppress it.
            /// </summary>
            public const float NearMissRadius = 1.5f;

            /// <summary>
            /// Calculates the penalty that should be applied for the provided suppression amount.
            /// </summary>
            public static SuppressionPenalty GetPenaltyFor(float suppressionPoints, TacticalActor actor = null)
            {
                float multiplier = GetThresholdMultiplier(actor);
                float heavyThreshold = HeavySuppressionThreshold * multiplier;
                float moderateThreshold = ModerateSuppressionThreshold * multiplier;
                float lightThreshold = LightSuppressionThreshold * multiplier;

                if (suppressionPoints >= heavyThreshold)
                {
                    return new SuppressionPenalty(SuppressionLevel.Heavy, HeavySuppressionPenalty);
                }

                if (suppressionPoints >= moderateThreshold)
                {
                    return new SuppressionPenalty(SuppressionLevel.Moderate, ModerateSuppressionPenalty);
                }

                if (suppressionPoints >= lightThreshold)
                {
                    return new SuppressionPenalty(SuppressionLevel.Light, LightSuppressionPenalty);
                }

                return SuppressionPenalty.None;
            }

            /// <summary>
            /// Returns the penalty fraction associated with the specified level.
            /// </summary>
            public static float GetPenaltyFraction(SuppressionLevel level)
            {
                switch (level)
                {
                    case SuppressionLevel.Light:
                        return LightSuppressionPenalty;
                    case SuppressionLevel.Moderate:
                        return ModerateSuppressionPenalty;
                    case SuppressionLevel.Heavy:
                        return HeavySuppressionPenalty;
                    default:
                        return 0f;
                }
            }

            /// <summary>
            /// Returns the maximum suppression that should be stored for the supplied actor.
            /// </summary>
            public static float GetMaxSuppressionFor(TacticalActor actor)
            {
                return HeavySuppressionThreshold * GetThresholdMultiplier(actor);
            }

            /// <summary>
            /// Clamps the incoming value to the maximum allowed suppression.
            /// </summary>
            public static float ClampSuppression(float value, TacticalActor actor = null)
            {
                float maxSuppression = GetMaxSuppressionFor(actor);
                return Mathf.Clamp(value, 0f, maxSuppression);
            }

            internal static float GetThresholdMultiplierFor(TacticalActor actor)
            {
                return GetThresholdMultiplier(actor);
            }

            private static float GetThresholdMultiplier(TacticalActor actor)
            {
                NavMeshNavigationComponent navMeshNavigationComponent = actor?.NavigationComponent as NavMeshNavigationComponent;
                if (navMeshNavigationComponent != null)
                {
                    float agentRadius = navMeshNavigationComponent.AgentNavSettings.AgentRadius;
                    if (agentRadius > 2f)
                    {
                        return 3f;
                    }

                    if (agentRadius > 1f)
                    {
                        return 2f;
                    }
                }

                return 1f;
            }
        }

        /// <summary>
        /// Provides runtime status definitions that mirror the three suppression tiers.
        /// </summary>
        public static class SuppressionStatuses
        {
            /// <summary>
            /// Tac status shown when an actor is lightly suppressed.
            /// </summary>
            public static TacStatusDef LightSuppressionStatus { get; } = CreateStatus(0,
                "{8214A4CE-DDA3-4059-9EEB-FE3BD22DE960}", "{0C8B14A3-2F02-4DAC-BE47-4A80A39366BC}");

            /// <summary>
            /// Tac status shown when an actor is moderately suppressed.
            /// </summary>
            public static TacStatusDef ModerateSuppressionStatus { get; } = CreateStatus(1,
                "{86BC2CB1-FA02-42B5-A987-7F754AEEC0EB}", "{F49EEACA-D08D-4BFF-ABBC-513F75D860B0}");

            /// <summary>
            /// Tac status shown when an actor is heavily suppressed.
            /// </summary>
            public static TacStatusDef HeavySuppressionStatus { get; } = CreateStatus(2,
                "{A7AF311C-22C6-44D8-95D7-6A9DFFF78C10}", "{C4D48E1F-7519-4EB8-87F4-13FAB6826EE3}");

            /// <summary>
            /// Returns the status definition that corresponds to the provided suppression level.
            /// </summary>
            public static TacStatusDef GetStatusDef(SuppressionLevel level)
            {
                switch (level)
                {
                    case SuppressionLevel.Light:
                        return LightSuppressionStatus;
                    case SuppressionLevel.Moderate:
                        return ModerateSuppressionStatus;
                    case SuppressionLevel.Heavy:
                        return HeavySuppressionStatus;
                    default:
                        return null;
                }
            }

            private static TacStatusDef CreateStatus(int level, string guid0, string guid1)
            {


                string name = $"TFTV_SUPPRESSION_STATUS";
                string locKeyName = $"{name}_{level}_NAME";
                string locKeyDesc = $"{name}_{level}_DESC";
                Sprite icon = Helper.CreateSpriteFromImageFile($"Suppression_{level}.png");

                DamageMultiplierStatusDef sourceStatus = DefCache.GetDef<DamageMultiplierStatusDef>("BionicResistances_StatusDef");
                DamageMultiplierStatusDef newStatus = Helper.CreateDefFromClone(sourceStatus, guid0, name);
                newStatus.Visuals = Helper.CreateDefFromClone(sourceStatus.Visuals, guid1, name);
                newStatus.Visuals.DisplayName1.LocalizationKey = locKeyName;
                newStatus.Visuals.Description.LocalizationKey = locKeyDesc;
                newStatus.Visuals.LargeIcon = icon;
                newStatus.Visuals.SmallIcon = icon;
                newStatus.DamageTypeDefs = new DamageTypeBaseEffectDef[] { };
                newStatus.Multiplier = 1;
                newStatus.DurationTurns = 0;
                newStatus.EffectName = $"{name}_{level}";
                newStatus.VisibleOnHealthbar = TacStatusDef.HealthBarVisibility.AlwaysVisible;
                newStatus.VisibleOnPassiveBar = true;
                newStatus.VisibleOnStatusScreen = TacStatusDef.StatusScreenVisibility.VisibleOnStatusesList;
                newStatus.ExpireOnEndOfTurn = true;

                return newStatus;
            }
        }

        /// <summary>
        /// Keeps track of suppression events accumulated against a specific actor.
        /// </summary>
        [Serializable]
        public class SuppressionTracker
        {
            private float _pendingSuppression;

            /// <summary>
            /// Registers a suppression event caused by the provided weapon.
            /// </summary>
            public void RegisterEvent(TacticalActor actor, Weapon weapon, float weight)
            {
                if (weight <= 0f)
                {
                    return;
                }

                float contribution = weight;

                //  TFTVLogger.Always($"{actor?.name} {weapon?.DisplayName} {weight}");

                if (weapon != null)
                {


                    WeaponDef weaponDef = weapon.WeaponDef;
                    if (weaponDef != null && weaponDef.DamagePayload.ProjectilesPerShot > 1)
                    {
                        contribution = Mathf.Min(contribution / weaponDef.DamagePayload.ProjectilesPerShot, 1f);
                        //  TFTVLogger.Always($"{actor?.name} {weapon?.DisplayName} {contribution}");
                    }
                }

                if (contribution <= 0f)
                {
                    return;
                }

                //TFTVLogger.Always($"_pendingSuppression: {_pendingSuppression} contribution: {contribution}");
                float newValue = _pendingSuppression + contribution;

                _pendingSuppression = SuppressionSettings.ClampSuppression(newValue, actor);
            }

            /// <summary>
            /// Consumes the currently accumulated suppression, returning the penalty to apply.
            /// </summary>
            public SuppressionPenalty ConsumePendingPenalty(TacticalActor actor)
            {
                if (_pendingSuppression <= 0f)
                {
                    return SuppressionPenalty.None;
                }

                SuppressionPenalty penalty = SuppressionSettings.GetPenaltyFor(_pendingSuppression, actor);
                _pendingSuppression = 0f;

                return penalty;
            }

            /// <summary>
            /// Clears all accumulated suppression without applying any penalty.
            /// </summary>
            public void Clear()
            {
                _pendingSuppression = 0f;
            }

            /// <summary>
            /// Returns the current suppression before it is consumed.
            /// </summary>
            public float PendingSuppression => _pendingSuppression;
        }
    }
}