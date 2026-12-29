using Base.Entities;
using Base.Levels;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla bug: shots can't pass between the steps of Synedrion's open staircases.
    ///
    /// Besides a collider per step and per support, those stairs (SYN_Floor_Stairs_4x2_B and its flipped copy) carry
    /// "Ramp_COL": a thin slab running diagonally from the bottom step to the top (3.6 m long, 2.4 m high), the smooth
    /// surface units walk up. It is on a walkable layer, so it is in every shot's blocking mask, and any line through
    /// the gaps between the steps crosses it. Free aim would not take a Triton's arm seen through the steps as a
    /// target, and the shot hit the stairs (playtest 2026-12-01).
    ///
    /// The ramps are recorded at tactical start and left out of two filters. They stay where they are for walking and
    /// navigation, and shots still hit the steps and supports themselves.
    ///  - TacticalMap.IgnoreNonVisibleActors: line of fire, damage prediction bullets, the free-aim part picker, blasts.
    ///  - PerceptionComponent.IgnoreSelfFilter: what real bullets in flight cast with (ProjectileLogic.ProjectileFlight
    ///    uses it instead of the visibility filter when the bullet is not a simulation). With only the first filter
    ///    patched, aiming took the target and the real bullet still hit the ramp (shot log 2026-12-01).
    ///
    /// The Renderforge mod (1.7.0) answers TacticalMap.IgnoreMeAndNonVisibleActors, which hands the first filter out, with
    /// one of its own that never asks IgnoreNonVisibleActors: aiming saw the ramps and the filled holes again. Whatever
    /// filter another mod puts there is wrapped too (audit 2026-12-28; reported to its author the same day).
    /// </summary>
    internal static class StairRampShotFix
    {
        private const string RampName = "Ramp_COL";

        /// <summary>Instance ids of the stair ramp colliders and of their transforms.</summary>
        private static readonly HashSet<int> Ramps = new HashSet<int>();

        /// <summary>Each perception's own ignore-self filter, wrapped to also leave out the ramps.</summary>
        private static readonly ConditionalWeakTable<Func<CastResult, bool>, Func<CastResult, bool>> WrappedSelfFilters =
            new ConditionalWeakTable<Func<CastResult, bool>, Func<CastResult, bool>>();

        private static int _lastLoggedFrame = -1;
        private static int _passLogs;

        internal static void RecordRamps()
        {
            try
            {
                Ramps.Clear();
                _passLogs = 0;
                int count = 0;

                foreach (Collider collider in UnityEngine.Object.FindObjectsOfType<Collider>())
                {
                    if (collider == null || collider.name != RampName || !InStaircase(collider.transform))
                    {
                        continue;
                    }

                    Ramps.Add(collider.GetInstanceID());
                    Ramps.Add(collider.transform.GetInstanceID());
                    count++;
                }

                if (count > 0)
                {
                    TFTVLogger.Always($"[StairRamps] {count} staircase ramp(s) left out of shot checks");
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static bool InStaircase(Transform t)
        {
            for (Transform p = t.parent; p != null; p = p.parent)
            {
                if (p.name.IndexOf("Stairs", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsRamp(Collider c)
        {
            return Ramps.Count > 0 && c != null && Ramps.Contains(c.GetInstanceID());
        }

        private static Func<CastResult, bool> WrapSelfFilter(Func<CastResult, bool> filter)
        {
            return r =>
            {
                if (IsRamp(r.Collider))
                {
                    if (_lastLoggedFrame != Time.frameCount && _passLogs < 30)
                    {
                        _lastLoggedFrame = Time.frameCount;
                        _passLogs++;
                        TFTVLogger.Always($"[StairRamps] cast passed through {r.Collider.transform.parent?.name}/{r.Collider.name}");
                    }

                    return false;
                }

                // Holes in cut-out props (wire fences): see CutoutShots.
                if (CutoutShots.IsHole(r))
                {
                    return false;
                }

                return filter(r);
            };
        }

        [HarmonyPatch(typeof(PerceptionComponent), nameof(PerceptionComponent.IgnoreSelfFilter), MethodType.Getter)]
        internal static class PerceptionComponent_IgnoreSelfFilter_StairRamps_Patch
        {
            private static void Postfix(PerceptionComponent __instance, ref Func<CastResult, bool> __result)
            {
                try
                {
                    if (Ramps.Count == 0 && !CutoutShots.Any || __result == null || !(__instance is TacticalPerception))
                    {
                        return;
                    }

                    __result = WrappedSelfFilters.GetValue(__result, WrapSelfFilter);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(TacticalMap), nameof(TacticalMap.IgnoreNonVisibleActors), new Type[] { typeof(TacticalActorBase), typeof(Collider) })]
        internal static class TacticalMap_IgnoreNonVisibleActors_Collider_StairRamps_Patch
        {
            private static void Postfix(Collider c, ref bool __result)
            {
                if (__result && IsRamp(c))
                {
                    __result = false;
                }
            }
        }

        [HarmonyPatch(typeof(TacticalMap), nameof(TacticalMap.IgnoreNonVisibleActors), new Type[] { typeof(TacticalActorBase), typeof(CastResult) })]
        internal static class TacticalMap_IgnoreNonVisibleActors_CastResult_StairRamps_Patch
        {
            private static void Postfix(CastResult r, ref bool __result)
            {
                if (__result && PassesThrough(r))
                {
                    __result = false;
                }
            }
        }

        private static bool PassesThrough(CastResult r)
        {
            return Ramps.Count > 0 && r.Transform != null && Ramps.Contains(r.Transform.GetInstanceID())
                || CutoutShots.Any && CutoutShots.IsHole(r);
        }

        /// <summary>Filters other mods hand out instead of the game's, wrapped to also leave out ramps and holes.</summary>
        private static readonly ConditionalWeakTable<Func<CastResult, bool>, Func<CastResult, bool>> WrappedForeignFilters =
            new ConditionalWeakTable<Func<CastResult, bool>, Func<CastResult, bool>>();

        private static bool _foreignLogged;

        /// <summary>The compiler's class behind the game's own filter.</summary>
        private static Type _gameFilter;

        private static Func<CastResult, bool> WrapForeignFilter(Func<CastResult, bool> filter)
        {
            if (!_foreignLogged)
            {
                _foreignLogged = true;
                TFTVLogger.Always($"[StairRamps] another mod's line of fire filter ({filter.Method.DeclaringType?.FullName}) gets the stairs and fence fixes too");
            }

            return r => filter(r) && !PassesThrough(r);
        }

        /// <summary>Runs after a prefix that skipped the game's method too. The game's own filter already has both fixes.</summary>
        [HarmonyPatch(typeof(TacticalMap), nameof(TacticalMap.IgnoreMeAndNonVisibleActors), new Type[] { typeof(TacticalActorBase), typeof(ActorComponent[]) })]
        internal static class TacticalMap_IgnoreMeAndNonVisibleActors_ForeignFilter_Patch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(ref Func<CastResult, bool> __result)
            {
                try
                {
                    if (__result == null || Ramps.Count == 0 && !CutoutShots.Any)
                    {
                        return;
                    }

                    Type owner = __result.Target?.GetType();

                    if (owner != null && (owner == _gameFilter || owner.DeclaringType == typeof(TacticalMap)))
                    {
                        _gameFilter = owner;
                        return;
                    }

                    __result = WrappedForeignFilters.GetValue(__result, WrapForeignFilter);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
