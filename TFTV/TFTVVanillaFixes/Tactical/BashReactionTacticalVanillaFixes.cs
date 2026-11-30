using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using System;
using System.Collections.Generic;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    internal class BashReactionTacticalVanillaFixes
    {
        /// <summary>
        /// A melee riposte could freeze the game for ~25 s (playtest 2026-11-25, Watcher torso ElectricTentacleAttack
        /// against an Armadillo; traced with TFTVBashAnimProbe 2026-11-26).
        ///
        /// Hits taken while a unit is in slow motion (return fire slows the units that will retaliate) are held back
        /// (TacticalActor.PollForPendingHurtReaction waits until its timing scale is back to 1). BashCrt removes that
        /// slow motion as the riposte starts, so the held hurt fires one frame after StartActionAnimation set the
        /// Animator's Action trigger. PlayReactionAnimation only refuses a hurt when IsInActionAnimState, and the
        /// Animator is still in its idle at that frame: the Reaction trigger is set too, the hurt clip replaces the
        /// riposte clip 0.05 s in, and its ActionDo / ShootShot / ActionEnd events never come. The bash then waits out
        /// three 7.5-10 s timeouts.
        ///
        /// A non-forced hurt reaction is now refused while the unit runs a bash of its own, as vanilla already does once
        /// the action state is reached.
        /// </summary>
        [HarmonyPatch(typeof(TacticalActor), nameof(TacticalActor.PlayReactionAnimation))]
        internal static class TacticalActor_PlayReactionAnimation_NotDuringOwnBash_Patch
        {
            private static bool Prefix(TacticalActor __instance, string __0, bool __2)
            {
                try
                {
                    if (__2 || __0 != "Hurt" || __instance == null || __instance.IsDead)
                    {
                        return true;
                    }

                    List<TacticalAbility> executing = __instance.ExecutingAbilities;
                    if (executing == null)
                    {
                        return true;
                    }

                    foreach (TacticalAbility ability in executing)
                    {
                        if (ability is BashAbility)
                        {
                            TFTVLogger.Always($"[BashReaction] {__instance.DisplayName}'s hurt reaction skipped: it is running {ability.AbilityDef?.name}");
                            return false;
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                return true;
            }
        }
    }
}
