using Base.AI;
using Base.Core;
using HarmonyLib;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TFTV.TFTVTacticalTempo;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// Jet jump spots worked out over several frames before an AI unit decides (2026-12-21).
    ///
    /// The Myrmidons' fly-and-strike target generator (Swarmer_FlyAndStrikeAbilityZone, an AIActorRangeZoneTargetGenerator
    /// with the jet jump as its move ability) asks JetJumpAbility.GetTargetsData for every spot the unit can jump to. With
    /// nothing in the level's situation cache that is GetDefaultTargets plus CanJumpTo (a capsule cast along each flight)
    /// for every spot, all in one frame: 0.75-1.5 s stalls, 145,000-336,000 physics queries in a frame, 3.7 s over one
    /// alien turn (haven defence, 2026-12-21). The game fills that cache over frames (CacheTargetsDataOverTime, under a
    /// per-frame budget) but only for the player's units (TacSituationCache.EvaluateApplicableAbilities stops on an AI
    /// turn), so on the AI's turn every decision computed the lot at once.
    ///
    /// Here the AI unit's own pre-decision step (TacAIActor.BeforeEvaluation, where the move-range precalc already waits)
    /// runs that same fill under the AI's per-frame budget. The cache is keyed by the ability and GetTargets returns it as
    /// it is, so the generator gets the very spots it would have computed: same choices, no stall. The cache is cleared
    /// whenever an ability that changes the game starts (TacSituationCache.OnAbilityExecuting); a fill that saw a clear,
    /// or a walker start, is dropped, and none starts while a unit walks (Tactical Tempo moves units at the same time).
    /// </summary>
    internal static class TFTVAIJetJumpCache
    {
        private const string Tag = "[AI jump cache] ";
        private const int MaxLogs = 40;

        /// <summary>Times the situation cache was cleared, to tell whether a fill still holds.</summary>
        private static int _invalidations;
        private static int _logs;

        private static bool AnyWalking => AIMoves.AnyStillWalking || ConcurrentMoves.AnyWalkingOrStarting;

        [HarmonyPatch(typeof(TacSituationCache), nameof(TacSituationCache.Invalidate))]
        internal static class TacSituationCache_Invalidate_JetJumpCache_Patch
        {
            private static void Postfix()
            {
                _invalidations++;
            }
        }

        [HarmonyPatch(typeof(TacAIActor), nameof(TacAIActor.BeforeEvaluation))]
        internal static class TacAIActor_BeforeEvaluation_JetJumpCache_Patch
        {
            private static void Postfix(TacAIActor __instance, ref IEnumerator<NextUpdate> __result)
            {
                try
                {
                    TacticalActor actor = __instance?.TacticalActor;
                    JetJumpAbility jump = actor?.GetAbility<JetJumpAbility>();

                    if (jump != null && __result != null && actor.TacticalFaction != null && !actor.TacticalFaction.IsControlledByPlayer)
                    {
                        __result = ThenCache(__result, actor, jump);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static IEnumerator<NextUpdate> ThenCache(IEnumerator<NextUpdate> inner, TacticalActor actor, JetJumpAbility jump)
        {
            while (inner.MoveNext())
            {
                yield return inner.Current;
            }

            IEnumerator<NextUpdate> fill = null;
            string skipped = null;
            TacSituationCache cache = null;
            int startInvalidations = _invalidations;
            float startWall = Time.realtimeSinceStartup;
            int startFrame = Time.frameCount;
            long ticks = 0;

            try
            {
                cache = actor.TacticalLevel?.SituationCache;

                if (cache?.Cache == null || cache.Cache.ContainsKey(jump))
                {
                    yield break;
                }

                if (AnyWalking)
                {
                    skipped = "a unit is walking";
                }
                else if (!jump.IsReadyForCaching())
                {
                    yield break;
                }
                else
                {
                    fill = jump.CacheTargetsDataOverTime(new UpdateableBudgeter(actor.TacticalLevel.Timing, BudgetMs(actor)));
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                yield break;
            }

            if (fill != null)
            {
                while (true)
                {
                    bool more;
                    long start = Stopwatch.GetTimestamp();

                    try
                    {
                        more = fill.MoveNext();
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                        skipped = "failed";
                        break;
                    }
                    finally
                    {
                        ticks += Stopwatch.GetTimestamp() - start;
                    }

                    if (!more)
                    {
                        break;
                    }

                    if (_invalidations != startInvalidations || AnyWalking)
                    {
                        skipped = _invalidations != startInvalidations ? "the situation changed" : "a unit started walking";
                        break;
                    }

                    yield return fill.Current;
                }

                try
                {
                    fill.Dispose();
                }
                catch
                {
                }

                // Filled across a clear: the spots may be out of date, so the generator works them out itself.
                if (_invalidations != startInvalidations && cache.Cache.ContainsKey(jump))
                {
                    cache.Cache.Remove(jump);
                    skipped = skipped ?? "the situation changed";
                }
            }

            Log(actor, jump, cache, skipped, Time.realtimeSinceStartup - startWall, Time.frameCount - startFrame, ticks);
        }

        /// <summary>The AI's own per-frame thinking time (Tactical Tempo raises it while nothing moves), at least 5 ms.</summary>
        private static int BudgetMs(TacticalActor actor)
        {
            try
            {
                AIFaction ai = AIMoves.AIFactionOf(actor.TacticalFaction);

                if (ai != null && ai.TimeBudget > 0f)
                {
                    return Mathf.Max(5, Mathf.RoundToInt(ai.TimeBudget * 1000f));
                }
            }
            catch
            {
            }

            return 10;
        }

        private static void Log(TacticalActor actor, JetJumpAbility jump, TacSituationCache cache, string skipped, float wall, int frames, long ticks)
        {
            if (_logs >= MaxLogs)
            {
                return;
            }

            _logs++;

            try
            {
                double ms = ticks * 1000.0 / Stopwatch.Frequency;
                int spots = cache?.Cache != null && cache.Cache.TryGetValue(jump, out object value) && value is IEnumerable<TacticalAbilityTarget> targets
                    ? targets.Count() : -1;

                TFTVLogger.Always(Tag + $"{actor.DisplayName}: " + (skipped != null
                    ? $"jump spots not cached ({skipped}){(frames > 0 ? $" after {wall:0.00} s, {ms:0} ms of work" : "")}; the decision works them out itself"
                    : $"{spots} jump spots cached over {frames} frames in {wall:0.00} s ({ms:0} ms of work, {BudgetMs(actor)} ms a frame)")
                    + (_logs == MaxLogs ? " (last such line this session)" : ""));
            }
            catch
            {
            }
        }
    }
}
