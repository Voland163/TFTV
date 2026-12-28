using Base.AI;
using Base.Core;
using HarmonyLib;
using System;
using System.Collections.Generic;

namespace TFTV.TFTVTacticalTempo
{
    /// <summary>
    /// One failing AI action no longer ends the whole AI turn.
    ///
    /// AIFaction.EvaluateTargets runs as a coroutine inside the AI turn's coroutine chain. An exception thrown while it
    /// scores targets stops every coroutine above it: the decision, Tactical Tempo's AI loop, the faction's PlayTurnCrt
    /// and the level's NextTurnCrt ("Broken coroutine call chain"), and the AI turn never ends. Playtest 2026-11-28 (Bcr5):
    /// an Anu walker broke a window, the navmesh started updating, a path request in a consideration threw "Map is
    /// updating, cannot calculate path!", and the game sat in the AI turn until it was quit. With simultaneous AI moves
    /// the AI decides while units walk, so map updates during a decision are no longer rare.
    ///
    /// The evaluation is wrapped: an exception is logged, the action's targets are dropped (so a half-scored target is
    /// never picked) and the decision goes on with the other actions.
    /// </summary>
    [HarmonyPatch(typeof(AIFaction), "EvaluateTargets")]
    internal static class AIEvaluationGuard
    {
        // On the method: the game's Harmony takes no notice of a priority on the class.
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(AIAction __0, IList<AIScoredTarget> __3, ref IEnumerator<NextUpdate> __result)
        {
            if (__result != null)
            {
                __result = Guard(__0?.ActionDef?.name, __3, __result);
            }
        }

        private static IEnumerator<NextUpdate> Guard(string action, IList<AIScoredTarget> targets, IEnumerator<NextUpdate> inner)
        {
            while (true)
            {
                bool more;
                try
                {
                    more = inner.MoveNext();
                }
                catch (Exception e)
                {
                    int dropped = targets?.Count ?? 0;
                    try
                    {
                        targets?.Clear();
                    }
                    catch
                    {
                        // a read-only list: nothing to drop
                    }

                    TFTVLogger.Always($"[AI guard] {action ?? "an action"} stopped scoring ({e.GetType().Name}: {e.Message.Split('\n')[0]}); " +
                        $"{dropped} target(s) dropped, the decision goes on without it");
                    TFTVLogger.Error(e);
                    yield break;
                }

                if (!more)
                {
                    yield break;
                }

                yield return inner.Current;
            }
        }
    }
}
