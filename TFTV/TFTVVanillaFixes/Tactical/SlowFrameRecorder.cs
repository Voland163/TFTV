using HarmonyLib;
using PhoenixPoint.Tactical.View;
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
    /// Diagnostic (user, 2026-12-18): what is in the long frames. Free aim had up to 298 frames over 50 ms in a turn while
    /// its own update never took more than about 59 ms, so the time went somewhere else. Each tactical frame is timed
    /// from TacticalView.Update to the next; for a frame over 50 ms one "[SlowFrame]" line gives:
    ///   - the frame's length and whether free aim ran in it;
    ///   - TacticalView.Update as a whole (the game's view update with every mod's hooks on it);
    ///   - each hook on the per-frame methods (TacticalView.Update, UIStateFreeCam.UpdateState, the health bars' and
    ///     first-person panel's LateUpdate), timed one by one: TFTV's and any other mod's;
    ///   - free aim's own update (UIStateFreeCam.UpdateState);
    ///   - whether a garbage collection ran (GC.CollectionCount) and how much the managed heap grew;
    ///   - the physics queries made in the frame (PhysicsCastCost).
    /// What none of these cover is rendering, physics stepping, animation and the game's other code.
    /// Per turn (Tactical Tempo's AI loop, like [AimCost]): "[SlowFrame] summary ..." with how many slow frames had a
    /// garbage collection, a heavy hook, a heavy free-aim update, and the allocation rate.
    /// Remove with the other diagnostics before a public release.
    /// </summary>
    internal static class SlowFrameRecorder
    {
        private const float SlowSeconds = 0.05f;
        private const double HeavyMs = 10.0;
        private const int MaxAimLinesPerTurn = 40;
        private const int MaxOtherLinesPerTurn = 15;
        private const string OwnId = "tftv.slowframe";

        private sealed class Stat
        {
            public int Calls;
            public long Ticks;
            public long Worst;
        }

        private static readonly MethodBase[] PerFrame =
        {
            AccessTools.Method(typeof(TacticalView), "Update"),
            AccessTools.Method(typeof(UIStateFreeCam), "UpdateState"),
            AccessTools.Method(typeof(HealthbarUIActorElement), "LateUpdate"),
            AccessTools.Method(typeof(PhoenixPoint.Tactical.View.ViewControllers.FirstPersonInfoPanelStatusBars), "LateUpdate"),
        };

        private static bool _hooked;
        private static readonly Dictionary<MethodBase, string> HookNames = new Dictionary<MethodBase, string>();

        /// <summary>Hooks on the LateUpdates: they run outside TacticalView.Update, so they add to what is covered.</summary>
        private static readonly HashSet<string> OutsideViewHooks = new HashSet<string>();
        private static bool _inView;
        private static bool _aimInView;

        // This frame (since the last TacticalView.Update).
        private static readonly Dictionary<string, long> FrameHooks = new Dictionary<string, long>();
        private static long _frameViewTicks;
        private static long _frameAimTicks;
        private static bool _frameAimed;
        private static int _gcAtFrameStart;
        private static long _heapAtFrameStart;
        private static long _queriesAtFrameStart;
        private static bool _started;

        // This turn.
        private static readonly Dictionary<string, Stat> TurnHooks = new Dictionary<string, Stat>();
        private static int _frames;
        private static float _seconds;
        private static int _slow;
        private static int _slowAimed;
        private static int _slowWithGc;
        private static int _slowWithHook;
        private static int _slowWithAim;
        private static int _slowWithView;
        private static int _gcs;
        private static long _allocated;
        private static float _slowSeconds;
        private static int _aimLines;
        private static int _otherLines;

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        /// <summary>Times every hook other mods' and TFTV's patches put on the per-frame methods, once.</summary>
        private static void HookOnce()
        {
            if (_hooked)
            {
                return;
            }

            _hooked = true;
            Harmony harmony = new Harmony(OwnId);
            MethodInfo prefix = AccessTools.Method(typeof(SlowFrameRecorder), nameof(HookPrefix));
            MethodInfo postfix = AccessTools.Method(typeof(SlowFrameRecorder), nameof(HookPostfix));
            int hooked = 0;
            List<string> failed = new List<string>();

            foreach (MethodBase original in PerFrame.Where(m => m != null))
            {
                Patches info = Harmony.GetPatchInfo(original);

                if (info == null)
                {
                    continue;
                }

                bool outsideView = original.Name == "LateUpdate";

                foreach (Patch patch in info.Prefixes.Concat(info.Postfixes))
                {
                    MethodInfo method = patch.PatchMethod;

                    if (method == null || method.DeclaringType == typeof(SlowFrameRecorder) || method.DeclaringType?.DeclaringType == typeof(SlowFrameRecorder)
                        || method.DeclaringType?.DeclaringType == typeof(FreeAimOpeningCost) || HookNames.ContainsKey(method))
                    {
                        continue;
                    }

                    string name = $"{method.DeclaringType?.Name}.{method.Name}{(patch.owner.IndexOf("tftv", StringComparison.OrdinalIgnoreCase) >= 0 ? "" : " [" + patch.owner + "]")}";

                    try
                    {
                        HookNames[method] = name;

                        if (outsideView)
                        {
                            OutsideViewHooks.Add(name);
                        }

                        harmony.Patch(method, new HarmonyMethod(prefix), new HarmonyMethod(postfix));
                        hooked++;
                    }
                    catch (Exception e)
                    {
                        HookNames.Remove(method);
                        failed.Add($"{name} ({e.GetType().Name})");
                    }
                }
            }

            TFTVLogger.Always($"[SlowFrame] timing {hooked} per-frame hooks" + (failed.Count > 0 ? $"; could not time {string.Join(", ", failed)}" : ""));
        }

        private static void HookPrefix(out long __state)
        {
            __state = Stopwatch.GetTimestamp();
        }

        private static void HookPostfix(MethodBase __originalMethod, long __state)
        {
            try
            {
                if (__state == 0 || !HookNames.TryGetValue(__originalMethod, out string name))
                {
                    return;
                }

                long ticks = Stopwatch.GetTimestamp() - __state;
                FrameHooks.TryGetValue(name, out long sum);
                FrameHooks[name] = sum + ticks;
            }
            catch (Exception)
            {
                // Never break the hook it times.
            }
        }

        /// <summary>Called at the start of every TacticalView.Update: closes the frame that just ended.</summary>
        private static void FrameTick()
        {
            HookOnce();

            float dt = Time.unscaledDeltaTime;
            int gc = GC.CollectionCount(0);
            long heap = GC.GetTotalMemory(false);
            long queries = PhysicsCastCost.LeafCalls;

            if (_started)
            {
                CloseFrame(dt, gc - _gcAtFrameStart, heap - _heapAtFrameStart, Math.Max(0, queries - _queriesAtFrameStart), heap);
            }

            _started = true;
            _gcAtFrameStart = gc;
            _heapAtFrameStart = heap;
            _queriesAtFrameStart = queries;
            FrameHooks.Clear();
            _frameViewTicks = 0;
            _frameAimTicks = 0;
            _frameAimed = false;
            _aimInView = false;
        }

        private static void CloseFrame(float dt, int gcs, long heapChange, long queries, long heap)
        {
            _frames++;
            _seconds += dt;
            _gcs += gcs;
            _allocated += gcs == 0 && heapChange > 0 ? heapChange : 0;

            string heaviest = null;
            long heaviestTicks = 0;

            foreach (KeyValuePair<string, long> hook in FrameHooks)
            {
                if (!TurnHooks.TryGetValue(hook.Key, out Stat stat))
                {
                    stat = new Stat();
                    TurnHooks[hook.Key] = stat;
                }

                stat.Calls++;
                stat.Ticks += hook.Value;
                stat.Worst = Math.Max(stat.Worst, hook.Value);

                if (hook.Value > heaviestTicks)
                {
                    heaviestTicks = hook.Value;
                    heaviest = hook.Key;
                }
            }

            if (dt < SlowSeconds)
            {
                return;
            }

            _slow++;
            _slowSeconds += dt;
            _slowAimed += _frameAimed ? 1 : 0;
            _slowWithGc += gcs > 0 ? 1 : 0;
            _slowWithHook += Ms(heaviestTicks) >= HeavyMs ? 1 : 0;
            _slowWithAim += Ms(_frameAimTicks) >= HeavyMs ? 1 : 0;
            _slowWithView += Ms(_frameViewTicks) >= HeavyMs ? 1 : 0;

            // Separate caps: loading a save fills a turn's lines with slow frames before any aiming (2026-12-18).
            if (_frameAimed ? _aimLines >= MaxAimLinesPerTurn : _otherLines >= MaxOtherLinesPerTurn)
            {
                return;
            }

            if (_frameAimed)
            {
                _aimLines++;
            }
            else
            {
                _otherLines++;
            }
            long hooksTicks = FrameHooks.Values.Sum();
            string hooks = string.Join(", ", FrameHooks.Where(h => Ms(h.Value) >= 0.5).OrderByDescending(h => h.Value)
                .Take(5).Select(h => $"{h.Key} {Ms(h.Value):0.0}"));
            double covered = Ms(_frameViewTicks) + (_aimInView ? 0 : Ms(_frameAimTicks)) + Ms(FrameHooks.Where(h => OutsideViewHooks.Contains(h.Key)).Sum(h => h.Value));

            TFTVLogger.Always($"[SlowFrame] {dt * 1000f:0} ms{(_frameAimed ? " (free aim)" : "")}: view update {Ms(_frameViewTicks):0.0} ms, " +
                $"free-aim update {Ms(_frameAimTicks):0.0} ms, hooks {Ms(hooksTicks):0.0} ms{(hooks.Length > 0 ? " [" + hooks + "]" : "")}; " +
                $"{(gcs > 0 ? $"GARBAGE COLLECTION ({gcs})" : "no garbage collection")}, heap {heap / 1048576.0:0} MB ({heapChange / 1048576.0:+0.0;-0.0} MB); " +
                $"{queries} physics queries; about {Math.Max(0, dt * 1000f - covered):0} ms outside these (rendering, physics, animation, the game's other code)");
        }

        internal static void LogTurn(string who)
        {
            try
            {
                if (_frames == 0)
                {
                    return;
                }

                string hooks = string.Join(" | ", TurnHooks.OrderByDescending(h => h.Value.Ticks).Take(8)
                    .Select(h => $"{h.Key} {Ms(h.Value.Ticks):0} ms ({Ms(h.Value.Ticks) / Math.Max(1, h.Value.Calls):0.00} a frame, worst {Ms(h.Value.Worst):0.0})"));

                TFTVLogger.Always($"[SlowFrame] summary {who}: {_frames} frames in {_seconds:0.0} s ({_frames / Math.Max(0.01f, _seconds):0} fps), " +
                    $"{_slow} over 50 ms ({_slowSeconds:0.0} s, {_slowAimed} while aiming): {_slowWithGc} with a garbage collection, " +
                    $"{_slowWithHook} with a hook over {HeavyMs:0} ms, {_slowWithAim} with free aim's update over {HeavyMs:0} ms, {_slowWithView} with the view update over {HeavyMs:0} ms; " +
                    $"{_gcs} garbage collections in all (one every {_seconds / Math.Max(1, _gcs):0.0} s), about {_allocated / 1048576.0 / Math.Max(0.01f, _seconds):0.0} MB allocated a second; " +
                    $"hooks: {hooks}");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
            finally
            {
                TurnHooks.Clear();
                _frames = 0;
                _seconds = 0f;
                _slow = 0;
                _slowAimed = 0;
                _slowWithGc = 0;
                _slowWithHook = 0;
                _slowWithAim = 0;
                _slowWithView = 0;
                _gcs = 0;
                _allocated = 0;
                _slowSeconds = 0f;
                _aimLines = 0;
                _otherLines = 0;
            }
        }

        [HarmonyPatch(typeof(TacticalView), "Update")]
        internal static class TacticalView_Update_SlowFrame_Patch
        {
            [HarmonyPriority(Priority.First + 1)]
            private static void Prefix(out long __state)
            {
                __state = 0;

                try
                {
                    FrameTick();
                    _inView = true;
                    __state = Stopwatch.GetTimestamp();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            [HarmonyPriority(Priority.Last - 1)]
            private static void Postfix(long __state)
            {
                _inView = false;

                if (__state != 0)
                {
                    _frameViewTicks += Stopwatch.GetTimestamp() - __state;
                }
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), "UpdateState")]
        internal static class UIStateFreeCam_UpdateState_SlowFrame_Patch
        {
            [HarmonyPriority(Priority.First + 1)]
            private static void Prefix(out long __state)
            {
                __state = Stopwatch.GetTimestamp();
                _frameAimed = true;
                _aimInView |= _inView;
            }

            [HarmonyPriority(Priority.Last - 1)]
            private static void Postfix(long __state)
            {
                _frameAimTicks += Stopwatch.GetTimestamp() - __state;
            }
        }
    }
}
