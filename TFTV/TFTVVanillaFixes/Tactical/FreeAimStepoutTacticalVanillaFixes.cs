using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla bugs: free aim can't shoot around a corner at an enemy the normal shot can hit.
    ///
    /// A soldier behind a corner shoots by stepping out. Free aim takes the step when it turns to its target
    /// (UIStateFreeCam.TurnFPSCamToActor, _stepoutOffset) and puts its camera at the gun from the stepped-out spot. With
    /// no step the gun is behind the wall: the camera ends up against the wall and shooting is disabled (weapon clipping
    /// into a wall), while the normal shot steps out and fires (playtest 2026-12-01: Ruth Johnston at (0.5, -11.5) behind
    /// a wall, Arthron at (16.5, -4.5)).
    ///
    /// 1. Free aim looks for a firing spot for one body part only, the one TryGetShootTarget picks (the Arthron's torso).
    ///    The normal shot looks part by part and only the head could be hit, from a step 1 m north. Free aim found
    ///    nothing and took no step. Now, when it finds no step and nothing on that enemy can be hit from where the
    ///    soldier stands, it takes the step the normal shot found for another part of the same enemy.
    /// 2. On every camera update it drops the step (ShouldCancelStepout) when the camera looks within 45 degrees of the
    ///    step's own direction, meant for turning to look sideways along it; a step around the end of a wall can point
    ///    at the target too. Now the step is dropped only when the camera turns more than 45 degrees away from the
    ///    target it was taken for.
    /// </summary>
    internal static class FreeAimStepoutTacticalVanillaFixes
    {
        private static readonly float KeepCos = Mathf.Cos(45f * Mathf.Deg2Rad);

        private static readonly AccessTools.FieldRef<UIStateFreeCam, Vector3> StepoutOffset =
            AccessTools.FieldRefAccess<UIStateFreeCam, Vector3>("_stepoutOffset");

        private static readonly AccessTools.FieldRef<UIStateFreeCam, TacticalActor> ControlledActor =
            AccessTools.FieldRefAccess<UIStateFreeCam, TacticalActor>("_controlledActor");

        private static readonly AccessTools.FieldRef<UIStateFreeCam, bool> TurningToActor =
            AccessTools.FieldRefAccess<UIStateFreeCam, bool>("_turningToActor");

        private static readonly AccessTools.FieldRef<UIStateShoot, List<TacticalAbilityTarget>> ValidShoots =
            AccessTools.FieldRefAccess<UIStateShoot, List<TacticalAbilityTarget>>("_selectedValidShoots");

        private static readonly MethodInfo GetCameraPosMethod = AccessTools.Method(typeof(UIStateFreeCam), "GetCameraPosByCameraTarget");
        private static readonly MethodInfo GetFovMethod = AccessTools.Method(typeof(UIStateFreeCam), "GetVerticalFOVNeededForActor");
        private static readonly MethodInfo TurnToPosMethod = AccessTools.Method(typeof(UIStateFreeCam), "TurnFPSCamToPos");

        private sealed class Peek
        {
            internal Vector3 Direction;
            internal string Target;
            internal bool Logged;
        }

        /// <summary>The flat direction from the stepped-out spot to the target, per free-aim state.</summary>
        private static readonly ConditionalWeakTable<UIStateFreeCam, Peek> Peeks = new ConditionalWeakTable<UIStateFreeCam, Peek>();

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude < 1e-6f ? Vector3.zero : v.normalized;
        }

        private static bool IsSet(Vector3 v) => !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z);

        [HarmonyPatch(typeof(UIStateFreeCam), "TurnFPSCamToActor")]
        internal static class UIStateFreeCam_TurnFPSCamToActor_Stepout_Patch
        {
            private static void Postfix(UIStateFreeCam __instance, TacticalActorBase __0, bool __1)
            {
                try
                {
                    Peeks.Remove(__instance);

                    TacticalActor shooter = ControlledActor(__instance);

                    if (shooter == null || __0 == null)
                    {
                        return;
                    }

                    Transform aimPoint = __0.GetAimPoint();

                    if (Flat(StepoutOffset(__instance)) == Vector3.zero)
                    {
                        aimPoint = BorrowNormalShotStep(__instance, shooter, __0, __1) ?? aimPoint;
                    }

                    TurnedTo.Remove(__instance);
                    TurnedTo.Add(__instance, __0);

                    Vector3 offset = StepoutOffset(__instance);

                    if (Flat(offset) == Vector3.zero || aimPoint == null)
                    {
                        return;
                    }

                    Vector3 direction = Flat(aimPoint.position - (shooter.Pos + offset));

                    if (direction != Vector3.zero)
                    {
                        Peeks.Add(__instance, new Peek { Direction = direction, Target = __0.name });
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>
        /// Free aim found no step for its one body part: take the step the normal shot found for another part of the same
        /// enemy, when nothing on it can be hit from where the soldier stands, and turn the camera again from there.
        /// Returns the aim point of the part the step was found for, or null if nothing changed.
        /// </summary>
        private static Transform BorrowNormalShotStep(UIStateFreeCam state, TacticalActor shooter, TacticalActorBase enemy, bool animate)
        {
            List<TacticalAbilityTarget> shoots = ValidShoots(state);

            if (shoots == null || GetCameraPosMethod == null || GetFovMethod == null || TurnToPosMethod == null)
            {
                return null;
            }

            List<TacticalAbilityTarget> onEnemy = shoots
                .Where(t => t != null && t.GetTargetActor() == enemy && IsSet(t.ShootFromPos))
                .ToList();

            if (onEnemy.Count == 0 || onEnemy.Any(t => Vector3.Distance(Flat3(t.ShootFromPos), Flat3(shooter.Pos)) < 0.1f))
            {
                return null;
            }

            TacticalAbilityTarget pick = onEnemy[0];
            Vector3 offset = pick.ShootFromPos - shooter.Pos;
            Transform aimPoint = pick.DamageReceiver?.GetAimPoint() ?? enemy.GetAimPoint();

            if (aimPoint == null)
            {
                return null;
            }

            StepoutOffset(state) = offset;
            TurningToActor(state) = true;

            try
            {
                Vector3 cameraPos = (Vector3)GetCameraPosMethod.Invoke(state, new object[] { aimPoint.position });
                float fov = (float)GetFovMethod.Invoke(state, new object[] { cameraPos, enemy });
                TurnToPosMethod.Invoke(state, new object[] { animate, aimPoint.position, fov });
            }
            finally
            {
                TurningToActor(state) = false;
            }

            TFTVLogger.Always($"[FreeAimStepout] {shooter.DisplayName}: no firing spot for free aim's default part of {enemy.name}; " +
                $"steps out ({offset.x:0.0}, {offset.z:0.0}) as the normal shot does for {pick.DamageReceiver}");

            return aimPoint;
        }

        private static Vector3 Flat3(Vector3 v) => new Vector3(v.x, 0f, v.z);

        /// <summary>Cover closer than this to the free-aim camera, under the reticle, counts as the shooter's own cover.</summary>
        private const float OwnCoverDistance = 2f;
        private const float StepAsideInterval = 0.75f;

        private static readonly AccessTools.FieldRef<UIStateFreeCam, bool> CameraMoving =
            AccessTools.FieldRefAccess<UIStateFreeCam, bool>("_cameraMoving");

        private static readonly MethodInfo AbilityTargetAtMethod = AccessTools.Method(typeof(UIStateFreeCam), "GetAbilityTarget", new[] { typeof(Vector3) });
        private static readonly MethodInfo UseSimulationGetter = AccessTools.PropertyGetter(typeof(UIStateFreeCam), "_useSimulation");
        private static readonly MethodInfo TargetActorGetter = AccessTools.PropertyGetter(typeof(UIStateShoot), "_abilityTargetActor");

        /// <summary>The enemy free aim last turned to, per free-aim state.</summary>
        private static readonly ConditionalWeakTable<UIStateFreeCam, TacticalActorBase> TurnedTo = new ConditionalWeakTable<UIStateFreeCam, TacticalActorBase>();

        private static readonly ConditionalWeakTable<UIStateFreeCam, object[]> LastStepAside = new ConditionalWeakTable<UIStateFreeCam, object[]>();

        /// <summary>
        /// Free aim keeps one step-out, chosen for its target when it turned to it. Aiming at another part of the same
        /// enemy can put the shooter's own cover (the pillar it stepped out from) under the reticle: nothing can be
        /// hit there, though a step the other way or further out would see it (playtest 2026-12-01, Ruth at (0.5, -11.5)
        /// behind a pillar, Arthron at (2.5, -6.5): its shield could be aimed at, its body to the right of it not).
        /// When the reticle is blocked by cover right next to the camera, the step-out search is run again for the
        /// aimed point (at the target's distance) and, if it finds another spot, the shooter steps there and the camera
        /// looks at the same point from it.
        /// </summary>
        [HarmonyPatch(typeof(UIStateFreeCam), nameof(UIStateFreeCam.UpdateInfoAtRay))]
        internal static class UIStateFreeCam_UpdateInfoAtRay_StepAside_Patch
        {
            private static void Postfix(UIStateFreeCam __instance, Ray ray, float fov)
            {
                try
                {
                    if (CameraMoving(__instance) || TurningToActor(__instance) || AbilityTargetAtMethod == null || TurnToPosMethod == null)
                    {
                        return;
                    }

                    if (LastStepAside.TryGetValue(__instance, out object[] last) && Time.unscaledTime - (float)last[0] < StepAsideInterval)
                    {
                        return;
                    }

                    bool blocking = Physics.Raycast(ray, out RaycastHit hit, 60f, PhoenixPoint.Common.Utils.UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore);

                    if (!blocking || hit.distance > OwnCoverDistance || hit.collider.GetComponentInParent<TacticalActorBase>() != null)
                    {
                        return;
                    }

                    TacticalActor shooter = ControlledActor(__instance);
                    PhoenixPoint.Tactical.Entities.Weapons.Weapon weapon = shooter?.Equipments?.SelectedWeapon;

                    if (shooter == null || weapon == null)
                    {
                        return;
                    }

                    TacticalActorBase enemy = TurnedTo.TryGetValue(__instance, out TacticalActorBase turned) && turned != null
                        ? turned
                        : TargetActorGetter?.Invoke(__instance, null) as TacticalActorBase;

                    if (enemy == null)
                    {
                        return;
                    }

                    LastStepAside.Remove(__instance);
                    LastStepAside.Add(__instance, new object[] { Time.unscaledTime });

                    // The aimed point at the enemy's depth: past the cover, on the enemy if the reticle is on it.
                    Transform enemyAim = enemy.GetAimPoint();
                    float distance = Vector3.Distance(ray.origin, enemyAim != null ? enemyAim.position : enemy.Pos);
                    Vector3 aim = ray.GetPoint(Mathf.Max(distance, OwnCoverDistance + 1f));

                    // Spots to try: where the normal shot may fire at this enemy from, and standing. Nearest first.
                    Vector3 current = shooter.Pos + StepoutOffset(__instance);
                    Vector3 eyes = shooter.VisionPoint - shooter.Pos;
                    List<Vector3> spots = new List<Vector3> { shooter.Pos };

                    foreach (TacticalAbilityTarget valid in ValidShoots(__instance) ?? new List<TacticalAbilityTarget>())
                    {
                        if (valid != null && valid.GetTargetActor() == enemy && IsSet(valid.ShootFromPos)
                            && !spots.Any(p => Vector3.Distance(Flat3(p), Flat3(valid.ShootFromPos)) < 0.1f))
                        {
                            spots.Add(valid.ShootFromPos);
                        }
                    }

                    List<string> tried = new List<string>();
                    Vector3? pick = null;

                    foreach (Vector3 spot in spots.OrderBy(p => Vector3.Distance(Flat3(p), Flat3(current))))
                    {
                        if (Vector3.Distance(Flat3(spot), Flat3(current)) < 0.1f)
                        {
                            continue;
                        }

                        Vector3 from = spot + eyes;
                        bool clear = !Physics.Linecast(from, aim, out RaycastHit block, PhoenixPoint.Common.Utils.UnityLayers.BlockingAll, QueryTriggerInteraction.Ignore)
                            || block.collider.GetComponentInParent<TacticalActorBase>() != null
                            || Vector3.Distance(block.point, aim) < 0.3f;

                        tried.Add($"{spot} {(clear ? "clear" : $"blocked by {block.collider.name} at {block.distance:0.0} m")}");

                        if (clear)
                        {
                            pick = spot;
                            break;
                        }
                    }

                    if (pick == null)
                    {
                        return;
                    }

                    Vector3 shootPos = pick.Value;
                    Vector3 offset = shootPos - shooter.Pos;
                    StepoutOffset(__instance) = offset;

                    Peeks.Remove(__instance);
                    Vector3 direction = Flat(aim - shootPos);

                    if (direction != Vector3.zero)
                    {
                        Peeks.Add(__instance, new Peek { Direction = direction, Target = enemy != null ? enemy.name : "aim point" });
                    }

                    TurnToPosMethod.Invoke(__instance, new object[] { true, aim, fov });

                    TFTVLogger.Always($"[FreeAimStepout] {shooter.DisplayName}: own cover {hit.collider.name} {hit.distance:0.0} m under the reticle; " +
                        $"steps to ({offset.x:0.0}, {offset.z:0.0}) to aim at {enemy.name} ({string.Join("; ", tried)})");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "ShouldCancelStepout")]
        internal static class UIStateFreeCam_ShouldCancelStepout_KeepPeek_Patch
        {
            private static bool Prefix(UIStateFreeCam __instance, Vector3 faceDirection, ref bool __result)
            {
                try
                {
                    Vector3 offset = Flat(StepoutOffset(__instance));
                    Vector3 face = Flat(faceDirection);

                    if (offset == Vector3.zero || face == Vector3.zero || !Peeks.TryGetValue(__instance, out Peek peek))
                    {
                        return true;
                    }

                    __result = Vector3.Dot(face, peek.Direction) < KeepCos;

                    bool vanilla = Mathf.Abs(Vector3.Dot(face, offset)) > KeepCos;

                    if (vanilla && !__result && !peek.Logged)
                    {
                        peek.Logged = true;
                        TacticalActor shooter = ControlledActor(__instance);
                        TFTVLogger.Always($"[FreeAimStepout] {shooter?.DisplayName} keeps the step-out ({StepoutOffset(__instance).x:0.0}, " +
                            $"{StepoutOffset(__instance).z:0.0}) aiming at {peek.Target}; vanilla would have dropped it and put the gun behind cover");
                    }

                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return true;
                }
            }
        }
    }
}
