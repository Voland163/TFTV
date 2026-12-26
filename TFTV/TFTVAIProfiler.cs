using Base.AI;
using Base.Core;
using HarmonyLib;
using PhoenixPoint.Tactical.AI;
using PhoenixPoint.Tactical.Entities;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace TFTV
{
    /// <summary>
    /// DIAGNOSTIC (2026-11-26): where AI decision time goes. Setting TacticalTempoSettings.AIProfiler.
    ///
    /// AIFaction.EvaluateActionsAsync is one decision for one unit: BeforeEvaluation (TacAIActor; includes the async
    /// move-range precalc), then per action of the template EvaluateTargets (target generators' FillTargets, then each
    /// consideration's Evaluate per target). All are coroutines run by Timing, yielding when AIFaction.TimeBudget is used
    /// up in a frame.
    ///
    /// Per decision, tagged [AI profile] in TFTV.log and Player.log: wall time, frames, the faction's own main-thread
    /// evaluation stopwatch (AIFaction.TotalTimeElapsedMS), the precalc wait, and main-thread ms per action (scoring +
    /// target generation, target count), per consideration (ms, calls) and per target generator. A turn summary follows
    /// Tactical Tempo's "AI turn" line. Times are Stopwatch ticks around each coroutine step and each Evaluate call,
    /// Harmony patches on those methods included.
    /// </summary>
    internal static class TFTVAIProfiler
    {
        private const string Tag = "[AI profile] ";

        private sealed class Stat
        {
            internal long Ticks;
            internal long GenTicks;
            internal int Count;
        }

        private sealed class Decision
        {
            internal string Actor;
            internal float StartWall;
            internal int StartFrame;
            internal string CurrentAction;
            internal float PrecalcWall;
            internal readonly Dictionary<string, Stat> Actions = new Dictionary<string, Stat>();
            internal readonly Dictionary<string, Stat> Considerations = new Dictionary<string, Stat>();

            /// <summary>By def while deciding: reading a def's name makes a new string, over 200,000 times a turn.</summary>
            internal readonly Dictionary<UnityEngine.Object, Stat> ConsiderationsByDef = new Dictionary<UnityEngine.Object, Stat>();
            internal readonly Dictionary<string, Stat> Generators = new Dictionary<string, Stat>();
        }

        private static Decision _current;

        private static readonly Dictionary<string, Stat> TurnActions = new Dictionary<string, Stat>();
        private static readonly Dictionary<string, Stat> TurnConsiderations = new Dictionary<string, Stat>();
        private static readonly Dictionary<string, Stat> TurnGenerators = new Dictionary<string, Stat>();
        private static int _turnDecisions;
        private static double _turnWall;
        private static double _turnCompute;
        private static double _turnPrecalc;
        private static int _turnFrames;

        private static bool On => TFTVTacticalTempo.TacticalTempoMain.Settings?.AIProfiler == true;

        private static double Ms(long ticks)
        {
            return ticks * 1000.0 / Stopwatch.Frequency;
        }

        private static void Log(string message)
        {
            TFTVLogger.Always(Tag + message);
            UnityEngine.Debug.Log(Tag + message);
        }

        private static Stat Get(Dictionary<string, Stat> map, string key)
        {
            if (!map.TryGetValue(key ?? "?", out Stat stat))
            {
                stat = new Stat();
                map[key ?? "?"] = stat;
            }

            return stat;
        }

        private static string ShortName(string defName)
        {
            if (string.IsNullOrEmpty(defName))
            {
                return "?";
            }

            foreach (string suffix in new[] { "_AIActionDef", "_AIConsiderationDef", "_AITargetGeneratorDef", "AIConsiderationDef", "AITargetGeneratorDef" })
            {
                if (defName.EndsWith(suffix))
                {
                    return defName.Substring(0, defName.Length - suffix.Length);
                }
            }

            return defName;
        }

        #region Decision

        [HarmonyPatch(typeof(AIFaction), nameof(AIFaction.EvaluateActionsAsync))]
        internal static class AIFaction_EvaluateActionsAsync_Profile
        {
            private static void Postfix(AIFaction __instance, IEnumerable<IAIActor> __0, ref IEnumerator<NextUpdate> __result)
            {
                if (On && __result != null)
                {
                    __result = WrapDecision(__instance, __0, __result);
                }
            }
        }

        private static IEnumerator<NextUpdate> WrapDecision(AIFaction faction, IEnumerable<IAIActor> actors, IEnumerator<NextUpdate> inner)
        {
            Begin(actors);
            try
            {
                while (inner.MoveNext())
                {
                    yield return inner.Current;
                }
            }
            finally
            {
                End(faction);
            }
        }

        private static void Begin(IEnumerable<IAIActor> actors)
        {
            try
            {
                IAIActor first = actors?.FirstOrDefault();
                TacticalActor actor = (first as TacAIActor)?.TacticalActor;
                string name = actor != null
                    ? actor.DisplayName + " (" + ((float)actor.CharacterStats.ActionPoints).ToString("0.#") + " AP)"
                    : first?.ToString() ?? "?";
                _current = new Decision { Actor = name, StartWall = Time.realtimeSinceStartup, StartFrame = Time.frameCount };
            }
            catch (Exception e)
            {
                _current = null;
                Log("begin failed: " + e.Message);
            }
        }

        private static void End(AIFaction faction)
        {
            Decision d = _current;
            _current = null;
            if (d == null)
            {
                return;
            }

            try
            {
                foreach (KeyValuePair<UnityEngine.Object, Stat> pair in d.ConsiderationsByDef)
                {
                    Stat named = Get(d.Considerations, pair.Key.name);
                    named.Ticks += pair.Value.Ticks;
                    named.Count += pair.Value.Count;
                }

                float wall = Time.realtimeSinceStartup - d.StartWall;
                int frames = Time.frameCount - d.StartFrame;
                double compute = faction.TotalTimeElapsedMS / 1000.0;
                string picked = ShortName(faction.EvaluationResult?.Action?.ActionDef?.name ?? "nothing");

                _turnDecisions++;
                _turnWall += wall;
                _turnCompute += compute;
                _turnFrames += frames;
                _turnPrecalc += d.PrecalcWall;
                Merge(TurnActions, d.Actions);
                Merge(TurnConsiderations, d.Considerations);
                Merge(TurnGenerators, d.Generators);

                Log(d.Actor + " -> " + picked + ": " + wall.ToString("0.00") + " s, " + frames + " frames ("
                    + (wall > 0f ? (frames / wall).ToString("0") : "?") + " fps), AI compute " + compute.ToString("0.00") + " s ("
                    + (wall > 0f ? (100.0 * compute / wall).ToString("0") : "?") + "% of the wall time), move-range precalc wait "
                    + d.PrecalcWall.ToString("0.00") + " s");
                if (wall >= 0.5f)
                {
                    LogTables("  ", d.Actions, d.Considerations, d.Generators, 8, 10, 6);
                }
            }
            catch (Exception e)
            {
                Log("end failed: " + e.Message);
            }
        }

        private static void Merge(Dictionary<string, Stat> into, Dictionary<string, Stat> from)
        {
            foreach (KeyValuePair<string, Stat> pair in from)
            {
                Stat stat = Get(into, pair.Key);
                stat.Ticks += pair.Value.Ticks;
                stat.GenTicks += pair.Value.GenTicks;
                stat.Count += pair.Value.Count;
            }
        }

        private static void LogTables(string indent, Dictionary<string, Stat> actions, Dictionary<string, Stat> considerations, Dictionary<string, Stat> generators,
            int topActions, int topConsiderations, int topGenerators)
        {
            Log(indent + "actions (scoring ms + target ms / targets): " + string.Join(" | ", actions
                .OrderByDescending(p => p.Value.Ticks + p.Value.GenTicks).Take(topActions)
                .Select(p => ShortName(p.Key) + " " + Ms(p.Value.Ticks).ToString("0") + "+" + Ms(p.Value.GenTicks).ToString("0") + "/" + p.Value.Count)));
            Log(indent + "considerations (ms / calls): " + string.Join(" | ", considerations
                .OrderByDescending(p => p.Value.Ticks).Take(topConsiderations)
                .Select(p => ShortName(p.Key) + " " + Ms(p.Value.Ticks).ToString("0") + "/" + p.Value.Count)));
            Log(indent + "target generators (ms / runs): " + string.Join(" | ", generators
                .OrderByDescending(p => p.Value.Ticks).Take(topGenerators)
                .Select(p => ShortName(p.Key) + " " + Ms(p.Value.Ticks).ToString("0") + "/" + p.Value.Count)));
        }

        /// <summary>After Tactical Tempo's "AI turn" line.</summary>
        internal static void LogTurn(string faction, float turnSeconds)
        {
            try
            {
                if (_turnDecisions > 0)
                {
                    Log("TURN " + faction + ": " + _turnDecisions + " decisions took " + _turnWall.ToString("0.0") + " s of the " + turnSeconds.ToString("0.0")
                        + " s turn (" + (_turnWall > 0 ? (_turnFrames / _turnWall).ToString("0") : "?") + " fps); AI compute "
                        + _turnCompute.ToString("0.0") + " s; move-range precalc waits " + _turnPrecalc.ToString("0.0") + " s");
                    LogTables("  turn ", TurnActions, TurnConsiderations, TurnGenerators, 12, 15, 8);
                    TFTVAIShotMemo.LogTurn(faction);
#if AGENT_TEST
                    TFTVAgentTestShots.LogTurn(faction);
#endif
                }
            }
            catch (Exception e)
            {
                Log("turn summary failed: " + e.Message);
            }

            Clear();
        }

        internal static void Clear()
        {
            _current = null;
            TurnActions.Clear();
            TurnConsiderations.Clear();
            TurnGenerators.Clear();
            _turnDecisions = 0;
            _turnWall = 0;
            _turnCompute = 0;
            _turnPrecalc = 0;
            _turnFrames = 0;
        }

        #endregion

        #region Actions, precalc

        [HarmonyPatch(typeof(AIFaction), "EvaluateTargets")]
        internal static class AIFaction_EvaluateTargets_Profile
        {
            private static void Postfix(AIAction __0, IList<AIScoredTarget> __3, ref IEnumerator<NextUpdate> __result)
            {
                if (_current != null && __result != null)
                {
                    __result = WrapAction(__0?.ActionDef?.name, __3, __result);
                }
            }
        }

        private static IEnumerator<NextUpdate> WrapAction(string action, IList<AIScoredTarget> targets, IEnumerator<NextUpdate> inner)
        {
            Decision d = _current;
            Stat stat = d != null ? Get(d.Actions, action) : null;
            while (true)
            {
                long start = Stopwatch.GetTimestamp();
                if (d != null)
                {
                    d.CurrentAction = action;
                }

                bool more = inner.MoveNext();
                if (stat != null)
                {
                    stat.Ticks += Stopwatch.GetTimestamp() - start;
                }

                if (!more)
                {
                    break;
                }

                yield return inner.Current;
            }

            if (stat != null)
            {
                stat.Count += targets?.Count ?? 0;
            }
        }

        [HarmonyPatch(typeof(TacAIActor), nameof(TacAIActor.BeforeEvaluation))]
        internal static class TacAIActor_BeforeEvaluation_Profile
        {
            private static void Postfix(ref IEnumerator<NextUpdate> __result)
            {
                if (_current != null && __result != null)
                {
                    __result = WrapPrecalc(__result);
                }
            }
        }

        private static IEnumerator<NextUpdate> WrapPrecalc(IEnumerator<NextUpdate> inner)
        {
            Decision d = _current;
            float start = Time.realtimeSinceStartup;
            try
            {
                while (inner.MoveNext())
                {
                    yield return inner.Current;
                }
            }
            finally
            {
                if (d != null)
                {
                    d.PrecalcWall += Time.realtimeSinceStartup - start;
                }
            }
        }

        #endregion

        #region Considerations and target generators

        private static IEnumerable<Assembly> AIAssemblies()
        {
            yield return typeof(AIConsideration).Assembly;
            yield return typeof(TacAIActor).Assembly;
            yield return typeof(TFTVAIProfiler).Assembly;
        }

        private static IEnumerable<MethodBase> Overrides(Type baseType, string name, int paramCount)
        {
            HashSet<MethodBase> seen = new HashSet<MethodBase>();
            foreach (Assembly assembly in AIAssemblies().Distinct())
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }

                foreach (Type type in types)
                {
                    if (type.IsAbstract || type.IsGenericTypeDefinition || !baseType.IsAssignableFrom(type))
                    {
                        continue;
                    }

                    MethodInfo method = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                        .FirstOrDefault(m => m.Name == name && !m.IsAbstract && m.GetParameters().Length == paramCount && m.GetMethodBody() != null);
                    if (method != null && seen.Add(method))
                    {
                        yield return method;
                    }
                }
            }
        }

        [HarmonyPatch]
        internal static class AIConsideration_Evaluate_Profile
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                return Overrides(typeof(AIConsideration), "Evaluate", 3).ToList();
            }

            [HarmonyPriority(Priority.First)]
            private static void Prefix(out long __state)
            {
                __state = _current != null ? Stopwatch.GetTimestamp() : 0L;
            }

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(AIConsideration __instance, long __state)
            {
                Decision d = _current;
                if (d == null || __state == 0L)
                {
                    return;
                }

                UnityEngine.Object def = __instance?.BaseDef;
                if (def is null)
                {
                    return;
                }

                if (!d.ConsiderationsByDef.TryGetValue(def, out Stat stat))
                {
                    stat = new Stat();
                    d.ConsiderationsByDef[def] = stat;
                }

                stat.Ticks += Stopwatch.GetTimestamp() - __state;
                stat.Count++;
            }
        }

        [HarmonyPatch]
        internal static class AITargetGenerator_FillTargets_Profile
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                return Overrides(typeof(AITargetGenerator), "FillTargets", 6).ToList();
            }

            private static void Postfix(AITargetGenerator __instance, ref IEnumerator<NextUpdate> __result)
            {
                if (_current != null && __result != null)
                {
                    __result = WrapGenerator(__instance?.BaseDef?.name, __result);
                }
            }
        }

        private static IEnumerator<NextUpdate> WrapGenerator(string generator, IEnumerator<NextUpdate> inner)
        {
            Decision d = _current;
            Stat stat = d != null ? Get(d.Generators, generator) : null;
            if (stat != null)
            {
                stat.Count++;
            }

            while (true)
            {
                long start = Stopwatch.GetTimestamp();
                bool more = inner.MoveNext();
                long spent = Stopwatch.GetTimestamp() - start;
                if (stat != null)
                {
                    stat.Ticks += spent;
                    if (d.CurrentAction != null)
                    {
                        Get(d.Actions, d.CurrentAction).GenTicks += spent;
                    }
                }

                if (!more)
                {
                    break;
                }

                yield return inner.Current;
            }
        }

        #endregion
    }
}
