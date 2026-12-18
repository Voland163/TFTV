using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Diagnostic: what free aim costs per frame, asked for 2026-12-18 (free aim felt sluggish at Hoplites and the
    /// Cyclops, while keeping TFTV's mesh hit boxes up cost only about 0.16 ms a frame). Times the free-aim state's
    /// per-frame update and its parts (picking what is under the reticle, the damage previews, the target info),
    /// DamagePredictor.Simulate wherever it is called, and counts the physics queries made inside the free-aim update.
    /// Logged per turn by Tactical Tempo's AI loop next to [PhysicsCost] and [MeshHitbox cost]: "[AimCost] ...".
    /// Remove with the other diagnostics before a public release.
    /// </summary>
    internal static class AimPreviewCost
    {
        private sealed class Stat
        {
            public int Calls;
            public long Ticks;
            public long Worst;
        }

        private static readonly string[] Order = { "update", "info at ray", "cursor pick", "previews", "Simulate" };
        private static readonly Dictionary<string, Stat> Stats = new Dictionary<string, Stat>();
        private static readonly Dictionary<string, int> Depth = new Dictionary<string, int>();
        private static readonly Dictionary<string, int> EnteredFrame = new Dictionary<string, int>();
        private static int _frames;
        private static float _aimSeconds;
        private static long _queries;
        private static long _queriesAtStart;
        private static int _slowFrames;

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        private static bool Enter(string key)
        {
            // A call that threw never left; a new frame starts from the top again.
            int frame = Time.frameCount;
            Depth.TryGetValue(key, out int depth);

            if (depth > 0 && EnteredFrame.TryGetValue(key, out int entered) && entered != frame)
            {
                depth = 0;
            }

            Depth[key] = depth + 1;

            if (depth == 0)
            {
                EnteredFrame[key] = frame;
            }

            return depth == 0;
        }

        private static void Leave(string key, long started)
        {
            Depth.TryGetValue(key, out int depth);
            Depth[key] = Math.Max(0, depth - 1);

            if (started == 0)
            {
                return;
            }

            long ticks = Stopwatch.GetTimestamp() - started;

            if (!Stats.TryGetValue(key, out Stat stat))
            {
                stat = new Stat();
                Stats[key] = stat;
            }

            stat.Calls++;
            stat.Ticks += ticks;
            stat.Worst = Math.Max(stat.Worst, ticks);
        }

        internal static void LogTurn(string who)
        {
            try
            {
                if (Stats.Count == 0)
                {
                    return;
                }

                List<string> parts = new List<string>();

                foreach (string key in Order.Concat(Stats.Keys.Except(Order)))
                {
                    if (Stats.TryGetValue(key, out Stat s) && s.Calls > 0)
                    {
                        parts.Add($"{key} {s.Calls} calls, {Ms(s.Ticks):0} ms, {Ms(s.Ticks) / s.Calls:0.00} ms each, worst {Ms(s.Worst):0.0}");
                    }
                }

                string frames = _frames > 0
                    ? $"free aim {_frames} frames in {_aimSeconds:0.0} s ({_frames / Math.Max(0.01f, _aimSeconds):0} fps), {_slowFrames} frames over 50 ms, " +
                      $"{_queries} physics queries inside its updates ({(double)_queries / _frames:0} a frame); "
                    : "no free aim; ";

                TFTVLogger.Always($"[AimCost] {who}: {frames}{string.Join(" | ", parts)}");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
            finally
            {
                Stats.Clear();
                Depth.Clear();
                _frames = 0;
                _aimSeconds = 0f;
                _queries = 0;
                _slowFrames = 0;
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "UpdateState")]
        internal static class UIStateFreeCam_UpdateState_AimCost_Patch
        {
            [HarmonyPriority(Priority.First)]
            private static void Prefix(out long __state)
            {
                __state = 0;

                try
                {
                    if (!Enter("update"))
                    {
                        __state = -1;
                        return;
                    }

                    _frames++;
                    float dt = Time.unscaledDeltaTime;
                    _aimSeconds += dt;
                    _slowFrames += dt > 0.05f ? 1 : 0;
                    _queriesAtStart = PhysicsCastCost.LeafCalls;
                    __state = Stopwatch.GetTimestamp();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(long __state)
            {
                try
                {
                    if (__state > 0)
                    {
                        _queries += Math.Max(0, PhysicsCastCost.LeafCalls - _queriesAtStart);
                    }

                    if (__state != 0)
                    {
                        Leave("update", Math.Max(0, __state));
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch]
        internal static class UIStateFreeCam_Parts_AimCost_Patch
        {
            private static readonly Dictionary<MethodBase, string> Keys = new Dictionary<MethodBase, string>();

            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (KeyValuePair<string, string> part in new Dictionary<string, string>
                {
                    { "UpdateInfoAtRay", "info at ray" },
                    { "GetDamageReceiverUnderCursor", "cursor pick" },
                    { "UpdatePredictionsForDamageReceiver", "previews" },
                })
                {
                    MethodInfo method = AccessTools.Method(typeof(UIStateFreeCam), part.Key);

                    if (method != null)
                    {
                        Keys[method] = part.Value;
                        yield return method;
                    }
                }

                foreach (MethodInfo method in AccessTools.GetDeclaredMethods(typeof(DamagePredictor)).Where(m => m.Name == "Simulate"))
                {
                    Keys[method] = "Simulate";
                    yield return method;
                }
            }

            [HarmonyPriority(Priority.First)]
            private static void Prefix(MethodBase __originalMethod, out long __state)
            {
                __state = 0;

                try
                {
                    if (Keys.TryGetValue(__originalMethod, out string key))
                    {
                        // -1: entered but nested in an outer call of the same kind, which is the one timed.
                        __state = Enter(key) ? Stopwatch.GetTimestamp() : -1;
                    }
                }
                catch (Exception)
                {
                    // Off the main thread (Time.frameCount throws there): not timed.
                }
            }

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(MethodBase __originalMethod, long __state)
            {
                try
                {
                    if (__state != 0 && Keys.TryGetValue(__originalMethod, out string key))
                    {
                        Leave(key, Math.Max(0, __state));
                    }
                }
                catch (Exception)
                {
                    // Off the main thread: not timed.
                }
            }
        }
    }
}
