using Base.AI;
using HarmonyLib;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using System;
using UnityEngine;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// More AI thinking per frame while nothing is moving on screen.
    ///
    /// The AI evaluates as a coroutine that yields once it has used AIFaction.TimeBudget in a frame
    /// (AISettingsDef.MillisecondsEvaluationBudget, stock 10 ms; TimeOff / TimeYield in EvaluateTargets and the
    /// movement-zone target generators). At ~40 fps the AI got at most 40% of each frame: in the 2026-11-25 Bcr5 log a
    /// 16 s decision was at most ~7 s of computing, and deciding took 98-118 s of 180 s AI turns.
    ///
    /// During an AI turn the budget is raised to <see cref="TacticalTempoSettings.AIThinkBudgetMs"/> while no AI or
    /// player walker moves and the action cam is idle; otherwise the stock budget is kept so motion stays smooth.
    /// </summary>
    internal static class AIThinkBudget
    {
        private static readonly AccessTools.FieldRef<AIFaction, AISettingsDef> SettingsRef =
            AccessTools.FieldRefAccess<AIFaction, AISettingsDef>("_aiSettingsDef");

        private static bool? _raised;

        internal static void Tick(TacticalView view)
        {
            TacticalLevelController level = view?.TacticalLevel;
            TacticalFaction current = level?.CurrentFaction;
            if (current == null || current.IsControlledByPlayer)
            {
                return;
            }

            AIFaction ai = AIMoves.AIFactionOf(current);
            if (ai == null)
            {
                return;
            }

            float stock = StockSeconds(ai);
            int ms = TacticalTempoMain.Settings.AIThinkBudgetMs;
            bool calm = !AIMoves.AnyStillWalking && !ConcurrentMoves.AnyWalking && !ActionCam.Busy;
            bool raise = ms > 0 && calm && ms * 0.001f > stock;
            float want = raise ? ms * 0.001f : stock;

            if (Math.Abs(ai.TimeBudget - want) > 1e-6f)
            {
                ai.TimeBudget = want;
            }

            if (_raised != raise)
            {
                _raised = raise;
                Log.Debug("AI think budget " + (want * 1000f).ToString("0") + " ms per frame (" + (raise ? "nothing moving" : "stock") + ")");
            }
        }

        private static float StockSeconds(AIFaction ai)
        {
            try
            {
                AISettingsDef settings = SettingsRef(ai);
                if (settings != null && settings.MillisecondsEvaluationBudget > 0)
                {
                    return settings.MillisecondsEvaluationBudget * 0.001f;
                }
            }
            catch
            {
            }

            return 0.01f;
        }

        internal static void Reset()
        {
            _raised = null;
        }
    }
}
