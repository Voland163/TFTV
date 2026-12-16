using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Levels;
using System;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla bug: loading a tactical save hands out turn-start statuses again, from where units stand at save time.
    ///
    /// A save is made during the player's turn, and loading it plays that turn's start again
    /// (TacticalFaction.PlayTurnCrt): every actor's StartTurn runs, and with it every ApplyStatusAbility whose status
    /// comes at the start of the turn. Those apply their status if its conditions hold now. A Berserker who moved next
    /// to a Triton and was saved got Killer Instinct on load, though it started the turn nowhere near an enemy
    /// (playtest 2026-12-06), and a boost already spent this turn came back. Master Marksman works the same way.
    ///
    /// The statuses the units really had are in the save. So during that replay (a level loaded from a save, before
    /// any turn has started since - the turn-started callback runs after the actors' StartTurn, which vanilla's own
    /// TacticalActor.StartTurn relies on to keep this turn's ability uses), turn-start statuses are not applied.
    /// Auras and everything else StartTurn does are untouched.
    /// </summary>
    internal static class TurnStartStatusOnLoadTacticalVanillaFixes
    {
        private static bool _skipApply;
        private static int _skipped;

        private static bool IsLoadReplay(TacticalLevelController level)
        {
            return level != null && level.IsFromSaveGame && !level.HasAnyTurnStarted;
        }

        [HarmonyPatch(typeof(ApplyStatusAbility), "StartTurn")]
        internal static class ApplyStatusAbility_StartTurn_NoReapplyOnLoad_Patch
        {
            private static void Prefix(ApplyStatusAbility __instance)
            {
                try
                {
                    _skipApply = __instance?.ApplyStatusAbilityDef != null
                        && __instance.ApplyStatusAbilityDef.StatusApplicationTrigger == StatusApplicationTrigger.StartTurn
                        && !__instance.IsAura
                        && IsLoadReplay(__instance.TacticalActorBase?.TacticalLevel);
                }
                catch (Exception e)
                {
                    _skipApply = false;
                    TFTVLogger.Error(e);
                }
            }

            private static Exception Finalizer(Exception __exception)
            {
                _skipApply = false;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(ApplyStatusAbility), "ApplyStatusIfNotApplied")]
        internal static class ApplyStatusAbility_ApplyStatusIfNotApplied_NoReapplyOnLoad_Patch
        {
            private static bool Prefix(ApplyStatusAbility __instance, TacticalActorBase __0)
            {
                if (!_skipApply)
                {
                    return true;
                }

                try
                {
                    if (_skipped++ < 20)
                    {
                        TFTVLogger.Always($"[TurnStartOnLoad] {__instance.TacticalAbilityDef?.name} not applied again to {(__0 as TacticalActor)?.DisplayName ?? __0?.name} while the save loads; its status, if it had one, came with the save");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                return false;
            }
        }
    }
}
