using Base.Levels;
using PhoenixPoint.Common.Core;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla bug: a bullet fired at an enemy right next to the shooter can pass through it without a hit.
    ///
    /// ProjectileLogic.ProjectileFlight starts each bullet at the muzzle. It checks the muzzle once with a 1 cm
    /// overlap sphere (InitialPositionOverlapCheck), then casts lines forward from it. A line cast does not hit a
    /// collider it starts inside, and a 1 cm overlap does not find a mesh collider the point sits inside (only its
    /// surface counts). So when the barrel already reaches into or past the target, nothing between the shooter
    /// and the muzzle is ever checked, and the burst flies on through.
    ///
    /// Seen 2026-12-11 (tester log): a New Jericho Heavy diagonally next to an Arthron Shieldbearer Alpha (shield
    /// planted) fired 12 gauss rounds at its pincer from 1.2 m. None hit anything, and every one passed within
    /// 0.3 m of the Arthron's centre line. Shots at 1.6-3 m hit about as often as longer ones in the testers' logs.
    ///
    /// Fix: when the vanilla muzzle check finds nothing, cast from the shooter's centre line, at muzzle height, out
    /// to the muzzle. If that crosses a collider of an enemy of the shooter, the bullet hits it there, as the
    /// vanilla muzzle check would have. Walls on that stretch are ignored (the barrel poking past cover still shoots
    /// as before), and so are friends and neutrals, so this adds no friendly fire.
    ///
    /// [PointBlank] logs each bullet fired with an enemy within 2.5 m of the muzzle: where it started and ended,
    /// what it hit, and which of the enemy's colliders the first 3 m of its path crosses or starts inside.
    /// </summary>
    internal static class PointBlankShotFix
    {
        private const float LogRadius = 2.5f;
        private const float PathProbeLength = 3f;
        private const int MaxLogsPerShot = 20;

        private static readonly Func<ProjectileLogic, CastHit, Vector3, bool> OnProjectileHit =
            AccessTools.MethodDelegate<Func<ProjectileLogic, CastHit, Vector3, bool>>(AccessTools.Method(typeof(ProjectileLogic), "OnProjectileHit"));

        /// <summary>The muzzle hit the fix counted, per bullet, for the log at the end of its flight.</summary>
        private static readonly Dictionary<ProjectileLogic, string> Counted = new Dictionary<ProjectileLogic, string>();

        private static int _logsThisFrame;
        private static int _logFrame = -1;

        private static int ShotMask()
        {
            return PhoenixPoint.Common.Utils.UnityLayers.Characters.Mask | PhoenixPoint.Common.Utils.UnityLayers.BlockingAll.value;
        }

        private static bool IsEnemyPart(Collider collider, TacticalActor shooter, out TacticalActor owner)
        {
            owner = collider != null ? collider.GetComponentInParent<TacticalActorBase>() as TacticalActor : null;
            return owner != null && owner != shooter && owner.IsAlive && owner.RelationTo(shooter) == FactionRelation.Enemy;
        }

        /// <summary>
        /// The enemy collider between the shooter's centre line and the muzzle, nearest the muzzle: the one the barrel
        /// is in or reaches past.
        /// </summary>
        private static bool TryFindPartBehindMuzzle(TacticalActor shooter, Vector3 muzzle, out RaycastHit found, out TacticalActor owner)
        {
            found = default;
            owner = null;

            Vector3 origin = new Vector3(shooter.Pos.x, muzzle.y, shooter.Pos.z);
            Vector3 delta = muzzle - origin;
            float length = delta.magnitude;

            if (length < 0.05f)
            {
                return false;
            }

            float best = -1f;

            foreach (RaycastHit hit in Physics.RaycastAll(origin, delta / length, length, ShotMask(), QueryTriggerInteraction.Ignore))
            {
                if (hit.distance > best && IsEnemyPart(hit.collider, shooter, out TacticalActor hitOwner))
                {
                    best = hit.distance;
                    found = hit;
                    owner = hitOwner;
                }
            }

            return best >= 0f;
        }

        [HarmonyPatch(typeof(ProjectileLogic), "InitialPositionOverlapCheck")]
        internal static class ProjectileLogic_InitialPositionOverlapCheck_PointBlank_Patch
        {
            private static void Postfix(ProjectileLogic __instance, Vector3 pos, Vector3 dir, ref CastHit lastHit, ref bool __result)
            {
                try
                {
                    if (__result || __instance == null || __instance.IsSimulation || OnProjectileHit == null)
                    {
                        return;
                    }

                    TacticalActor shooter = __instance.TacticalActor;

                    if (shooter == null || !TryFindPartBehindMuzzle(shooter, pos, out RaycastHit found, out TacticalActor owner))
                    {
                        return;
                    }

                    CastHit hit = new CastHit { Collider = found.collider, Point = found.point, Normal = -dir };
                    __result = OnProjectileHit(__instance, hit, dir);
                    lastHit = hit;

                    if (Counted.Count > 200)
                    {
                        Counted.Clear();
                    }

                    Counted[__instance] = $"{owner.DisplayName} {found.collider.name} at {found.point}, {Vector3.Distance(found.point, pos):0.00} m behind the muzzle (stops: {__result})";
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        // A prefix: OnTrajectoryEnd applies the damage and then clears the accumulation that says whom it hit.
        [HarmonyPatch(typeof(ProjectileLogic), "OnTrajectoryEnd")]
        internal static class ProjectileLogic_OnTrajectoryEnd_PointBlank_Patch
        {
            private static void Prefix(ProjectileLogic __instance, CastHit lastHit)
            {
                try
                {
                    string counted = null;

                    if (__instance != null && Counted.TryGetValue(__instance, out counted))
                    {
                        Counted.Remove(__instance);
                    }

                    if (__instance == null || __instance.IsSimulation || __instance.Trajectory == null)
                    {
                        return;
                    }

                    TacticalActor shooter = __instance.TacticalActor;

                    if (shooter?.TacticalLevel?.Map == null)
                    {
                        return;
                    }

                    __instance.Trajectory.Sample(0f, out Vector3 muzzle, out Vector3 startDir);

                    List<TacticalActor> near = shooter.TacticalLevel.Map.GetActors<TacticalActor>(a => a.IsAlive && a != shooter
                        && a.RelationTo(shooter) == FactionRelation.Enemy
                        && Vector2.Distance(new Vector2(a.Pos.x, a.Pos.z), new Vector2(muzzle.x, muzzle.z)) <= LogRadius).ToList();

                    if (near.Count == 0)
                    {
                        return;
                    }

                    if (_logFrame != Time.frameCount)
                    {
                        _logFrame = Time.frameCount;
                        _logsThisFrame = 0;
                    }

                    if (++_logsThisFrame > MaxLogsPerShot)
                    {
                        return;
                    }

                    Vector3 end;
                    if (lastHit.Collider != null)
                    {
                        end = lastHit.Point;
                    }
                    else
                    {
                        __instance.Trajectory.Sample(__instance.Trajectory.Length, out end, out _);
                    }

                    StringBuilder sb = new StringBuilder();
                    sb.Append($"[PointBlank] {shooter.DisplayName} {__instance.Weapon?.WeaponDef?.name}: muzzle {muzzle} ({Vector2.Distance(new Vector2(shooter.Pos.x, shooter.Pos.z), new Vector2(muzzle.x, muzzle.z)):0.00} m from its centre line), ");
                    sb.Append($"ends {end} ({Vector3.Distance(muzzle, end):0.0} m on), last hit ");
                    sb.Append(lastHit.Collider != null
                        ? $"{lastHit.Collider.GetComponentInParent<TacticalActorBase>()?.DisplayName ?? "level"} {lastHit.Collider.name}"
                        : "nothing");

                    if (counted != null)
                    {
                        sb.Append($"; counted at the muzzle: {counted}");
                    }

                    Vector3 dir = startDir.sqrMagnitude > 0.0001f ? startDir.normalized : (end - muzzle).normalized;
                    Collider[] crossed = Physics.OverlapCapsule(muzzle, muzzle + dir * PathProbeLength, 0.02f, ShotMask(), QueryTriggerInteraction.Ignore);

                    foreach (TacticalActor enemy in near)
                    {
                        sb.Append($"\n   {enemy.DisplayName} at {enemy.Pos}, {Vector2.Distance(new Vector2(enemy.Pos.x, enemy.Pos.z), new Vector2(muzzle.x, muzzle.z)):0.00} m from the muzzle; path crosses: ");

                        List<string> parts = new List<string>();

                        foreach (Collider c in crossed)
                        {
                            if (c == null || c.GetComponentInParent<TacticalActorBase>() != enemy)
                            {
                                continue;
                            }

                            string kind = c is MeshCollider mesh ? (mesh.convex ? "convex mesh" : "mesh") : c.GetType().Name.Replace("Collider", "").ToLowerInvariant();
                            bool inside = c.bounds.Contains(muzzle);
                            parts.Add($"{c.name} ({kind}, layer {LayerMask.LayerToName(c.gameObject.layer)}, bounds {c.bounds.min}-{c.bounds.max}{(inside ? ", muzzle inside its bounds" : "")})");
                        }

                        sb.Append(parts.Count > 0 ? string.Join("; ", parts) : "none");
                    }

                    TFTVLogger.Always(sb.ToString());
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
