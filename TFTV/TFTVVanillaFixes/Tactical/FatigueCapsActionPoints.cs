using HarmonyLib;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Tactical.Entities.Statuses;
using System;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Vanilla: Tired and Exhausted set a unit's action points to 75% / 50% of its maximum, also when it has fewer. Paralysis
    /// is charged before them at the start of a turn, so a tired soldier with 23 of 24 paralysis damage got back the AP it had
    /// just lost and played with 3 of 4 (playtest 2026-12-24). They only lower action points now.
    /// </summary>
    [HarmonyPatch(typeof(FatigueStatus), "ReduceActionPoints")]
    internal static class FatigueCapsActionPoints
    {
        private static bool Prefix(FatigueStatus __instance)
        {
            try
            {
                CharacterStats stats = __instance.TacticalActor.CharacterStats;
                float now = stats.ActionPoints;
                float most = __instance.FatigueStatusDef.ReduceActionPointsTo * (float)stats.ActionPoints.Max;

                if (now < most - 0.01f)
                {
                    TFTVLogger.Always($"[Fatigue] {__instance.TacticalActor.DisplayName} keeps its {now:0.#} AP: {__instance.FatigueStatusDef.name} would have raised it to {most:0.#}");
                }

                stats.ActionPoints.Set(Mathf.Min(now, most), true);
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
