using Base.Levels;
using Base.Utils.Maths;
using HarmonyLib;
using PhoenixPoint.Tactical.Entities.Weapons;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Line of fire checks of guns in long pieces (playtest 2026-12-24: 112 checks took 75 ms in one frame when going back
    /// from free aim, a single check up to 1,500 physics queries).
    ///
    /// Weapon.TraceLineOfEffect walks the shot's path in steps of one physics tick of flight and casts a ray along each. That
    /// is needed for a grenade's curve, but a gun's path (LineTrajectory) is straight, and it runs on to the edge of the
    /// map when nothing is in the way. Straight paths are walked in pieces of <see cref="PieceLength"/> here, made of whole
    /// steps of the game's. The game sorts the hits of a piece by distance and keeps the nearest one its filter accepts, so
    /// the result is the same.
    ///
    /// One exception: a ray reports only the first point where it meets a mesh. If that point is a hole of a cut-out prop
    /// (CutoutShots) the hit is dropped, and a second crossing of the same mesh further along the piece would be missed. A
    /// piece that went through a hole is walked again in the game's own steps.
    ///
    /// Some checks are also done the game's way and compared; the log line [LineSteps] gives the differences and the time.
    /// </summary>
    internal static class LongLineOfFireSteps
    {
        private const float PieceLength = 12f;
        private const int CompareEvery = 25;
        private const int MaxCompared = 400;
        private const int CompareLogEvery = 50;
        private const int MaxDifferenceLogs = 10;

        private static int _traces, _compared, _different, _ties;
        private static long _longTicks, _shortTicks;
        private static FieldInfo _castField;

        private static void Trace(Trajectory trajectory, float step, TrajectoryUtil.ProcessSegment process, float maxLength)
        {
            if (!(trajectory is LineTrajectory) || !(step > 0f) || step * 2f > PieceLength)
            {
                TrajectoryUtil.Trace(trajectory, step, process, maxLength);
                return;
            }

            _traces++;

            if (_compared >= MaxCompared || _traces % CompareEvery != 0)
            {
                TraceLong(trajectory, step, process, maxLength);
                return;
            }

            long started = Stopwatch.GetTimestamp();
            TraceLong(trajectory, step, process, maxLength);
            long between = Stopwatch.GetTimestamp();
            CastResult? mine = Found(process);
            long again = Stopwatch.GetTimestamp();
            TrajectoryUtil.Trace(trajectory, step, process, maxLength);
            _shortTicks += Stopwatch.GetTimestamp() - again;
            _longTicks += between - started;
            Compare(mine, Found(process));
        }

        private static void TraceLong(Trajectory trajectory, float step, TrajectoryUtil.ProcessSegment process, float maxLength)
        {
            float length = maxLength < 0f ? trajectory.Length : maxLength;
            float piece = step * (int)(PieceLength / step);
            float at = 0f;
            TrajectoryPoint from = PointAt(trajectory, 0f);

            while (at < length)
            {
                float end = Math.Min(at + piece, length);

                // Too far out for the distance to grow any more.
                if (!(end > at))
                {
                    return;
                }

                TrajectoryPoint to = PointAt(trajectory, end);
                int holes = CutoutShots.HolesPassed;
                bool goOn = process(from, to);

                if (CutoutShots.HolesPassed != holes)
                {
                    goOn = WalkPiece(trajectory, step, process, from, at, end);
                }

                if (!goOn)
                {
                    return;
                }

                from = to;
                at = end;
            }
        }

        /// <summary>One piece in the game's own steps. False once something was hit.</summary>
        private static bool WalkPiece(Trajectory trajectory, float step, TrajectoryUtil.ProcessSegment process, TrajectoryPoint from, float at, float end)
        {
            while (at < end)
            {
                float next = Math.Min(at + step, end);

                if (!(next > at))
                {
                    return true;
                }

                TrajectoryPoint to = PointAt(trajectory, next);

                if (!process(from, to))
                {
                    return false;
                }

                from = to;
                at = next;
            }

            return true;
        }

        private static TrajectoryPoint PointAt(Trajectory trajectory, float distance)
        {
            trajectory.Sample(distance, out UnityEngine.Vector3 position, out UnityEngine.Vector3 direction);
            return new TrajectoryPoint { Distance = distance, Position = position, Direction = direction };
        }

        /// <summary>The hit a walk ended with, from the cast its step method works on.</summary>
        private static CastResult? Found(TrajectoryUtil.ProcessSegment process)
        {
            if (process.Target == null)
            {
                return null;
            }

            if (_castField == null || _castField.DeclaringType != process.Target.GetType())
            {
                _castField = AccessTools.Field(process.Target.GetType(), "cast");
            }

            PhysicsCast cast = _castField?.GetValue(process.Target) as PhysicsCast;
            return cast != null && cast.Results.Count > 0 ? cast.Results[0] : (CastResult?)null;
        }

        private static void Compare(CastResult? mine, CastResult? game)
        {
            _compared++;
            bool same = mine.HasValue == game.HasValue
                && (!mine.HasValue || (mine.Value.Point - game.Value.Point).sqrMagnitude < 0.0004f);

            // Two colliders at the same point: the game's sort leaves their order to chance, in its own steps as well.
            if (same && mine.HasValue && mine.Value.Collider != game.Value.Collider)
            {
                _ties++;
            }

            if (!same && ++_different <= MaxDifferenceLogs)
            {
                TFTVLogger.Always($"[LineSteps] different: long pieces {Describe(mine)}, the game's steps {Describe(game)}");
            }

            if (_compared % CompareLogEvery == 0)
            {
                TFTVLogger.Always($"[LineSteps] {_compared} of {_traces} line of fire checks compared, {_different} different, {_ties} with two colliders at the same point; " +
                    $"{Ms(_longTicks) / _compared:0.000} ms each in long pieces, {Ms(_shortTicks) / _compared:0.000} ms in the game's steps");
            }
        }

        private static string Describe(CastResult? hit)
        {
            return hit.HasValue ? $"{(hit.Value.Collider != null ? hit.Value.Collider.name : "?")} at {hit.Value.Point}" : "nothing";
        }

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        [HarmonyPatch]
        internal static class Weapon_TraceLineOfEffect_LongSteps_Patch
        {
            private static MethodBase TargetMethod()
            {
                return AccessTools.GetDeclaredMethods(typeof(Weapon))
                    .Single(m => m.Name == nameof(Weapon.TraceLineOfEffect) && m.GetParameters().Length == 4);
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                MethodInfo walk = AccessTools.Method(typeof(TrajectoryUtil), nameof(TrajectoryUtil.Trace));
                List<CodeInstruction> code = instructions.ToList();
                int found = 0;

                foreach (CodeInstruction line in code)
                {
                    if (line.opcode == OpCodes.Call && line.operand is MethodInfo method && method == walk)
                    {
                        line.operand = AccessTools.Method(typeof(LongLineOfFireSteps), nameof(Trace));
                        found++;
                    }
                }

                if (found != 1)
                {
                    TFTVLogger.Always($"[LineSteps] {found} walks along the line of fire found instead of 1");
                }

                return code;
            }
        }
    }
}
