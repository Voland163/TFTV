using Base.Entities;
using Base.Entities.Effects;
using Base.Levels;
using HarmonyLib;
using PhoenixPoint.Common.Levels.ActorDeployment;
using PhoenixPoint.Common.Utils;
using PhoenixPoint.Tactical;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Effects.DamageTypes;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// A spider drone launcher shot that spends its charge and leaves no drone (reported 2026-12-24, as old as the game).
    ///
    /// SpawnActorEffect takes the grid square the shot landed on and gives up without a word when a drone can't stand there:
    /// against a wall, on a prop, at an edge. A drone that starts in the air (the shot hit somebody) is deleted when
    /// there is no free square to fall to, and hitting something without the expected attachment point throws.
    ///
    /// Vanilla still has the first go. When no drone came of it, the effect is applied once more at the nearest square to
    /// the impact where one can stand, one in the open from the impact if there is any. The worms a Chiron
    /// launches go through the same effect and get the same second go (2026-12-26).
    /// </summary>
    internal static class SpiderDroneSpawn
    {
        private const float SearchRadius = 3.5f;
        private const float MaxRise = 1.2f;
        private const int FloorsPerColumn = 3;

        /// <summary>The effect takes anybody within this height of the square for somebody that was hit.</summary>
        private const float ActorCheckHeight = 1.2f;

        private static readonly MethodInfo OnApply = AccessTools.Method(typeof(SpawnActorEffect), "OnApply");
        private static bool _again;

        private static bool IsDrone(SpawnActorEffect effect)
        {
            string name = effect?.SpawnActorEffectDef?.TacActorDef?.name;
            return name != null && (name.IndexOf("SpiderDrone", StringComparison.Ordinal) >= 0 || name.IndexOf("worm", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static string Name(SpawnActorEffect effect) => effect.SpawnActorEffectDef.TacActorDef.name.Replace("_ActorDef", "");

        private static IEnumerable<TacticalActor> InPlay(TacticalActor shooter)
        {
            return shooter.Map.GetActors<TacticalActor>().Where(a => a != null && a.InPlay && !a.IsDead);
        }

        private static bool FindSpot(TacticalActor shooter, SpawnActorEffect effect, Vector3 impact, out Vector3 spot, out bool open)
        {
            spot = impact;
            open = false;

            ActorDeployData deploy = new ActorDeployData(effect.SpawnActorEffectDef.TacActorDef);
            deploy.InitializeInstanceData();
            NavMeshNavigationComponentDef nav = deploy.ComponentSetDef.Components.OfType<NavMeshNavigationComponentDef>().FirstOrDefault();
            PerceptionComponentDef perception = deploy.ComponentSetDef.Components.OfType<PerceptionComponentDef>().FirstOrDefault();
            TacticalMap map = shooter.Map;

            // Off the surface it hit, on the shooter's side of it.
            Vector3 back = shooter.Pos - impact;
            back.y = 0f;
            Vector3 from = impact + (back.sqrMagnitude > 0.01f ? back.normalized * 0.35f : Vector3.zero) + Vector3.up * 0.2f;

            float best = float.MaxValue;

            foreach (Vector3 column in TacticalMap.GetPositionsInRange(TacticalMap.SnapXZToGrid(impact), 0f, SearchRadius))
            {
                Vector3 origin = new Vector3(column.x, impact.y + 1f, column.z);

                for (int i = 0; i < FloorsPerColumn; i++)
                {
                    CastResult floor = map.CastFirstFloorAt(origin, UnityLayers.FloorAllMask, null);

                    if (!floor.IsValid)
                    {
                        break;
                    }

                    Vector3 point = floor.Point;
                    origin = point - Vector3.up * 0.05f;

                    if (point.y > impact.y + MaxRise || !map.CanStandAt(nav, perception, point) || map.GetTacActorAt(point, ActorCheckHeight) != null)
                    {
                        continue;
                    }

                    bool clear = !Physics.Linecast(from, point + Vector3.up * 0.3f, UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore);
                    float distance = (new Vector2(point.x, point.z) - new Vector2(from.x, from.z)).magnitude + 0.5f * Mathf.Abs(point.y - impact.y);

                    if ((clear && !open) || (clear == open && distance < best))
                    {
                        open = clear;
                        best = distance;
                        spot = point;
                    }
                }
            }

            return best < float.MaxValue;
        }

        [HarmonyPatch(typeof(SpawnActorEffect), "OnApply")]
        internal static class SpawnActorEffect_OnApply_SpiderDroneSpawn_Patch
        {
            private static void Prefix(SpawnActorEffect __instance, EffectTarget __0, out HashSet<TacticalActor> __state)
            {
                __state = null;

                try
                {
                    if (_again || __0 == null || !IsDrone(__instance) || __instance.IsSimulation(__0)
                        || !(TacUtil.GetSourceTacticalActorBase(__instance.Source) is TacticalActor shooter))
                    {
                        return;
                    }

                    __state = new HashSet<TacticalActor>(InPlay(shooter));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static Exception Finalizer(SpawnActorEffect __instance, EffectTarget __0, HashSet<TacticalActor> __state, Exception __exception)
            {
                if (__state == null)
                {
                    return __exception;
                }

                try
                {
                    TacticalActor shooter = (TacticalActor)TacUtil.GetSourceTacticalActorBase(__instance.Source);

                    if (InPlay(shooter).Any(a => !__state.Contains(a)))
                    {
                        return __exception;
                    }

                    string why = __exception != null ? $"the game failed ({__exception.GetType().Name})" : "the game gave up on the square";

                    if (!FindSpot(shooter, __instance, __0.Position, out Vector3 spot, out bool open))
                    {
                        TFTVLogger.Always($"[SpiderDrone] {shooter.DisplayName}'s {Name(__instance)} landed at {__0.Position}: {why}, and there is no square for it within {SearchRadius:0.0} m");
                        return __exception;
                    }

                    _again = true;

                    try
                    {
                        OnApply.Invoke(__instance, new object[] { new EffectTarget { Position = spot + Vector3.up * 0.1f, Rotation = __0.Rotation } });
                    }
                    finally
                    {
                        _again = false;
                    }

                    bool there = InPlay(shooter).Any(a => !__state.Contains(a));
                    TFTVLogger.Always($"[SpiderDrone] {shooter.DisplayName}'s {Name(__instance)} landed at {__0.Position}: {why}; " +
                        $"{(there ? "put down" : "NOT put down")} at {spot}{(open ? "" : " (nothing nearer in the open)")}");

                    return there ? null : __exception;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return __exception;
                }
            }
        }
    }
}
