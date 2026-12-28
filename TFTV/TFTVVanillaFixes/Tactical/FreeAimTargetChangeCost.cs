using Base.Levels;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.View.ViewModules;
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
    /// Diagnostic (2026-12-24): where the time goes when the reticle goes to another unit or body part in free aim. Times
    /// the parts of UIStateFreeCam.UpdateInfoAtRay, each without what it calls that is timed on its own, with the physics
    /// queries made in it. "[AimTarget] ..." for the changes that took 5 ms or more. Remove before a public release.
    /// </summary>
    internal static class FreeAimTargetChangeCost
    {
        private const double LogFromMs = 5.0;
        private const int MaxLogs = 60;
        private const string Rest = "the rest";

        private sealed class Part
        {
            public int Calls;
            public long Ticks;
            public long Queries;
        }

        private sealed class Open
        {
            public string Key;
            public long Started, Queries, InnerTicks, InnerQueries;
        }

        private static readonly Dictionary<string, Part> Parts = new Dictionary<string, Part>();
        private static readonly Stack<Open> Running = new Stack<Open>();
        private static readonly Dictionary<MethodBase, string> Keys = new Dictionary<MethodBase, string>();
        private static bool _inside;
        private static int _logs;

        private static Open Start(string key)
        {
            Open open = new Open { Key = key, Queries = PhysicsCastCost.LeafCalls, Started = Stopwatch.GetTimestamp() };
            Running.Push(open);
            return open;
        }

        private static void Stop(Open open)
        {
            long ticks = Stopwatch.GetTimestamp() - open.Started;
            long queries = PhysicsCastCost.LeafCalls - open.Queries;

            // Anything above it threw and never stopped.
            while (Running.Count > 0 && Running.Pop() != open)
            {
            }

            if (!Parts.TryGetValue(open.Key, out Part part))
            {
                Parts[open.Key] = part = new Part();
            }

            part.Calls++;
            part.Ticks += ticks - open.InnerTicks;
            part.Queries += queries - open.InnerQueries;

            if (Running.Count > 0)
            {
                Running.Peek().InnerTicks += ticks;
                Running.Peek().InnerQueries += queries;
            }
        }

        /// <summary>Stands in for the health bars' line trace (FreeAimHealthbarPool's transpiler).</summary>
        internal static CastResult? BarLine(Weapon weapon, Vector3 origin, Vector3 aim, bool isSimulation)
        {
            if (!_inside)
            {
                return weapon.TraceLineOfEffect(origin, aim, isSimulation);
            }

            Open open = Start("bars' lines of fire");

            try
            {
                return weapon.TraceLineOfEffect(origin, aim, isSimulation);
            }
            finally
            {
                Stop(open);
            }
        }

        [HarmonyPatch(typeof(UIStateFreeCam), nameof(UIStateFreeCam.UpdateInfoAtRay))]
        internal static class UIStateFreeCam_UpdateInfoAtRay_AimTarget_Patch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Prefix(UIStateFreeCam __instance, out object[] __state)
            {
                Parts.Clear();
                Running.Clear();
                _inside = _logs < MaxLogs;
                __state = _inside ? new object[] { __instance.SelectedDamageReceiver, Start(Rest) } : null;
            }

            [HarmonyPriority(Priority.First)]
            private static void Postfix(UIStateFreeCam __instance, object[] __state)
            {
                bool inside = _inside;
                _inside = false;

                // The throttle skipped the update: the prefix may not have run.
                if (!inside || __state == null)
                {
                    return;
                }

                Open whole = (Open)__state[1];
                Stop(whole);
                IDamageReceiver now = __instance.SelectedDamageReceiver;
                double ms = Ms(Parts.Values.Sum(p => p.Ticks));

                if (ms < LogFromMs || ReferenceEquals(now, __state[0]))
                {
                    return;
                }

                _logs++;
                TacticalActorBase before = (__state[0] as IDamageReceiver)?.GetActor();
                TacticalActorBase actor = now?.GetActor();
                string what = now == null ? "off the target" : before == actor ? "another part of" : "a new target,";
                TFTVLogger.Always($"[AimTarget] {what} {(actor != null ? actor.DisplayName : "")}: {ms:0.0} ms, {Parts.Values.Sum(p => p.Queries)} physics queries: " +
                    string.Join(" | ", Parts.OrderByDescending(p => p.Value.Ticks)
                        .Select(p => $"{p.Key} {Ms(p.Value.Ticks):0.0} ms ({p.Value.Calls}x, {p.Value.Queries} queries)")));
            }
        }

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        [HarmonyPatch]
        internal static class UIStateFreeCam_Parts_AimTarget_Patch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach ((Type type, string name, string key) in new[]
                {
                    (typeof(UIStateFreeCam), "GetDamageReceiverUnderCursor", "what is under the reticle"),
                    (typeof(UIStateFreeCam), "DestroyAimPointHealthbars", "old bars away"),
                    (typeof(UIStateFreeCam), "CreateOrUpdateTargetActorHealthbars", "listing the parts"),
                    (typeof(UIStateFreeCam), "CreateOrUpdateAimPointHealthbar", "bars"),
                    (typeof(UIStateFreeCam), "UpdatePredictionsForDamageReceiver", "predictions"),
                    (typeof(UIStateFreeCam), "SimulateDamagePrediction", "simulated shots"),
                    (typeof(UIStateFreeCam), "UpdateHealthbarsLOD", "bars' distance check"),
                    (typeof(UIModuleFreeFirstPersonShooting), "OnNewDamageReceiverSelected", "info panel"),
                    (typeof(Weapon), "GetShootTarget", "shooting position search"),
                })
                {
                    MethodInfo method = AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name);

                    if (method != null)
                    {
                        Keys[method] = key;
                        yield return method;
                    }
                }

                MethodInfo setTarget = AccessTools.GetDeclaredMethods(typeof(UIStateShoot)).FirstOrDefault(m => m.Name == "SetShootTarget" && m.GetParameters().Length == 2);

                if (setTarget != null)
                {
                    Keys[setTarget] = "setting the shot target";
                    yield return setTarget;
                }
            }

            [HarmonyPriority(Priority.First)]
            private static void Prefix(MethodBase __originalMethod, out object __state)
            {
                __state = _inside && Keys.TryGetValue(__originalMethod, out string key) ? Start(key) : null;
            }

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(object __state)
            {
                if (__state is Open open && _inside)
                {
                    Stop(open);
                }
            }
        }
    }
}
