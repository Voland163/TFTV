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

        /// <summary>
        /// A unit's name for the log. DisplayName throws for some units (47 times in one haven defence, every one from
        /// the pull-back's log line, Blathergut 2026-12-12), so fall back to the object's name.
        /// </summary>
        private static string NameOf(TacticalActorBase actor)
        {
            if (actor == null)
            {
                return "nobody";
            }

            try
            {
                return actor.DisplayName;
            }
            catch
            {
                return actor.name;
            }
        }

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

        /// <summary>Gap left between a pulled-back muzzle and the nearest collider of the unit it reached into.</summary>
        private const float BodyMargin = 0.15f;

        /// <summary>Targets farther than this from the shooter are never close enough for the barrel to reach them.</summary>
        private const float PullBackRange = 3f;

        /// <summary>How far past the muzzle a body surface still counts as reached (a muzzle right on the surface).</summary>
        private const float SurfaceSlack = 0.3f;

        /// <summary>How far around the centre line -> muzzle stretch other units' colliders are looked for.</summary>
        private const float FootprintSearch = 1f;

        private static readonly HashSet<string> PulledLogged = new HashSet<string>();

        /// <summary>
        /// Pull-backs logged per mission. Blathergut's nest (2026-12-14) logged 379, 300 of them from one Arthron Bane
        /// Champion while the AI weighed shots; the fix works, so the first few per mission are enough.
        /// </summary>
        private const int MaxPulledLogsPerMission = 40;
        private static int _pulledLogs;
        private static object _pulledLevel;

        /// <summary>
        /// The muzzle pulled back out of an adjacent unit. At 1 m a mind-controlled Forsaken's hand cannon had its
        /// muzzle 0.96 m in front of it, 0.09 m from the target's centre, inside its torso (playtest 2026-12-12). Free
        /// aim's camera looks along muzzle -> target, so it started out facing away; the damage prediction started
        /// inside the torso and showed nothing on the arm under the reticle; and both bullets, aimed at the arm, hit
        /// the torso the muzzle was in. The camera (UIStateFreeCam.GetCameraPosByCameraTarget), the prediction
        /// (DamagePredictor.Simulate), the bullet (Weapon.FireProjectile) and the line-of-fire checks all take this
        /// point.
        ///
        /// Now, when the target stands within <see cref="PullBackRange"/>, a line is cast from the shooter's centre
        /// line (at muzzle height) through the muzzle. If it meets a collider of another unit before the muzzle (or
        /// just past it), the muzzle is moved back along that line to <see cref="BodyMargin"/> short of it, never behind
        /// the centre line. A first try used the target's movement radius as its size; that radius read 0 for a
        /// Forsaken, so the muzzle stopped on the edge of its torso and the shot still hit the torso.
        /// </summary>
        [HarmonyPatch(typeof(TacticalPerception), "GetShotOrigin")]
        internal static class TacticalPerception_GetShotOrigin_PointBlank_Patch
        {
            private static void Postfix(TacticalPerception __instance, Vector3 position, PhoenixPoint.Tactical.Entities.Abilities.TacticalAbilityTarget target, ref Vector3 __result)
            {
                try
                {
                    if (target == null || float.IsNaN(__result.x) || float.IsInfinity(__result.x))
                    {
                        return;
                    }

                    TacticalActor shooter = __instance.TacActor;
                    TacticalActorBase aimed = target.Actor ?? target.DamageReceiver?.GetActor();

                    if (shooter == null || aimed == shooter)
                    {
                        return;
                    }

                    if (aimed != null)
                    {
                        Vector3 flat = aimed.Pos - position;
                        flat.y = 0f;

                        if (flat.magnitude > PullBackRange)
                        {
                            return;
                        }
                    }
                    else if (shooter.TacticalFaction == null || !shooter.TacticalFaction.IsControlledByPlayer)
                    {
                        // Free aim asks with a position-only target (UIStateFreeCam.GetAbilityTarget(Vector3)) for its
                        // camera and damage prediction; the first version skipped those and only the bullet moved
                        // (retest 2026-12-12). Units the player controls are checked whatever the target; AI calls,
                        // which come by the thousand, only with an actor in reach.
                        return;
                    }

                    Vector3 centreLine = new Vector3(position.x, __result.y, position.z);
                    Vector3 delta = __result - centreLine;
                    float length = delta.magnitude;

                    if (length < 0.05f)
                    {
                        return;
                    }

                    Vector3 direction = delta / length;
                    Vector3 flatDirection = new Vector3(direction.x, 0f, direction.z);
                    float flatShare = flatDirection.magnitude;

                    if (flatShare < 0.1f)
                    {
                        return;
                    }

                    flatDirection /= flatShare;
                    float flatMuzzle = length * flatShare;

                    // Each other unit's footprint: the box around its body-part colliders, at any height. A raycast at
                    // muzzle height missed a crouched Forsaken whose colliders top out at the muzzle's height: the
                    // muzzle sat right above its back, free aim looked down from inside the body (no prediction) and
                    // the bullet flew over it (retest 2026-12-12).
                    Dictionary<TacticalActorBase, Bounds> footprints = new Dictionary<TacticalActorBase, Bounds>();
                    Vector3 middle = (centreLine + __result) * 0.5f;

                    foreach (Collider collider in Physics.OverlapSphere(middle, length * 0.5f + FootprintSearch, PhoenixPoint.Common.Utils.UnityLayers.Characters.Mask, QueryTriggerInteraction.Ignore))
                    {
                        TacticalActorBase owner = collider != null ? collider.GetComponentInParent<TacticalActorBase>() : null;

                        // Units only: a building or other object is no body the barrel can reach into, and its box
                        // would pull the muzzle back to the shooter's centre.
                        if (owner == null || owner == shooter || !(owner is TacticalActor))
                        {
                            continue;
                        }

                        if (footprints.TryGetValue(owner, out Bounds bounds))
                        {
                            bounds.Encapsulate(collider.bounds);
                            footprints[owner] = bounds;
                        }
                        else
                        {
                            footprints[owner] = collider.bounds;
                        }
                    }

                    float first = float.MaxValue;
                    TacticalActorBase reached = null;
                    string part = null;
                    Ray flatRay = new Ray(centreLine, flatDirection);

                    foreach (KeyValuePair<TacticalActorBase, Bounds> footprint in footprints)
                    {
                        Bounds column = footprint.Value;
                        column.center = new Vector3(column.center.x, centreLine.y, column.center.z);
                        column.size = new Vector3(column.size.x, 100f, column.size.z);

                        float entry;

                        if (column.Contains(centreLine))
                        {
                            entry = 0f;
                        }
                        else if (!column.IntersectRay(flatRay, out entry))
                        {
                            continue;
                        }

                        if (entry < first && entry < flatMuzzle + SurfaceSlack)
                        {
                            first = entry;
                            reached = footprint.Key;
                            part = $"footprint {footprint.Value.min}-{footprint.Value.max}";
                        }
                    }

                    if (reached == null)
                    {
                        return;
                    }

                    // Distances so far are along the ground; the muzzle moves along its own (maybe sloped) line.
                    float keep = Mathf.Max(0f, first - BodyMargin) / flatShare;

                    if (keep >= length)
                    {
                        return;
                    }

                    Vector3 before = __result;
                    __result = centreLine + direction * keep;

                    if (!ReferenceEquals(_pulledLevel, shooter.TacticalLevel))
                    {
                        _pulledLevel = shooter.TacticalLevel;
                        _pulledLogs = 0;
                        PulledLogged.Clear();
                    }

                    if (_pulledLogs < MaxPulledLogsPerMission && PulledLogged.Add($"{shooter.name}>{reached.name}@{Mathf.RoundToInt(position.x)},{Mathf.RoundToInt(position.z)} h{Mathf.RoundToInt(before.y * 10f)}{(aimed == null ? " position" : "")}"))
                    {
                        TFTVLogger.Always($"[PointBlank] {NameOf(shooter)}'s muzzle reached into {NameOf(reached)} ({part} {first:0.00} m from its centre line, muzzle at {length:0.00} m, {(aimed == null ? "position target: free aim camera or prediction" : "aimed at " + NameOf(aimed))}): " +
                            $"shot origin pulled back {length - keep:0.00} m, {before} -> {__result}");

                        if (++_pulledLogs == MaxPulledLogsPerMission)
                        {
                            TFTVLogger.Always($"[PointBlank] {MaxPulledLogsPerMission} pull-backs logged; the rest of this mission's are not");
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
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

                    Counted[__instance] = $"{NameOf(owner)} {found.collider.name} at {found.point}, {Vector3.Distance(found.point, pos):0.00} m behind the muzzle (stops: {__result})";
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
                    sb.Append($"[PointBlank] {NameOf(shooter)} {__instance.Weapon?.WeaponDef?.name}: muzzle {muzzle} ({Vector2.Distance(new Vector2(shooter.Pos.x, shooter.Pos.z), new Vector2(muzzle.x, muzzle.z)):0.00} m from its centre line), ");
                    sb.Append($"ends {end} ({Vector3.Distance(muzzle, end):0.0} m on), last hit ");
                    sb.Append(lastHit.Collider != null
                        ? $"{(lastHit.Collider.GetComponentInParent<TacticalActorBase>() is TacticalActorBase hitActor ? NameOf(hitActor) : "level")} {lastHit.Collider.name}"
                        : "nothing");

                    if (counted != null)
                    {
                        sb.Append($"; counted at the muzzle: {counted}");
                    }

                    Vector3 dir = startDir.sqrMagnitude > 0.0001f ? startDir.normalized : (end - muzzle).normalized;
                    Collider[] crossed = Physics.OverlapCapsule(muzzle, muzzle + dir * PathProbeLength, 0.02f, ShotMask(), QueryTriggerInteraction.Ignore);

                    foreach (TacticalActor enemy in near)
                    {
                        sb.Append($"\n   {NameOf(enemy)} at {enemy.Pos}, {Vector2.Distance(new Vector2(enemy.Pos.x, enemy.Pos.z), new Vector2(muzzle.x, muzzle.z)):0.00} m from the muzzle; path crosses: ");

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
