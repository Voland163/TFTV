using Base.Core;
using Base.Utils.Maths;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;

namespace TFTV.TFTVTacticalTempo
{
    internal static class ActionCamPatches
    {
        [HarmonyPatch(typeof(ShootAbility), nameof(ShootAbility.Activate))]
        internal static class ShootActivatePatch
        {
            private static void Prefix(ShootAbility __instance, object parameter)
            {
                try
                {
                    ActionCam.RecordShot(__instance, parameter);
                }
                catch (Exception e)
                {
                    Log.Error("could not record a shot", e);
                }
            }
        }

        [HarmonyPatch(typeof(Projectile), nameof(Projectile.Activate))]
        internal static class ProjectileActivatePatch
        {
            private static readonly AccessTools.FieldRef<Projectile, ProjectileLogic> LogicRef =
                AccessTools.FieldRefAccess<Projectile, ProjectileLogic>("_logic");

            // Arguments by position: (TacticalActor, Weapon, Trajectory, TacticalAbility).
            private static void Postfix(Projectile __instance, TacticalActor __0, Trajectory __2, TacticalAbility __3)
            {
                try
                {
                    ActionCam.ConsiderBullet(__instance, __0, __2, __3, LogicRef(__instance));
                }
                catch (Exception e)
                {
                    Log.Error("could not consider a bullet", e);
                }
            }
        }

        /// <summary>
        /// The root of the game's Timing tree reports Time.timeScale as its scale. The game never changes
        /// timeScale itself, but values derived from it get cached: animator speeds (TacticalActor.SyncTimeScale)
        /// and waits like FireWeaponAtTargetCrt's 0.5 s / CumulativeScale. While the action cam has time slowed,
        /// the root reports the scale from before, so none of those pick up the slow motion; Unity's animators and
        /// the game's scaled deltas still slow down through Time.timeScale itself.
        /// </summary>
        [HarmonyPatch(typeof(Timing), "ParentCumulativeScale", MethodType.Getter)]
        internal static class RootTimingScalePatch
        {
            private static void Postfix(Timing __instance, ref float __result)
            {
                if (ActionCam.SlowMotionActive && __instance.ParentTime == null)
                {
                    __result = ActionCam.TimeScaleBeforeSlowMotion;
                }
            }
        }

        [HarmonyPatch(typeof(Projectile), nameof(Projectile.Done))]
        internal static class ProjectileDonePatch
        {
            private static void Prefix(Projectile __instance)
            {
                try
                {
                    ActionCam.OnBulletDone(__instance);
                }
                catch (Exception e)
                {
                    Log.Error("could not end a bullet shot", e);
                }
            }
        }
    }
}
