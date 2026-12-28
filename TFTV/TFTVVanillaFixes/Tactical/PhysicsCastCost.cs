using Base.Levels;
using HarmonyLib;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Diagnostic (user, 2026-12-16): what the game's physics checks cost, per faction turn, to compare scenery collision with
    /// the drawn-shape prop colliders on and off (Ctrl+Shift+F7). A Snapshot developer said mesh colliders are "crazy
    /// intensive on simulation (AI thinking)"; ray tests against them measured cheaper, but sphere, capsule and box sweeps
    /// and overlap tests were not measured.
    ///
    /// Every game physics query goes through Base.Levels.PhysicsCast: Cast picks one of its private methods by shape, each a
    /// single UnityEngine.Physics call (Raycast / RaycastNonAlloc, SphereCast(NonAlloc), CapsuleCast(NonAlloc),
    /// BoxCast(NonAlloc), OverlapSphere/Capsule/Box(NonAlloc)). Those are timed: physics engine time only. CastSingleOrAll
    /// and OverlapOrCast are timed too: physics plus the game's filters and sorting.
    ///
    /// Not covered: code calling UnityEngine.Physics directly instead of PhysicsCast. Logged per AI turn as [PhysicsCost], from
    /// Tactical Tempo's AI turn loop (TacticalFaction.EndTurn postfixes never fired in play), with the AI turns' total this
    /// mission and whether the prop swap is on.
    /// </summary>
    internal static class PhysicsCastCost
    {
        /// <summary>
        /// Off since 2026-12-24: queries are counted, not timed. Timing took 0.2 us a call on the game's Mono (measured), twice
        /// per query: about 1 s of an enemy turn of 2.4 million queries. The counter takes 3 ns.
        /// </summary>
        private static readonly bool Timed = false;

        private static long _counted;
        private static long _countedAtTurnStart;

        private static readonly string[] Leaves =
        {
            "Raycast", "RaycastAll", "CastSphere", "CastSphereAll", "CastCapsule", "CastCapsuleAll", "CastBox", "CastBoxAll",
            "OverlapSphere", "OverlapCapsule", "OverlapBox",
        };

        private static readonly string[] Wrappers = { "CastSingleOrAll", "OverlapOrCast" };

        private static readonly Dictionary<MethodBase, int> Index = new Dictionary<MethodBase, int>();
        private static readonly string[] Names = Leaves.Concat(Wrappers).ToArray();
        private static readonly long[] TurnTicks = new long[Names.Length];
        private static readonly int[] TurnCalls = new int[Names.Length];
        private static readonly long[] MissionTicks = new long[Names.Length];
        private static readonly int[] MissionCalls = new int[Names.Length];
        private static object _level;
        private static int _turns;

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        /// <summary>Queries counted so far this turn (leaves only), for callers that count their own share (AimPreviewCost).</summary>
        internal static long LeafCalls
        {
            get
            {
                if (!Timed)
                {
                    return _counted;
                }

                long n = 0;

                for (int i = 0; i < Leaves.Length; i++)
                {
                    n += TurnCalls[i];
                }

                return n;
            }
        }

        private static string Describe(long[] ticks, int[] calls)
        {
            long physics = 0, withFilters = 0;
            int queries = 0;
            List<string> parts = new List<string>();

            for (int i = 0; i < Names.Length; i++)
            {
                if (i < Leaves.Length)
                {
                    physics += ticks[i];
                    queries += calls[i];

                    if (calls[i] > 0)
                    {
                        parts.Add($"{Names[i]} {calls[i]} in {Ms(ticks[i]):0.0} ms ({(ticks[i] * 1000000.0 / Stopwatch.Frequency / calls[i]):0.0} us)");
                    }
                }
                else
                {
                    withFilters += ticks[i];
                }
            }

            return $"physics {Ms(physics):0.0} ms for {queries} queries, {Ms(withFilters):0.0} ms with the game's filters and sorting" +
                (parts.Count > 0 ? ": " + string.Join(", ", parts) : "");
        }

        private static void NewMissionIfNeeded(TacticalFaction faction)
        {
            object level = faction?.TacticalLevel;

            if (!ReferenceEquals(level, _level))
            {
                _level = level;
                _turns = 0;
                Array.Clear(MissionTicks, 0, MissionTicks.Length);
                Array.Clear(MissionCalls, 0, MissionCalls.Length);
            }
        }

        [HarmonyPatch]
        internal static class PhysicsCast_Queries_Count_Patch
        {
            private static bool Prepare()
            {
                return !Timed;
            }

            private static IEnumerable<MethodBase> TargetMethods()
            {
                return Leaves.Select(name => (MethodBase)AccessTools.Method(typeof(PhysicsCast), name)).Where(m => m != null);
            }

            private static void Postfix()
            {
                _counted++;
            }
        }

        [HarmonyPatch]
        internal static class PhysicsCast_Queries_Cost_Patch
        {
            private static bool Prepare()
            {
                return Timed;
            }

            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (string name in Names)
                {
                    MethodBase method = AccessTools.Method(typeof(PhysicsCast), name);

                    if (method != null)
                    {
                        Index[method] = Array.IndexOf(Names, name);
                        yield return method;
                    }
                }
            }

            private static void Prefix(out long __state)
            {
                __state = Stopwatch.GetTimestamp();
            }

            private static void Postfix(MethodBase __originalMethod, long __state)
            {
                if (Index.TryGetValue(__originalMethod, out int i))
                {
                    TurnTicks[i] += Stopwatch.GetTimestamp() - __state;
                    TurnCalls[i]++;
                }
            }
        }

        /// <summary>
        /// AI turn start (Tactical Tempo's AI loop): what was counted since the last AI turn (the player's turn, a load) is
        /// logged apart and dropped, so the AI turn line holds the AI turn only.
        /// </summary>
        internal static void AITurnStarted(TacticalFaction faction)
        {
            try
            {
                if (!Timed)
                {
                    _countedAtTurnStart = _counted;
                    return;
                }

                NewMissionIfNeeded(faction);

                if (TurnCalls.Sum() > 0)
                {
                    TFTVLogger.Always($"[PhysicsCost] before {faction?.TacticalFactionDef?.name}'s AI turn (player turn, loading), prop swap {(PropDrawnColliders.Enabled ? "on" : "OFF")}: {Describe(TurnTicks, TurnCalls)}");
                }

                Array.Clear(TurnTicks, 0, TurnTicks.Length);
                Array.Clear(TurnCalls, 0, TurnCalls.Length);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>A labelled stretch (Ctrl+Shift+F6): what was counted since the last turn line or toggle, then dropped.</summary>
        internal static void LogSegment(string label)
        {
            try
            {
                if (TurnCalls.Sum() > 0)
                {
                    TFTVLogger.Always($"[PhysicsCost] {label}, prop swap {(PropDrawnColliders.Enabled ? "on" : "OFF")}: {Describe(TurnTicks, TurnCalls)}");
                }

                Array.Clear(TurnTicks, 0, TurnTicks.Length);
                Array.Clear(TurnCalls, 0, TurnCalls.Length);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        /// <summary>AI turn end (Tactical Tempo's turn summary): this AI turn's physics, and every AI turn's this mission.</summary>
        internal static void AITurnEnded(TacticalFaction faction, float turnSeconds)
        {
            try
            {
                if (!Timed)
                {
                    TFTVLogger.Always($"[PhysicsCost] AI turn {faction?.TacticalFactionDef?.name} {faction?.TurnNumber} ({turnSeconds:0.0} s): {_counted - _countedAtTurnStart} physics queries (counted, not timed)");
                    return;
                }

                NewMissionIfNeeded(faction);
                _turns++;

                for (int i = 0; i < Names.Length; i++)
                {
                    MissionTicks[i] += TurnTicks[i];
                    MissionCalls[i] += TurnCalls[i];
                }

                TFTVLogger.Always($"[PhysicsCost] AI turn {faction?.TacticalFactionDef?.name} {faction?.TurnNumber} ({turnSeconds:0.0} s), prop swap {(PropDrawnColliders.Enabled ? "on" : "OFF")}: {Describe(TurnTicks, TurnCalls)}");
                TFTVLogger.Always($"[PhysicsCost] AI turns this mission ({_turns}): {Describe(MissionTicks, MissionCalls)}");
                Array.Clear(TurnTicks, 0, TurnTicks.Length);
                Array.Clear(TurnCalls, 0, TurnCalls.Length);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
