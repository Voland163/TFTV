using Base.Entities.Statuses;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using System;
using System.Diagnostics;
using System.Linq;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Diagnostic. Mounted Mindfraggers have died at a turn start without taking any damage: their Health went to 0
    /// with no source (Rescue Ops 2026-11-27; a Synedrion map 2026-12-06, where the freed mindfragged soldier then
    /// joined Phoenix). The [MCDBG] stack stopped at BaseStat.OnStatChange, short of whatever set the Health.
    ///
    /// TacticalActorBase.OnHealthChange is where vanilla turns Health reaching 0 into Die(). When that happens and
    /// no damage is being applied further up the stack, this logs the whole call stack, so the next case names the
    /// method that set the Health. Deaths from hits, bleeding, fire and the like go through ApplyDamage and are not
    /// logged.
    /// </summary>
    internal static class UnexplainedDeathLogTacticalVanillaFixes
    {
        private const int MaxLogged = 30;
        private static int _logged;

        [HarmonyPatch(typeof(TacticalActorBase), "OnHealthChange")]
        internal static class TacticalActorBase_OnHealthChange_UnexplainedDeathLog_Patch
        {
            private static void Prefix(TacticalActorBase __instance, BaseStat __0, StatChangeType __1, float __2)
            {
                try
                {
                    if (_logged >= MaxLogged || __instance == null || !__instance.InPlay || __1 != (StatChangeType)0
                        || __2 < 1E-05f || __0 == null || (float)__0.Value >= 1E-05f)
                    {
                        return;
                    }

                    var methods = new StackTrace(1, false).GetFrames()?
                        .Select(f => f.GetMethod())
                        .Where(m => m != null)
                        .ToList();

                    if (methods == null || methods.Any(m => m.Name.Contains("ApplyDamage")))
                    {
                        return;
                    }

                    _logged++;

                    string frames = string.Join(" < ", methods
                        .Where(m => m.DeclaringType == null || !m.DeclaringType.FullName.StartsWith("System."))
                        .Take(60)
                        .Select(m => (m.DeclaringType?.Name ?? "?") + "." + m.Name));

                    TacticalActor actor = __instance as TacticalActor;
                    string mounted = __instance.IsMounted ? ", mounted" : "";

                    TFTVLogger.Always($"[DeathNoDamage] {(actor?.DisplayName ?? __instance.name)} ({__instance.name}{mounted}, " +
                        $"{__instance.TacticalFaction?.Faction?.FactionDef?.name}) Health {__2} -> {(float)__0.Value} " +
                        $"(max {(__0 as StatusStat)?.Max}) with no damage being applied, during " +
                        $"{__instance.TacticalLevel?.CurrentFaction?.Faction?.FactionDef?.name}'s turn; via {frames}");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }
    }
}
